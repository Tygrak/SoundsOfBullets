using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.Game;

/// <summary>
/// A laser: a beam rather than a projectile. Touhou-style lasers have three phases
/// — a thin warning line, a short "grow", then the damaging beam — and a sweeping
/// or curvy one bends over time.
/// </summary>
public sealed class Laser
{
    public Cx Origin;
    public double Angle;
    public double InitialAngle;
    public double AngleSpeed;

    /// <summary>How far the beam may rotate from its spawn angle (fairness cap).</summary>
    public double MaxSweep = 0.85;
    public double Length = 900.0;

    /// <summary>Half-width of the damaging beam, in playfield pixels.</summary>
    public double Width = 9.0;

    /// <summary>Curvature of the beam, radians per 100 pixels (0 = straight).</summary>
    public double Curve;

    public int Segments = 12;

    public int BirthFrame;
    public int WarningFrames = 42;
    public int FadeInFrames = 8;
    public int ActiveFrames = 60;
    public int FadeOutFrames = 12;

    public Color Colour = Palette.Pink;

    public bool Alive = true;

    /// <summary>Only grazes once per laser, like a bullet that can only be grazed so often.</summary>
    public bool Grazed;

    public int Age(int frame) => frame - BirthFrame;

    public bool IsDangerous(int frame)
    {
        int age = Age(frame);
        return age >= WarningFrames && age < WarningFrames + ActiveFrames;
    }

    public bool IsFinished(int frame) =>
        Age(frame) >= WarningFrames + ActiveFrames + FadeOutFrames;

    /// <summary>Current beam width: swells in, holds, then thins out.</summary>
    public double CurrentWidth(int frame)
    {
        int age = Age(frame);

        if (age < WarningFrames)
        {
            return 1.0;
        }

        int active = age - WarningFrames;

        if (active < FadeInFrames)
        {
            return 2.0 + (Width - 2.0) * (active / (double)FadeInFrames);
        }

        if (active >= ActiveFrames)
        {
            double t = Math.Clamp((active - ActiveFrames) / (double)FadeOutFrames, 0.0, 1.0);
            return Width * (1.0 - t);
        }

        return Width;
    }

    /// <summary>
    /// Samples the beam as a polyline. A curvy laser bends by <see cref="Curve"/>
    /// per sample, which is how arcs and spirals are drawn.
    /// </summary>
    public void Sample(int frame, List<Cx> points)
    {
        points.Clear();

        double angle = Angle;
        Cx position = Origin;
        double step = Length / Math.Max(1, Segments);
        double width = CurrentWidth(frame);

        points.Add(position);

        for (int i = 1; i <= Segments; i++)
        {
            if (Curve != 0.0)
            {
                angle += Curve * (step / 100.0);
            }

            position += Cx.FromPolar(step, angle);
            points.Add(position);

            if (width <= 0.5)
            {
                break;
            }
        }
    }
}

/// <summary>
/// Owns and draws every laser, and runs the player collision against them.
/// Lasers are separate from <see cref="BulletField"/> because they are beams, not
/// moving projectiles: one draw call per beam and a swept distance test.
/// </summary>
public partial class LaserField : Node2D
{
    private readonly List<Laser> _lasers = new(32);
    private readonly List<Cx> _points = new(24);

    private static readonly Color Core = new(1f, 1f, 1f, 0.95f);

    public override void _Ready()
    {
        // Behind the bullets, in front of the starfield.
        ZIndex = 3;
    }

    public int ActiveCount => _lasers.Count;

    public Laser Spawn(
        Cx origin,
        double angle,
        Color colour,
        double width = 9.0,
        double length = 900.0,
        double curve = 0.0,
        double angleSpeed = 0.0,
        int warningFrames = 42,
        int activeFrames = 60,
        int segments = 12,
        int birthFrame = 0)
    {
        var laser = new Laser
        {
            Origin = origin,
            Angle = angle,
            InitialAngle = angle,
            Colour = colour,
            Width = width,
            Length = length,
            Curve = curve,
            AngleSpeed = angleSpeed,
            WarningFrames = warningFrames,
            ActiveFrames = activeFrames,
            Segments = Math.Clamp(segments, 2, 32),
            BirthFrame = birthFrame,
        };

        _lasers.Add(laser);
        return laser;
    }

    public void Clear()
    {
        _lasers.Clear();
        QueueRedraw();
    }

    /// <summary>Advances every beam, resolves hits and drops finished ones.</summary>
    public void Update(PlayerController player, int frame, Action<double, Cx, Color> onGraze,
        bool collidePlayer = true)
    {
        _frame = frame;
        bool hadLasers = _lasers.Count > 0;

        bool canHit = collidePlayer && player.IsAlive && player.IsVulnerable;
        Cx playerPos = player.Pos;
        Cx playerPrev = player.Pos - player.Velocity;

        for (int i = _lasers.Count - 1; i >= 0; i--)
        {
            Laser laser = _lasers[i];

            if (laser.IsFinished(frame))
            {
                _lasers.RemoveAt(i);
                continue;
            }

            // AngleSpeed is radians per second; one physics tick is 1/TicksPerSecond.
            laser.Angle = Math.Clamp(laser.Angle + laser.AngleSpeed / Sim.TicksPerSecond,
                laser.InitialAngle - laser.MaxSweep,
                laser.InitialAngle + laser.MaxSweep);

            if (!canHit)
            {
                continue;
            }

            laser.Sample(frame, _points);

            if (_points.Count < 2)
            {
                continue;
            }

            double half = Math.Max(0.5, laser.CurrentWidth(frame) * 0.5);
            double grazeHalf = half + 10.0;

            // Distance from where the player is (and was) to the beam. The player
            // moves only a few pixels per frame, so testing both ends is enough and
            // much cheaper than a full segment-segment distance.
            double distance = Math.Min(
                DistanceToPolyline(playerPos, _points),
                DistanceToPolyline(playerPrev, _points));

            if (laser.IsDangerous(frame) && distance <= half)
            {
                player.Hit();
                continue;
            }

            if (laser.IsDangerous(frame) && !laser.Grazed && distance <= grazeHalf)
            {
                laser.Grazed = true;
                onGraze(20.0, playerPos, laser.Colour);
            }
        }

        if (hadLasers)
        {
            QueueRedraw();
        }
    }

    /// <summary>Shortest distance from a point to a sampled polyline.</summary>
    private static double DistanceToPolyline(Cx point, List<Cx> points)
    {
        double best = double.MaxValue;

        for (int i = 0; i + 1 < points.Count; i++)
        {
            double d = Geometry.ClosestPointDistanceSquared(points[i], points[i + 1], point);

            if (d < best)
            {
                best = d;
            }
        }

        return Math.Sqrt(best);
    }

    public override void _Draw()
    {
        foreach (Laser laser in _lasers)
        {
            int frame = _frame;
            laser.Sample(frame, _points);

            if (_points.Count < 2)
            {
                continue;
            }

            double width = laser.CurrentWidth(frame);
            bool warning = laser.Age(frame) < laser.WarningFrames;

            Color body = warning
                ? new Color(laser.Colour.R, laser.Colour.G, laser.Colour.B, 0.35f)
                : laser.Colour;

            for (int i = 0; i + 1 < _points.Count; i++)
            {
                Vector2 a = _points[i];
                Vector2 b = _points[i + 1];

                if (warning)
                {
                    DrawLine(a, b, new Color(body.R, body.G, body.B, 0.45f), 1.5f, true);
                    continue;
                }

                // Three passes: soft outer glow, the body, and a bright core.
                DrawLine(a, b, new Color(body.R, body.G, body.B, 0.22f), (float)width * 2.6f, true);
                DrawLine(a, b, new Color(body.R, body.G, body.B, 0.85f), (float)width, true);
                DrawLine(a, b, new Color(Core.R, Core.G, Core.B, 0.9f), (float)Math.Max(1.0, width * 0.4), true);
            }
        }
    }

    /// <summary>The draw pass gets no frame number, so the last tick's is kept.</summary>
    private int _frame;

    public void SetFrame(int frame) => _frame = frame;
}
