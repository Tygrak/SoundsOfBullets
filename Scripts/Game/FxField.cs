using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.Game;

/// <summary>
/// Tiny pooled sprite particle field used for graze sparks, enemy deaths and
/// bomb flashes. Not a gameplay system - purely visual feedback.
/// </summary>
public partial class FxField : Node2D
{
    private sealed class Fx
    {
        public Cx Pos;
        public Cx Velocity;
        public float Age;
        public float Life;
        public float Scale0;
        public float Scale1;
        public float Rotation;
        public float RotationSpeed;
        public Color Tint;
        public bool Graze;
        public Sprite2D View = null!;
    }

    private readonly List<Fx> _fx = new(256);
    private readonly Stack<Fx> _fxPool = new();
    private readonly RandomNumberGenerator _rng = new();
    private Texture2D? _glow;
    private Texture2D? _spark;
    private CanvasItemMaterial? _additive;
    private bool _prewarmed;

    /// <summary>Upper bound on live graze sparks, so a dense chart cannot smear the field.</summary>
    private const int MaxGrazeSparks = 128;

    private int _grazeLive;

    public override void _Ready()
    {
        ZIndex = 30;
        _glow = GD.Load<Texture2D>("res://Assets/Fx/flare.png");
        _spark = GD.Load<Texture2D>("res://Assets/Fx/spark.png") ?? _glow;
        _additive = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add };
        _rng.Randomize();
    }

    /// <summary>
    /// Pre-creates the pooled graze particles and sprite views behind the opaque
    /// loading overlay, so the first grazes of a chart do not construct nodes.
    /// </summary>
    public void Prewarm()
    {
        if (_prewarmed)
        {
            return;
        }

        _prewarmed = true;
        int count = MaxGrazeSparks + 32;

        for (int i = 0; i < count; i++)
        {
            Fx fx = new() { View = CreateView() };
            fx.View.Visible = false;
            _fxPool.Push(fx);
        }
    }

    private void SpawnSprite(Cx pos, Cx vel, float life, float scale0, float scale1, Color tint,
        float rotationSpeed = 0f, bool graze = false, Texture2D? texture = null, float startRotation = 0f)
    {
        Fx f;

        if (_fxPool.Count > 0)
        {
            f = _fxPool.Pop();
        }
        else
        {
            f = new Fx { View = CreateView() };
        }

        Sprite2D view = f.View;
        view.Texture = texture ?? _glow;
        view.Material = _additive;
        view.Modulate = tint;
        view.Visible = true;
        view.Rotation = startRotation;
        view.Position = pos;

        f.Pos = pos;
        f.Velocity = vel;
        f.Age = 0f;
        f.Life = life;
        f.Scale0 = scale0;
        f.Scale1 = scale1;
        f.Rotation = startRotation;
        f.RotationSpeed = rotationSpeed;
        f.Tint = tint;
        f.Graze = graze;
        _fx.Add(f);
    }

    private Sprite2D CreateView()
    {
        var view = new Sprite2D { Centered = true, Material = _additive };
        AddChild(view);
        return view;
    }

    /// <summary>
    /// A few small flecks thrown from the grazed bullet's position, roughly along the
    /// direction from the player to that bullet. Very short-lived, so they read as a
    /// flick rather than a cloud or a trail.
    /// </summary>
    public void Graze(Cx pos, Color tint, Cx playerPos)
    {
        int slots = MaxGrazeSparks - _grazeLive;
        int count = Math.Min(3, slots);

        if (count <= 0)
        {
            return;
        }

        Cx fromPlayer = pos - playerPos;
        double baseAngle = fromPlayer.Abs > 0.0001
            ? fromPlayer.Arg
            : _rng.RandfRange(0f, Mathf.Tau);

        Color spark = tint.Lerp(Colors.White, 0.5f);
        spark.A = 1f;

        for (int i = 0; i < count; i++)
        {
            // Keep the flecks roughly on the bullet's side of the player, not a
            // full-circle burst.
            double angle = baseAngle + _rng.RandfRange(-0.45f, 0.45f);
            double speed = _rng.RandfRange(4.5f, 6.5f);
            float life = _rng.RandfRange(10f, 14f);
            float scale0 = _rng.RandfRange(0.16f, 0.22f);
            float scale1 = _rng.RandfRange(0.34f, 0.46f);

            SpawnSprite(pos, Cx.FromPolar(speed, angle), life, scale0, scale1, spark,
                rotationSpeed: _rng.RandfRange(-0.18f, 0.18f), graze: true, texture: _spark,
                startRotation: _rng.RandfRange(0f, Mathf.Tau));

            _grazeLive++;
        }
    }

    /// <summary>Radial burst for enemy deaths and bombs.</summary>
    public void Burst(Cx pos, Color tint, int count, float speed = 3.5f)
    {
        for (int i = 0; i < count; i++)
        {
            double angle = Mathf.Tau * i / count + _rng.RandfRange(-0.2f, 0.2f);
            SpawnSprite(pos, Cx.FromPolar(speed * _rng.RandfRange(0.5f, 1.4f), angle), 24f, 0.4f, 1.5f, tint);
        }
    }

    public void Update(double dt)
    {
        for (int i = _fx.Count - 1; i >= 0; i--)
        {
            Fx f = _fx[i];
            // Lifetimes, velocity and damping are authored in legacy 60 Hz frames
            // while dt is in seconds; scale all of them by the elapsed frame time.
            float frameDelta = (float)(dt * 60.0);
            f.Age += frameDelta;

            if (f.Age >= f.Life)
            {
                if (f.Graze)
                {
                    _grazeLive--;
                }

                f.View.Visible = false;
                _fxPool.Push(f);
                int last = _fx.Count - 1;
                _fx[i] = _fx[last];
                _fx.RemoveAt(last);
                continue;
            }

            float t = f.Age / f.Life;
            f.Pos += f.Velocity * frameDelta;
            f.Velocity *= (float)Math.Pow(0.92, frameDelta);
            f.Rotation += f.RotationSpeed * frameDelta;

            float scale = Mathf.Lerp(f.Scale0, f.Scale1, t);
            f.View.Position = f.Pos;
            f.View.Rotation = f.Rotation;
            f.View.Scale = new Vector2(scale, scale);
            f.View.Modulate = new Color(f.Tint.R, f.Tint.G, f.Tint.B, f.Tint.A * (1f - t));
        }
    }

    public void Clear()
    {
        foreach (Fx f in _fx)
        {
            f.View.Visible = false;
            _fxPool.Push(f);
        }

        _fx.Clear();
        _grazeLive = 0;
    }
}
