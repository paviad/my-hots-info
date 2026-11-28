using System.Text.RegularExpressions;
using OpenCvSharp;
using Tesseract;
using Rect = OpenCvSharp.Rect;

namespace MyReplayLibrary.Draft;

public enum ProfileTab {
    Other,
    Summary,
    Roster,
    MatchHistory,
}

/// <summary>A hero from the Summary tab's "Most played" cards.</summary>
public sealed record MostPlayedHero(string Hero, int? Level, int? Games);

/// <summary>A hero on the Roster tab, with the player's level on it when it could be read.</summary>
public sealed record RosterHero(string Hero, int? Level);

/// <summary>A row of the Match History tab. <see cref="Won"/> is null when the result couldn't be read.</summary>
public sealed record RecentMatch(string Mode, string Hero, string Map, bool? Won, string Age);

/// <summary>
/// What one profile page showed. <see cref="Name"/> is null when it couldn't be read (e.g. a
/// Chinese name); <see cref="Tag"/> is the number after '#', which is always plain digits. Only
/// the open tab's part is filled in.
/// </summary>
public sealed record ProfileReading(
    string? Name,
    int? Tag,
    ProfileTab Tab,
    int? PlayerLevel = null,
    string? Rank = null,
    int? GamesPlayed = null,
    IReadOnlyList<MostPlayedHero>? MostPlayed = null,
    IReadOnlyList<RosterHero>? Roster = null,
    IReadOnlyList<RecentMatch>? Matches = null);

/// <summary>
/// Reads a player's in-game profile page (1920x1080 frame): the name and tag, and the Summary,
/// Roster or Match History tab, whichever is open. Everything is in fixed places.
/// </summary>
public sealed partial class ProfileReader : IDisposable {
    internal static readonly Rect Header = new(470, 150, 700, 45);

    /// <summary>Where each tab's label is; the open tab has a bright line under it.</summary>
    private static readonly (ProfileTab Tab, int X0, int X1)[] TabLabels = [
        (ProfileTab.Summary, 352, 421),
        (ProfileTab.Other, 451, 538), // Progression
        (ProfileTab.Roster, 567, 615),
        (ProfileTab.MatchHistory, 645, 748),
        (ProfileTab.Other, 778, 845), // Statistics
    ];

    private const int TabUnderlineY = 256;

    // Summary tab.
    private static readonly int[] CardX = [360, 561, 761, 962];
    private static readonly Rect PlayerLevelText = new(1290, 372, 200, 46);
    private static readonly Rect RankText = new(1290, 470, 300, 46);
    private static readonly Rect GamesPlayedText = new(1188, 672, 360, 30);

    // Roster tab: 8 columns, 4 rows visible.
    private const int RosterX0 = 392;
    private const double RosterDx = 96.3;
    private const int RosterY0 = 457;
    private const int RosterDy = 127;

    // Match history: 12 rows.
    private const int HistoryY0 = 363;
    private const double HistoryDy = 48.73;

    private readonly TesseractEngine _engine;
    private readonly IReadOnlyList<string> _heroes;

    /// <param name="heroes">Portrait keys of every hero (see <see cref="HeroPortraits"/>).</param>
    public ProfileReader(IReadOnlyList<string> heroes) {
        _heroes = heroes;
        _engine = new(AppPaths.TessDataPath, "eng", EngineMode.LstmOnly) { DefaultPageSegMode = PageSegMode.SingleLine };
        _engine.SetVariable("debug_file", "NUL");
    }

    public void Dispose() => _engine.Dispose();

    public ProfileReading Read(Mat frame) {
        var (name, tag) = ReadHeader(frame);
        var tab = OpenTab(frame);
        return tab switch {
            ProfileTab.Summary => ReadSummary(frame, name, tag),
            ProfileTab.Roster => new(name, tag, tab, Roster: ReadRoster(frame)),
            ProfileTab.MatchHistory => new(name, tag, tab, Matches: ReadHistory(frame)),
            _ => new(name, tag, tab),
        };
    }

    /// <summary>
    /// The name and the number after '#'; a name that isn't plain Latin text comes back null.
    /// The name is pure white and the tag a little greyer, so the tag starts after the last
    /// pure white column, and each is read on its own: read together, the '#' often comes out
    /// as a digit.
    /// </summary>
    internal (string? Name, int? Tag) ReadHeader(Mat frame) {
        using var region = new Mat(frame, Header);
        using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
        using var value = hsv.ExtractChannel(2);
        using var columnMax = new Mat();
        Cv2.Reduce(value, columnMax, ReduceDimension.Row, ReduceTypes.Max, -1);
        columnMax.GetArray(out byte[] maxes);
        var nameEnd = Array.FindLastIndex(maxes, v => v >= 250);
        if (nameEnd < 0 || nameEnd + 10 >= Header.Width) {
            return (null, null);
        }

        // Both glow; a cutoff just under their own brightness keeps the glow out of the letters.
        var nameText = Text(frame, Header with { Width = nameEnd + 2 }, threshold: 220);
        string tagText;
        _engine.SetVariable("tessedit_char_whitelist", "#0123456789");
        try {
            tagText = Text(frame, Header with { X = Header.X + nameEnd + 4, Width = Header.Width - nameEnd - 4 }, threshold: 180);
        }
        finally {
            _engine.SetVariable("tessedit_char_whitelist", "");
        }

        var tag = TagRegex().Match(tagText);
        var name = nameText.Trim();
        var plain = name.Length >= 2 && name.All(char.IsAsciiLetterOrDigit);
        return (plain ? name : null, tag.Success ? int.Parse(tag.Groups[1].Value) : null);
    }

    internal static ProfileTab OpenTab(Mat frame) {
        using var hsv = frame.CvtColor(ColorConversionCodes.BGR2HSV);
        var best = (Tab: ProfileTab.Other, Brightness: 0.0);
        foreach (var (tab, x0, x1) in TabLabels) {
            using var strip = new Mat(hsv, new Rect(x0, TabUnderlineY, x1 - x0, 4));
            var brightness = Cv2.Mean(strip).Val2;
            if (brightness > best.Brightness) {
                best = (tab, brightness);
            }
        }

        return best.Brightness > 120 ? best.Tab : ProfileTab.Other;
    }

    private ProfileReading ReadSummary(Mat frame, string? name, int? tag) {
        var mostPlayed = new List<MostPlayedHero>();
        foreach (var x in CardX) {
            var (hero, score) = Hero(Text(frame, new Rect(x, 542, 180, 30), CardText));
            if (score < 0.7) {
                continue;
            }

            mostPlayed.Add(new(hero, Number(Text(frame, new Rect(x, 567, 180, 22), CardText)),
                Number(Text(frame, new Rect(x, 588, 180, 20), CardSubText))));
        }

        var rank = Regex.Replace(Text(frame, RankText), @"[^A-Za-z0-9 ]", "").Trim();
        return new(name, tag, ProfileTab.Summary,
            PlayerLevel: Digits(frame, PlayerLevelText),
            Rank: rank.Length > 0 ? rank : null,
            GamesPlayed: Number(Text(frame, GamesPlayedText)),
            MostPlayed: mostPlayed);
    }

    /// <summary>
    /// The visible heroes in the order shown, which is by XP unless the player changed the sort.
    /// The levels on the badges are best effort: Tesseract sometimes drops or adds a "1".
    /// </summary>
    private List<RosterHero> ReadRoster(Mat frame) {
        var roster = new List<RosterHero>();
        for (var row = 0; row < 4; row++) {
            for (var col = 0; col < 8; col++) {
                var cx = (int)(RosterX0 + col * RosterDx);
                var cy = RosterY0 + row * RosterDy;
                var (hero, score) = Hero(Text(frame, new Rect(cx - 55, cy + 47, 110, 24)));
                if (score >= 0.7) {
                    roster.Add(new(hero, Digits(frame, new Rect(cx - 26, cy + 21, 52, 24))));
                }
            }
        }

        return roster;
    }

    private List<RecentMatch> ReadHistory(Mat frame) {
        var matches = new List<RecentMatch>();
        for (var i = 0; i < 12; i++) {
            var y = (int)(HistoryY0 + i * HistoryDy) - 15;
            var (hero, score) = Hero(Text(frame, new Rect(560, y, 150, 30)));
            if (score < 0.7) {
                continue;
            }

            matches.Add(new(Text(frame, new Rect(350, y, 165, 30)), hero, Text(frame, new Rect(700, y, 230, 30)),
                Won(frame, new Rect(935, y, 60, 30)), Text(frame, new Rect(1045, y, 95, 30))));
        }

        return matches;
    }

    /// <summary>"Win" is green and "Loss" red.</summary>
    private static bool? Won(Mat frame, Rect where) {
        using var region = new Mat(frame, where);
        using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
        using var bright = new Mat();
        Cv2.InRange(hsv, new Scalar(0, 80, 120), new Scalar(180, 255, 255), bright);
        if (Cv2.CountNonZero(bright) < 10) {
            return null;
        }

        using var hue = hsv.ExtractChannel(0);
        var meanHue = Cv2.Mean(hue, bright).Val0;
        return meanHue is > 35 and < 90 ? true : meanHue is < 15 or > 160 ? false : null;
    }

    private (string Hero, double Score) Hero(string text) => HeroNameMatcher.Best(text, _heroes);

    /// <summary>
    /// Cutoff for white text over a hero's art (the Summary cards), where an automatic one
    /// would take in the bright art.
    /// </summary>
    private const int CardText = 180;

    /// <summary>Cutoff for the dimmer grey lines on the Summary cards ("172 GAMES").</summary>
    private const int CardSubText = 60;

    /// <summary>
    /// A number standing on its own, such as the player level or a level on a portrait's badge.
    /// Only white pixels count: the badges' gold frames are as bright as the digits.
    /// </summary>
    internal int? Digits(Mat frame, Rect where) {
        _engine.SetVariable("tessedit_char_whitelist", "0123456789,");
        try {
            return Number(Text(frame, where, CardText, whiteOnly: true));
        }
        finally {
            _engine.SetVariable("tessedit_char_whitelist", "");
        }
    }

    /// <summary>The first number in the text, e.g. 1277 from "1,277 GAMES PLAYED".</summary>
    private static int? Number(string text) {
        var match = NumberRegex().Match(text);
        return match.Success && int.TryParse(match.Value.Replace(",", ""), out var n) ? n : null;
    }

    /// <summary>
    /// The text in <paramref name="where"/>: light letters on the dark page, taken by their
    /// brightness so coloured text reads too, turned dark on light and enlarged for Tesseract.
    /// The cutoff is <paramref name="threshold"/>, or chosen per region when null.
    /// <paramref name="whiteOnly"/> also drops saturated pixels, for white text on coloured art.
    /// </summary>
    internal string Text(Mat frame, Rect where, int? threshold = null, bool whiteOnly = false) {
        using var region = new Mat(frame, where);
        using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
        using var value = hsv.ExtractChannel(2);
        if (whiteOnly) {
            using var saturated = new Mat();
            Cv2.InRange(hsv, new Scalar(0, 70, 0), new Scalar(180, 255, 255), saturated);
            value.SetTo(Scalar.Black, saturated);
        }

        using var big = value.Resize(new Size(), 3, 3, InterpolationFlags.Cubic);
        using var binary = new Mat();
        Cv2.Threshold(big, binary, threshold ?? 0, 255, threshold is null ? ThresholdTypes.BinaryInv | ThresholdTypes.Otsu : ThresholdTypes.BinaryInv);
        using var padded = new Mat();
        Cv2.CopyMakeBorder(binary, padded, 10, 10, 10, 10, BorderTypes.Constant, Scalar.White);
        Cv2.ImEncode(".png", padded, out var png);
        using var pix = Pix.LoadFromMemory(png);
        using var page = _engine.Process(pix);
        return page.GetText().Trim();
    }

    /// <summary>The tag's digits, after a '#' or what the '#' was misread as.</summary>
    [GeneratedRegex(@"(\d{3,6})\s*$")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\d[\d,]*")]
    private static partial Regex NumberRegex();
}
