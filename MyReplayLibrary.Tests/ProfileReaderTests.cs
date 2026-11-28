using MyReplayLibrary.Draft;
using OpenCvSharp;

namespace MyReplayLibrary.Tests;

/// <summary>Profile pages opened during recorded drafts, one per tab.</summary>
public sealed class ProfileReaderTests : IDisposable {
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private readonly HeroPortraits _portraits = new();
    private readonly ProfileReader _reader;

    public ProfileReaderTests() {
        _reader = new(_portraits.Keys);
    }

    public void Dispose() {
        _reader.Dispose();
        _portraits.Dispose();
    }

    private ProfileReading Read(string name) {
        using var frame = Cv2.ImRead(Path.Combine(Fixtures, $"profile-{name}.jpg"));
        return _reader.Read(frame);
    }

    [Fact]
    public void Summary_tab() {
        var p = Read("summary");
        Assert.Equal(("deadman", 1364, ProfileTab.Summary), (p.Name, p.Tag, p.Tab));
        Assert.Equal((372, "Silver 5", 1277), (p.PlayerLevel, p.Rank, p.GamesPlayed));
        Assert.Equal([
            new MostPlayedHero("deathwing", 32, 172), new MostPlayedHero("tychus", 30, 171),
            new MostPlayedHero("brightwing", 25, 154), new MostPlayedHero("varian", 24, 138),
        ], p.MostPlayed!);
    }

    [Theory]
    // "#118543": the two narrow 1s leave a gap as wide as the space before the '#'.
    [InlineData("bluehydra", "BlueHydra", 118543, "Silver 5")]
    // "#2165" is followed by a boost icon.
    [InlineData("kikkuru", "Kikkuru", 2165, "Silver 3")]
    // A screenshot; "Silver 4" was read as just "Silver".
    [InlineData("mcfudge", "McFudge", 1946, "Silver 4")]
    public void Name_and_tag_of_a_live_draft_profile(string fixture, string name, int tag, string rank) {
        var p = Read(fixture);
        Assert.Equal((name, tag, ProfileTab.Summary, rank), (p.Name, p.Tag, p.Tab, p.Rank));
        Assert.True(p.IsComplete);
    }

    [Fact]
    public void Roster_tab() {
        var p = Read("roster");
        Assert.Equal(("perles", 2682, ProfileTab.Roster), (p.Name, p.Tag, p.Tab));
        // In the order shown, which is by XP.
        Assert.Equal([
            "thebutcher", "valla", "falstad", "kaelthas", "anubarak", "johanna", "gazlowe", "muradin",
            "raynor", "xul", "azmodan", "kharazim", "tassadar", "artanis", "liming", "guldan",
            "lili", "lunara", "zagara", "jaina", "etc", "nazeebo", "stitches", "anduin",
            "sgthammer", "sylvanas", "chromie", "zuljin", "orphea", "junkrat", "thrall", "tychus",
        ], p.Roster!.Select(r => r.Hero));
        Assert.Equal([737, 691, 231], p.Roster.Take(3).Select(r => r.Level));
    }

    [Fact]
    public void Match_history_tab() {
        var p = Read("history");
        Assert.Equal(("perles", 2682, ProfileTab.MatchHistory), (p.Name, p.Tag, p.Tab));
        Assert.Equal(12, p.Matches!.Count);
        Assert.Equal(["tassadar", "lunara", "valla", "falstad", "falstad", "falstad", "falstad", "valla", "valla", "falstad", "valla", "valla"],
            p.Matches.Select(m => m.Hero));
        Assert.Equal([false, false, true, false, false, true, true, true, true, true, false, true], p.Matches.Select(m => m.Won));
        Assert.Equal(("Storm League", "Sky Temple", "2min"), (p.Matches[0].Mode, p.Matches[0].Map, p.Matches[0].Age));
    }
}
