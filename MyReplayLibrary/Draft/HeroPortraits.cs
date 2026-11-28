using System.Reflection;
using OpenCvSharp;

namespace MyReplayLibrary.Draft;

/// <summary>
/// The app's hero portraits (embedded from MyHotsInfo\Resources\Images\Portraits), used to name
/// the hero in a ban slot. Ban slots always show the default portrait, so skins don't matter
/// there. A hero is known by its portrait key: the file name without <c>portrait_</c>, which is
/// the display name run through <c>Strip()</c> (e.g. "thebutcher", "ltmorales", "lucio").
/// </summary>
public sealed class HeroPortraits : IDisposable {
    private const string ResourcePrefix = "Portraits.portrait_";

    /// <summary>Portrait sizes tried, because the game scales portraits differently per hero.</summary>
    private static readonly int[] BanSizes = [56, 61, 66, 71, 76, 81, 86, 91, 96];

    private readonly Dictionary<string, Mat[]> _scaled = [];

    public HeroPortraits() {
        var assembly = typeof(HeroPortraits).Assembly;
        foreach (var name in assembly.GetManifestResourceNames()) {
            if (!name.StartsWith(ResourcePrefix) || !name.EndsWith(".png") || name.EndsWith("_circle.png")) {
                continue;
            }

            var key = name[ResourcePrefix.Length..^".png".Length];
            using var portrait = Load(assembly, name);
            _scaled[key] = [.. BanSizes.Select(s => portrait.Resize(new Size(s, s), 0, 0, InterpolationFlags.Area))];
        }

        if (_scaled.Count == 0) {
            throw new InvalidOperationException("No hero portraits are embedded in MyReplayLibrary");
        }

        Keys = [.. _scaled.Keys.Order()];
    }

    /// <summary>Every hero's portrait key, sorted.</summary>
    public IReadOnlyList<string> Keys { get; }

    /// <summary>The best-matching hero for a ban-slot crop and its score (normalised correlation, up to 1).</summary>
    public (string Hero, double Score) Identify(Mat crop) {
        var best = ("", double.MinValue);
        using var result = new Mat();
        foreach (var (key, sizes) in _scaled) {
            foreach (var portrait in sizes) {
                if (portrait.Width < crop.Width || portrait.Height < crop.Height) {
                    continue;
                }

                Cv2.MatchTemplate(portrait, crop, result, TemplateMatchModes.CCoeffNormed);
                result.MinMaxLoc(out _, out double score);
                if (score > best.Item2) {
                    best = (key, score);
                }
            }
        }

        return best;
    }

    /// <summary>How well a ban-slot crop matches one hero's portrait.</summary>
    public double Score(Mat crop, string hero) {
        if (!_scaled.TryGetValue(hero, out var sizes)) {
            return double.MinValue;
        }

        var best = double.MinValue;
        using var result = new Mat();
        foreach (var portrait in sizes) {
            if (portrait.Width < crop.Width || portrait.Height < crop.Height) {
                continue;
            }

            Cv2.MatchTemplate(portrait, crop, result, TemplateMatchModes.CCoeffNormed);
            result.MinMaxLoc(out _, out double score);
            best = Math.Max(best, score);
        }

        return best;
    }

    public void Dispose() {
        foreach (var mats in _scaled.Values) {
            foreach (var m in mats) {
                m.Dispose();
            }
        }
    }

    private static Mat Load(Assembly assembly, string resource) {
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return Cv2.ImDecode(memory.ToArray(), ImreadModes.Color);
    }
}
