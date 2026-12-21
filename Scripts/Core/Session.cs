using System;

namespace SoundOfBullets.Core;

/// <summary>
/// Hand-off between the main menu and the game scene. Godot's
/// <c>ChangeSceneToFile</c> destroys the menu, so the choice is parked here for
/// <see cref="Game.GameRoot"/> to pick up.
/// </summary>
public static class Session
{
    /// <summary>Track to load, or null to start without music (classic stage).</summary>
    public static string? SongPath { get; set; }

    /// <summary>Open the chart editor as soon as the chart is ready.</summary>
    public static bool StartInEditor { get; set; }

    /// <summary>Open the pattern test room instead of a normal music run.</summary>
    public static bool PatternRoom { get; set; }

    /// <summary>Guards the test-only "skip the menu" hook so it only fires once.</summary>
    public static bool AutoStartUsed { get; set; }

    /// <summary>Result of the run that just ended, shown by the results screen.</summary>
    public static RunResult? LastResult { get; set; }

    public static void Clear()
    {
        SongPath = null;
        StartInEditor = false;
        PatternRoom = false;
    }
}
