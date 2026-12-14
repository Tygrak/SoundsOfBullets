using System;
using Godot;

namespace SoundOfBullets.Game;

/// <summary>
/// Cheap parallax-ish starfield background inside the playfield. Fills the
/// playfield with a vertical gradient and drifting stars so the ported movement
/// is easy to read.
/// </summary>
public partial class Starfield : Node2D
{
    private struct Star
    {
        public float X;
        public float Y;
        public float Speed;
        public float Size;
        public float Alpha;
        public float Hue;
    }

    private const int StarCount = 130;
    private readonly Star[] _stars = new Star[StarCount];
    private float _time;

    public override void _Ready()
    {
        ZIndex = -20;
        var rng = new RandomNumberGenerator { Seed = 12345 };

        for (int i = 0; i < StarCount; i++)
        {
            _stars[i] = new Star
            {
                X = rng.RandfRange(0f, 480f),
                Y = rng.RandfRange(0f, 560f),
                Speed = rng.RandfRange(0.25f, 1.4f),
                Size = rng.RandfRange(0.6f, 1.8f),
                Alpha = rng.RandfRange(0.25f, 0.85f),
                Hue = rng.Randf(),
            };
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        _time += (float)delta;

        for (int i = 0; i < _stars.Length; i++)
        {
            ref Star s = ref _stars[i];
            s.Y += s.Speed;

            if (s.Y > 560f)
            {
                s.Y = -2f;
                s.X = (float)GD.RandRange(0.0, 480.0);
            }
        }

        QueueRedraw();
    }

    public override void _Draw()
    {
        // Vertical gradient, 14px bands.
        for (int y = 0; y < 560; y += 14)
        {
            float t = y / 560f;
            var c = new Color(
                Mathf.Lerp(0.055f, 0.012f, t),
                Mathf.Lerp(0.050f, 0.010f, t),
                Mathf.Lerp(0.115f, 0.030f, t));
            DrawRect(new Rect2(0, y, 480, 14), c);
        }

        // Soft nebula blobs.
        DrawGlow(new Vector2(120 + Mathf.Sin(_time * 0.2f) * 12f, 150), 150f, new Color(0.20f, 0.10f, 0.35f, 0.10f));
        DrawGlow(new Vector2(360, 400 + Mathf.Cos(_time * 0.15f) * 18f), 130f, new Color(0.05f, 0.22f, 0.35f, 0.09f));

        foreach (Star s in _stars)
        {
            Color c = Color.FromHsv(s.Hue * 0.25f + 0.5f, 0.25f, 1f, s.Alpha);
            DrawCircle(new Vector2(s.X, s.Y), s.Size, c);
        }
    }

    /// <summary>Draws a soft blob by stacking translucent circles, so the edge fades out.</summary>
    private void DrawGlow(Vector2 center, float radius, Color color)
    {
        const int steps = 12;
        Color step = new(color.R, color.G, color.B, color.A / steps);

        for (int i = steps; i >= 1; i--)
        {
            DrawCircle(center, radius * i / steps, step);
        }
    }
}
