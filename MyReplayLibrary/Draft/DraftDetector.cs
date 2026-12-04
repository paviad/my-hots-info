using System.Reflection;
using OpenCvSharp;

namespace MyReplayLibrary.Draft;

/// <summary>
/// Watches game frames (a few per second) for draft bans, draft picks and profile pages.
/// Feed it frames in time order with <see cref="Process"/>; it returns what each frame settled.
/// <para>
/// Picks: a locked pick's name plate turns solid lavender (ours) or pink (theirs); a hovered
/// pick's plate stays dark. The hero is read from the plate's text, which skins don't change.
/// </para>
/// <para>
/// Bans: about a second after a ban locks, a "&lt;HERO&gt; BANNED" banner appears; the hero's
/// name is read off it, or matched from the slot's portrait when the text is unclear. The ban
/// goes to the slot whose border is pulsing (the banning team's), or else to the next free slot
/// of the team whose name plates glow (the team acting). When no banner shows, e.g. because the
/// game was out of focus and its picture froze, a ban is final once its slot stops pulsing, which
/// happens only when the turn passes, several seconds later.
/// </para>
/// <para>
/// A draft screen with nothing banned or picked, after a draft that had both, is a new draft:
/// the last one was dodged and the next match was found quickly.
/// </para>
/// <para>
/// Profiles: the profile page's tab strip is in a fixed place. Once the page holds still it is
/// reported, again whenever another player's profile or another tab is shown. A profile opened
/// from a slot's right-click menu is reported with that slot: the menu opens where the click was,
/// beside the slot's portrait.
/// </para>
/// </summary>
public sealed class DraftDetector : IDisposable {
    /// <summary>Samples in a row a plate must look locked before it counts.</summary>
    private const int StableSamples = 2;

    /// <summary>Waited after a pick locks before reading it, so its lock-in flash has faded.</summary>
    private static readonly TimeSpan PickReadDelay = TimeSpan.FromSeconds(1.5);

    private static readonly TimeSpan PickRetry = TimeSpan.FromSeconds(0.5);
    private const int PickTries = 10;
    private const double PickMinScore = 0.8;

    /// <summary>An active ban slot's border brightens at least once in this long.</summary>
    private static readonly TimeSpan BanWindow = TimeSpan.FromSeconds(3);

    private const double BanMinScore = 0.55;

    /// <summary>A banner name read this well is taken as is.</summary>
    private const double BannerSure = 0.9;

    /// <summary>A banner name read at least this well is taken unless the portrait match is confident.</summary>
    private const double BannerMinScore = 0.8;

    private const double PortraitSure = 0.75;

    /// <summary>
    /// A slot whose portrait matches the banner's hero this poorly doesn't show it (yet): its lock-in
    /// flash still covers it, or the banner is another slot's.
    /// </summary>
    private const double BannerPortraitMatch = 0.6;

    /// <summary>
    /// How well the profile page's tab strip must match. Its thin letters blur when a frame is
    /// scaled down, e.g. from 1920x1200: pages there score 0.55-0.75 (0.8-1.0 at 1080), anything
    /// else at most 0.3.
    /// </summary>
    private const double ProfileTabsMatch = 0.45;

    /// <summary>Frames a banner is read on before an unclear reading is taken anyway; it shows for about three seconds.</summary>
    private const int MaxBannerTries = 6;

    /// <summary>How long a banner must be missing before it counts as gone; bans are seconds apart.</summary>
    private static readonly TimeSpan BannerGone = TimeSpan.FromSeconds(0.75);

    /// <summary>How recently a ban slot's border must have lit up for the slot to count as the one banning.</summary>
    private static readonly TimeSpan PulseRecent = TimeSpan.FromSeconds(2);

    /// <summary>How long an empty draft screen must last, after a draft with lock-ins, to count as a new draft.</summary>
    private static readonly TimeSpan EmptyForNewDraft = TimeSpan.FromSeconds(2);

    /// <summary>A profile showing up this soon after a slot's right-click menu was opened from that menu.</summary>
    private static readonly TimeSpan MenuToProfile = TimeSpan.FromSeconds(5);

    /// <summary>A profile page gone this long has been closed; one showing after that is another.</summary>
    private static readonly TimeSpan ProfileGone = TimeSpan.FromSeconds(2);

    private const double PlayerMenuMinScore = 0.8;

    /// <summary>How long the draft stays "on" after its screen was last recognised.</summary>
    private static readonly TimeSpan DraftGrace = TimeSpan.FromSeconds(20);

    /// <summary>A draft not seen for this long is over; the next one starts fresh.</summary>
    private static readonly TimeSpan DraftOver = TimeSpan.FromSeconds(90);

    private readonly HeroPortraits _portraits;
    private readonly PlateReader _plates;
    private readonly Mat _draftButtons = LoadTemplate("draft-buttons.png", gray: true);
    private readonly Mat _profileTabs = LoadTemplate("profile-tabs.png", gray: true);
    private readonly Mat _banLogo = LoadTemplate("ban-logo.png", gray: true);
    private readonly Mat _banned = LoadTemplate("banned.png", gray: true);
    private readonly Mat _banSkipped = LoadTemplate("ban-skipped.png", gray: true);
    private readonly Mat _playerMenu = LoadTemplate("player-menu.png", gray: true);

    private TimeSpan? _lastDraft;
    private DraftState _draft = new();
    private Mat? _lastProfileKey;
    private int _profileStable;
    private Mat? _previousProfile;

    /// <summary>The slot whose right-click menu was last seen, and when; cleared once a profile opens.</summary>
    private (int Slot, TimeSpan Time)? _menu;

    /// <summary>The slot the open profile belongs to, when it was opened from a slot's menu.</summary>
    private int? _profileSlot;

    private TimeSpan? _profileSeen;

    public DraftDetector() {
        _portraits = new();
        _plates = new(_portraits.Keys);
    }

    /// <summary>Heroes' portrait keys, which <see cref="BanLocked.Hero"/> and <see cref="PickLocked.Hero"/> come from.</summary>
    public IReadOnlyList<string> Heroes => _portraits.Keys;

    /// <summary>
    /// Looks at one frame, of any size: frames that aren't 1920x1080 are laid out as at 1920x1080
    /// (see <see cref="DraftLayout.ToLayout"/>). Give them their own proportions, not stretched.
    /// </summary>
    public List<DraftEvent> Process(Mat frame, TimeSpan time) {
        using var scaled = DraftLayout.ToLayout(frame);
        var f = scaled ?? frame;
        using var gray = f.CvtColor(ColorConversionCodes.BGR2GRAY);

        // The profile page is a window in the middle of the screen, laid out apart from the sides.
        var wide = frame.Width * DraftLayout.Height != frame.Height * DraftLayout.Width;
        using var centred = wide ? DraftLayout.ToLayout(frame, centred: true) : null;
        using var centredGray = centred?.CvtColor(ColorConversionCodes.BGR2GRAY);

        var events = new List<DraftEvent>();
        CheckPlayerMenu(gray, time);
        CheckProfile(centred ?? f, centredGray ?? gray, time, events);

        using var hsv = f.CvtColor(ColorConversionCodes.BGR2HSV);
        if (Matches(gray, DraftLayout.DraftButtons, _draftButtons, 0.7)) {
            if (_lastDraft is not { } last || time - last > DraftOver) {
                if (_lastDraft is { } previous && !_draft.Finished) {
                    Finish(events, previous);
                }

                StartDraft(events, time);
            }
            else if (IsRestarted(gray, hsv, time)) {
                // The last draft was dodged and the next one started before it timed out.
                StartDraft(events, time);
            }

            _lastDraft = time;
        }

        if (_lastDraft is not { } lastDraft) {
            return events;
        }

        if (time - lastDraft > DraftGrace) {
            if (time - lastDraft > DraftOver && !_draft.Finished) {
                Finish(events, time);
            }

            return events;
        }

        CheckPicks(f, hsv, time, events);
        UpdateActingTeam(hsv);
        CheckBanner(f, gray, time, events);
        CheckBans(f, gray, hsv, time, events);
        return events;
    }

    /// <summary>Call when no more frames are coming, to settle what's still open.</summary>
    public List<DraftEvent> Flush(TimeSpan time) {
        var events = new List<DraftEvent>();
        if (!_draft.Finished) {
            Finish(events, time);
        }

        return events;
    }

    public void Dispose() {
        _plates.Dispose();
        _portraits.Dispose();
        _draftButtons.Dispose();
        _profileTabs.Dispose();
        _banLogo.Dispose();
        _banSkipped.Dispose();
        _banned.Dispose();
        _playerMenu.Dispose();
        _lastProfileKey?.Dispose();
        _previousProfile?.Dispose();
        _draft.Dispose();
    }

    private void CheckPicks(Mat frame, Mat hsv, TimeSpan time, List<DraftEvent> events) {
        var d = _draft;
        for (var s = 0; s < 10; s++) {
            if (d.Picked[s]) {
                continue;
            }

            d.PickRun[s] = PlateLocked(hsv, s) ? d.PickRun[s] + 1 : 0;
            if (d.PickRun[s] >= StableSamples) {
                d.Picked[s] = true;
                d.PendingPicks.Add(new(s, time, time + PickReadDelay));
            }
        }

        foreach (var p in d.PendingPicks.Where(p => p.Due <= time).ToList()) {
            var (hero, score, text) = _plates.Read(frame, p.Slot);
            if (score >= PickMinScore || p.Tries >= PickTries) {
                d.PendingPicks.Remove(p);
                var side = DraftLayout.IsOurs(p.Slot) ? DraftSide.Ours : DraftSide.Theirs;
                events.Add(new PickLocked(p.LockedAt, side, p.Slot, hero, score, text));
            }
            else {
                p.Due = time + PickRetry;
                p.Tries++;
            }
        }
    }

    private void StartDraft(List<DraftEvent> events, TimeSpan time) {
        _draft.Dispose();
        _draft = new();
        events.Add(new DraftStarted(time));
    }

    /// <summary>
    /// The draft had lock-ins, yet the screen has shown no ban and no locked pick for a while: a
    /// new draft has begun.
    /// </summary>
    private bool IsRestarted(Mat gray, Mat hsv, TimeSpan time) {
        var d = _draft;
        var hadLocks = d.Picked.Any(p => p) || d.Bans.Any(b => b.Done);
        var empty = hadLocks
                    && Enumerable.Range(0, 6).All(s => {
                        using var crop = new Mat(gray, DraftLayout.BanCrop(s));
                        return IsEmpty(crop);
                    })
                    && Enumerable.Range(0, 10).All(s => !PlateLocked(hsv, s));
        if (!empty) {
            d.EmptySince = null;
            return false;
        }

        d.EmptySince ??= time;
        return time - d.EmptySince >= EmptyForNewDraft;
    }

    /// <summary>The team taking its turn has its unlocked name plates glowing in its colour.</summary>
    private void UpdateActingTeam(Mat hsv) {
        var d = _draft;
        var ours = Enumerable.Range(0, 5).Count(s => !d.Picked[s] && PlateGlows(hsv, s));
        var theirs = Enumerable.Range(5, 5).Count(s => !d.Picked[s] && PlateGlows(hsv, s));
        if (ours > 0 && theirs == 0) {
            d.Acting = DraftSide.Ours;
        }
        else if (theirs > 0 && ours == 0) {
            d.Acting = DraftSide.Theirs;
        }
    }

    /// <summary>Reports a ban as soon as its "BANNED" banner shows.</summary>
    private void CheckBanner(Mat frame, Mat gray, TimeSpan time, List<DraftEvent> events) {
        var d = _draft;
        var (score, at) = BanBanner.Find(frame, _banned);
        var showing = score > (d.BannerOn ? BanBanner.OffScore : BanBanner.OnScore);
        if (showing) {
            d.BannerLost = null;
            if (!d.BannerOn) {
                d.BannerOn = true;
                d.BannerPending = true;
            }
        }
        else if (d.BannerOn) {
            // One frame can miss a banner that is still sliding across (a flash over its
            // letters). Taking it as a new banner when it is found again would ban its hero twice.
            d.BannerLost ??= time;
            if (time - d.BannerLost >= BannerGone) {
                d.BannerOn = false;
                d.BannerPending = false;
                d.BannerTries = 0;
                d.BannerLost = null;
            }
        }

        if (!showing || !d.BannerPending || BanningSlots(time) is not [_, ..] slots) {
            return;
        }

        var (hero, heroScore) = ("", 0.0);
        using (var name = BanBanner.NameCrop(frame, at, _banned.Size())) {
            if (name is not null) {
                (hero, heroScore, _) = _plates.ReadText(name);
            }
        }

        // Both teams' slots can light up together under one banner (a hidden enemy ban revealed
        // with ours, the other slot's border not yet lit): the banner names the hero whose
        // portrait is in its slot. The other slot is read from its portrait once it settles.
        // Both slots can also lock in on one frame, still flashing white so neither shows its hero
        // and the banner's slot doesn't count as filled: wait for its portrait to show.
        var s = slots[0];
        if (heroScore >= BannerMinScore) {
            var filled = Enumerable.Range(0, 6).Where(c => !d.Bans[c].Done && !IsEmpty(gray, c)).Union(slots).ToList();
            var (best, match) = filled
                .Select(c => {
                    using var crop = new Mat(frame, DraftLayout.BanCrop(c));
                    return (Slot: c, Score: _portraits.Score(crop, hero));
                })
                .MaxBy(c => c.Score);
            if (match < BannerPortraitMatch && ++d.BannerTries < MaxBannerTries) {
                return;
            }

            s = best;
        }

        if (heroScore < BannerSure) {
            // Not a clean read: a confident portrait match wins, else the banner if it's close.
            using var crop = new Mat(frame, DraftLayout.BanCrop(s));
            var (portrait, portraitScore) = _portraits.Identify(crop);
            if (portraitScore >= PortraitSure || heroScore < BannerMinScore) {
                // Neither the name nor the portrait is clear on this frame (a sparkle crossing
                // the letters): read the banner again on the next frames while it lasts.
                if (portraitScore < PortraitSure && ++d.BannerTries < MaxBannerTries) {
                    return;
                }

                (hero, heroScore) = (portrait, portraitScore);
            }
        }

        d.BannerPending = false;
        d.BannerTries = 0;
        d.Bans[s].Done = true;
        d.Bans[s].Unresolved = false;
        events.Add(new BanLocked(time, DraftLayout.IsOurBan(s) ? DraftSide.Ours : DraftSide.Theirs, s, hero, heroScore));
    }

    /// <summary>
    /// The ban slots a banner may belong to, likeliest first: those whose border is pulsing (the
    /// acting team's first, then the brightest), else the acting team's next free slot. Empty
    /// when unknown yet.
    /// </summary>
    private List<int> BanningSlots(TimeSpan time) {
        var d = _draft;
        var pulsing = Enumerable.Range(0, 6)
            .Where(s => d.Bans[s] is { Done: false, Active: true } && RecentPeak(d.Bans[s], time) > 100)
            .ToList();
        if (pulsing.Count > 0) {
            return [
                .. pulsing
                    .OrderByDescending(s => d.Acting is { } acting && DraftLayout.IsOurBan(s) == (acting == DraftSide.Ours))
                    .ThenByDescending(s => RecentPeak(d.Bans[s], time)),
            ];
        }

        if (d.Acting is not { } side) {
            return [];
        }

        var first = side == DraftSide.Ours ? 0 : 3;
        return [.. Enumerable.Range(first, 3).Where(s => !d.Bans[s].Done).Take(1)];
    }

    private static double RecentPeak(BanSlot slot, TimeSpan time) =>
        slot.Border.Where(b => time - b.Time <= PulseRecent).Select(b => b.Brightness).DefaultIfEmpty(0).Max();

    private void CheckBans(Mat frame, Mat gray, Mat hsv, TimeSpan time, List<DraftEvent> events) {
        var d = _draft;
        for (var s = 0; s < 6; s++) {
            var slot = d.Bans[s];
            if (slot.Done) {
                continue;
            }

            // A team that lets its ban time run out gets a cracked, empty hexagon.
            slot.SkippedSeen = Matches(gray, DraftLayout.BanSkippedArea(s), _banSkipped, 0.75) ? slot.SkippedSeen + 1 : 0;
            if (slot.SkippedSeen >= 2) {
                slot.Done = true;
                slot.Unresolved = false;
                events.Add(new BanLocked(time, DraftLayout.IsOurBan(s) ? DraftSide.Ours : DraftSide.Theirs, s, BanLocked.NoHero, 1));
                continue;
            }

            slot.Border.Enqueue((time, BorderBrightness(hsv, s)));
            while (slot.Border.Count > 0 && time - slot.Border.Peek().Time > BanWindow) {
                slot.Border.Dequeue();
            }

            var peak = slot.Border.Max(b => b.Brightness);
            var cropRect = DraftLayout.BanCrop(s);
            using var grayCrop = new Mat(gray, cropRect);

            // A pulsing border swings widely and peaks bright; a settled one stays dim, though
            // some heroes' portraits keep it a little above the usual.
            var quiet = peak < 85 || (peak < 100 && peak - slot.Border.Min(b => b.Brightness) < 20);

            if (peak > 100 && !quiet && !IsEmpty(grayCrop)) {
                slot.Active = true;
                if (!Matches(grayCrop, _banLogo, 0.4)) {
                    var crop = new Mat(frame, cropRect).Clone();
                    using var cropHsv = new Mat(hsv, cropRect);
                    slot.AddView(Cv2.Mean(cropHsv).Val2, crop);
                }
            }
            else if (slot.Active && time - slot.FirstBorderTime(time) >= BanWindow - TimeSpan.FromSeconds(0.5) && quiet) {
                var (hero, score) = IdentifyBan(slot);
                if (score < BanMinScore) {
                    // Probably the turn hasn't really started (a dim placeholder); wait for more.
                    slot.Reset();
                    slot.Unresolved = true;
                    continue;
                }

                slot.Done = true;
                slot.Unresolved = false;
                events.Add(new BanLocked(time - BanWindow, DraftLayout.IsOurBan(s) ? DraftSide.Ours : DraftSide.Theirs, s, hero, score));
            }
        }
    }

    private (string Hero, double Score) IdentifyBan(BanSlot slot) {
        if (slot.Views.Count == 0) {
            return ("", 0);
        }

        // Once the turn ends the slot dims; the last full-brightness views show the hero best.
        var brightest = slot.Views.Max(v => v.Brightness);
        return slot.Views.Where(v => v.Brightness >= 0.8 * brightest).TakeLast(3)
            .Select(v => _portraits.Identify(v.Crop))
            .MaxBy(r => r.Score);
    }

    /// <summary>Reports slots whose team never showed a hero in time: they didn't ban.</summary>
    private void Finish(List<DraftEvent> events, TimeSpan time) {
        for (var s = 0; s < 6; s++) {
            var slot = _draft.Bans[s];
            if (slot is { Unresolved: true, Done: false }) {
                slot.Done = true;
                events.Add(new BanLocked(time, DraftLayout.IsOurBan(s) ? DraftSide.Ours : DraftSide.Theirs, s, BanLocked.NoHero, 0));
            }
        }

        _draft.Finished = true;
    }

    /// <summary>Notes which slot a right-click menu is open for, if one is.</summary>
    private void CheckPlayerMenu(Mat gray, TimeSpan time) {
        foreach (var area in DraftLayout.PlayerMenuAreas) {
            using var roi = new Mat(gray, area);
            using var result = new Mat();
            Cv2.MatchTemplate(roi, _playerMenu, result, TemplateMatchModes.CCoeffNormed);
            result.MinMaxLoc(out _, out double score, out _, out var at);
            if (score < PlayerMenuMinScore) {
                continue;
            }

            var top = new Point(area.X + at.X - DraftLayout.PlayerMenuLineOffset.X, area.Y + at.Y - DraftLayout.PlayerMenuLineOffset.Y);
            var ours = top.X < DraftLayout.Width / 2;
            var slot = Enumerable.Range(ours ? 0 : 5, 5).MinBy(s => Math.Abs(DraftLayout.PortraitCentres[s].Y - top.Y));
            if (Math.Abs(DraftLayout.PortraitCentres[slot].Y - top.Y) <= DraftLayout.PlayerMenuReach) {
                _menu = (slot, time);
            }

            return;
        }
    }

    private void CheckProfile(Mat frame, Mat gray, TimeSpan time, List<DraftEvent> events) {
        if (!Matches(gray, DraftLayout.ProfileTabs, _profileTabs, ProfileTabsMatch)) {
            _profileStable = 0;
            _previousProfile?.Dispose();
            _previousProfile = null;
            return;
        }

        // Whose profile this is: the slot whose menu was just used, else, for a page that has
        // stayed open, whoever it was when it opened.
        if (_menu is { } menu) {
            _profileSlot = time - menu.Time <= MenuToProfile ? menu.Slot : null;
            _menu = null;
        }
        else if (_profileSeen is { } seen && time - seen > ProfileGone) {
            _profileSlot = null;
        }

        _profileSeen = time;

        // A tab's content loads after its frame, so wait until the whole page has held still:
        // three samples in a row nearly the same.
        using var page = new Mat(gray, DraftLayout.ProfilePage);
        var key = page.Resize(new Size(DraftLayout.ProfilePage.Width / 8, DraftLayout.ProfilePage.Height / 8), 0, 0, InterpolationFlags.Area);

        _profileStable = _previousProfile is not null && MeanDifference(_previousProfile, key) < 2 ? _profileStable + 1 : 0;
        _previousProfile?.Dispose();
        _previousProfile = key;

        // Report each settled page once: another player, another tab, or the same tab once more
        // of it has loaded or it was scrolled.
        if (_profileStable >= 2 && (_lastProfileKey is null || MeanDifference(_lastProfileKey, key) > 4)) {
            _lastProfileKey?.Dispose();
            _lastProfileKey = key.Clone();
            events.Add(new ProfileShown(time, frame.Clone(), _profileSlot));
        }
    }

    private static bool PlateLocked(Mat hsv, int slot) {
        using var patch = new Mat(hsv, DraftLayout.PlatePatch(slot));
        var (s, v) = (Median(patch, 1), Median(patch, 2));
        return v > 150 && s < 150;
    }

    /// <summary>An unlocked plate lit in its team's colour while that team takes its turn.</summary>
    private static bool PlateGlows(Mat hsv, int slot) {
        using var patch = new Mat(hsv, DraftLayout.PlatePatch(slot));
        return Median(patch, 1) > 170 && Median(patch, 2) > 65;
    }

    private static double BorderBrightness(Mat hsv, int slot) {
        var (left, right) = DraftLayout.BanBorder(slot);
        using var l = new Mat(hsv, left);
        using var r = new Mat(hsv, right);
        using var both = new Mat();
        Cv2.VConcat([l, r], both);
        return Median(both, 2);
    }

    private static bool IsEmpty(Mat gray, int banSlot) {
        using var crop = new Mat(gray, DraftLayout.BanCrop(banSlot));
        return IsEmpty(crop);
    }

    private static bool IsEmpty(Mat grayCrop) {
        Cv2.MeanStdDev(grayCrop, out var mean, out var stddev);
        return mean.Val0 < 30 || stddev.Val0 < 12;
    }

    private static bool Matches(Mat gray, Rect where, Mat template, double threshold) {
        const int pad = 4;
        var area = new Rect(where.X - pad, where.Y - pad, where.Width + 2 * pad, where.Height + 2 * pad)
            .Intersect(new Rect(0, 0, gray.Width, gray.Height));
        using var roi = new Mat(gray, area);
        return Matches(roi, template, threshold);
    }

    private static bool Matches(Mat roi, Mat template, double threshold) {
        if (roi.Width < template.Width || roi.Height < template.Height) {
            return false;
        }

        using var result = new Mat();
        Cv2.MatchTemplate(roi, template, result, TemplateMatchModes.CCoeffNormed);
        result.MinMaxLoc(out _, out double max);
        return max > threshold;
    }

    private static double Median(Mat m, int channel) {
        using var c = m.ExtractChannel(channel);
        c.GetArray(out byte[] values);
        Array.Sort(values);
        return values[values.Length / 2];
    }

    private static double MeanDifference(Mat a, Mat b) {
        using var diff = new Mat();
        Cv2.Absdiff(a, b, diff);
        return Cv2.Mean(diff).Val0;
    }

    private static Mat LoadTemplate(string name, bool gray) {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream($"DraftTemplates.{name}")
                           ?? throw new InvalidOperationException($"Draft template {name} isn't embedded");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return Cv2.ImDecode(memory.ToArray(), gray ? ImreadModes.Grayscale : ImreadModes.Color);
    }

    private sealed class PendingPick(int slot, TimeSpan lockedAt, TimeSpan due) {
        public int Slot { get; } = slot;
        public TimeSpan LockedAt { get; } = lockedAt;
        public TimeSpan Due { get; set; } = due;
        public int Tries { get; set; }
    }

    private sealed class BanSlot : IDisposable {
        private const int MaxViews = 16;

        public Queue<(TimeSpan Time, double Brightness)> Border { get; } = new();
        public List<(double Brightness, Mat Crop)> Views { get; } = [];
        public bool Active { get; set; }
        public bool Done { get; set; }
        public bool Unresolved { get; set; }
        public int SkippedSeen { get; set; }

        public TimeSpan FirstBorderTime(TimeSpan fallback) => Border.Count > 0 ? Border.Peek().Time : fallback;

        public void AddView(double brightness, Mat crop) {
            Views.Add((brightness, crop));
            if (Views.Count > MaxViews) {
                Views[0].Crop.Dispose();
                Views.RemoveAt(0);
            }
        }

        public void Reset() {
            Active = false;
            Dispose();
        }

        public void Dispose() {
            foreach (var v in Views) {
                v.Crop.Dispose();
            }

            Views.Clear();
        }
    }

    private sealed class DraftState : IDisposable {
        public bool[] Picked { get; } = new bool[10];
        public int[] PickRun { get; } = new int[10];
        public List<PendingPick> PendingPicks { get; } = [];
        public BanSlot[] Bans { get; } = [.. Enumerable.Range(0, 6).Select(_ => new BanSlot())];
        public bool Finished { get; set; }

        /// <summary>The team whose turn it is, as last seen by its glowing plates.</summary>
        public DraftSide? Acting { get; set; }

        public bool BannerOn { get; set; }

        /// <summary>A banner appeared whose ban hasn't been assigned to a slot yet.</summary>
        public bool BannerPending { get; set; }

        /// <summary>Frames the pending banner has been read on without a clear answer.</summary>
        public int BannerTries { get; set; }

        /// <summary>When a banner still counted as showing was last found missing.</summary>
        public TimeSpan? BannerLost { get; set; }

        /// <summary>Since when the screen has shown nothing banned or picked, after lock-ins.</summary>
        public TimeSpan? EmptySince { get; set; }

        public void Dispose() {
            foreach (var b in Bans) {
                b.Dispose();
            }
        }
    }
}
