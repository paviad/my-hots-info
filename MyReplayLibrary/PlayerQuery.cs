using Heroes.ReplayParser;
using Microsoft.EntityFrameworkCore;
using MyReplayLibrary.Data;
using MyReplayLibrary.Data.Models;

namespace MyReplayLibrary;

public class PlayerQuery(ReplayDbContext dc) {
    private string? _gameMode;
    private GameMode? _gm;

    public string? GameMode {
        get => _gameMode;
        set {
            _gameMode = value;
            _gm = ParseGameMode(value);
        }
    }

    public async Task<List<(PlayerEntry, int)>> GetMostMet(int most) {
        var gmJoin = _gm is null ? "" : "inner join replays on replays.id=replaycharacters.replayid";
        var gmClause = _gm is null ? "" : $"and replays.gamemode='{_gm.Value}'";
        var q = $"""
                 with t as (
                    select playerid, count(*) cnt
                    from replaycharacters
                    {gmJoin}
                    where isme=0 {gmClause}
                    group by playerid)
                 select p.* from t
                 inner join players p on p.id=t.playerid
                 order by t.cnt desc
                 limit {most}
                 """;
        var q2 = await dc.Players.FromSqlRaw(q).ToListAsync();
        var pids = q2.ToDictionary(z => z.Id);
        var q3 = await dc.ReplayCharacters.Where(r => pids.Keys.Contains(r.PlayerId)).GroupBy(r => r.PlayerId)
            .ToListAsync();
        var q4 = q3.Select(r => (pids[r.Key], r.Count())).OrderByDescending(z => z.Item2).ToList();
        return q4;
    }

    public async Task<ReplayEntry> GetReplay(int id) {
        var replay = await dc.Replays
            .Include(r => r.Chats)
            .Include(r => r.ReplayCharacters).ThenInclude(r => r.Player)
            .Include(r => r.ReplayCharacters).ThenInclude(r => r.ReplayCharacterTalents)
            .Include(r => r.ReplayCharacters).ThenInclude(r => r.ReplayCharacterMatchAwards)
            .Include(r => r.ReplayCharacters).ThenInclude(r => r.ReplayCharacterDraftOrder)
            .Include(r => r.ReplayCharacters).ThenInclude(r => r.ReplayCharacterScoreResult)
            .AsSplitQuery()
            .SingleAsync(r => r.Id == id);

        return replay;
    }

    /// <summary>
    /// The name, tier and description of each talent picked in these replays, as of the build each replay
    /// ran on. Talents the scraped data doesn't know are left out.
    /// </summary>
    public async Task<Dictionary<ReplayCharacterTalent, HeroTalentInformation>> GetTalentInfos(
        IReadOnlyCollection<ReplayEntry> replays) {
        if (replays.Count == 0) {
            return [];
        }

        var buildMin = replays.Min(r => r.ReplayBuild);
        var buildMax = replays.Max(r => r.ReplayBuild);
        var heroes = replays.SelectMany(r => r.ReplayCharacters).Select(r => r.CharacterId).Distinct().ToList();
        var infos = (await dc.HeroTalentInformations
                .Where(t => heroes.Contains(t.Character) && t.ReplayBuildFirst <= buildMax && t.ReplayBuildLast >= buildMin)
                .ToListAsync())
            .ToLookup(t => (t.Character, t.TalentId));

        var dic = new Dictionary<ReplayCharacterTalent, HeroTalentInformation>();
        foreach (var replay in replays) {
            foreach (var character in replay.ReplayCharacters) {
                foreach (var talent in character.ReplayCharacterTalents) {
                    var info = infos[(character.CharacterId, talent.TalentId)].FirstOrDefault(t =>
                        t.ReplayBuildFirst <= replay.ReplayBuild && replay.ReplayBuild <= t.ReplayBuildLast);
                    if (info is not null) {
                        dic[talent] = info;
                    }
                }
            }
        }

        return dic;
    }

    public async Task<IEnumerable<ReplayEntry>> ListReplays(string? since, string? to, int? skip, int? take,
        string? hero, string? map, bool? win) {
        IQueryable<ReplayEntry> q = dc.Replays
            .OrderByDescending(z => z.TimestampReplay)
            .Include(r => r.ReplayCharacters).ThenInclude(r => r.Player)
            .Include(r => r.ReplayCharacters).ThenInclude(r => r.ReplayCharacterTalents)
            .Include(r => r.ReplayCharacters).ThenInclude(r => r.ReplayCharacterMatchAwards);

        if (_gm is not null) {
            q = q.Where(r => r.GameMode == _gm.Value);
        }

        if (skip.HasValue) {
            q = q.Skip(skip.Value);
        }

        if (take.HasValue) {
            q = q.Take(take.Value);
        }

        if (hero is not null) {
            q = q.Where(z => z.ReplayCharacters.Any(r => r.IsMe && EF.Functions.Like(r.CharacterId, hero)));
        }

        if (map is not null) {
            q = q.Where(z => EF.Functions.Like(z.MapId, map));
        }

        if (win is not null) {
            q = q.Where(z => z.ReplayCharacters.Any(r => r.IsMe && r.IsWinner == win.Value));
        }

        var replays = await q.AsSplitQuery().ToListAsync();

        return replays;
    }

    public async Task<List<ReplayEntry>> QueryByChat(string messageExpression) {
        var replays = await dc.Replays.Where(r => r.Chats.Any(c => EF.Functions.Like(c.Text, messageExpression)))
            .Include(r => r.Chats)
            .Include(r => r.ReplayCharacters)
            .ThenInclude(rc => rc.Player)
            .Include(r => r.ReplayCharacters)
            .ThenInclude(rc => rc.ReplayCharacterTalents)
            .Include(r => r.ReplayCharacters)
            .ThenInclude(rc => rc.ReplayCharacterMatchAwards)
            .AsSplitQuery()
            .ToListAsync();

        return replays;
    }

    public async Task<List<HeroRecord>> QueryByHero(string hero) {
        var heros = await dc.ReplayCharacters
            .Where(z => EF.Functions.Like(z.CharacterId, hero))
            .Select(r => r.CharacterId)
            .Distinct()
            .ToListAsync();

        var replays = await dc.ReplayCharacters
            .Include(r => r.Replay)
            .ThenInclude(r => r.ReplayCharacters)
            .ThenInclude(r => r.Player)
            .Where(r => _gm == null || r.Replay.GameMode == _gm)
            .Where(z => EF.Functions.Like(z.CharacterId, hero))
            .Select(r => r.Replay)
            .ToListAsync();

        var rc =
            from h in heros
            let anal = AnalyzeHero(h)
            select new HeroRecord(h, anal.total, anal.byHero);

        return [.. rc];

        (ResultRecord total, Dictionary<string, ResultRecord> byHero) AnalyzeHero(string h1) {
            var rpls = replays!.Where(r => r.ReplayCharacters.Any(z => z.CharacterId == h1 && !z.IsMe)).ToList();
            var heroes = rpls.GroupBy(r => Me(r).CharacterId);
            var byHero = heroes.ToDictionary(r => r.Key, r => AnalyzeReplays([.. r]));

            var total = AnalyzeReplays(rpls);

            return (total, byHero);

            ResultRecord AnalyzeReplays(List<ReplayEntry> rpls1) {
                var numGames = rpls1.Count;
                var wins = rpls1.Count(z => Them(z).Any(y => y.IsWinner));
                var weWon = rpls1.Count(z => Them(z).Any(y => y.IsWinner) && Me(z).IsWinner);
                var weLost = rpls1.Count(z => !Them(z).Any(y => y.IsWinner) && !Me(z).IsWinner);
                var weBeatThem = rpls1.Count(z => !Them(z).Any(y => y.IsWinner) && Me(z).IsWinner);
                var theyBeatUs = rpls1.Count(z => Them(z).Any(y => y.IsWinner) && !Me(z).IsWinner);
                ResultRecord rc1 = new(numGames, wins, weWon, weLost, weBeatThem, theyBeatUs);
                return rc1;
            }

            IEnumerable<ReplayCharacter> Them(ReplayEntry z) {
                return z.ReplayCharacters.Where(y => y.CharacterId == h1);
            }
        }
    }

    /// <summary>
    /// Every appearance of the hero in my games: played by me, by an ally or by an enemy, with the map, the mode
    /// and whether my team won. A game where the hero was on both teams counts once for each side.
    /// </summary>
    public async Task<List<HeroGame>> GetHeroGames(string hero) {
        var rows = await dc.ReplayCharacters
            .Where(c => c.CharacterId == hero)
            .Select(c => new {
                c.IsMe,
                c.IsWinner,
                c.Replay.GameMode,
                c.Replay.MapId,
                MeWon = c.Replay.ReplayCharacters.Where(m => m.IsMe).Select(m => (bool?)m.IsWinner).FirstOrDefault(),
            })
            .AsNoTracking()
            .ToListAsync();

        return [
            .. rows
                .Where(r => r.MeWon is not null)
                .Select(r => new HeroGame(r.GameMode, r.MapId,
                    r.IsMe ? HeroSide.Me : r.IsWinner == r.MeWon ? HeroSide.Ally : HeroSide.Enemy, r.MeWon!.Value)),
        ];
    }

    /// <summary>The maps and the modes of my games, most played first.</summary>
    public async Task<(List<string> Maps, List<Heroes.ReplayParser.GameMode> Modes)> GetMapsAndModes() {
        var maps = await dc.Replays.GroupBy(r => r.MapId).OrderByDescending(g => g.Count()).Select(g => g.Key)
            .ToListAsync();
        var modes = await dc.Replays.GroupBy(r => r.GameMode).OrderByDescending(g => g.Count()).Select(g => g.Key)
            .ToListAsync();
        return (maps, modes);
    }

    /// <summary>A <see cref="NameMatcher"/> over every player met, for resolving names read by OCR.</summary>
    public async Task<NameMatcher> GetNameMatcher() {
        var counts = await dc.ReplayCharacters
            .Where(r => !r.IsMe)
            .GroupBy(r => r.Player.Name)
            .Select(g => new { Name = g.Key, Games = g.Count() })
            .ToListAsync();
        return new NameMatcher(counts.Select(c => (c.Name, c.Games)));
    }

    /// <summary>The names the app's owner has played under.</summary>
    public async Task<HashSet<string>> GetMyNames() {
        var names = await dc.ReplayCharacters.Where(r => r.IsMe).Select(r => r.Player.Name).Distinct().ToListAsync();
        return names.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The tag numbers of the owner's accounts.</summary>
    public async Task<HashSet<int>> GetMyTags() =>
        (await dc.ReplayCharacters.Where(r => r.IsMe).Select(r => r.Player.BattleTag).Distinct().ToListAsync()).ToHashSet();

    public async Task<List<PlayerRecord>> QueryByName(string name, bool caseSensitive = false) {
        List<PlayerEntry> players;
        if (name.Contains('#')) {
            var parts = name.Split('#');
            name = parts[0];
            var battleTag = int.Parse(parts[1]);
            players = await dc.Players
                .Where(r => EF.Functions.Like(r.Name, name) && r.BattleTag == battleTag)
                .ToListAsync();
        }
        else {
            players = await dc.Players.Where(r => EF.Functions.Like(r.Name, name)).ToListAsync();
            if (caseSensitive) {
                players = players.Where(r => r.Name.StartsWith(name)).ToList();
            }
        }

        var pids = players.Select(r => r.Id).ToList();
        var replays = await dc.ReplayCharacters
            .Include(r => r.Replay)
            .ThenInclude(r => r.ReplayCharacters)
            .ThenInclude(r => r.Player)
            .Where(r => _gm == null || r.Replay.GameMode == _gm)
            .Where(r => pids.Contains(r.PlayerId) && !r.IsMe)
            .Select(r => r.Replay)
            .ToListAsync();

        var rc =
            from p in players
            let tag = $"{p.Name}#{p.BattleTag}"
            let anal = AnalyzePid(p.Id)
            select new PlayerRecord(tag, anal.total, anal.byHero) { LastMet = anal.lastMet };

        return [.. rc];

        (ResultRecord total, Dictionary<string, ResultRecord> byHero, DateTime? lastMet) AnalyzePid(int pid) {
            var rpls = replays!.Where(r => r.ReplayCharacters.Any(z => z.PlayerId == pid)).ToList();
            var heroes = rpls.GroupBy(r => Them(r).CharacterId);
            var byHero = heroes.ToDictionary(r => r.Key, r => AnalyzeReplays([.. r]));

            var total = AnalyzeReplays(rpls);

            return (total, byHero, rpls.Count == 0 ? null : rpls.Max(r => r.TimestampReplay));

            ResultRecord AnalyzeReplays(List<ReplayEntry> rpls1) {
                var numGames = rpls1.Count;
                var wins = rpls1.Count(z => Them(z).IsWinner);
                var weWon = rpls1.Count(z => Them(z).IsWinner && Me(z).IsWinner);
                var weLost = rpls1.Count(z => !Them(z).IsWinner && !Me(z).IsWinner);
                var weBeatThem = rpls1.Count(z => !Them(z).IsWinner && Me(z).IsWinner);
                var theyBeatUs = rpls1.Count(z => Them(z).IsWinner && !Me(z).IsWinner);
                ResultRecord rc1 = new(numGames, wins, weWon, weLost, weBeatThem, theyBeatUs);
                return rc1;
            }

            ReplayCharacter Them(ReplayEntry z) {
                return z.ReplayCharacters.Single(y => y.PlayerId == pid);
            }
        }
    }

    public async Task<int> GetPreviousBuildNumber() {
        var previousBuildNumber = await dc.BuildNumbers.OrderByDescending(r => r.Buildnumber1).Skip(1).FirstAsync();
        return previousBuildNumber.Buildnumber1;
    }

    public async Task<int> GetLatestBuildNumber() {
        var previousBuildNumber = await dc.BuildNumbers.OrderByDescending(r => r.Buildnumber1).FirstAsync();
        return previousBuildNumber.Buildnumber1;
    }

    public async Task<List<TalentRecord>> QueryTalent(string keyword, int? buildNumber) {
        var query = dc.HeroTalentInformations.AsQueryable();

        if (buildNumber.HasValue) {
            query = query.Where(t => t.ReplayBuildFirst <= buildNumber.Value && t.ReplayBuildLast >= buildNumber.Value);
        }

        var talents = await query.Where(t =>
            EF.Functions.Like(t.TalentName, $"%{keyword}%") || EF.Functions.Like(t.Character, keyword)).ToListAsync();

        var rc =
            from talent in talents
            select new TalentRecord(
                BuildNumberFirst: talent.ReplayBuildFirst,
                BuildNumberLast: talent.ReplayBuildLast,
                HeroName: talent.Character,
                TalentIdString: talent.TalentId.ToString(),
                TalentId: talent.TalentId,
                TalentName: talent.TalentName,
                TalentDescription: talent.TalentDescription,
                Tier: talent.TalentTier
            );

        return rc.ToList();
    }

    private ReplayCharacter Me(ReplayEntry z) {
        return z.ReplayCharacters.Single(y => y.IsMe);
    }

    private GameMode? ParseGameMode(string? value) {
        if (value is null) {
            return null;
        }

        if (value.Equals("sl", StringComparison.InvariantCultureIgnoreCase)) {
            return Heroes.ReplayParser.GameMode.StormLeague;
        }

        if (value.Equals("qm", StringComparison.InvariantCultureIgnoreCase)) {
            return Heroes.ReplayParser.GameMode.QuickMatch;
        }

        if (value.Equals("aram", StringComparison.InvariantCultureIgnoreCase)) {
            return Heroes.ReplayParser.GameMode.ARAM;
        }

        if (value.Equals("ud", StringComparison.InvariantCultureIgnoreCase)) {
            return Heroes.ReplayParser.GameMode.UnrankedDraft;
        }

        return null;
    }

    public record ResultRecord(int NumGames, int Wins, int WeWon, int WeLost, int WeBeatThem, int TheyBeatUs);

    public record PlayerRecord(string? BattleTag, ResultRecord Totals, Dictionary<string, ResultRecord> ByHero) {
        /// <summary>UTC time of the latest game with this player, or null when there is none.</summary>
        public DateTime? LastMet { get; init; }
    }

    public record HeroRecord(string Hero, ResultRecord Totals, Dictionary<string, ResultRecord> ByHero);
}

/// <summary>Who played the hero, as seen from my side.</summary>
public enum HeroSide { Me, Ally, Enemy }

/// <summary>One appearance of a hero in one of my games; <see cref="Won"/> is whether my team won.</summary>
public record HeroGame(GameMode GameMode, string MapId, HeroSide Side, bool Won);

public record TalentRecord(
    int BuildNumberFirst,
    int BuildNumberLast,
    string HeroName,
    string TalentIdString,
    int TalentId,
    string TalentName,
    string TalentDescription,
    int Tier
);
