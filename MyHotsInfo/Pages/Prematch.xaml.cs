using MyHotsInfo.Utils;
using MyReplayLibrary;
using MyReplayLibrary.Draft;

namespace MyHotsInfo.Pages;

public partial class Prematch : ContentPage, IQueryAttributable {
    // Placeholders the game shows instead of a real name; looking them up finds strangers.
    private static readonly HashSet<string> GenericNames = new(StringComparer.OrdinalIgnoreCase) {
        "Player",
        "Aventurier",
    };

    private static readonly Color MyTeamColor = Color.FromArgb("#3B82F6");
    private static readonly Color OtherTeamColor = Color.FromArgb("#E5484D");
    private static readonly Color UnknownTeamColor = Colors.Gray;

    private readonly IServiceProvider _svcp;
    private readonly MyNavigator _myNavigator;

    public Prematch(IServiceProvider svcp, MyNavigator myNavigator) {
        _svcp = svcp;
        _myNavigator = myNavigator;
        InitializeComponent();
    }

    /// <summary>Re-matches the draft's live profiles to the shown slots; unhooked when the page is rebuilt.</summary>
    private Action? _profilesChanged;

    /// <summary>
    /// Shows each slot's saved profile, and keeps showing the profiles opened during this draft
    /// on the slots they belong to as they come in.
    /// </summary>
    private async Task ShowProfiles(List<PrematchSlot> slots, DraftBoard board) {
        if (_profilesChanged is not null) {
            board.ProfilesChanged -= _profilesChanged;
        }

        // A slot's saved profile is that of its most recently met candidate that has one.
        using var scope = _svcp.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<ProfileStore>();
        var saved = await store.Load([.. slots.SelectMany(s => s.AllCandidates.Select(c => c.BattleTag))]);

        _profilesChanged = Show;
        board.ProfilesChanged += _profilesChanged;
        Show();
        return;

        void Show() {
            var live = new Dictionary<PrematchSlot, LiveProfile>();
            foreach (var profile in board.Profiles) {
                if (SlotOf(profile) is { } slot) {
                    live[slot] = profile;
                }
            }

            foreach (var slot in slots) {
                if (live.TryGetValue(slot, out var now)) {
                    slot.Narrow(now.Tag);
                }

                var old = SavedOf(slot);
                if (live.TryGetValue(slot, out now)) {
                    slot.Profile.Set(old?.Merge(now.Profile) ?? now.Profile, live: true);
                }
                else {
                    slot.Profile.Set(old, live: false);
                }
            }
        }

        SavedProfile? SavedOf(PrematchSlot slot) =>
            slot.AllCandidates.Select(c => saved.GetValueOrDefault(c.BattleTag)).FirstOrDefault(p => p is not null);

        // By the tag of one of the slot's candidates; else by name; an unreadable name goes to
        // the one slot whose name couldn't be read either, if there's just one.
        PrematchSlot? SlotOf(LiveProfile profile) {
            List<PrematchSlot> byTag = [.. slots.Where(s => s.CandidateTags.Contains(profile.Tag))];
            if (byTag.Count > 1 && profile.Name is { } tagName) {
                byTag = [.. byTag.Where(s => ProfileStore.NamesAlike(s.Name, tagName))];
            }

            if (byTag.Count == 1) {
                return byTag[0];
            }

            List<PrematchSlot> byName = profile.Name is { } name
                ? [.. slots.Where(s => !s.NameUnread && ProfileStore.NamesAlike(s.Name, name))]
                : [.. slots.Where(s => s.NameUnread)];
            return byName.Count == 1 ? byName[0] : null;
        }
    }

    private void FoldedTapped(object? sender, TappedEventArgs e) {
        if ((sender as BindableObject)?.BindingContext is PrematchSlot slot) {
            slot.Expand();
        }
    }

    private void CandidateTapped(object? sender, TappedEventArgs e) {
        if ((sender as BindableObject)?.BindingContext is PrematchCandidate candidate) {
            _myNavigator.GoToPlayer(candidate.BattleTag);
        }
    }

    /// <param name="query">"names": the ten screen slots, 0-4 left and 5-9 right, "" where unread.</param>
    public async void ApplyQueryAttributes(IDictionary<string, object> query) {
        try {
            BindingContext = PrematchViewModel.Loading();
            var slots = (List<string>)query["names"];

            using var scope = _svcp.CreateScope();
            var playerQuery = scope.ServiceProvider.GetRequiredService<PlayerQuery>();
            var myNames = await playerQuery.GetMyNames();
            var matcher = await playerQuery.GetNameMatcher();

            var left = slots.Take(5).ToList();
            var right = slots.Skip(5).ToList();
            // The draft screen always shows the owner's team on the left; the loading screen shows
            // teams on fixed sides, so look for the owner's name.
            var meLeft = left.Any(myNames.Contains);
            var meRight = right.Any(myNames.Contains);
            var known = meLeft != meRight;
            var (mine, other) = meRight && !meLeft ? (right, left) : (left, right);

            // The draft detector knows our team as the draft screen's left side, which is the
            // owner's team; slots keep the screen's top-to-bottom order.
            var board = _svcp.GetRequiredService<DraftBoard>();
            var myTeam = new PrematchTeam(known ? "Your team" : "Left team", known ? MyTeamColor : UnknownTeamColor,
                WithPicks(await BuildSlots(mine), board.Ours), board.Ours);
            var otherTeam = new PrematchTeam(known ? "Enemy team" : "Right team", known ? OtherTeamColor : UnknownTeamColor,
                WithPicks(await BuildSlots(other), board.Theirs), board.Theirs);
            BindingContext = PrematchViewModel.Loaded(myTeam, otherTeam);
            await ShowProfiles([.. myTeam.Slots, .. otherTeam.Slots], board);

            static List<PrematchSlot> WithPicks(List<PrematchSlot> slots, DraftBoardSide side) {
                for (var i = 0; i < slots.Count && i < side.Picks.Length; i++) {
                    slots[i].Pick = side.Picks[i];
                }

                return slots;
            }

            async Task<List<PrematchSlot>> BuildSlots(List<string> names) {
                List<PrematchSlot> rc = [];
                foreach (var name in names) {
                    rc.Add(await BuildSlot(name));
                }

                return rc;
            }

            async Task<PrematchSlot> BuildSlot(string name) {
                if (name == "") {
                    return PrematchSlot.Unread();
                }

                if (myNames.Contains(name)) {
                    return PrematchSlot.Plain(name, "You");
                }

                // Check after resolving: OCR often misreads "Player" as "PIayer" and the like.
                var resolved = matcher.Resolve(name) ?? name;
                if (GenericNames.Contains(resolved)) {
                    return PrematchSlot.Plain(resolved, "Name hidden");
                }

                var results = await playerQuery.QueryByName(resolved, true);
                var players = results.Where(r => r.Totals.NumGames > 0).OrderByDescending(r => r.Totals.NumGames).ToList();
                if (players.Count == 0) {
                    // Either a stranger or a misread name; can't tell which.
                    return PrematchSlot.Plain(name, "No games together");
                }

                var title = players[0].BattleTag!.Split('#')[0];
                return PrematchSlot.WithCandidates(title, [.. players.Select(ToCandidate)], DateTime.UtcNow);
            }

            static PrematchCandidate ToCandidate(PlayerQuery.PlayerRecord p) {
                var t = p.Totals;

                var heroes =
                    from kv in p.ByHero
                    orderby kv.Value.NumGames descending
                    select new PrematchHeroRecord(kv.Key, kv.Value.NumGames, kv.Value.Wins);

                return new PrematchCandidate(p.BattleTag!, t.NumGames, p.LastMet,
                    Record(t.WeWon, t.WeLost), Record(t.WeBeatThem, t.TheyBeatUs), [.. heroes.Take(6)]);
            }
        }
        catch (Exception e) {
            BindingContext = PrematchViewModel.Failed($"Couldn't load player stats: {e.Message}");
        }

        return;

        // "games · share you won", or a dash when there were none
        static string Record(int won, int lost) => won + lost == 0 ? "–" : $"{won + lost} · {1.0 * won / (won + lost):P0}";
    }
}
