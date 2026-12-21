using System;
using System.Collections.Generic;

namespace SoundOfBullets.Charts;

public enum BulletMotionKind
{
    /// <summary>Move straight at the base speed for a duration.</summary>
    Move,
    /// <summary>Move at baseSpeed * Value for a duration (Value can be 0.1, 2, ...).</summary>
    Speed,
    /// <summary>Stand still for a fixed duration.</summary>
    Stop,
    /// <summary>Stand still until the bullet's group is released.</summary>
    Hold,
    /// <summary>Rotate direction by Value degrees; over Duration seconds if &gt; 0, otherwise instantly.</summary>
    Turn,
}

/// <summary>One timed piece of a bullet motion script.</summary>
public sealed class BulletMotionSegment
{
    public BulletMotionKind Kind;
    public double Duration = -1.0; // seconds; negative = forever
    public double Value;           // speed factor or turn degrees
    public double Factor = 1.0;    // movement speed factor during a Turn/Curve

    public BulletMotionSegment Clone() => (BulletMotionSegment)MemberwiseClone();
}

/// <summary>
/// A compiled per-bullet motion timeline. Built by the pattern language's
/// <c>motion(...)</c> helper and stored on notes created by <c>shot</c>.
/// </summary>
public sealed class BulletMotion
{
    public readonly List<BulletMotionSegment> Segments = new();
}

/// <summary>Runtime state for one bullet executing a <see cref="BulletMotion"/>.</summary>
public sealed class BulletMotionState
{
    public required BulletMotion Program;
    public int Index;
    public double Elapsed;
    public double Direction;      // screen-space radians
    public double BaseSpeed;      // legacy 60 Hz px/frame
    public double SpeedFactor = 1.0;
    public bool Holding;
    public double HoldStartClock;
    public string GroupKey = string.Empty;
}

/// <summary>
/// Advances a bullet's <see cref="BulletMotionState"/> through its timeline. Pure
/// logic (no rendering), also used by the pattern regression test.
/// </summary>
public static class BulletMotionRunner
{
    public static void Advance(BulletMotionState state, double dtSeconds, double clockNow,
        Func<string, double, bool> isGroupReleasedAfter)
    {
        double remaining = Math.Max(0.0, dtSeconds);
        int guard = 0;

        while (guard++ < 32)
        {
            if (state.Index >= state.Program.Segments.Count)
            {
                state.SpeedFactor = 1.0;
                break;
            }

            BulletMotionSegment seg = state.Program.Segments[state.Index];

            if (seg.Kind == BulletMotionKind.Hold)
            {
                state.SpeedFactor = 0.0;

                if (!state.Holding)
                {
                    state.Holding = true;
                    state.HoldStartClock = clockNow;
                }

                if (state.GroupKey.Length > 0 && isGroupReleasedAfter(state.GroupKey, state.HoldStartClock))
                {
                    state.Holding = false;
                    state.Index++;
                    state.Elapsed = 0.0;
                    continue;
                }

                break;
            }

            state.Holding = false;

            if (seg.Kind == BulletMotionKind.Move || seg.Kind == BulletMotionKind.Speed
                || seg.Kind == BulletMotionKind.Stop)
            {
                state.SpeedFactor = seg.Kind switch
                {
                    BulletMotionKind.Move => 1.0,
                    BulletMotionKind.Stop => 0.0,
                    _ => seg.Value,
                };

                if (seg.Duration < 0.0)
                {
                    break;
                }

                double step = Math.Min(remaining, Math.Max(0.0, seg.Duration - state.Elapsed));
                state.Elapsed += step;
                remaining -= step;

                if (state.Elapsed >= seg.Duration - 1e-9)
                {
                    state.Index++;
                    state.Elapsed = 0.0;
                    state.SpeedFactor = 1.0;

                    if (remaining <= 1e-9)
                    {
                        break;
                    }

                    continue;
                }

                break;
            }

            // Instant turn (Duration <= 0) or a curve turning Value degrees over Duration.
            if (seg.Duration <= 1e-9)
            {
                state.Direction += seg.Value * Math.PI / 180.0;
                state.Index++;
                state.Elapsed = 0.0;
                continue;
            }

            state.SpeedFactor = seg.Factor;
            double turnStep = Math.Min(remaining, Math.Max(0.0, seg.Duration - state.Elapsed));

            if (turnStep > 0.0)
            {
                double fraction = turnStep / seg.Duration;
                state.Direction += seg.Value * Math.PI / 180.0 * fraction;
                state.Elapsed += turnStep;
                remaining -= turnStep;
            }

            if (state.Elapsed >= seg.Duration - 1e-9)
            {
                state.Index++;
                state.Elapsed = 0.0;
                state.SpeedFactor = 1.0;

                if (remaining <= 1e-9)
                {
                    break;
                }

                continue;
            }

            break;
        }
    }
}

/// <summary>
/// A release event for a bullet group: all holding bullets in that group that
/// entered their hold before this event resume on the next movement segment.
/// </summary>
public sealed class ChartRelease
{
    public float Time;
    public string Group = string.Empty;
    public string Block = string.Empty;

    public ChartRelease Clone() => (ChartRelease)MemberwiseClone();
}
