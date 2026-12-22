using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.Game;

/// <summary>
/// Manages stage enemies, their visuals and their per-frame behaviour scripts.
///
/// Each enemy is drawn exactly like Taisei's fairies: a slowly spinning magic
/// circle (<c>fairy_circle</c>) behind a two-frame character sprite
/// (<c>enemy/fairy_blue</c> and friends). Sprites and textures are shared.
/// </summary>
public partial class EnemyField : Node2D
{
    private readonly List<Enemy> _enemies = new(32);
    private readonly List<Enemy> _pendingRemove = new(8);

    public IReadOnlyList<Enemy> Enemies => _enemies;

    /// <summary>Raised when an enemy dies, with the final position and size.</summary>
    public Action<Enemy>? OnKilled;

    public override void _Ready()
    {
        ZIndex = 1;
    }

    public Enemy Spawn(
        Cx pos,
        MoveParams move,
        double hp,
        double hitRadius,
        EnemyStyle style,
        Action<Enemy, int>? behaviour = null,
        bool isBoss = false,
        string name = "fairy")
    {
        var enemy = new Enemy
        {
            Pos = pos,
            PrevPos = pos,
            Move = move,
            Hp = hp,
            MaxHp = hp,
            HitRadius = hitRadius,
            Behaviour = behaviour,
            Style = style,
            IsBoss = isBoss,
            Name = name,
        };

        var circle = new Sprite2D
        {
            Texture = EnemySprites.Circle(style),
            Centered = true,
            Modulate = isBoss ? new Color(1f, 0.45f, 0.45f, 0.55f) : new Color(1f, 1f, 1f, 0.42f),
            ZIndex = -1,
        };

        float cs = EnemySprites.CircleScale(style);
        circle.Scale = new Vector2(cs, cs);

        var body = new Sprite2D
        {
            Texture = EnemySprites.Frame(style, 0),
            Centered = true,
            Visible = true,
        };

        float bs = EnemySprites.BodyScale(style);
        body.Scale = new Vector2(bs, bs);

        AddChild(circle);
        AddChild(body);

        enemy.Circle = circle;
        enemy.Body = body;

        _enemies.Add(enemy);
        SyncView(enemy);
        return enemy;
    }

    private int _tick;

    public void Update()
    {
        _pendingRemove.Clear();
        _tick++;
        bool logicTick = (_tick & 1) == 1;

        for (int i = 0; i < _enemies.Count; i++)
        {
            Enemy e = _enemies[i];

            if (!e.Alive)
            {
                _pendingRemove.Add(e);
                continue;
            }

            e.Update(logicTick);

            if (logicTick)
            {
                e.VisualTime += 1f / 60f;
                e.Behaviour?.Invoke(e, e.Age);

                if (e.Circle != null)
                {
                    e.Circle.Rotation += 0.02f;
                }
            }

            // Cull enemies that flew far outside the playfield.
            if (e.Pos.Y > Constants.ViewportH + 160 || e.Pos.X < -220 || e.Pos.X > Constants.ViewportW + 220)
            {
                _pendingRemove.Add(e);
                e.Alive = false;
                continue;
            }

            SyncView(e);
        }

        if (_pendingRemove.Count == 0)
        {
            return;
        }

        foreach (Enemy e in _pendingRemove)
        {
            bool killed = e.Hp <= 0.0;

            e.Circle?.QueueFree();
            e.Body?.QueueFree();
            e.Circle = null;
            e.Body = null;

            _enemies.Remove(e);

            if (killed)
            {
                OnKilled?.Invoke(e);
            }
        }
    }

    private static void SyncView(Enemy e)
    {
        Sprite2D? body = e.Body;
        Sprite2D? circle = e.Circle;

        if (body == null || circle == null)
        {
            return;
        }

        body.Position = e.Pos;
        circle.Position = e.Pos;

        // The magic circle spins and breathes for both fairies and bosses. Its scale
        // is *assigned* every frame (never multiplied into the previous value), or
        // the aura would grow without bound. A custom boss scale also scales the
        // circle behind it so the aura stays proportional to the sprite.
        BossSpriteSet? boss = e.BossVisual;
        bool isBoss = boss != null;
        float circleBase;

        if (isBoss)
        {
            float reference = boss!.IsCustom ? BossSprites.CustomDrawScale : BossSprites.DrawScale;
            float relative = reference > 0f ? boss.DrawScale / reference : 1f;
            circleBase = 1.05f * relative;
        }
        else
        {
            circleBase = EnemySprites.CircleScale(e.Style);
        }

        float breathe = 1f + 0.14f * Mathf.Sin(e.Age * 0.1f);
        float pulse = Mathf.Clamp(e.Pulse, 0.5f, 1.6f);
        float circleScale = circleBase * breathe * pulse;
        circle.Scale = new Vector2(circleScale, circleScale);

        if (isBoss)
        {
            BossSpriteSet bossSet = boss!;

            if (bossSet.Frames.Length > 0)
            {
                int index = bossSet.Fps > 0.0001f
                    ? (int)(e.VisualTime * bossSet.Fps) % bossSet.Frames.Length
                    : 0;
                body.Texture = bossSet.Frames[index];
            }

            float bossScale = bossSet.DrawScale * pulse;
            body.Scale = new Vector2(bossScale, bossScale);
        }
        else
        {
            // Taisei's `.ani`: the fairy hovers between two frames.
            int frame = (e.Age / 9) & 1;
            body.Texture = EnemySprites.Frame(e.Style, frame);

            float bodyScale = EnemySprites.BodyScale(e.Style) * pulse;
            body.Scale = new Vector2(bodyScale, bodyScale);
        }

        body.Modulate = e.HitFlash > 0 ? new Color(1.8f, 1.8f, 1.8f) : Colors.White;
    }

    public void Clear()
    {
        foreach (Enemy e in _enemies)
        {
            e.Circle?.QueueFree();
            e.Body?.QueueFree();
            e.Circle = null;
            e.Body = null;
        }

        _enemies.Clear();
    }

    public Enemy? Boss
    {
        get
        {
            for (int i = 0; i < _enemies.Count; i++)
            {
                if (_enemies[i].IsBoss && _enemies[i].Alive)
                {
                    return _enemies[i];
                }
            }

            return null;
        }
    }
}
