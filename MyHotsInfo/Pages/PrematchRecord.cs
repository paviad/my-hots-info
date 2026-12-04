using System.Collections.ObjectModel;
using System.ComponentModel;
using MyHotsInfo.Utils;
using MyReplayLibrary.Draft;

namespace MyHotsInfo.Pages;

/// <summary>One side of the draft or loading screen, with its bans and picks as the draft goes.</summary>
public record PrematchTeam(string Title, Color Accent, List<PrematchSlot> Slots, DraftBoardSide Draft);

/// <summary>
/// One player slot. A name can belong to several players in the database, and nothing on the
/// screenshot says which one this is, so every one with games is a candidate. Players met only
/// once, long ago, say little, so when there are many candidates those are folded into one line
/// that expands on request.
/// </summary>
public class PrematchSlot : INotifyPropertyChanged {
    private const int AlwaysShowAll = 2;
    private static readonly TimeSpan Recent = TimeSpan.FromDays(90);

    private readonly List<PrematchCandidate> _folded;

    private PrematchSlot(string name, string? status, List<PrematchCandidate> shown, List<PrematchCandidate> folded) {
        Name = name;
        Status = status;
        Candidates = new(shown);
        _folded = folded;
        if (folded.Count > 0) {
            var first = folded.Min(c => c.LastMetUtc)!.Value.ToLocalTime().ToString("MMM yyyy");
            var last = folded.Max(c => c.LastMetUtc)!.Value.ToLocalTime().ToString("MMM yyyy");
            var range = first == last ? first : $"{first} – {last}";
            FoldedText = shown.Count == 0 ? $"Each met once, {range}" : $"+{folded.Count} others, each met once, {range}";
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; }
    public string? Status { get; private set; }
    public bool HasStatus => Status is not null;
    public ObservableCollection<PrematchCandidate> Candidates { get; }
    public bool HasCandidates => Candidates.Count > 0;
    public string? FoldedText { get; private set; }
    public bool HasFolded => _folded.Count > 0;

    /// <summary>The candidates folded into <see cref="FoldedText"/>, until expanded.</summary>
    public IReadOnlyList<PrematchCandidate> Folded => _folded;

    /// <summary>The hero this player locked in, filled in live during the draft.</summary>
    public DraftHeroSlot Pick { get; set; } = new();

    /// <summary>What the player's in-game profile showed, saved earlier or opened during this draft.</summary>
    public PrematchProfile Profile { get; } = new();

    /// <summary>The screen's name for this slot couldn't be read.</summary>
    public bool NameUnread { get; private init; }

    /// <summary>Every player this slot may be, folded ones included.</summary>
    public IEnumerable<PrematchCandidate> AllCandidates => Candidates.Concat(_folded);

    /// <summary>The tag numbers of the players this slot may be.</summary>
    public IEnumerable<int> CandidateTags => AllCandidates.Select(c => c.TagNumber).OfType<int>();

    /// <summary>
    /// The slot has one of your names, but so does another slot on your team: it's you or a
    /// namesake (the game's placeholder name "Player" is also a name some players really have).
    /// </summary>
    public bool MaybeMe { get; private init; }

    /// <summary>A profile opened from this slot showed whether it's you; null until then.</summary>
    public bool? IsMe { get; private set; }

    public static PrematchSlot Plain(string name, string status) => new(name, status, [], []);

    public static PrematchSlot Me(string name) => new(name, "You", [], []) { IsMe = true };

    public static PrematchSlot PossiblyMe(string name) => new(name, $"You, or another {name}", [], []) { MaybeMe = true };

    /// <summary>
    /// Settles whether a slot that may be you is: by its profile, or by elimination. A null
    /// <paramref name="status"/> leaves the status as it is.
    /// </summary>
    public void SetMe(bool isMe, string? status) {
        IsMe = isMe;
        if (status is not null) {
            SetStatus(status);
        }
    }

    /// <summary>
    /// The player's profile showed their tag, for a slot whose name wasn't looked up (a hidden
    /// or shared name): shows that one player, or that you haven't met them.
    /// </summary>
    public void Identify(int tag, PrematchCandidate? player) {
        if (Candidates.Count == 1 && Candidates[0] == player && _folded.Count == 0) {
            return;
        }

        Candidates.Clear();
        if (player is not null) {
            Candidates.Add(player);
        }

        _folded.Clear();
        FoldedText = null;
        SetStatus(player is null ? $"#{tag} · no games together" : null);
        foreach (var name in new[] { nameof(FoldedText), nameof(HasCandidates), nameof(HasFolded) }) {
            PropertyChanged?.Invoke(this, new(name));
        }
    }

    private void SetStatus(string? status) {
        if (Status == status) {
            return;
        }

        Status = status;
        PropertyChanged?.Invoke(this, new(nameof(Status)));
        PropertyChanged?.Invoke(this, new(nameof(HasStatus)));
    }

    public static PrematchSlot Unread() => new("—", "Couldn't read name", [], []) { NameUnread = true };

    /// <summary>Most recently met first; folds the one-time meetings when there are many.</summary>
    public static PrematchSlot WithCandidates(string name, List<PrematchCandidate> candidates, DateTime nowUtc) {
        var sorted = candidates.OrderByDescending(c => c.LastMetUtc).ToList();
        var status = sorted.Count > 1 ? $"{sorted.Count} players with this name" : null;
        if (sorted.Count <= AlwaysShowAll) {
            return new(name, status, sorted, []);
        }

        var recentOnce = sorted.FirstOrDefault(c => c.NumGames == 1 && nowUtc - c.LastMetUtc < Recent);
        var shown = sorted.Where(c => c.NumGames > 1 || c == recentOnce).ToList();
        return new(name, status, shown, [.. sorted.Except(shown)]);
    }

    /// <summary>
    /// The player's profile showed their tag: drops the other players with this name. A tag none
    /// of them has is a player not met before.
    /// </summary>
    public void Narrow(int tag) {
        var all = AllCandidates.ToList();
        if (all.Count == 0 || all.All(c => c.TagNumber == tag)) {
            return;
        }

        var match = all.FirstOrDefault(c => c.TagNumber == tag);
        Candidates.Clear();
        if (match is not null) {
            Candidates.Add(match);
        }

        _folded.Clear();
        Status = match is null ? $"#{tag} · no games together" : null;
        FoldedText = null;
        foreach (var name in new[] { nameof(Status), nameof(HasStatus), nameof(FoldedText), nameof(HasCandidates), nameof(HasFolded) }) {
            PropertyChanged?.Invoke(this, new(name));
        }
    }

    public void Expand() {
        foreach (var c in _folded) {
            Candidates.Add(c);
        }

        _folded.Clear();
        PropertyChanged?.Invoke(this, new(nameof(HasCandidates)));
        PropertyChanged?.Invoke(this, new(nameof(HasFolded)));
    }
}

/// <summary>
/// A player the slot's name may belong to. <paramref name="WithYou"/>: games on your team and
/// the share you won; <paramref name="Against"/>: games on the other team and the share you
/// won; "–" when none.
/// </summary>
public record PrematchCandidate(
    string BattleTag,
    int NumGames,
    DateTime? LastMetUtc,
    string WithYou,
    string Against,
    List<PrematchHeroRecord> Heroes) {
    /// <summary>The "#1234" part, since the name is already the slot's heading.</summary>
    public string Tag => BattleTag.Contains('#') ? BattleTag[BattleTag.IndexOf('#')..] : BattleTag;

    public int? TagNumber => BattleTag.Contains('#') && int.TryParse(BattleTag[(BattleTag.IndexOf('#') + 1)..], out var n) ? n : null;

    public string LastMet {
        get {
            if (LastMetUtc is not { } t) {
                return "–";
            }

            var days = (int)(DateTime.UtcNow - t).TotalDays;
            return days switch {
                < 1 => "today",
                < 2 => "yesterday",
                < 30 => $"{days} days ago",
                _ => t.ToLocalTime().ToString("MMM yyyy"),
            };
        }
    }
}

/// <summary>A hero the player played in your games, and how many of those games they won.</summary>
public record PrematchHeroRecord(string Hero, int NumGames, int Wins) {
    public string ToolTip => $"{Hero}: won {Wins} of {NumGames} ({1.0 * Wins / NumGames:P0})";
}

/// <summary>
/// The player's in-game profile, as one line for their card: rank, level and games, then the
/// heroes they've played most ever, their top heroes by XP, and what they've played lately.
/// </summary>
public class PrematchProfile : INotifyPropertyChanged {
    private const int RosterShown = 6;
    private const int RecentShown = 4;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool HasProfile { get; private set; }
    public bool NoProfile => !HasProfile;

    /// <summary>E.g. "Diamond 3 · level 1085 · 4,994 games".</summary>
    public string? Headline { get; private set; }

    /// <summary>When the profile was read, if not during this draft, e.g. "seen 3 days ago".</summary>
    public string? Age { get; private set; }

    public List<ProfileHero> MostPlayed { get; private set; } = [];
    public List<ProfileHero> TopXp { get; private set; } = [];
    public List<ProfileHero> Recent { get; private set; } = [];
    public bool HasMostPlayed => MostPlayed.Count > 0;
    public bool HasTopXp => TopXp.Count > 0;
    public bool HasRecent => Recent.Count > 0;

    /// <param name="live">Opened during this draft, so its age isn't worth showing.</param>
    public void Set(SavedProfile? p, bool live) {
        HasProfile = p is not null;
        Headline = p is null
            ? null
            : string.Join(" · ", new[] {
                p.Rank,
                p.PlayerLevel is { } level ? $"level {level}" : null,
                p.GamesPlayed is { } games ? $"{games:N0} games" : null,
            }.OfType<string>());

        var newest = p is null ? null : new[] { p.SummaryAt, p.RosterAt, p.MatchesAt }.Max();
        Age = live || newest is not { } at ? null : $"seen {Ago(at)}";

        MostPlayed = p?.MostPlayed.Select(h => new ProfileHero(h.Hero,
            h.Games is { } g ? $"{h.Hero}: {g} games" : h.Hero, null)).ToList() ?? [];
        TopXp = p?.Roster.Take(RosterShown).Select(h => new ProfileHero(h.Hero,
            h.Level is { } l ? $"{h.Hero}: level {l}" : h.Hero, null)).ToList() ?? [];
        Recent = p is null
            ? []
            : [
                .. p.Matches.GroupBy(m => m.Hero)
                    .OrderByDescending(g => g.Count())
                    .Take(RecentShown)
                    .Select(g => new ProfileHero(g.Key,
                        $"{g.Key}: {g.Count()} of the last {p.Matches.Count} games, won {g.Count(m => m.Won == true)}",
                        g.Count() > 1 ? $"×{g.Count()}" : null)),
            ];

        foreach (var name in new[] {
                     nameof(HasProfile), nameof(NoProfile), nameof(Headline), nameof(Age), nameof(MostPlayed), nameof(TopXp), nameof(Recent),
                     nameof(HasMostPlayed), nameof(HasTopXp), nameof(HasRecent),
                 }) {
            PropertyChanged?.Invoke(this, new(name));
        }
    }

    private static string Ago(DateTimeOffset at) {
        var days = (int)(DateTimeOffset.Now - at).TotalDays;
        return days switch {
            < 1 => "today",
            < 2 => "yesterday",
            < 60 => $"{days} days ago",
            _ => at.ToLocalTime().ToString("MMM yyyy"),
        };
    }
}

/// <summary>A hero on a profile line: its portrait, a tooltip, and an optional count (e.g. "×5").</summary>
public record ProfileHero(string Hero, string ToolTip, string? Count) {
    public bool HasCount => Count is not null;
}
