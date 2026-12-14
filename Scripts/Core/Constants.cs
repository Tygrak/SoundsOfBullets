using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.Core;

/// <summary>
/// Danmaku geometry constants and the bullet palette.
/// Every value here is taken from Taisei so that the ported movement code keeps
/// its original feel (Taisei's playfield is 480x560 inside an 800x600 screen).
/// </summary>
public static class Constants
{
    public const double ViewportX = 40.0;
    public const double ViewportY = 20.0;
    public const double ViewportW = 480.0;
    public const double ViewportH = 560.0;

    /// <summary>Distance the player is kept away from the playfield border (Taisei's PLR_MIN_BORDER_DIST).</summary>
    public const double PlayerBorderDist = 16.0;

    /// <summary>Reimu's movement speed in pixels per frame (unfocused).</summary>
    public const double PlayerSpeed = 5.625;
    /// <summary>Reimu's movement speed while focused.</summary>
    public const double PlayerFocusSpeed = 2.5;

    /// <summary>Frames of invulnerability after taking a hit (Taisei's PLR_RECOVERY_TIME).</summary>
    public const int PlayerRecoveryTime = 210;
    public const int PlayerStartLives = 3;
    public const int PlayerStartBombs = 3;

    /// <summary>Taisei fades projectiles in over this many frames.</summary>
    public const int SpawnFadeFrames = 16;
}

/// <summary>Standard danmaku bullet colours.</summary>
public static class Palette
{
    public static readonly Color Red = new("#ff3c3c");
    public static readonly Color Orange = new("#ff8c2a");
    public static readonly Color Yellow = new("#ffe04a");
    public static readonly Color Green = new("#4fe04f");
    public static readonly Color Teal = new("#5ef0d8");
    public static readonly Color Blue = new("#4f9cff");
    public static readonly Color Violet = new("#b06fff");
    public static readonly Color Pink = new("#ff7fd2");
    public static readonly Color White = new("#ffffff");
    public static readonly Color Crimson = new("#ff2d7a");
    public static readonly Color Amber = new("#ffc94a");

    private static readonly Color[] All =
    {
        Red, Orange, Yellow, Green, Teal, Blue, Violet, Pink, Amber,
    };

    /// <summary>Deterministic palette entry, used by the stress test and the music mapping.</summary>
    public static Color At(int index) => All[((index % All.Length) + All.Length) % All.Length];
}
