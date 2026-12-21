using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.Game;

/// <summary>
/// Debug overlay that draws every enemy bullet's actual collision ellipse and
/// the player's collision point. Toggle with H or the "Show hitboxes" checkbox
/// in the Pattern Test Room; <c>SOB_HITBOXES=1</c> starts it enabled.
/// </summary>
public partial class HitboxOverlay : Node2D
{
    public static bool Enabled { get; private set; } = DebugFlags.Hitboxes;

    public static HitboxOverlay? Instance { get; private set; }

    private BulletField? _bullets;
    private PlayerController? _player;
    private GameRoot? _game;

    public static void SetEnabled(bool enabled)
    {
        Enabled = enabled;

        if (Instance != null)
        {
            Instance.Visible = enabled;

            if (enabled)
            {
                Instance.QueueRedraw();
            }
        }
    }

    public static void Toggle() => SetEnabled(!Enabled);

    public override void _Ready()
    {
        Instance = this;
        _bullets = GetNodeOrNull<BulletField>("../Bullets");
        _player = GetNodeOrNull<PlayerController>("../Player");
        _game = GetNodeOrNull<GameRoot>("../../..");
        Visible = Enabled && (_game == null || _game.IsPatternRoomMode);
        ZIndex = 20;
    }

    public override void _ExitTree()
    {
        if (Instance == this)
        {
            Instance = null;
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        bool active = Enabled && (_game == null || _game.IsPatternRoomMode);

        if (Visible != active)
        {
            Visible = active;
        }

        if (Visible)
        {
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        if (!Enabled || (_game != null && !_game.IsPatternRoomMode))
        {
            return;
        }

        Color outline = new(0.15f, 1.0f, 0.35f, 0.95f);
        Color centre = new(1.0f, 1.0f, 0.25f, 0.95f);

        if (_bullets != null)
        {
            IReadOnlyList<Bullet> bullets = _bullets.DebugBullets;

            for (int i = 0; i < bullets.Count; i++)
            {
                Bullet b = bullets[i];

                if (b.Kind != BulletKind.Enemy)
                {
                    continue;
                }

                if (b.Pos.X < -64.0 || b.Pos.X > Constants.ViewportW + 64.0
                    || b.Pos.Y < -64.0 || b.Pos.Y > Constants.ViewportH + 64.0)
                {
                    continue;
                }

                double scale = Math.Max(0.0, b.Scale);
                double width = b.CollisionSize.X * scale;
                double height = b.CollisionSize.Y * scale;

                if (width <= 0.0 || height <= 0.0)
                {
                    continue;
                }

                var pos = new Vector2((float)b.Pos.X, (float)b.Pos.Y);
                double rotation = b.Angle + Math.PI / 2.0;

                if (Math.Abs(width - height) < 0.001)
                {
                    DrawArc(pos, (float)(width * 0.5), 0f, Mathf.Tau, 24, outline, 1.5f, true);
                }
                else
                {
                    DrawEllipse(pos, (float)(width * 0.5), (float)(height * 0.5),
                        (float)rotation, outline, 1.5f);
                }

                DrawCircle(pos, 1.25f, centre, true, -1f, true);
            }
        }

        if (_player != null)
        {
            var p = new Vector2((float)_player.Pos.X, (float)_player.Pos.Y);
            var playerColour = new Color(1.0f, 0.25f, 0.55f, 0.95f);
            DrawArc(p, 2.5f, 0f, Mathf.Tau, 16, playerColour, 1.4f, true);
            DrawLine(p - new Vector2(4f, 0f), p + new Vector2(4f, 0f), playerColour, 1.0f, true);
            DrawLine(p - new Vector2(0f, 4f), p + new Vector2(0f, 4f), playerColour, 1.0f, true);
        }
    }

    private void DrawEllipse(Vector2 centre, float rx, float ry, float rotation, Color color, float width)
    {
        const int Steps = 28;
        var points = new Vector2[Steps + 1];
        float cosRot = MathF.Cos(rotation);
        float sinRot = MathF.Sin(rotation);

        for (int i = 0; i <= Steps; i++)
        {
            float t = Mathf.Tau * i / Steps;
            float lx = MathF.Cos(t) * rx;
            float ly = MathF.Sin(t) * ry;
            points[i] = new Vector2(
                centre.X + lx * cosRot - ly * sinRot,
                centre.Y + lx * sinRot + ly * cosRot);
        }

        DrawPolyline(points, color, width, true);
    }
}
