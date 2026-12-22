using System;
using System.Collections.Generic;
using SoundOfBullets.Core;

namespace SoundOfBullets.Charts;

/// <summary>What a boss-movement cue does when its time is reached.</summary>
public enum BossCueKind
{
    /// <summary>Smoothly move onto the configured/default sine patrol, then follow it.</summary>
    Patrol,

    /// <summary>Stop and stay at the current position.</summary>
    Stay,

    /// <summary>Move toward (X, Y) at Speed pixels/frame and then stay there.</summary>
    Move,
}

/// <summary>
/// One boss-movement cue on the chart timeline: at <see cref="Time"/> seconds,
/// switch to <see cref="Kind"/>. For Move, <see cref="X"/> and <see cref="Y"/> are
/// the target normalised 0..1 playfield coordinates. For Patrol they are the
/// patrol centre, with amplitude/frequency controls and <see cref="Speed"/> as the
/// approach speed in pixels per frame (0 = snap).
/// </summary>
public sealed class BossCue
{
    public float Time;
    public BossCueKind Kind = BossCueKind.Move;
    public float X = BossTrack.DefaultCenterX;
    public float Y = BossTrack.DefaultCenterY;
    public float Speed = BossTrack.DefaultSpeed;

    /// <summary>Patrol horizontal amplitude in playfield pixels.</summary>
    public float PatrolAmpX = BossTrack.DefaultAmpX;

    /// <summary>Patrol vertical amplitude in playfield pixels.</summary>
    public float PatrolAmpY = BossTrack.DefaultAmpY;

    /// <summary>Patrol horizontal angular frequency in radians/second.</summary>
    public float PatrolFreqX = BossTrack.DefaultFreqX;

    /// <summary>Patrol vertical angular frequency in radians/second.</summary>
    public float PatrolFreqY = BossTrack.DefaultFreqY;

    /// <summary>Pattern block that generated this cue (empty for hand-placed cues).</summary>
    public string Block = string.Empty;

    public BossCue Clone() => (BossCue)MemberwiseClone();
}

/// <summary>
/// Evaluates the conductor boss position for a chart at any time. With no cues the
/// boss does the original sine patrol; cues can smoothly join a (default or
/// configured) patrol, stay in place, or move to a chosen position at a chosen
/// speed. Evaluation is pure, so the game and the chart editor always agree
/// (seeking, restarting and scrubbing included).
/// </summary>
public static class BossTrack
{
    public const float DefaultSpeed = 2.0f;

    public const float DefaultCenterX = 0.5f;
    public const float DefaultCenterY = 96f / 560f;
    public const float DefaultAmpX = 84f;
    public const float DefaultAmpY = 16f;
    public const float DefaultFreqX = 0.55f;
    public const float DefaultFreqY = 0.9f;

    private static Cx PatrolAt(double time, double centerX, double centerY,
        double ampX, double ampY, double freqX, double freqY) => new(
        centerX + ampX * Math.Sin(freqX * time),
        centerY + ampY * Math.Sin(freqY * time));

    public static Cx DefaultPosition(double time)
    {
        time = Math.Max(0.0, time);
        return PatrolAt(time,
            Constants.ViewportW * DefaultCenterX,
            Constants.ViewportH * DefaultCenterY,
            DefaultAmpX, DefaultAmpY, DefaultFreqX, DefaultFreqY);
    }

    public static Cx Evaluate(IReadOnlyList<BossCue> cues, double time)
    {
        time = Math.Max(0.0, time);

        // Mode: 0 = on patrol path, 1 = stay, 2 = moving toward a fixed target,
        // 3 = smoothly blending from a previous position onto a patrol path.
        int mode = 0;
        double ax = Constants.ViewportW * DefaultCenterX;
        double ay = Constants.ViewportH * DefaultCenterY;

        double patrolCenterX = Constants.ViewportW * DefaultCenterX;
        double patrolCenterY = Constants.ViewportH * DefaultCenterY;
        double patrolAmpX = DefaultAmpX;
        double patrolAmpY = DefaultAmpY;
        double patrolFreqX = DefaultFreqX;
        double patrolFreqY = DefaultFreqY;

        double moveStartX = 0.0;
        double moveStartY = 0.0;
        double moveTargetX = 0.0;
        double moveTargetY = 0.0;
        double moveSpeed = 0.0;
        double moveStartTime = 0.0;

        double blendStartX = 0.0;
        double blendStartY = 0.0;
        double blendStartTime = 0.0;
        double blendDuration = 0.0;

        double cursor = 0.0;

        Cx PatrolPoint(double t) => PatrolAt(t, patrolCenterX, patrolCenterY,
            patrolAmpX, patrolAmpY, patrolFreqX, patrolFreqY);

        void Advance(double targetTime)
        {
            if (targetTime <= cursor)
            {
                return;
            }

            if (mode == 0)
            {
                Cx p = PatrolPoint(targetTime);
                ax = p.X;
                ay = p.Y;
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
                    mode = 1;
                }
                else
                {
                    double fraction = elapsed * moveSpeed / distance;
                    ax = moveStartX + dx * fraction;
                    ay = moveStartY + dy * fraction;
                }
            }
            else if (mode == 3)
            {
                Cx target = PatrolPoint(targetTime);
                double elapsed = Math.Max(0.0, targetTime - blendStartTime);

                if (blendDuration <= 0.0001 || elapsed >= blendDuration)
                {
                    ax = target.X;
                    ay = target.Y;
                    mode = 0;
                }
                else
                {
                    double u = elapsed / blendDuration;
                    double smooth = u * u * (3.0 - 2.0 * u);
                    ax = blendStartX + (target.X - blendStartX) * smooth;
                    ay = blendStartY + (target.Y - blendStartY) * smooth;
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
                {
                    patrolCenterX = Math.Clamp(cue.X, 0f, 1f) * Constants.ViewportW;
                    patrolCenterY = Math.Clamp(cue.Y, 0f, 1f) * Constants.ViewportH;
                    patrolAmpX = Math.Max(0f, cue.PatrolAmpX);
                    patrolAmpY = Math.Max(0f, cue.PatrolAmpY);
                    patrolFreqX = Math.Max(0f, cue.PatrolFreqX);
                    patrolFreqY = Math.Max(0f, cue.PatrolFreqY);

                    Cx targetNow = PatrolPoint(cueTime);
                    double dx = targetNow.X - ax;
                    double dy = targetNow.Y - ay;
                    double distance = Math.Sqrt(dx * dx + dy * dy);

                    if (cue.Speed <= 0.001f || distance <= 0.0001)
                    {
                        ax = targetNow.X;
                        ay = targetNow.Y;
                        mode = 0;
                    }
                    else
                    {
                        blendStartX = ax;
                        blendStartY = ay;
                        blendStartTime = cueTime;
                        blendDuration = distance / (cue.Speed * 60.0);
                        mode = 3;
                    }

                    break;
                }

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
