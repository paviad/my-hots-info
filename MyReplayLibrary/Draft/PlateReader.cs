using MyHotsInfo.Extensions;
using OpenCvSharp;
using Tesseract;

namespace MyReplayLibrary.Draft;

/// <summary>
/// Reads the hero name off a locked pick's name plate. The plate shows the hero's name whatever
/// skin was picked, which the hex portrait doesn't.
/// </summary>
public sealed class PlateReader : IDisposable {
    private readonly TesseractEngine _engine;
    private readonly IReadOnlyList<string> _heroes;

    /// <param name="heroes">Portrait keys of the heroes a plate may show.</param>
    public PlateReader(IReadOnlyList<string> heroes) {
        _heroes = heroes;
        _engine = new(AppPaths.TessDataPath, "eng", EngineMode.LstmOnly) { DefaultPageSegMode = PageSegMode.SingleLine };
        _engine.SetVariable("tessedit_char_whitelist", "ABCDEFGHIJKLMNOPQRSTUVWXYZ'.-: ");
        _engine.SetVariable("debug_file", "NUL");
    }

    /// <summary>The hero on the plate of <paramref name="playerSlot"/>, how sure the match is (0-1), and the raw text.</summary>
    public (string Hero, double Score, string Text) Read(Mat frame, int playerSlot) {
        using var crop = Straighten(frame, playerSlot);
        using var clean = Clean(crop);
        return ReadText(clean);
    }

    /// <summary>The hero named by a line of black capitals on white, how sure the match is (0-1), and the raw text.</summary>
    public (string Hero, double Score, string Text) ReadText(Mat clean) {
        Cv2.ImEncode(".png", clean, out var png);
        using var pix = Pix.LoadFromMemory(png);
        using var page = _engine.Process(pix);
        var text = page.GetText().Trim();
        var (hero, score) = HeroNameMatcher.Best(text, _heroes);
        return (hero, score, text);
    }

    public void Dispose() => _engine.Dispose();

    /// <summary>The hero-name line of the plate, rotated level.</summary>
    internal static Mat Straighten(Mat frame, int playerSlot) {
        var c = DraftLayout.PlateText[playerSlot];
        var angle = DraftLayout.IsOurs(playerSlot) ? DraftLayout.PlateTextAngle : -DraftLayout.PlateTextAngle;
        var size = DraftLayout.PlateTextSize;
        using var m = Cv2.GetRotationMatrix2D(new Point2f(c.X, c.Y), angle, 1.0);
        m.Set(0, 2, m.At<double>(0, 2) + size.Width / 2.0 - c.X);
        m.Set(1, 2, m.At<double>(1, 2) + size.Height / 2.0 - c.Y);
        var output = new Mat();
        Cv2.WarpAffine(frame, output, m, size, InterpolationFlags.Cubic);
        return output;
    }

    /// <summary>
    /// Dark letters on the light plate become black on white; anything touching the crop's edge
    /// (the plate's coloured stripe and border) and specks too small to be letters are dropped.
    /// </summary>
    internal static Mat Clean(Mat crop) {
        using var gray = crop.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var big = gray.Resize(new Size(), 3, 3, InterpolationFlags.Cubic);
        using var binary = new Mat();
        Cv2.Threshold(big, binary, 0, 255, ThresholdTypes.BinaryInv | ThresholdTypes.Otsu);

        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(binary, labels, stats, centroids);
        using var keep = new Mat(binary.Size(), MatType.CV_8UC1, Scalar.Black);
        for (var i = 1; i < n; i++) {
            var x = stats.At<int>(i, (int)ConnectedComponentsTypes.Left);
            var y = stats.At<int>(i, (int)ConnectedComponentsTypes.Top);
            var w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
            var h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            var area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            var touchesEdge = x == 0 || y == 0 || x + w >= binary.Width || y + h >= binary.Height;
            if (touchesEdge || h < binary.Height * 0.25 || area < 30) {
                continue;
            }

            using var component = labels.InRange(i, i);
            keep.SetTo(Scalar.White, component);
        }

        using var inverted = new Mat();
        Cv2.BitwiseNot(keep, inverted);
        var output = new Mat();
        Cv2.CopyMakeBorder(inverted, output, 10, 10, 10, 10, BorderTypes.Constant, Scalar.White);
        return output;
    }
}

/// <summary>Fuzzy-matches OCR text to a hero's portrait key.</summary>
public static class HeroNameMatcher {
    /// <summary>Score lost per letter of the text left over when a key matches only part of it.</summary>
    private const double LeftoverPenalty = 0.04;

    /// <summary>
    /// The hero whose key is most like the letters in <paramref name="text"/>, also trying every
    /// stretch of the text as long as the key, in case stray letters stuck to either end. Such a
    /// partial match loses a little per leftover letter, so "SYLVANAS" is Sylvanas, not Ana.
    /// </summary>
    public static (string Hero, double Score) Best(string text, IReadOnlyList<string> heroes) {
        var letters = new string([.. text.Strip().Where(char.IsAsciiLetterLower)]);
        if (letters.Length < 3) {
            return ("", 0);
        }

        var best = ("", 0.0);
        foreach (var hero in heroes) {
            var score = Similarity(letters, hero);
            var penalty = LeftoverPenalty * (letters.Length - hero.Length);
            for (var i = 0; i + hero.Length <= letters.Length; i++) {
                score = Math.Max(score, Similarity(letters.Substring(i, hero.Length), hero) - penalty);
            }

            if (score > best.Item2) {
                best = (hero, score);
            }
        }

        return best;
    }

    /// <summary>1 for equal strings, falling with the edit distance relative to their combined length.</summary>
    public static double Similarity(string a, string b) {
        var total = a.Length + b.Length;
        return total == 0 ? 1 : (total - 2.0 * Distance(a, b)) / total;
    }

    private static int Distance(string a, string b) {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++) {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++) {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
