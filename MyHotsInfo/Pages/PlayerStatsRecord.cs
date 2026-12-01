using MyReplayLibrary;

namespace MyHotsInfo.Pages;

/// <summary>A player's games with you by hero, and what their in-game profile last showed.</summary>
public record PlayerStatsRecord(string BattleTag, List<PlayerStatsRow> Rows, PrematchProfile Profile);

public record PlayerStatsRow(string? Hero, string Label, PlayerQuery.ResultRecord Result) {
    public double WinRate => Result.NumGames == 0 ? 0 : 1.0 * Result.Wins / Result.NumGames;
}
