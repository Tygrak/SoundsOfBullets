using System;
using System.Collections.Generic;
using SoundOfBullets.Core;

namespace SoundOfBullets.Charts;

/// <summary>What a boss-movement cue does when its time is reached.</summary>
public enum BossCueKind
{
    /// <summary>Resume the default sine patrol, anchored where the boss currently is.</summary>
    Patrol,

    /// <summary>Stop and stay at the current position.</summary>
    Stay,

    /// <summary>Move toward (X, Y) at Speed pixels/frame and then stay there.</summary>
    Move,
}

/// <summary>
/// One boss-movement cue on the chart timeline: at <see cref="Time"/> seconds,
/// switch to <see cref="Kind"/>. Move targets are normalised 0..1 playfield
/// coordinates and <see cref="Speed"/> is in pixels per frame (0 = snap).
/// </summary>
public sealed class BossCue
{
    public float Time;
    public BossCueKind Kind = BossCueKind.Move;
    public float X = 0.5f;
    public float Y = 0.1714f;
    public float Speed = BossTrack.DefaultSpeed;

    /// <summary>Pattern block that generated this cue (empty for hand-placed cues).</summary>
    public string Block = string.Empty;

    public BossCue Clone() => (BossCue)MemberwiseClone();
}

/// <summary>
/// Evaluates the conductor boss position for a chart at any time. With no cues the
/// boss does the original sine patrol; cues can switch to patrol, stay in place, or
/// move to a chosen position at a chosen speed. Evaluation is pure, so the game and
/// the chart editor always agree (seeking, restarting and scrubbing included).
/// </summary>
public static class BossTrack
{
    public const float DefaultSpeed = 2.0f;

    private static Cx PatrolAt(double time) => new(
        Constants.ViewportW * 0.5 + 84.0 * Math.Sin(time * 0.55),
        96.0 + 16.0 * Math.Sin(time * 0.9));

    public static Cx DefaultPosition(double time) => PatrolAt(Math.Max(0.0, time));

    public static Cx Evaluate(IReadOnlyList<BossCue> cues, double time)
    {
        time = Math.Max(0.0, time);

        // Mode: 0 = patrol, 1 = stay, 2 = moving toward a target.
        int mode = 0;
        double ax = Constants.ViewportW * 0.5;
        double ay = 96.0;
        double patrolAnchorX = Constants.ViewportW * 0.5;
        double patrolAnchorY = 96.0;
        double patrolRef = 0.0;
        double moveStartX = 0.0;
        double moveStartY = 0.0;
        double moveTargetX = 0.0;
        double moveTargetY = 0.0;
        double moveSpeed = 0.0;
        double moveStartTime = 0.0;
        double cursor = 0.0;

        void Advance(double targetTime)
        {
            if (targetTime <= cursor)
            {
                return;
            }

            if (mode == 0)
            {
                Cx now = PatrolAt(targetTime);
                Cx reference = PatrolAt(patrolRef);
                ax = patrolAnchorX + (now.X - reference.X);
                ay = patrolAnchorY + (now.Y - reference.Y);
            }
            else if (mode == 2)
            {
                double elapsed = Math.Max(0.0, targetTime - moveStartTime);
                double dx = moveTargetX - moveStartX;
                double dy = moveTargetY - moveStartY;
                double distance = Math.Sqrt(dx * dx + dy * dy);

                if (moveSpeed <= 0.0 || distance <= 0.0001 || elapsed * moveSpeed >= distance)
                {
                    ax = moveTargetX;
                    ay = moveTargetY;
                }
                else
                {
                    double fraction = elapsed * moveSpeed / distance;
                    ax = moveStartX + dx * fraction;
                    ay = moveStartY + dy * fraction;
                }
            }

            cursor = targetTime;
        }

        for (int i = 0; i < cues.Count; i++)
        {
            BossCue cue = cues[i];

            if (cue.Time > time + 0.00001)
            {
                break;
            }

            double cueTime = Math.Max(0.0, cue.Time);
            Advance(cueTime);

            switch (cue.Kind)
            {
                case BossCueKind.Patrol:
                    patrolAnchorX = ax;
                    patrolAnchorY = ay;
                    patrolRef = cueTime;
                    mode = 0;
                    break;

                case BossCueKind.Stay:
                    mode = 1;
                    break;

                case BossCueKind.Move:
                {
                    double tx = Math.Clamp(cue.X, 0f, 1f) * Constants.ViewportW;
                    double ty = Math.Clamp(cue.Y, 0f, 1f) * Constants.ViewportH;

                    if (cue.Speed <= 0.001f)
                    {
                        ax = tx;
                        ay = ty;
                        mode = 1;
                    }
                    else
                    {
                        moveStartX = ax;
                        moveStartY = ay;
                        moveTargetX = tx;
                        moveTargetY = ty;
                        moveSpeed = cue.Speed * 60.0;
                        moveStartTime = cueTime;
                        mode = 2;
                    }

                    break;
                }
            }
        }

        Advance(time);
        return new Cx(ax, ay);
    }
}
