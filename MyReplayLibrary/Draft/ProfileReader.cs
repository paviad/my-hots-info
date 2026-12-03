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
    IReadOnlyList<RecentMatch>? Matches = null) {
    /// <summary>
    /// The tag and the open tab's content were read. A tab shows its frame before its content,
    /// so a page caught while loading reads as an empty Summary, Roster or Match History. A
    /// Summary with no games (stats hidden, or none in the chosen game types) is read once its
    /// role counts show they are all 0.
    /// </summary>
    public bool IsComplete => Tag is not null && Tab switch {
        ProfileTab.Summary => MostPlayed is { Count: > 0 } || GamesPlayed == 0,
        ProfileTab.Roster => Roster is { Count: > 0 },
        ProfileTab.MatchHistory => Matches is { Count: > 0 },
        _ => false,
    };
}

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

    /// <summary>Under the games played chart: the games played in each role, from just past the first role's icon (read as a digit).</summary>
    private static readonly Rect RoleGamesText = new(1208, 862, 382, 30);

    // Roster tab: 8 columns, 4 rows visible.
    private const int RosterX0 = 392;
    private const double RosterDx = 96.3;
    private const int RosterY0 = 457;
    private const int RosterDy = 127;

    // Match history: 12 rows.
    private const int HistoryY0 = 363;
    private const double HistoryDy = 48.73;

    private readonly TesseractEngine _engine;

    /// <summary>
    /// For the name: the screenshot reader's languages, so Cyrillic and accented names read too
    /// (English alone reads "Бронебрюх" as "bpoHebplox"). Everything else on the page is English.
    /// </summary>
    private readonly TesseractEngine _names;

    private readonly IReadOnlyList<string> _heroes;

    /// <param name="heroes">Portrait keys of every hero (see <see cref="HeroPortraits"/>).</param>
    public ProfileReader(IReadOnlyList<string> heroes) {
        _heroes = heroes;
        _engine = new(AppPaths.TessDataPath, "eng", EngineMode.LstmOnly) { DefaultPageSegMode = PageSegMode.SingleLine };
        _engine.SetVariable("debug_file", "NUL");
        _names = new(AppPaths.TessDataPath, new OcrOptions().Languages, EngineMode.LstmOnly) { DefaultPageSegMode = PageSegMode.SingleLine };
        _names.SetVariable("debug_file", "NUL");
    }

    public void Dispose() {
        _engine.Dispose();
        _names.Dispose();
    }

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

    private static readonly int[] TagThresholds = [140, 120, 160];

    /// <summary>Gaps between letters are narrower than this; the space before the '#' is wider.</summary>
    private const int WordGap = 8;

    /// <summary>
    /// The name and the number after '#'; a name that isn't read as letters and digits of one
    /// script (e.g. Chinese, which isn't loaded) comes back null.
    /// Names have no spaces, so the first wide gap is the one before the '#'; the tag ends at
    /// the next one (an icon may follow it). Name and tag are read apart: read together, the
    /// '#' often comes out as a digit.
    /// </summary>
    internal (string? Name, int? Tag) ReadHeader(Mat frame) {
        using var region = new Mat(frame, Header);
        using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
        using var value = hsv.ExtractChannel(2);
        using var columnMax = new Mat();
        Cv2.Reduce(value, columnMax, ReduceDimension.Row, ReduceTypes.Max, -1);
        columnMax.GetArray(out byte[] maxes);
        var words = Words(maxes);
        if (words.Count < 2) {
            return (null, null);
        }

        var (nameStart, nameEnd) = words[0];
        var (tagStart, tagEnd) = words[1];

        // Narrow digits like "11" leave gaps as wide as a space, so the tag goes on through
        // whatever follows at full height; an icon after it (e.g. a boost) is shorter.
        var tagHeight = Height(value, words[1]);
        foreach (var word in words.Skip(2)) {
            if (Height(value, word) < 0.85 * tagHeight) {
                break;
            }

            tagEnd = word.End;
        }

        // Both glow; a cutoff just under their own brightness keeps the glow out of the letters.
        var nameText = Text(frame, new Rect(Header.X + nameStart - 3, Header.Y, nameEnd - nameStart + 6, Header.Height), threshold: 220, engine: _names);
        // The tag is dimmer; read at a few cutoffs and go with the majority, since any one of
        // them now and then adds or changes a digit ("#2506" as "#25006").
        var tagRect = new Rect(Header.X + tagStart - 3, Header.Y, tagEnd - tagStart + 6, Header.Height);
        var tags = new List<int>();
        _engine.SetVariable("tessedit_char_whitelist", "#0123456789");
        try {
            foreach (var threshold in TagThresholds) {
                if (TagRegex().Match(Text(frame, tagRect, threshold)) is { Success: true } m) {
                    tags.Add(int.Parse(m.Groups[1].Value));
                }
            }
        }
        finally {
            _engine.SetVariable("tessedit_char_whitelist", "");
        }

        int? tag = tags.Count == 0 ? null : tags.GroupBy(t => t).MaxBy(g => g.Count())!.Key;
        var name = nameText.Trim();
        return (IsName(name) ? name : null, tag);
    }

    /// <summary>
    /// Letters and digits, the letters all Latin or all Cyrillic. A misread mixes them (a Latin
    /// name with a Cyrillic "а" for an "a"), or brings in other marks.
    /// </summary>
    internal static bool IsName(string name) =>
        name.Length >= 2
        && name.All(char.IsLetterOrDigit)
        && !(name.Any(IsCyrillic) && name.Any(c => char.IsLetter(c) && !IsCyrillic(c)));

    private static bool IsCyrillic(char c) => c is >= (char)0x0400 and <= (char)0x04FF;

    /// <summary>How many rows of the word's columns have lit pixels, top to bottom.</summary>
    private static int Height(Mat value, (int Start, int End) word) {
        using var columns = new Mat(value, new Rect(word.Start, 0, word.End - word.Start + 1, value.Rows));
        using var rowMax = new Mat();
        Cv2.Reduce(columns, rowMax, ReduceDimension.Column, ReduceTypes.Max, -1);
        rowMax.GetArray(out byte[] rows);
        var top = Array.FindIndex(rows, v => v > 150);
        var bottom = Array.FindLastIndex(rows, v => v > 150);
        return top < 0 ? 0 : bottom - top + 1;
    }

    /// <summary>Runs of lit columns (brighter than the page) separated by at least <see cref="WordGap"/> dark ones.</summary>
    private static List<(int Start, int End)> Words(byte[] columnMax) {
        var words = new List<(int Start, int End)>();
        int? start = null;
        var lastLit = -1;
        for (var x = 0; x < columnMax.Length; x++) {
            if (columnMax[x] <= 150) {
                continue;
            }

            if (start is null) {
                start = x;
            }
            else if (x - lastLit - 1 >= WordGap) {
                words.Add((start.Value, lastLit));
                start = x;
            }

            lastLit = x;
        }

        if (start is not null) {
            words.Add((start.Value, lastLit));
        }

        return words;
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

        // No most played heroes: still loading, or the player has no games to show. A loading
        // page reads "0 GAMES PLAYED" too, but its role counts come in first.
        var games = mostPlayed.Count > 0 ? Number(Text(frame, GamesPlayedText)) : NoRoleGames(frame) ? 0 : null;
        return new(name, tag, ProfileTab.Summary,
            PlayerLevel: Digits(frame, PlayerLevelText),
            Rank: Rank(RankLine(frame)),
            GamesPlayed: games,
            MostPlayed: mostPlayed);
    }

    /// <summary>Every role's count under the games played chart reads 0.</summary>
    private bool NoRoleGames(Mat frame) {
        _engine.SetVariable("tessedit_char_whitelist", "0123456789, ");
        try {
            var counts = NumberRegex().Matches(Text(frame, RoleGamesText));
            return counts.Count >= 4 && counts.All(c => c.Value == "0");
        }
        finally {
            _engine.SetVariable("tessedit_char_whitelist", "");
        }
    }

    /// <summary>Storm League ranks; "Placement" while the season's placement games are still to play.</summary>
    private static readonly string[] Leagues = ["Bronze", "Silver", "Gold", "Platinum", "Diamond", "Master", "Grandmaster", "Placement"];

    /// <summary>
    /// The rank line, read as only the leagues' letters and the tiers: otherwise a "4" can come
    /// out as "&amp;".
    /// </summary>
    private string RankLine(Mat frame) {
        _engine.SetVariable("tessedit_char_whitelist", string.Concat(Leagues.SelectMany(l => l).Distinct()) + "12345 ");
        try {
            return Text(frame, RankText);
        }
        finally {
            _engine.SetVariable("tessedit_char_whitelist", "");
        }
    }

    /// <summary>
    /// The Storm League rank, e.g. "Silver 5", its league's name set right when misread
    /// ("SHver 5"); null when the text isn't a league.
    /// </summary>
    private static string? Rank(string text) {
        var parts = Regex.Replace(text, @"[^A-Za-z0-9 ]", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) {
            return null;
        }

        var word = parts[0].ToLowerInvariant();
        var league = Leagues.MaxBy(l => HeroNameMatcher.Similarity(l.ToLowerInvariant(), word))!;
        if (HeroNameMatcher.Similarity(league.ToLowerInvariant(), word) < 0.6) {
            return null;
        }

        var tier = parts.Skip(1).FirstOrDefault(p => p.All(char.IsAsciiDigit));
        return tier is null ? league : $"{league} {tier}";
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
    /// Read with <paramref name="engine"/>, or the English one.
    /// </summary>
    internal string Text(Mat frame, Rect where, int? threshold = null, bool whiteOnly = false, TesseractEngine? engine = null) {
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
        using var page = (engine ?? _engine).Process(pix);
        return page.GetText().Trim();
    }

    /// <summary>The tag's digits, after a '#' or what the '#' was misread as.</summary>
    /// <summary>
    /// The tag's digits: after the '#' when it was read, else the last run of digits. Tags have
    /// up to 7 digits (newer accounts, e.g. #2141801); stopping at 6 dropped the first one.
    /// </summary>
    [GeneratedRegex(@"(?:#\s*|^|\D)(\d{3,8})\s*$")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\d[\d,]*")]
    private static partial Regex NumberRegex();
}
