using System;
using Godot;
using SoundOfBullets.Charts;

namespace SoundOfBullets.Game;

/// <summary>
/// Animated playfield background: a gradient based on the selected background
/// colour plus drifting particles. Options supply the base colour/visibility and
/// chart background cues can override them over time with fades. Particles can be
/// classic stars or slow, larger snowflakes.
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
        public float Phase;
    }

    private const int MaxParticles = 512;
    private const float Width = 480f;
    private const float Height = 560f;
    private static readonly Color DefaultBackgroundColor = new(0.055f, 0.050f, 0.115f, 1f);
    private static readonly Color DefaultParticleColor = new(0.9f, 0.95f, 1f, 1f);
    private readonly Star[] _stars = new Star[MaxParticles];
    private float _time;
    private BackgroundLook _look = BackgroundLook.Default(DefaultBackgroundColor, true, DefaultParticleColor);

    /// <summary>Current resolved background colour (for diagnostics/tests).</summary>
    public Color BackgroundColor => _look.Color;

    /// <summary>Current particle opacity 0..1 (for diagnostics/tests).</summary>
    public float ParticleOpacity => _look.Particles;

    /// <summary>Whether the active particle style is snow (for diagnostics/tests).</summary>
    public bool IsSnow => _look.Snow;

    public override void _Ready()
    {
        ZIndex = -20;
        var rng = new RandomNumberGenerator { Seed = 12345 };

        for (int i = 0; i < MaxParticles; i++)
        {
            _stars[i] = new Star
            {
                X = rng.RandfRange(0f, Width),
                Y = rng.RandfRange(0f, Height),
                Speed = rng.RandfRange(0.25f, 1.4f),
                Size = rng.RandfRange(0.6f, 1.8f),
                Alpha = rng.RandfRange(0.25f, 0.85f),
                Hue = rng.Randf(),
                Phase = rng.RandfRange(0f, Mathf.Tau),
            };
        }
    }

    /// <summary>
    /// Resolves the chart's background cues at <paramref name="time"/> against the
    /// player's baseline options and stores the result for the next draw.
    /// </summary>
    public void ApplyBackground(Chart? chart, float time, bool particlesEnabled)
    {
        _look = BackgroundTrack.Evaluate(chart, time, DefaultBackgroundColor, particlesEnabled,
            DefaultParticleColor);
    }

    public override void _PhysicsProcess(double delta)
    {
        _time += (float)delta;

        float speedScale = Mathf.Max(0f, _look.Speed);
        bool snow = _look.Snow;

        for (int i = 0; i < _stars.Length; i++)
        {
            ref Star s = ref _stars[i];

            // Snow uses a narrower, higher minimum fall speed band so no flake
            // appears to hang in place while the others drift down.
            float baseSpeed = snow
                ? 0.55f + (s.Speed - 0.25f) / 1.15f * 0.6f
                : s.Speed;
            s.Y += baseSpeed * speedScale;

            if (s.Y > Height + 2f)
            {
                s.Y = -4f;
                s.X = (float)GD.RandRange(0.0, Width);
            }
        }

        QueueRedraw();
    }

    public override void _Draw()
    {
        Color top = _look.Color;
        Color bottom = new(top.R * 0.22f, top.G * 0.20f, top.B * 0.26f);

        // Vertical gradient, 14px bands.
        for (int y = 0; y < Height; y += 14)
        {
            float t = y / Height;
            Color c = top.Lerp(bottom, t);
            DrawRect(new Rect2(0, y, Width, 14), c);
        }

        // Soft nebula blobs scale with the brightness of the chosen colour so a
        // pure black background stays completely black.
        float brightness = Mathf.Clamp((top.R + top.G + top.B) / 0.22f, 0f, 1.25f);

        if (brightness > 0.01f)
        {
            DrawGlow(new Vector2(120 + Mathf.Sin(_time * 0.2f) * 12f, 150), 150f,
                new Color(0.20f, 0.10f, 0.35f, 0.10f * brightness));
            DrawGlow(new Vector2(360, 400 + Mathf.Cos(_time * 0.15f) * 18f), 130f,
                new Color(0.05f, 0.22f, 0.35f, 0.09f * brightness));
        }

        float particleAlpha = Mathf.Clamp(_look.Particles, 0f, 1f);

        if (particleAlpha <= 0.005f)
        {
            return;
        }

        int count = Mathf.Clamp(Mathf.RoundToInt(_look.Count), 0, MaxParticles);

        if (count <= 0)
        {
            return;
        }

        if (_look.Snow)
        {
            DrawSnow(particleAlpha, count);
        }
        else
        {
            DrawStars(particleAlpha, count);
        }
    }

    private void DrawStars(float opacity, int count)
    {
        float scale = _look.Scale;
        Color particleColor = _look.ParticleColor;

        for (int i = 0; i < count; i++)
        {
            Star s = _stars[i];
            Color c = new(particleColor.R, particleColor.G, particleColor.B, s.Alpha * opacity);
            float size = Mathf.Max(0.25f, s.Size * scale);
            DrawCircle(new Vector2(s.X, s.Y), size, c);
        }
    }

    private void DrawSnow(float opacity, int count)
    {
        float scale = _look.Scale;
        Color particleColor = _look.ParticleColor;

        for (int i = 0; i < count; i++)
        {
            Star s = _stars[i];
            float r = Mathf.Max(0.5f, s.Size * scale);
            float sway = Mathf.Sin(_time * 0.55f + s.Phase) * (3.5f + s.Size * 2.1f);
            Color flake = new(particleColor.R, particleColor.G, particleColor.B,
                Mathf.Clamp(s.Alpha * opacity, 0f, 1f));
            DrawCircle(new Vector2(s.X + sway, s.Y), r, flake);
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
