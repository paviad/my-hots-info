using OpenCvSharp;

namespace MyReplayLibrary.Draft;

public enum DraftSide {
    /// <summary>The player's own team, on the left of the draft screen.</summary>
    Ours,

    /// <summary>The enemy team, on the right.</summary>
    Theirs,
}

/// <summary>Something the detector saw; <see cref="Time"/> is the time of the frame that showed it.</summary>
public abstract record DraftEvent(TimeSpan Time);

/// <summary>A draft screen appeared after none for a while: a new draft, with nothing banned or picked yet.</summary>
public sealed record DraftStarted(TimeSpan Time) : DraftEvent(Time);

/// <summary>
/// A team's ban became final. <see cref="Hero"/> is a portrait key (see <see cref="HeroPortraits"/>),
/// or <see cref="NoHero"/> when the team didn't ban.
/// </summary>
public sealed record BanLocked(TimeSpan Time, DraftSide Side, int Slot, string Hero, double Confidence) : DraftEvent(Time) {
    public const string NoHero = "none";
}

/// <summary>A player locked in a hero. <see cref="Slot"/> is 0-4 for our team, 5-9 for theirs.</summary>
public sealed record PickLocked(TimeSpan Time, DraftSide Side, int Slot, string Hero, double Confidence, string Text) : DraftEvent(Time);

/// <summary>
/// A player's profile page has been on screen long enough to read. The frame is a full
/// 1920x1080 copy owned by the receiver. <see cref="Slot"/> is the player slot (0-9, as for
/// <see cref="PickLocked.Slot"/>) whose right-click menu opened the profile, null when it was
/// opened some other way or the menu wasn't seen.
/// </summary>
public sealed record ProfileShown(TimeSpan Time, Mat Frame, int? Slot = null) : DraftEvent(Time);
