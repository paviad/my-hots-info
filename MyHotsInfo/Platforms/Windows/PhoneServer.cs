using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using MyHotsInfo.Utils;
using MyReplayLibrary;

namespace MyHotsInfo.WinUI;

/// <summary>
/// Serves the prematch view to a phone on the local network, for playing on one screen: a page
/// at <c>/</c> that polls <c>/api/state</c>, and the hero portraits at <c>/img/{key}</c>. Runs
/// while <see cref="AppSettings.PhoneViewEnabled"/> is set, restarting when the settings change.
/// Read-only: nothing on the phone can change the app.
/// </summary>
public sealed partial class PhoneServer {
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly SettingsStore _settings;
    private readonly PrematchState _prematch;
    private readonly ProfileScanStatus _reader;
    private readonly ILogger<PhoneServer> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private WebApplication? _app;
    private int _port;

    public PhoneServer(SettingsStore settings, PrematchState prematch, ProfileScanStatus reader, ILogger<PhoneServer> logger) {
        _settings = settings;
        _prematch = prematch;
        _reader = reader;
        _logger = logger;
        settings.Changed += () => _ = ApplyAsync();
    }

    /// <summary>Whether it's serving, or why it isn't, for the settings page.</summary>
    public string Status { get; private set; } = "Off";

    /// <summary>The addresses a phone on the same network can open; empty while off.</summary>
    public IReadOnlyList<string> Urls { get; private set; } = [];

    /// <summary>Raised when <see cref="Status"/> or <see cref="Urls"/> change, on any thread.</summary>
    public event Action? Changed;

    /// <summary>Starts, stops or restarts the server to match the settings.</summary>
    public async Task ApplyAsync() {
        await _lock.WaitAsync();
        try {
            var s = _settings.Current;
            var want = s.PhoneViewEnabled ? s.PhoneViewPort : 0;
            if (_app is not null && want == _port) {
                return;
            }

            if (_app is { } old) {
                _app = null;
                await old.StopAsync();
                await old.DisposeAsync();
                Set("Off", []);
            }

            _port = want;
            if (want == 0) {
                return;
            }

            try {
                var app = Build(want);
                await app.StartAsync();
                _app = app;
                Set($"Serving on port {want}", [.. LocalAddresses().Select(a => $"http://{a}:{want}/")]);
            }
            catch (Exception x) {
                _logger.LogWarning(x, "Phone view couldn't start on port {port}", want);
                _port = 0;
                Set($"Couldn't start on port {want}: {x.GetBaseException().Message}", []);
            }
        }
        finally {
            _lock.Release();
        }
    }

    private void Set(string status, IReadOnlyList<string> urls) {
        Status = status;
        Urls = urls;
        Changed?.Invoke();
    }

    private WebApplication Build(int port) {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions {
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.WebHost.ConfigureKestrel(k => k.ListenAnyIP(port));
        builder.Logging.ClearProviders();

        var app = builder.Build();
        app.MapGet("/", () => Results.Text(Page.Value, "text/html; charset=utf-8"));
        app.MapGet("/api/state", GetState);
        app.MapGet("/img/{key}", GetImage);
        return app;
    }

    /// <summary>The state as JSON, or 304 when the phone already has it.</summary>
    private async Task<IResult> GetState(HttpContext ctx) {
        var state = await MainThread.InvokeOnMainThreadAsync(() => PhoneSnapshot.Build(_prematch, _reader));
        var json = JsonSerializer.SerializeToUtf8Bytes(state, JsonOptions);
        var etag = $"\"{Convert.ToHexString(SHA256.HashData(json), 0, 8)}\"";
        ctx.Response.Headers.CacheControl = "no-cache";
        ctx.Response.Headers.ETag = etag;
        return ctx.Request.Headers.IfNoneMatch == etag
            ? Results.StatusCode(StatusCodes.Status304NotModified)
            : Results.Bytes(json, "application/json");
    }

    /// <summary>A hero portrait, as the build put it next to the app: <c>portrait_{key}.scale-100.png</c>.</summary>
    private static IResult GetImage(string key, HttpContext ctx) {
        if (!KeyPattern().IsMatch(key)) {
            return Results.NotFound();
        }

        var file = new[] { $"portrait_{key}.scale-100.png", $"portrait_{key}.png" }
            .Select(f => Path.Combine(AppContext.BaseDirectory, f))
            .FirstOrDefault(File.Exists);
        if (file is null) {
            return Results.NotFound();
        }

        ctx.Response.Headers.CacheControl = "public, max-age=86400";
        return Results.File(file, "image/png");
    }

    [GeneratedRegex("^[a-z0-9_]+$")]
    private static partial Regex KeyPattern();

    private static readonly Lazy<string> Page = new(() => {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("MyHotsInfo.Web.phone.html")
                           ?? throw new InvalidOperationException("The phone page isn't in the app");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    /// <summary>
    /// The machine's IPv4 addresses on networks that are up, those with a gateway (the real
    /// Wi-Fi or Ethernet, not WSL's or Hyper-V's virtual switches) first.
    /// </summary>
    private static IEnumerable<IPAddress> LocalAddresses() =>
        from nic in NetworkInterface.GetAllNetworkInterfaces()
        where nic.OperationalStatus == OperationalStatus.Up
              && nic.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
        let ip = nic.GetIPProperties()
        orderby ip.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork) descending
        from a in ip.UnicastAddresses
        where a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address)
        select a.Address;
}
