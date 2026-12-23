using System;
using System.Collections.Generic;
using Godot;

namespace SoundOfBullets.Core;

/// <summary>
/// Environment-variable switches used for automated testing and for chasing
/// visual regressions. They are inert unless the variable is set.
/// </summary>
public static class DebugFlags
{
    /// <summary><c>SOB_GOD=1</c> - the player cannot be hit (useful for screenshots).</summary>
    public static readonly bool GodMode = OS.GetEnvironment("SOB_GOD") == "1";

    /// <summary><c>SOB_HITBOXES=1</c> - draw bullet/player collision hitboxes on startup.</summary>
    public static readonly bool Hitboxes = OS.GetEnvironment("SOB_HITBOXES") == "1";

    /// <summary>
    /// <c>SOB_BENCH=1</c> - deterministic frame-time benchmark: the chart clock advances
    /// by the physics step (no audio clock), collisions are ignored, and a summary with
    /// dropped-frame counts is printed when the song ends.
    /// </summary>
    public static readonly bool BenchMode = OS.GetEnvironment("SOB_BENCH") == "1";

    /// <summary><c>SOB_AUTOFIRE=1</c> - hold the shot button automatically.</summary>
    public static readonly bool AutoFire = OS.GetEnvironment("SOB_AUTOFIRE") == "1";

    /// <summary><c>SOB_FOCUS=1</c> - hold the focus (slow movement) button.</summary>
    public static readonly bool AutoFocus = OS.GetEnvironment("SOB_FOCUS") == "1";

    /// <summary>
    /// <c>SOB_BOT=1</c> - an automated dodger plays the chart instead of the keyboard,
    /// so generated patterns can be measured for fairness and difficulty.
    /// </summary>
    public static readonly bool BotMode = OS.GetEnvironment("SOB_BOT") == "1";

    /// <summary><c>SOB_BOTREPORT=1</c> - prints the bot's per-section difficulty table.</summary>
    public static readonly bool BotReport = OS.GetEnvironment("SOB_BOTREPORT") == "1";

    /// <summary>
    /// <c>SOB_BOTLEVEL</c> - 1 (default) is the normal human-like planner with a
    /// 0.5 s lookahead; 2 is handicapped (always focused, re-plans 3x slower) and
    /// approximates a casual player for difficulty measurements.
    /// </summary>
    public static readonly int BotLevel =
        int.TryParse(OS.GetEnvironment("SOB_BOTLEVEL"), out int level) ? level : 1;

    /// <summary><c>SOB_CAPTURE=&lt;frame&gt;</c> - save the window to <c>capture.png</c> on that frame.</summary>
    public static readonly int CaptureFrame = ParseCaptureFrame(OS.GetEnvironment("SOB_CAPTURE"));

    /// <summary>
    /// <c>SOB_CAPTURE=100,600,1200</c> saves several frames as
    /// <c>capture_&lt;frame&gt;.png</c>, which is how a run is sampled across sections.
    /// </summary>
    public static readonly HashSet<int> CaptureFrames = ParseCaptureFrames(OS.GetEnvironment("SOB_CAPTURE"));

    // Every switch that marks a run as automated. Keeping them in one list is what
    // keeps test runs quiet: any of these mutes the game.
    private static readonly string[] TestFlags =
    {
        "SOB_CAPTURE", "SOB_STRESS", "SOB_CHARTTEST", "SOB_EDITTEST", "SOB_SEEKTEST",
        "SOB_CLICKTEST", "SOB_ANALYZE", "SOB_BOT", "SOB_BOTREPORT", "SOB_BOTLEVEL",
        "SOB_PERF", "SOB_GOD", "SOB_AUTOFIRE", "SOB_FOCUS", "SOB_MOUSE",
        "SOB_SKIPMENU", "SOB_SONG", "SOB_MENUPLAY", "SOB_MENUEDIT",
        "SOB_OPENPAUSE", "SOB_OPENOPTS", "SOB_SETTINGSTEST",
        "SOB_LYRICSTEST", "SOB_LYRICQUERY", "SOB_RESTARTFRAME", "SOB_BOMBFRAME",
        "SOB_MMTEST", "SOB_MMTEST2", "SOB_TESTMOVE", "SOB_WDBG", "SOB_NOMUSIC",
        "SOB_HITBOXES", "SOB_GENTEST", "SOB_GENFORCE", "SOB_EDITPLAYTEST", "SOB_BULLETORDERTEST",
        "SOB_BENCH", "SOB_COVERPREFETCH",
    };

    /// <summary>
    /// True when this process is an automated run, so the master bus should be muted.
    /// Audio is on by default for normal play; <c>SOB_MUTE=1</c> forces silence in any
    /// run and <c>SOB_SOUND=1</c> forces audio back on during a test.
    /// </summary>
    public static readonly bool Mute = OS.GetEnvironment("SOB_SOUND") != "1"
        && (OS.GetEnvironment("SOB_MUTE") == "1" || AnyTestFlagSet());

    /// <summary>True when any automated-test environment flag is set.</summary>
    public static bool Automated => AnyTestFlagSet();

    private static bool AnyTestFlagSet()
    {
        foreach (string flag in TestFlags)
        {
            if (OS.GetEnvironment(flag) != string.Empty)
            {
                return true;
            }
        }

        return false;
    }

    private static HashSet<int> ParseCaptureFrames(string value)
    {
        var frames = new HashSet<int>();

        foreach (string part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, out int frame) && frame > 0)
            {
                frames.Add(frame);
            }
        }

        return frames;
    }

    private static int ParseCaptureFrame(string value) =>
        int.TryParse(value, out int frame) && frame > 0 ? frame : -1;
}
