using MyReplayLibrary.Draft;

namespace MyHotsInfo.Utils;

public enum ProfileScanState {
    Idle,
    Reading,
    Done,
}

/// <summary>
/// Whether a captured profile page is being read, for the title bar's indicator. Reading while
/// any captured page is still unread; Done once the last one is, falling back to Idle after a
/// while. <see cref="Changed"/> is raised on the main thread.
/// </summary>
public class ProfileScanStatus {
    private static readonly TimeSpan DoneShown = TimeSpan.FromSeconds(10);

    private readonly Lock _lock = new();
    private int _pending;
    private int _generation;

    public ProfileScanState State { get; private set; }

    /// <summary>What the indicator's tooltip says: the state, and the last page read.</summary>
    public string Detail { get; private set; } = "Profile reader: idle";

    /// <summary>
    /// The BattleTag of the last profile read ("?#1234" when the name couldn't be read), or
    /// "unreadable" when the last page couldn't be read; null before any.
    /// </summary>
    public string? Player { get; private set; }

    public event Action? Changed;

    /// <summary>A profile page was captured and queued for reading.</summary>
    public void Captured() {
        lock (_lock) {
            _pending++;
            _generation++;
        }

        Set(ProfileScanState.Reading, "Profile reader: reading a profile page…");
    }

    /// <summary>
    /// A queued page has been read; <paramref name="reading"/> is null when reading it failed.
    /// </summary>
    public void Read(ProfileReading? reading) {
        int generation;
        lock (_lock) {
            _pending = Math.Max(0, _pending - 1);
            if (_pending > 0) {
                return;
            }

            generation = ++_generation;
        }

        var player = reading is { IsComplete: true } ? $"{reading.Name ?? "?"}#{reading.Tag}" : null;
        var what = player is not null ? $"read {player} ({reading!.Tab})" : "couldn't read the last page";
        MainThread.BeginInvokeOnMainThread(() => Player = player ?? "unreadable");
        Set(ProfileScanState.Done, $"Profile reader: {what}");

        _ = BackToIdle(generation, what);
    }

    private async Task BackToIdle(int generation, string what) {
        await Task.Delay(DoneShown);
        lock (_lock) {
            if (generation != _generation) {
                return;
            }
        }

        Set(ProfileScanState.Idle, $"Profile reader: idle; last {what}");
    }

    private void Set(ProfileScanState state, string detail) {
        MainThread.BeginInvokeOnMainThread(() => {
            State = state;
            Detail = detail;
            Changed?.Invoke();
        });
    }
}
