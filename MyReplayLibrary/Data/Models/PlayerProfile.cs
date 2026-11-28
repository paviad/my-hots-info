using System.ComponentModel.DataAnnotations;

namespace MyReplayLibrary.Data.Models;

/// <summary>
/// What a player's in-game profile last showed, read off the screen during a draft. Each tab is
/// read when it's opened, so each part has its own time; the lists are stored as JSON.
/// </summary>
public class PlayerProfile {
    public int PlayerId { get; init; }
    public PlayerEntry Player { get; init; } = null!;

    /// <summary>When the Summary tab was read; the next four fields come from it.</summary>
    public DateTimeOffset? SummaryAt { get; set; }

    public int? PlayerLevel { get; set; }

    [MaxLength(100)]
    public string? Rank { get; set; }

    public int? GamesPlayed { get; set; }

    /// <summary>JSON list of <c>MostPlayedHero</c>.</summary>
    public string? MostPlayedJson { get; set; }

    public DateTimeOffset? RosterAt { get; set; }

    /// <summary>JSON list of <c>RosterHero</c>, in the order shown (by XP).</summary>
    public string? RosterJson { get; set; }

    public DateTimeOffset? MatchesAt { get; set; }

    /// <summary>JSON list of <c>RecentMatch</c>, most recent first.</summary>
    public string? MatchesJson { get; set; }
}
