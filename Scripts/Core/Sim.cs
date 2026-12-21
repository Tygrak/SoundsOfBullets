namespace SoundOfBullets.Core;

/// <summary>
/// Simulation clock constants. The engine runs physics at 120 Hz (two ticks per
/// legacy 60 Hz "Taisei frame"), while speeds, durations and pattern/chart values
/// stay authored in the familiar 60 Hz frame units. Movement converts its rates
/// to the real tick length with <see cref="TickScale"/>, and legacy frame counters
/// advance every <see cref="TicksPerLegacyFrame"/> physics ticks.
/// </summary>
public static class Sim
{
    /// <summary>Physics ticks per second configured in project.godot.</summary>
    public const int TicksPerSecond = 120;

    /// <summary>One physics tick as a fraction of a legacy 60 Hz frame (0.5).</summary>
    public const double TickScale = 60.0 / TicksPerSecond;

    /// <summary>Physics ticks per legacy 60 Hz frame (2).</summary>
    public const int TicksPerLegacyFrame = TicksPerSecond / 60;

    /// <summary>Converts a duration in legacy 60 Hz frames to physics ticks.</summary>
    public static int ToTicks(int legacyFrames) => legacyFrames * TicksPerLegacyFrame;

    /// <summary>Converts a duration in legacy 60 Hz frames to physics ticks.</summary>
    public static double ToTicks(double legacyFrames) => legacyFrames * TicksPerLegacyFrame;

    /// <summary>Converts physics ticks to legacy 60 Hz frames.</summary>
    public static double ToLegacyFrames(double ticks) => ticks * TickScale;
}
