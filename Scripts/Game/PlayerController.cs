using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.Game;

/// <summary>
/// The player character. Movement, focus and grazing are ported from Taisei's
/// <c>src/player.c</c> / <c>src/plrmodes/reimu.c</c> (MIT licensed).
///
/// The node's <see cref="Node2D.Position"/> is the character position in
/// playfield coordinates (0..480, 0..560).
/// </summary>
public partial class PlayerController : Node2D
{
    private Sprite2D _sprite = null!;
    private Texture2D[] _frames = Array.Empty<Texture2D>();

    private int _animTimer;
    private int _animIndex;

    private int _shotCooldown;
    private bool _hardFocus;

    /// <summary>Set by the SOB_AUTOFIRE=1 environment variable; used for automated captures.</summary>
    private bool _autoFire;

    /// <summary>Set by SOB_BOT=1: an automated dodger drives this player (test mode).</summary>
    private readonly bool _bot = DebugFlags.BotMode;

    private Cx _botStep;
    private bool _botHasStep;
    private Cx _botCached;
    private int _botCooldown;

    /// <summary>How much room the bot's chosen direction had, in pixels (test metric).</summary>
    public double BotBestClearance { get; private set; }

    /// <summary>True when no direction gave the bot a gap on the last decision.</summary>
    public bool BotBoxed => _bot && _botHasStep && BotBestClearance < 5.0;

    public Cx Pos;
    public Cx Velocity;

    public int Lives = Constants.PlayerStartLives;
    public int Bombs = Constants.PlayerStartBombs;

    public bool IsFocused { get; private set; }
    public bool IsAlive { get; private set; } = true;
    public bool GameOver { get; private set; }

    /// <summary>Frame on which invulnerability ends.</summary>
    public int InvulnerableUntil;

    public int Frame { get; set; }

    public BulletField? Bullets { get; set; }
    public Func<Cx?>? AcquireTarget { get; set; }
    public Action<double, Cx, Color>? OnGraze { get; set; }
    public Action? OnBomb { get; set; }

    /// <summary>Raised once per hit taken (used for the score penalty).</summary>
    public Action? OnHit { get; set; }

    /// <summary>Frames of delay between being hit and the hit actually resolving (0.15 s at 60 fps).</summary>
    public const int HitDelayFrames = 9;

    /// <summary>Frames left before a pending hit resolves (lose a life / die); 0 when none.</summary>
    private int _hitPending;

    /// <summary>True during the 0.15 s window after any hit, when a bomb cancels it.</summary>
    public bool HitPending => _hitPending > 0;

    public bool IsVulnerable => IsAlive && !Frozen && _hitPending <= 0 && Frame >= InvulnerableUntil;

    /// <summary>Frames of invulnerability granted by a bomb (2 seconds).</summary>
    public const int BombInvulnerability = 120;

    /// <summary>Frames after a resolved hit during which bombs cannot be used (0.5 s).</summary>
    public const int BombLockFrames = 30;

    /// <summary>Frame until which bombs are locked after taking a resolved hit.</summary>
    private int _bombLockedUntil;

    /// <summary>
    /// Set while the chart editor is open: the avatar stops responding, stops
    /// shooting and cannot be hit, so editing never interrupts the preview.
    /// </summary>
    public bool Frozen { get; set; }

    public override void _Ready()
    {
        // Sprite2D below the node so the focus ring (drawn in _Draw) stays visible.
        _sprite = GetNodeOrNull<Sprite2D>("Sprite") ?? throw new InvalidOperationException("PlayerController needs a Sprite2D child named 'Sprite'.");
        _sprite.ZIndex = -1;

        _frames = new Texture2D[11];
        for (int i = 0; i < _frames.Length; i++)
        {
            _frames[i] = GD.Load<Texture2D>($"res://Assets/Player/reimu_{i:00}.png");
        }

        // Taisei's player framegroup is drawn at 8/17 scale.
        _sprite.Scale = new Vector2(8f / 17f, 8f / 17f);

        _autoFire = DebugFlags.AutoFire;

        Pos = new Cx(Constants.ViewportW * 0.5, Constants.ViewportH - 64.0);
        Position = Pos;
        SetFrame(4);
    }

    public void ResetPlayer()
    {
        Lives = Constants.PlayerStartLives;
        Bombs = Constants.PlayerStartBombs;
        IsAlive = true;
        GameOver = false;
        _hitPending = 0;
        _bombLockedUntil = 0;
        InvulnerableUntil = Frame + 90;
        Pos = new Cx(Constants.ViewportW * 0.5, Constants.ViewportH - 64.0);
        Position = Pos;
        Velocity = Cx.Zero;
        Visible = true;
    }

    /// <summary>
    /// One frame of player control. Mirrors <c>player_applymovement()</c>:
    /// the input direction is normalised (so diagonals are not faster) and scaled
    /// by the focus-dependent speed, then the result is clamped to the playfield
    /// with a 16px border.
    /// </summary>
    public void Update()
    {
        if (Frozen)
        {
            Velocity = Cx.Zero;
            return;
        }

        Cx oldPos = Pos;
        Velocity = Cx.Zero;

        if (!IsAlive || GameOver)
        {
            return;
        }

        IsFocused = DebugFlags.AutoFocus || Input.IsActionPressed("focus");

        double dx = 0.0;
        double dy = 0.0;

        if (Input.IsActionPressed("move_left")) dx -= 1.0;
        if (Input.IsActionPressed("move_right")) dx += 1.0;
        if (Input.IsActionPressed("move_up")) dy -= 1.0;
        if (Input.IsActionPressed("move_down")) dy += 1.0;

        Cx direction = new(dx, dy);
        if (direction.Abs > 0)
        {
            direction /= direction.Abs;
        }

        if (_bot && Bullets != null)
        {
            direction = BotDirection();
        }

        if (!direction.IsZero)
        {
            double speed = IsFocused ? Constants.PlayerFocusSpeed : Constants.PlayerSpeed;
            // Speeds are authored per legacy 60 Hz frame; one physics tick is a
            // fractional step (Sim.TickScale) of that frame.
            Cx delta = direction * (speed * Sim.TickScale);

            Cx ofs = new(Constants.PlayerBorderDist, Constants.PlayerBorderDist);
            Cx max = new(Constants.ViewportW - Constants.PlayerBorderDist, Constants.ViewportH - Constants.PlayerBorderDist);
            Pos = Cx.Clamp(oldPos + delta, ofs, max);
        }

        Velocity = Pos - oldPos;
        Position = Pos;

        UpdateAnimation(direction);
        UpdateShooting();
        UpdateFocusVisuals();

        if (Input.IsActionJustPressed("bomb"))
        {
            TryBomb();
        }

        // Every hit starts a short countdown before it resolves; bombing during it
        // cancels the hit inside TryBomb (which sets _hitPending back to 0).
        if (_hitPending > 0)
        {
            _hitPending--;

            if (_hitPending <= 0)
            {
                ResolveHit();
            }
        }
    }

    /// <summary>
    /// Greedy one-step dodger used by <c>SOB_BOT=1</c>. It tries 16 directions plus
    /// standing still, extrapolates the next half second of bullets along each, and
    /// takes the direction with the most room. Small bonuses keep it near the lower
    /// middle and stop it flip-flopping, so runs stay comparable.
    /// </summary>
    private Cx BotDirection()
    {
        bool casual = DebugFlags.BotLevel >= 2;

        if (casual && _botCooldown > 0)
        {
            _botCooldown--;
            return _botCached;
        }

        const int directions = 16;
        int horizon = casual ? 14 : 30;
        double speed = casual ? Constants.PlayerFocusSpeed : Constants.PlayerSpeed;
        const double border = Constants.PlayerBorderDist;
        var min = new Cx(border, border);
        var max = new Cx(Constants.ViewportW - border, Constants.ViewportH - border);

        double bestScore = double.MinValue;
        Cx best = Cx.Zero;

        for (int i = 0; i <= directions; i++)
        {
            Cx step = i == directions ? Cx.Zero : Cx.FromPolar(speed, Math.Tau * i / directions);

            Cx next = Cx.Clamp(Pos + step, min, max);
            Cx actual = next - Pos;
            double score = Bullets!.PathClearance(Pos, actual, horizon);

            // Prefer the lower middle: corners are traps in a dense chart.
            Cx end = Cx.Clamp(Pos + actual * horizon, min, max);
            score -= Math.Abs(end.X - Constants.ViewportW * 0.5) * 0.04;
            score -= Math.Max(0.0, end.Y - (Constants.ViewportH - 110)) * 0.05;

            // Hysteresis, measured in the same units as clearance.
            if (_botHasStep)
            {
                score += 5.0 * (1.0 - ((step - _botStep).Abs / (Constants.PlayerSpeed + 0.001)));
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = step;
            }
        }

        _botStep = best;
        _botHasStep = true;
        BotBestClearance = bestScore;
        _botCached = best.Abs < 1e-9 ? Cx.Zero : best / best.Abs;
        _botCooldown = casual ? Sim.ToTicks(5) : 0;

        return _botCached;
    }

    private void UpdateAnimation(Cx direction)    {
        // Always use Taisei's "main" frames (4 5 6 7). The atlas also has a
        // sideways walk cycle (0 1 2 3), but it reads as a stiff shuffle at this
        // scale, so the character keeps its floating idle pose while moving and
        // only mirrors when going right.
        _sprite.FlipH = direction.X > 0;

        if (++_animTimer >= Sim.ToTicks(10))
        {
            _animTimer = 0;
            _animIndex = (_animIndex + 1) % 4;
        }

        SetFrame(4 + _animIndex);
    }

    private void SetFrame(int index)
    {
        if (index >= 0 && index < _frames.Length && _frames[index] != null)
        {
            _sprite.Texture = _frames[index];
        }
    }

    private void UpdateShooting()
    {
        if (_shotCooldown > 0)
        {
            _shotCooldown--;
        }

        if (!(_autoFire || Input.IsActionPressed("shoot")) || Bullets == null || _shotCooldown > 0)
        {
            return;
        }

        _shotCooldown = Sim.ToTicks(5);

        // Two ofuda straight up from the sides (unfocused), plus a pair of homing
        // ofuda while focused. The homing pair uses Taisei's move_towards().
        Bullets.Spawn(
            BulletProto.Ofuda,
            Pos + new Cx(-9, -14),
            MoveParams.Linear(new Cx(0, -20)),
            Palette.White,
            flags: BulletFlags.NoGraze | BulletFlags.NoSpawnFade,
            damage: 22,
            kind: BulletKind.Player);

        Bullets.Spawn(
            BulletProto.Ofuda,
            Pos + new Cx(9, -14),
            MoveParams.Linear(new Cx(0, -20)),
            Palette.White,
            flags: BulletFlags.NoGraze | BulletFlags.NoSpawnFade,
            damage: 22,
            kind: BulletKind.Player);

        if (IsFocused)
        {
            SpawnHomingShot(-16);
            SpawnHomingShot(16);
        }
    }

    private void SpawnHomingShot(double xOffset)
    {
        if (Bullets == null)
        {
            return;
        }

        Cx origin = Pos + new Cx(xOffset, -10);
        Cx? aim = AcquireTarget?.Invoke();

        // The ofuda launches upward and then turns towards the nearest enemy at a
        // bounded rate (see Patterns.Steer). If there is nothing to home in on it
        // simply keeps flying, and it expires instead of lingering forever.
        double launchAngle = aim.HasValue
            ? Math.PI * -0.5 + Math.Clamp((aim.Value - origin).Arg - Math.PI * -0.5, -0.6, 0.6)
            : Math.PI * -0.5;

        const double speed = 13.0;

        Patterns.Steer(
            Bullets,
            BulletProto.Ofuda,
            origin,
            MoveParams.Linear(Cx.FromPolar(speed, launchAngle)),
            () => AcquireTarget?.Invoke(),
            speed,
            turnRate: 0.14,
            homingFrames: 70,
            Palette.Amber,
            flags: BulletFlags.NoGraze | BulletFlags.NoSpawnFade,
            scale: 1.1,
            damage: 30,
            kind: BulletKind.Player,
            timeout: 140);
    }

    private void UpdateFocusVisuals()
    {
        bool focus = IsFocused;
        if (focus != _hardFocus)
        {
            _hardFocus = focus;
            QueueRedraw();
        }

        if (focus && !GameOver)
        {
            QueueRedraw();
        }

        // Invulnerability is mechanical only: the player sprite never blinks or
        // flickers after a hit.
        _sprite.Modulate = Colors.White;
    }

    public override void _Draw()
    {
        if (!_hardFocus || !IsAlive || GameOver)
        {
            return;
        }

        // Slow rotating focus ring, like Taisei's "fairy_circle" indicator.
        float rot = Frame * 0.06f;
        var ring = new Color(1f, 1f, 1f, 0.35f);
        DrawArc(Vector2.Zero, 26f, rot, rot + Mathf.Pi * 1.4f, 48, ring, 1.5f, true);
        DrawArc(Vector2.Zero, 26f, rot + Mathf.Pi, rot + Mathf.Pi * 2.4f, 48, ring, 1.5f, true);

        // Hitbox: the player is a point for collision purposes, shown as a dot.
        DrawCircle(Vector2.Zero, 3.6f, new Color(1f, 1f, 1f, 0.85f), true, -1f, true);
        DrawCircle(Vector2.Zero, 2.0f, new Color(1f, 0.25f, 0.3f, 1f), true, -1f, true);
    }

    // ---------------------------------------------------------------------
    // Damage
    // ---------------------------------------------------------------------

    public void Hit()
    {
        if (!IsVulnerable || GameOver || DebugFlags.GodMode)
        {
            return;
        }

        if (_bot)
        {
            // Test mode: count the touch and recover quickly, but never die, so the
            // whole track can be measured for how often a dodger gets caught.
            OnHit?.Invoke();
            InvulnerableUntil = Frame + 60;
            Bullets?.ClearEnemyBullets(Pos, 18);
            return;
        }

        // Every hit is delayed by 0.15 s before it resolves (lost life, respawn or
        // death). If a bomb is used in that window, TryBomb cancels the hit entirely.
        _hitPending = Sim.ToTicks(HitDelayFrames);
    }

    private void ResolveHit()
    {
        _hitPending = 0;
        Lives--;

        // Taking a hit refills the bomb stock up to the starting amount, but never
        // reduces a larger stock. A bomb that cancels the pending hit never reaches
        // this path, so bombing to survive still uses the bomb.
        Bombs = Math.Max(Bombs, Constants.PlayerStartBombs);

        // After a hit actually registers, bombs are locked briefly so the player
        // cannot waste one on a hit that has already resolved (or after dying).
        _bombLockedUntil = Frame + BombLockFrames;
        InvulnerableUntil = Frame + Constants.PlayerRecoveryTime;
        OnHit?.Invoke();

        if (Lives < 0)
        {
            Lives = 0;
            IsAlive = false;
            GameOver = true;
            Visible = false;
            _sprite.Modulate = Colors.White;
            return;
        }

        Pos = new Cx(Constants.ViewportW * 0.5, Constants.ViewportH - 64.0);
        Position = Pos;
        Velocity = Cx.Zero;

        // Clear the bullets around the respawn point so the player isn't instantly
        // hit again (Taisei clears a radius on death).
        Bullets?.ClearEnemyBullets(Pos, 120);
        _sprite.Modulate = Colors.White;
    }

    /// <summary>Brings the player back after dying (the Enter/continue path).</summary>
    public void ContinueAfterDeath()
    {
        Lives = Constants.PlayerStartLives;
        Bombs = Math.Max(Bombs, Constants.PlayerStartBombs);
        IsAlive = true;
        GameOver = false;
        _hitPending = 0;
        _bombLockedUntil = 0;
        InvulnerableUntil = Frame + Constants.PlayerRecoveryTime;
        Pos = new Cx(Constants.ViewportW * 0.5, Constants.ViewportH - 64.0);
        Position = Pos;
        Velocity = Cx.Zero;
        Visible = true;
        _sprite.Modulate = Colors.White;
        Bullets?.ClearEnemyBullets(Pos, 160);
    }

    public void TryBomb()
    {
        if (GameOver || !IsAlive || Bombs <= 0 || Bullets == null)
        {
            return;
        }

        // Death-bombs are still allowed while a hit is pending; only after it has
        // resolved does this brief lock apply.
        if (Frame < _bombLockedUntil)
        {
            return;
        }

        Bombs--;

        // Hit-dodging: a bomb pressed during the 0.3 s delay after a hit cancels it,
        // so no life is lost, no penalty is applied and the player does not respawn.
        if (_hitPending > 0)
        {
            _hitPending = 0;
        }

        // Two seconds of invulnerability; the expanding wave clears the field.
        InvulnerableUntil = Math.Max(InvulnerableUntil, Frame + BombInvulnerability);

        OnBomb?.Invoke();
    }
}
