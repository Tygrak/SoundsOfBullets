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
    private readonly Stack<Sprite2D> _pool = new();
    private readonly RandomNumberGenerator _rng = new();
    private Texture2D? _glow;
    private Texture2D? _spark;
    private CanvasItemMaterial? _additive;

    /// <summary>Upper bound on live graze sparks, so a dense chart cannot smear the field.</summary>
    private const int MaxGrazeSparks = 64;

    private int _grazeLive;

    public override void _Ready()
    {
        ZIndex = 30;
        _glow = GD.Load<Texture2D>("res://Assets/Fx/flare.png");
        _spark = GD.Load<Texture2D>("res://Assets/Fx/spark.png") ?? _glow;
        _additive = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add };
        _rng.Randomize();
    }

    private void SpawnSprite(Cx pos, Cx vel, float life, float scale0, float scale1, Color tint,
        float rotationSpeed = 0f, bool graze = false, Texture2D? texture = null, float startRotation = 0f)
    {
        Sprite2D view = _pool.Count > 0 ? _pool.Pop() : CreateView();

        view.Texture = texture ?? _glow;
        view.Material = _additive;
        view.Modulate = tint;
        view.Visible = true;
        view.Rotation = startRotation;
        view.Position = pos;

        _fx.Add(new Fx
        {
            Pos = pos,
            Velocity = vel,
            Age = 0f,
            Life = life,
            Scale0 = scale0,
            Scale1 = scale1,
            Rotation = startRotation,
            RotationSpeed = rotationSpeed,
            Tint = tint,
            Graze = graze,
            View = view,
        });
    }

    private Sprite2D CreateView()
    {
        var view = new Sprite2D { Centered = true, Material = _additive };
        AddChild(view);
        return view;
    }

    /// <summary>
    /// Tiny glint shown when the player grazes a bullet: short-lived and thrown
    /// outward, so it reads as a spark rather than a cloud that follows the player.
    /// </summary>
    public void Graze(Cx pos, Color tint)
    {
        if (_grazeLive >= MaxGrazeSparks)
        {
            return;
        }

        double angle = _rng.RandfRange(0f, Mathf.Tau);

        Color spark = tint.Lerp(Colors.White, 0.55f);
        spark.A = 1f;

        SpawnSprite(pos, Cx.FromPolar(4.2, angle), 30f, 0.20f, 0.55f, spark,
            rotationSpeed: _rng.RandfRange(-0.05f, 0.05f), graze: true, texture: _spark,
            startRotation: _rng.RandfRange(0f, Mathf.Tau));

        _grazeLive++;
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
            f.Age += (float)dt;

            if (f.Age >= f.Life)
            {
                if (f.Graze)
                {
                    _grazeLive--;
                }

                f.View.Visible = false;
                _pool.Push(f.View);
                _fx.RemoveAt(i);
                continue;
            }

            float t = f.Age / f.Life;
            f.Pos += f.Velocity;
            f.Velocity *= 0.92;
            f.Rotation += f.RotationSpeed;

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
            _pool.Push(f.View);
        }

        _fx.Clear();
        _grazeLive = 0;
    }
}
