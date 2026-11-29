using OpenCvSharp;

namespace MyReplayLibrary.Draft;

/// <summary>
/// Where things are on the draft screen and the profile page, in 1920x1080 coordinates. Player
/// slots 0-4 are our team (left, top to bottom), 5-9 the enemy (right, mirrored). Ban slots 0-2
/// are ours (top left), 3-5 theirs (top right).
/// </summary>
public static class DraftLayout {
    public const int Width = 1920;
    public const int Height = 1080;

    /// <summary>A patch inside each name plate; its colour says whether the pick is locked.</summary>
    public static readonly IReadOnlyList<Point> PlatePatches = Mirror([new(60, 200), new(155, 370), new(60, 540), new(155, 710), new(60, 880)]);

    public static readonly Size PlatePatchHalf = new(14, 8);

    /// <summary>Centre of the hero-name line on each plate.</summary>
    public static readonly IReadOnlyList<Point> PlateText = Mirror([new(50, 183), new(147, 353), new(50, 523), new(147, 693), new(50, 863)]);

    /// <summary>How far the plate text is tilted; left plates slope down to the right, right plates up.</summary>
    public const double PlateTextAngle = 33.0;

    public static readonly Size PlateTextSize = new(190, 36);

    public static readonly IReadOnlyList<Point> BanSlots = [new(315, 55), new(413, 55), new(512, 55), new(1410, 55), new(1510, 55), new(1608, 55)];

    /// <summary>Half the side of the square cut from the middle of a ban slot to identify the hero.</summary>
    public const int BanCropHalf = 18;

    /// <summary>
    /// Where the "&lt;HERO&gt; BANNED" banner's text can be; it slides in, and its position
    /// depends on the name's length.
    /// </summary>
    public static readonly Rect BannerText = new(500, 540, 1000, 250);

    /// <summary>The Loadout / Abilities / Talents buttons, only shown on the draft screen.</summary>
    public static readonly Rect DraftButtons = new(50, 930, 270, 120);

    /// <summary>The profile page's tab strip (Summary | Progression | Roster | ...).</summary>
    public static readonly Rect ProfileTabs = new(340, 222, 520, 36);

    /// <summary>The profile window, from its title bar down.</summary>
    public static readonly Rect ProfilePage = new(305, 130, 1310, 820);

    /// <summary>Centre of each player slot's portrait hexagon.</summary>
    public static readonly IReadOnlyList<Point> PortraitCentres = Mirror([new(120, 140), new(218, 315), new(120, 485), new(218, 650), new(120, 825)]);

    /// <summary>
    /// Where the menu a right-click on a player opens (Whisper, View Profile, ..., Block
    /// Communication) can be when it's for a draft slot: by the slots, not over the chat. The
    /// menu's top left is where the click was, inside the slot's portrait.
    /// </summary>
    public static readonly Rect[] PlayerMenuAreas = [new(0, 0, 720, Height), new(Width - 720, 0, 720, Height - 160)];

    /// <summary>From the menu's "Block Communication" line to the menu's top left corner.</summary>
    public static readonly Point PlayerMenuLineOffset = new(11, 182);

    /// <summary>How far a menu's top may be from its slot's portrait centre.</summary>
    public const int PlayerMenuReach = 85;

    public static bool IsOurs(int playerSlot) => playerSlot < 5;

    public static bool IsOurBan(int banSlot) => banSlot < 3;

    public static Rect BanCrop(int banSlot) {
        var c = BanSlots[banSlot];
        return new(c.X - BanCropHalf, c.Y - BanCropHalf, 2 * BanCropHalf, 2 * BanCropHalf);
    }

    /// <summary>
    /// Where to look for the cracked hexagon a skipped ban leaves; a little wider than the
    /// slot, as the hexagons aren't evenly spaced.
    /// </summary>
    public static Rect BanSkippedArea(int banSlot) {
        var c = BanSlots[banSlot];
        return new(c.X - 28, c.Y - 28, 56, 56);
    }

    /// <summary>The vertical edges of a ban slot's hexagon, which pulse while its team is banning.</summary>
    public static (Rect Left, Rect Right) BanBorder(int banSlot) {
        var c = BanSlots[banSlot];
        return (new(c.X - 42, c.Y - 12, 8, 24), new(c.X + 34, c.Y - 12, 8, 24));
    }

    public static Rect PlatePatch(int playerSlot) {
        var c = PlatePatches[playerSlot];
        return new(c.X - PlatePatchHalf.Width, c.Y - PlatePatchHalf.Height, 2 * PlatePatchHalf.Width, 2 * PlatePatchHalf.Height);
    }

    private static Point[] Mirror(Point[] left) => [.. left, .. left.Select(p => new Point(Width - p.X, p.Y))];
}
