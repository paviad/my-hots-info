using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MyHotsInfo.Extensions;
using MyReplayLibrary.Data;
using MyReplayLibrary.Data.Models;

namespace MyReplayLibrary.Draft;

/// <summary>Saves profile readings per player and loads them back.</summary>
public class ProfileStore(ReplayDbContext dc) {
    /// <summary>How alike a read name must be to a player's name to count as theirs.</summary>
    private const double NameMatch = 0.75;

    /// <summary>
    /// The player a reading belongs to, among those already in the database: the one with its
    /// tag number whose name is like the name read. Null when the name couldn't be read, or no
    /// single player fits.
    /// </summary>
    public async Task<int?> FindPlayer(string? name, int tag) {
        if (name is null) {
            return null;
        }

        var withTag = await dc.Players.Where(p => p.BattleTag == tag).ToListAsync();
        var alike = withTag.Where(p => NamesAlike(p.Name, name)).ToList();
        return alike.Count == 1 ? alike[0].Id : null;
    }

    /// <summary>
    /// The player of a just-saved replay with this tag number (and a like name, when it was
    /// read). The replay has every player's full BattleTag, so this works for unreadable names.
    /// </summary>
    public async Task<int?> FindPlayerInReplay(int replayId, string? name, int tag) {
        var players = await dc.ReplayCharacters.Where(c => c.ReplayId == replayId && c.Player.BattleTag == tag)
            .Select(c => c.Player).ToListAsync();
        if (players.Count > 1 && name is not null) {
            players = [.. players.Where(p => NamesAlike(p.Name, name))];
        }

        return players.Count == 1 ? players[0].Id : null;
    }

    /// <summary>Stores the tab the reading is from; the player's other tabs are kept.</summary>
    public async Task Save(int playerId, ProfileReading reading, DateTimeOffset at) {
        var profile = await dc.PlayerProfiles.FindAsync(playerId);
        if (profile is null) {
            profile = new PlayerProfile { PlayerId = playerId };
            dc.PlayerProfiles.Add(profile);
        }

        switch (reading.Tab) {
            case ProfileTab.Summary:
                profile.SummaryAt = at;
                profile.PlayerLevel = reading.PlayerLevel;
                profile.Rank = reading.Rank;
                profile.GamesPlayed = reading.GamesPlayed;
                profile.MostPlayedJson = JsonSerializer.Serialize(reading.MostPlayed ?? []);
                break;
            case ProfileTab.Roster:
                profile.RosterAt = at;
                profile.RosterJson = JsonSerializer.Serialize(reading.Roster ?? []);
                break;
            case ProfileTab.MatchHistory:
                profile.MatchesAt = at;
                profile.MatchesJson = JsonSerializer.Serialize(reading.Matches ?? []);
                break;
            default:
                return;
        }

        await dc.SaveChangesAsync();
    }

    /// <summary>Saved profiles of the players with these BattleTags ("name#1234"), by BattleTag.</summary>
    public async Task<Dictionary<string, SavedProfile>> Load(IReadOnlyCollection<string> battleTags) {
        var wanted = battleTags.Select(SplitTag).OfType<(string Name, int Tag)>().ToList();
        var tags = wanted.Select(w => w.Tag).Distinct().ToList();
        var profiles = await dc.PlayerProfiles.Include(p => p.Player)
            .Where(p => tags.Contains(p.Player.BattleTag))
            .ToListAsync();

        var result = new Dictionary<string, SavedProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, tag) in wanted) {
            var profile = profiles.FirstOrDefault(p => p.Player.BattleTag == tag
                                                       && string.Equals(p.Player.Name, name, StringComparison.OrdinalIgnoreCase));
            if (profile is not null) {
                result[$"{name}#{tag}"] = SavedProfile.From(profile);
            }
        }

        return result;
    }

    public static bool NamesAlike(string a, string b) =>
        HeroNameMatcher.Similarity(a.Strip() ?? "", b.Strip() ?? "") >= NameMatch;

    private static (string Name, int Tag)? SplitTag(string battleTag) {
        var hash = battleTag.LastIndexOf('#');
        return hash > 0 && int.TryParse(battleTag[(hash + 1)..], out var tag) ? (battleTag[..hash], tag) : null;
    }
}

/// <summary>A player's saved profile, with its lists decoded.</summary>
public sealed record SavedProfile(
    DateTimeOffset? SummaryAt,
    int? PlayerLevel,
    string? Rank,
    int? GamesPlayed,
    IReadOnlyList<MostPlayedHero> MostPlayed,
    DateTimeOffset? RosterAt,
    IReadOnlyList<RosterHero> Roster,
    DateTimeOffset? MatchesAt,
    IReadOnlyList<RecentMatch> Matches) {
    internal static SavedProfile From(PlayerProfile p) => new(
        p.SummaryAt, p.PlayerLevel, p.Rank, p.GamesPlayed, Decode<MostPlayedHero>(p.MostPlayedJson),
        p.RosterAt, Decode<RosterHero>(p.RosterJson),
        p.MatchesAt, Decode<RecentMatch>(p.MatchesJson));

    /// <summary>A reading taken now, as if saved and loaded back.</summary>
    public static SavedProfile From(ProfileReading r, DateTimeOffset at) => new(
        r.Tab == ProfileTab.Summary ? at : null, r.PlayerLevel, r.Rank, r.GamesPlayed, r.MostPlayed ?? [],
        r.Tab == ProfileTab.Roster ? at : null, r.Roster ?? [],
        r.Tab == ProfileTab.MatchHistory ? at : null, r.Matches ?? []);

    /// <summary>This profile with the tabs <paramref name="newer"/> has replacing its own.</summary>
    public SavedProfile Merge(SavedProfile newer) => new(
        newer.SummaryAt ?? SummaryAt, newer.SummaryAt is null ? PlayerLevel : newer.PlayerLevel,
        newer.SummaryAt is null ? Rank : newer.Rank, newer.SummaryAt is null ? GamesPlayed : newer.GamesPlayed,
        newer.SummaryAt is null ? MostPlayed : newer.MostPlayed,
        newer.RosterAt ?? RosterAt, newer.RosterAt is null ? Roster : newer.Roster,
        newer.MatchesAt ?? MatchesAt, newer.MatchesAt is null ? Matches : newer.Matches);

    private static IReadOnlyList<T> Decode<T>(string? json) =>
        string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<T>>(json) ?? [];
}
