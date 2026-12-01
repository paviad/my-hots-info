using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using MyReplayLibrary.Draft;

namespace MyHotsInfo.Utils;

/// <summary>
/// Reads the profile pages <see cref="DraftWatch"/> captures, one at a time in the background
/// (a page takes a second or two), shows each on the <see cref="DraftBoard"/> and saves it. A
/// profile whose player can't be told yet (an unreadable name, or one not in the database) is
/// saved when the game's replay arrives, which has every player's full BattleTag.
/// </summary>
public class ProfileWatch(DraftBoard board, ProfileScanStatus status, IServiceProvider services, ILogger<ProfileWatch> logger) {
    private readonly Channel<ProfileShown> _pages = Channel.CreateUnbounded<ProfileShown>();
    private readonly List<(ProfileReading Reading, DateTimeOffset At)> _unsaved = [];
    private readonly Lock _unsavedLock = new();

    /// <summary>Queues a captured page; the frame now belongs to this class.</summary>
    public void Add(ProfileShown page) {
        if (_pages.Writer.TryWrite(page)) {
            status.Captured();
        }
        else {
            page.Frame.Dispose();
        }
    }

    /// <summary>A new draft: profiles from the last one that were never placed are dropped.</summary>
    public void DraftStarted() {
        lock (_unsavedLock) {
            _unsaved.Clear();
        }
    }

    /// <summary>Saves the profiles of this game whose player couldn't be told until now.</summary>
    public async Task GameSaved(int replayId) {
        List<(ProfileReading Reading, DateTimeOffset At)> unsaved;
        lock (_unsavedLock) {
            unsaved = [.. _unsaved];
            _unsaved.Clear();
        }

        if (unsaved.Count == 0) {
            return;
        }

        try {
            using var scope = services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<ProfileStore>();
            foreach (var (reading, at) in unsaved) {
                if (await store.FindPlayerInReplay(replayId, reading.Name, reading.Tag!.Value) is { } playerId) {
                    await store.Save(playerId, reading, at);
                }
                else {
                    logger.LogInformation("No player #{tag} in replay {replay}; profile not saved", reading.Tag, replayId);
                }
            }
        }
        catch (Exception x) {
            logger.LogWarning(x, "Couldn't save the game's profiles");
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken) {
        await Task.Yield();
        using var portraits = new HeroPortraits();
        using var reader = new ProfileReader(portraits.Keys);
        await foreach (var page in _pages.Reader.ReadAllAsync(cancellationToken)) {
            ProfileReading? reading = null;
            try {
                var slot = page.Slot;
                using (page.Frame) {
                    reading = await Task.Run(() => reader.Read(page.Frame), cancellationToken);
                }

                logger.LogInformation("Profile: {name} #{tag} {tab}, slot {slot}", reading.Name, reading.Tag, reading.Tab, slot);
                if (!reading.IsComplete) {
                    continue;
                }

                var at = DateTimeOffset.Now;
                var read = reading;
                MainThread.BeginInvokeOnMainThread(() => board.AddProfile(read, slot, at));
                await SaveOrHold(reading, at);
            }
            catch (Exception x) when (x is not OperationCanceledException) {
                logger.LogWarning(x, "Couldn't read a profile page");
                reading = null;
            }
            finally {
                // Done once it's saved, too: the indicator's green means the profile is stored.
                status.Read(reading);
            }
        }
    }

    private async Task SaveOrHold(ProfileReading reading, DateTimeOffset at) {
        using var scope = services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<ProfileStore>();
        if (await store.FindPlayer(reading.Name, reading.Tag!.Value) is { } playerId) {
            await store.Save(playerId, reading, at);
            return;
        }

        lock (_unsavedLock) {
            _unsaved.Add((reading, at));
        }
    }
}
