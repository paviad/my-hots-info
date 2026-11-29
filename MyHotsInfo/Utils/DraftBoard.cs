using System.ComponentModel;
using Microsoft.Extensions.Logging;
using MyReplayLibrary.Draft;

namespace MyHotsInfo.Utils;

/// <summary>
/// The draft as it happens: each team's bans and picks, filled in by <see cref="DraftWatch"/>
/// as the detector sees them. Pages bind to it, so they update live. Only touched on the main
/// thread.
/// </summary>
public class DraftBoard {
    private readonly Dictionary<int, LiveProfile> _profiles = [];

    public DraftBoardSide Ours { get; } = new();
    public DraftBoardSide Theirs { get; } = new();

    /// <summary>Profiles opened during this draft, one per player (by tag), with every tab read so far.</summary>
    public IReadOnlyCollection<LiveProfile> Profiles => _profiles.Values;

    /// <summary>Raised when <see cref="Profiles"/> changes.</summary>
    public event Action? ProfilesChanged;

    /// <param name="slot">The player slot whose menu opened the profile, if known.</param>
    public void AddProfile(ProfileReading reading, int? slot, DateTimeOffset at) {
        if (reading.Tag is not { } tag) {
            return;
        }

        var profile = SavedProfile.From(reading, at);
        _profiles[tag] = _profiles.TryGetValue(tag, out var old)
            ? new LiveProfile(reading.Name ?? old.Name, tag, old.Profile.Merge(profile), slot ?? old.Slot)
            : new LiveProfile(reading.Name, tag, profile, slot);
        ProfilesChanged?.Invoke();
    }

    public void Apply(DraftEvent e) {
        switch (e) {
            case DraftStarted:
                Clear();
                break;
            case BanLocked b:
                // Ban slots 0-2 are ours, 3-5 theirs, filled left to right.
                Side(b.Side).Bans[b.Slot % 3].Set(b.Hero == BanLocked.NoHero ? null : b.Hero, skipped: b.Hero == BanLocked.NoHero);
                break;
            case PickLocked p:
                // Player slots 0-4 are ours, 5-9 theirs, top to bottom like the screen's names.
                Side(p.Side).Picks[p.Slot % 5].Set(p.Hero, skipped: false);
                break;
        }
    }

    public void Clear() {
        foreach (var slot in Ours.All.Concat(Theirs.All)) {
            slot.Set(null, skipped: false);
        }

        if (_profiles.Count > 0) {
            _profiles.Clear();
            ProfilesChanged?.Invoke();
        }
    }

    private DraftBoardSide Side(DraftSide side) => side == DraftSide.Ours ? Ours : Theirs;
}

/// <summary>
/// A profile opened during the draft. <see cref="Name"/> is null when it couldn't be read.
/// <see cref="Slot"/> is the player slot (0-4 ours, 5-9 theirs, top to bottom) it was opened
/// from, when known.
/// </summary>
public sealed record LiveProfile(string? Name, int Tag, SavedProfile Profile, int? Slot);

/// <summary>One team's three bans and five picks, in screen order.</summary>
public class DraftBoardSide {
    public DraftHeroSlot[] Bans { get; } = [new(), new(), new()];
    public DraftHeroSlot[] Picks { get; } = [new(), new(), new(), new(), new()];
    public IEnumerable<DraftHeroSlot> All => Bans.Concat(Picks);
}

/// <summary>A ban or pick slot: empty until the hero locks in.</summary>
public class DraftHeroSlot : INotifyPropertyChanged {
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The hero's portrait key, or null while nothing is locked.</summary>
    public string? Hero { get; private set; }

    public bool HasHero => Hero is not null;

    /// <summary>The team let its ban time out.</summary>
    public bool Skipped { get; private set; }

    /// <summary>Nothing decided yet.</summary>
    public bool IsEmpty => !HasHero && !Skipped;

    public void Set(string? hero, bool skipped) {
        if (Hero == hero && Skipped == skipped) {
            return;
        }

        Hero = hero;
        Skipped = skipped;
        PropertyChanged?.Invoke(this, new(nameof(Hero)));
        PropertyChanged?.Invoke(this, new(nameof(HasHero)));
        PropertyChanged?.Invoke(this, new(nameof(Skipped)));
        PropertyChanged?.Invoke(this, new(nameof(IsEmpty)));
    }
}

/// <summary>Runs the OBS draft watcher for the app's lifetime and posts what it sees to the <see cref="DraftBoard"/>.</summary>
public class DraftWatch(ObsDraftWatcher watcher, DraftBoard board, ProfileWatch profiles, ILogger<DraftWatch> logger) {
    public async Task RunAsync(CancellationToken cancellationToken) {
        _ = profiles.RunAsync(cancellationToken);
        try {
            await Task.Run(() => watcher.RunAsync(OnEvent, null, cancellationToken), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            /* closing */
        }
        catch (Exception x) {
            logger.LogWarning(x, "Draft watching stopped");
        }
    }

    private Task OnEvent(DraftEvent e) {
        switch (e) {
            case ProfileShown profile:
                profiles.Add(profile);
                return Task.CompletedTask;
            case DraftStarted:
                profiles.DraftStarted();
                break;
        }

        logger.LogInformation("Draft: {event}", e);
        MainThread.BeginInvokeOnMainThread(() => board.Apply(e));
        return Task.CompletedTask;
    }
}
