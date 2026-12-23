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

    /// <summary>
    /// Specific chart file to load instead of the song's default chart (used when
    /// returning to the editor after validating a saved version).
    /// </summary>
    public static string? ChartPath { get; set; }

    /// <summary>One-shot status message shown when the editor opens.</summary>
    public static string? EditorNotice { get; set; }

    /// <summary>Open the pattern test room instead of a normal music run.</summary>
    public static bool PatternRoom { get; set; }

    /// <summary>The menu's development Autoplay toggle was on when Play was pressed.</summary>
    public static bool AutoplayBot { get; set; }

    /// <summary>Guards the test-only "skip the menu" hook so it only fires once.</summary>
    public static bool AutoStartUsed { get; set; }

    /// <summary>Result of the run that just ended, shown by the results screen.</summary>
    public static RunResult? LastResult { get; set; }

    public static void Clear()
    {
        SongPath = null;
        StartInEditor = false;
        ChartPath = null;
        EditorNotice = null;
        PatternRoom = false;
        AutoplayBot = false;
    }
}
