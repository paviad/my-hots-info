using MyReplayLibrary.Draft;
using OpenCvSharp;

namespace MyReplayLibrary.Tests;

/// <summary>
/// Frames from a recorded Storm League draft on Cursed Hollow (2026-11-27). draft-locked: every
/// ban in and all picks locked except the enemy's last (slot 6, still picking). draft-ban: the
/// first ban phase, with our slots 2-4 hovering heroes but not locked. draft-early: the draft
/// before anything was banned. draft-profile: CartoonZombi's profile open over the draft.
/// </summary>
public sealed class DraftDetectorTests : IDisposable {
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private readonly HeroPortraits _portraits = new();

    public void Dispose() => _portraits.Dispose();

    private static Mat Frame(string name) => Cv2.ImRead(Path.Combine(Fixtures, $"draft-{name}.jpg"));

    [Fact]
    public void Plates_name_every_locked_pick() {
        using var frame = Frame("locked");
        using var reader = new PlateReader(_portraits.Keys);
        string[] expected = ["leoric", "blaze", "chromie", "falstad", "anduin", "guldan", "", "malfurion", "deathwing", "sylvanas"];
        for (var s = 0; s < 10; s++) {
            if (expected[s] == "") {
                continue;
            }

            var (hero, score, text) = reader.Read(frame, s);
            Assert.True(hero == expected[s] && score >= 0.8, $"slot {s}: read '{text}' as {hero} ({score:F2})");
        }
    }

    [Fact]
    public void Ban_portraits_identify_every_ban() {
        using var frame = Frame("locked");
        string[] expected = ["nazeebo", "xalatath", "stitches", "brightwing", "qhira", "thrall"];
        for (var s = 0; s < 6; s++) {
            using var crop = new Mat(frame, DraftLayout.BanCrop(s));
            var (hero, score) = _portraits.Identify(crop);
            Assert.True(hero == expected[s], $"ban slot {s}: {hero} ({score:F2})");
        }
    }

    [Fact]
    public void Hovered_picks_are_not_reported() {
        using var detector = new DraftDetector();
        using var early = Frame("early");
        using var ban = Frame("ban");
        var events = new List<DraftEvent>();
        events.AddRange(detector.Process(early, TimeSpan.FromSeconds(20)));
        for (var i = 0; i < 12; i++) {
            events.AddRange(detector.Process(ban, TimeSpan.FromSeconds(48 + i * 0.25)));
        }

        Assert.DoesNotContain(events, e => e is PickLocked);
    }

    [Fact]
    public void Locked_picks_are_reported_once_with_their_hero() {
        using var detector = new DraftDetector();
        using var frame = Frame("locked");
        var events = new List<DraftEvent>();
        for (var i = 0; i < 20; i++) {
            events.AddRange(detector.Process(frame, TimeSpan.FromSeconds(200 + i * 0.25)));
        }

        var picks = events.OfType<PickLocked>().OrderBy(p => p.Slot).Select(p => (p.Slot, p.Side, p.Hero)).ToList();
        Assert.Equal([
            (0, DraftSide.Ours, "leoric"), (1, DraftSide.Ours, "blaze"), (2, DraftSide.Ours, "chromie"),
            (3, DraftSide.Ours, "falstad"), (4, DraftSide.Ours, "anduin"), (5, DraftSide.Theirs, "guldan"),
            (7, DraftSide.Theirs, "malfurion"), (8, DraftSide.Theirs, "deathwing"), (9, DraftSide.Theirs, "sylvanas"),
        ], picks);
    }

    [Fact]
    public void A_ban_is_reported_when_its_banner_shows() {
        using var detector = new DraftDetector();
        using var banned = Frame("banned");
        var events = new List<DraftEvent>();
        for (var i = 0; i < 4; i++) {
            events.AddRange(detector.Process(banned, TimeSpan.FromSeconds(146 + i * 0.25)));
        }

        var ban = Assert.Single(events.OfType<BanLocked>());
        Assert.Equal((DraftSide.Ours, "stitches"), (ban.Side, ban.Hero));
        Assert.True(ban.Time <= TimeSpan.FromSeconds(146.5), $"reported at {ban.Time}");
    }

    [Fact]
    public void A_skipped_ban_is_reported_as_none() {
        // draft-skipped: the enemy let its first ban's time run out (Haunted Mines, 2026-11-28).
        using var detector = new DraftDetector();
        using var skipped = Frame("skipped");
        var events = new List<DraftEvent>();
        for (var i = 0; i < 4; i++) {
            events.AddRange(detector.Process(skipped, TimeSpan.FromSeconds(60 + i * 0.25)));
        }

        var ban = Assert.Single(events.OfType<BanLocked>());
        Assert.Equal((DraftSide.Theirs, 3, BanLocked.NoHero), (ban.Side, ban.Slot, ban.Hero));
    }

    [Fact]
    public void A_banner_goes_to_the_slot_showing_its_hero() {
        // Infernal Shrines, 2026-11-28. draft-hidden: the enemy's ban slot 4 pulses with the
        // logo that hides their choice. draft-revealed: it shows Johanna and our slot 1 Li-Ming,
        // both at once, under a single "LI-MING BANNED" banner.
        using var detector = new DraftDetector();
        using var hidden = Frame("hidden");
        using var revealed = Frame("revealed");
        var events = new List<DraftEvent>();
        var t = 90.0;
        for (var i = 0; i < 8; i++, t += 0.25) {
            events.AddRange(detector.Process(hidden, TimeSpan.FromSeconds(t)));
        }

        for (var i = 0; i < 4; i++, t += 0.25) {
            events.AddRange(detector.Process(revealed, TimeSpan.FromSeconds(t)));
        }

        var ban = Assert.Single(events.OfType<BanLocked>());
        Assert.Equal((DraftSide.Ours, 1, "liming"), (ban.Side, ban.Slot, ban.Hero));
    }

    [Fact]
    public void An_empty_draft_screen_after_lock_ins_starts_a_new_draft() {
        using var detector = new DraftDetector();
        using var locked = Frame("locked");
        using var waiting = Frame("waiting");
        var t = 200.0;
        var first = new List<DraftEvent>();
        for (var i = 0; i < 12; i++, t += 0.25) {
            first.AddRange(detector.Process(locked, TimeSpan.FromSeconds(t)));
        }

        Assert.Equal(9, first.OfType<PickLocked>().Count());

        // The draft was dodged; the next match's draft screen comes up empty within seconds.
        var restart = new List<DraftEvent>();
        for (var i = 0; i < 12; i++, t += 0.25) {
            restart.AddRange(detector.Process(waiting, TimeSpan.FromSeconds(t)));
        }

        Assert.Single(restart.OfType<DraftStarted>());

        // The new draft's picks are reported again.
        var second = new List<DraftEvent>();
        for (var i = 0; i < 12; i++, t += 0.25) {
            second.AddRange(detector.Process(locked, TimeSpan.FromSeconds(t)));
        }

        Assert.Equal(9, second.OfType<PickLocked>().Count());
    }

    [Fact]
    public void A_profile_is_reported_once_it_holds_still() {
        using var detector = new DraftDetector();
        using var profile = Frame("profile");
        using var early = Frame("early");

        // Three samples in a row nearly the same: the page has loaded.
        Assert.Empty(detector.Process(profile, TimeSpan.FromSeconds(30)).OfType<ProfileShown>());
        Assert.Empty(detector.Process(profile, TimeSpan.FromSeconds(30.25)).OfType<ProfileShown>());
        var shown = detector.Process(profile, TimeSpan.FromSeconds(30.5)).OfType<ProfileShown>().ToList();
        Assert.Single(shown);
        Assert.Equal(new Size(1920, 1080), shown[0].Frame.Size());
        shown[0].Frame.Dispose();

        // Still the same page: not reported again.
        Assert.Empty(detector.Process(profile, TimeSpan.FromSeconds(30.75)).OfType<ProfileShown>());
        Assert.Empty(detector.Process(early, TimeSpan.FromSeconds(31)).OfType<ProfileShown>());
    }

    /// <summary>
    /// From a Tomb of the Spider Queen draft (2026-11-29): draft-menu is the right-click menu of
    /// slot 3 (Brightwing, shown as "Player"), draft-profile-player the profile it opened.
    /// </summary>
    [Fact]
    public void A_profile_opened_from_a_slots_menu_is_reported_with_that_slot() {
        using var detector = new DraftDetector();
        using var menu = Frame("menu");
        using var profile = Frame("profile-player");
        using var early = Frame("early");

        detector.Process(menu, TimeSpan.FromSeconds(10));
        var shown = Enumerable.Range(0, 3)
            .SelectMany(i => detector.Process(profile, TimeSpan.FromSeconds(11 + i * 0.25)))
            .OfType<ProfileShown>().ToList();
        Assert.Single(shown);
        Assert.Equal(3, shown[0].Slot);
        shown[0].Frame.Dispose();

        // Closed, then opened again some other way: no slot.
        detector.Process(early, TimeSpan.FromSeconds(12));
        using var other = Frame("profile");
        shown = Enumerable.Range(0, 3)
            .SelectMany(i => detector.Process(other, TimeSpan.FromSeconds(20 + i * 0.25)))
            .OfType<ProfileShown>().ToList();
        Assert.Single(shown);
        Assert.Null(shown[0].Slot);
        shown[0].Frame.Dispose();
    }

    [Theory]
    [InlineData("LEORIC", "leoric")]
    [InlineData("BA AZE", "blaze")]
    [InlineData("GUL DAN", "guldan")]
    [InlineData("A DEATHWING J", "deathwing")]
    [InlineData("THE BUTCHER", "thebutcher")]
    [InlineData("LT. MORALES", "ltmorales")]
    public void Plate_text_matches_the_right_hero(string text, string hero) {
        Assert.Equal(hero, HeroNameMatcher.Best(text, _portraits.Keys).Hero);
    }
}
