using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using MyReplayLibrary.Obs;
using OpenCvSharp;

namespace MyReplayLibrary.Draft;

/// <summary>
/// Feeds <see cref="DraftDetector"/> with the game as OBS sees it: a few screenshots a second of
/// the game capture source in OBS's current scene, taken over OBS's WebSocket. Only reads from
/// OBS; it never switches scenes or changes sources.
/// </summary>
public sealed class ObsDraftWatcher(ILogger<ObsDraftWatcher> logger) {
    private const string GameProcess = "HeroesOfTheStorm_x64";
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    /// <summary>How often to check that the game is still running.</summary>
    private static readonly TimeSpan GameCheck = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Watches until cancelled, calling <paramref name="onEvent"/> for everything the detector
    /// reports. <paramref name="sourceName"/> picks the OBS source; by default the first game
    /// capture in the current program scene. Idles while the game isn't running; losing OBS is
    /// logged and retried.
    /// </summary>
    public async Task RunAsync(Func<DraftEvent, Task> onEvent, string? sourceName, CancellationToken cancellationToken) {
        using var detector = new DraftDetector();
        var clock = Stopwatch.StartNew();
        while (!cancellationToken.IsCancellationRequested) {
            try {
                if (!GameRunning()) {
                    await Task.Delay(GameCheck, cancellationToken);
                    continue;
                }

                await WatchAsync(detector, clock, onEvent, sourceName, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                break;
            }
            catch (Exception x) {
                logger.LogInformation("Not watching the draft: {message}; retrying in {delay}s", x.Message, RetryDelay.TotalSeconds);
                await Task.Delay(RetryDelay, cancellationToken);
            }
        }
    }

    private async Task WatchAsync(DraftDetector detector, Stopwatch clock, Func<DraftEvent, Task> onEvent,
        string? sourceName, CancellationToken cancellationToken) {
        var connection = ObsConnection.FromObsConfig()
                         ?? throw new InvalidOperationException("OBS's WebSocket server isn't enabled");
        await using var client = await ObsClient.ConnectAsync(connection, 0, cancellationToken);
        var source = sourceName ?? await FindGameCaptureAsync(client, cancellationToken);
        logger.LogInformation("Watching OBS source {source} for drafts and profiles", source);

        using var timer = new PeriodicTimer(Interval);
        var checkedGame = clock.Elapsed;
        do {
            if (clock.Elapsed - checkedGame > GameCheck) {
                checkedGame = clock.Elapsed;
                if (!GameRunning()) {
                    logger.LogInformation("The game closed; stopped watching OBS");
                    return;
                }
            }

            using var frame = await ScreenshotAsync(client, source, cancellationToken);
            if (frame is null || frame.Empty()) {
                continue;
            }

            foreach (var e in detector.Process(frame, clock.Elapsed)) {
                await onEvent(e);
            }
        } while (await timer.WaitForNextTickAsync(cancellationToken));
    }

    private static bool GameRunning() {
        var processes = Process.GetProcessesByName(GameProcess);
        foreach (var p in processes) {
            p.Dispose();
        }

        return processes.Length > 0;
    }

    /// <summary>The first game capture source in OBS's current program scene.</summary>
    private static async Task<string> FindGameCaptureAsync(ObsClient client, CancellationToken cancellationToken) {
        var scene = (await RequestAsync(client, "GetCurrentProgramScene", null, cancellationToken))
            .GetProperty("currentProgramSceneName").GetString()!;
        var items = await RequestAsync(client, "GetSceneItemList", new JsonObject { ["sceneName"] = scene }, cancellationToken);
        foreach (var item in items.GetProperty("sceneItems").EnumerateArray()) {
            if (item.TryGetProperty("inputKind", out var kind) && kind.GetString() == "game_capture") {
                return item.GetProperty("sourceName").GetString()!;
            }
        }

        throw new InvalidOperationException($"OBS scene '{scene}' has no game capture source");
    }

    private static async Task<Mat?> ScreenshotAsync(ObsClient client, string source, CancellationToken cancellationToken) {
        var shot = await RequestAsync(client, "GetSourceScreenshot", new JsonObject {
            ["sourceName"] = source,
            ["imageFormat"] = "jpg",
            // Only the height: OBS keeps the game's proportions (1728x1080 for a 1920x1200 game),
            // which the detector needs to place things; given both, it stretches to them.
            ["imageHeight"] = DraftLayout.Height,
            ["imageCompressionQuality"] = 90,
        }, cancellationToken);
        var dataUri = shot.GetProperty("imageData").GetString();
        if (string.IsNullOrEmpty(dataUri)) {
            return null;
        }

        var bytes = Convert.FromBase64String(dataUri[(dataUri.IndexOf(',') + 1)..]);
        return Cv2.ImDecode(bytes, ImreadModes.Color);
    }

    private static async Task<System.Text.Json.JsonElement> RequestAsync(ObsClient client, string type, JsonObject? data,
        CancellationToken cancellationToken) {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        return await client.RequestAsync(type, data, timeout.Token);
    }
}
