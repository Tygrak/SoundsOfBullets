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

    /// <summary>Set by SOB_BOT=1 or the menu's dev-only Autoplay Bot: an automated dodger drives this player.</summary>
    private bool _bot = DebugFlags.BotMode;
    private bool _menuAutoplay;

    /// <summary>Bot modes bomb when the planner finds no safe path at all.</summary>
    private bool _autoplayBombs = true;

    private static readonly StringName FocusAction = new("focus");
    private static readonly StringName MoveLeftAction = new("move_left");
    private static readonly StringName MoveRightAction = new("move_right");
    private static readonly StringName MoveUpAction = new("move_up");
    private static readonly StringName MoveDownAction = new("move_down");
    private static readonly StringName ShootAction = new("shoot");
    private static readonly StringName BombAction = new("bomb");

    // Bot planning works on 60 Hz legacy frames (the units bullets use) and only
    // re-plans every few frames, holding its chosen input direction in between.
    // That is both far cheaper than re-planning every 120 Hz physics tick and much
    // closer to how a person holds a direction between small adjustments.
    private const int BotDecisionLegacyFrames = 10;
    private const int BotCasualDecisionLegacyFrames = 30;
    private const int BotMinHoldLegacyFrames = 15;
    private const int BotHorizonFrames = 22;
    private const int BotSamples = 12;
    private const double BotSafetyMargin = 8.0;
    private const double BotClearanceCap = 90.0;
    private const double BotComfortClearance = 24.0;

    // Calm lower-middle home zone the bot drifts back to when safe. The actual
    // movement bounds live in BotArena (inset rectangle with rounded corners).
    private const double BotZoneMinX = 170.0;
    private const double BotZoneMaxX = 310.0;
    private const double BotZoneMinY = 415.0;
    private const double BotZoneMaxY = 485.0;
    private const double BotCornerMarginX = 96.0;
    private const double BotCornerMarginY = 96.0;
    private const double BotCornerPenalty = 24.0;
    private const double BotDiag = 0.7071067811865476;

    // Exactly the directions a keyboard can produce (cardinals + diagonals),
    // then stand still, rather than arbitrary 16-way angles.
    private static readonly Cx[] BotDirections =
    {
        new(-1, 0), new(1, 0), new(0, -1), new(0, 1),
        new(-BotDiag, -BotDiag), new(BotDiag, -BotDiag),
        new(-BotDiag, BotDiag), new(BotDiag, BotDiag),
        Cx.Zero,
    };

    private Cx _botDir;
    private Cx _botLastMoveDir;
    private int _botMoveAgeTicks;
    private int _botDecisionTimer;
    private bool _botHasDecision;

    /// <summary>How much room the bot's chosen direction had, in pixels (test metric).</summary>
    public double BotBestClearance { get; private set; }

    /// <summary>True when no direction gave the bot a gap on the last decision.</summary>
    public bool BotBoxed => _bot && _botHasDecision && BotBestClearance < 5.0;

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

    /// <summary>
    /// Development-only autoplay from the main menu: the dodge bot drives movement
    /// and holds the shot button so it plays the chart on its own.
    /// </summary>
    public void EnableAutoplay()
    {
        _bot = true;
        _autoFire = true;
        _autoplayBombs = true;
        _menuAutoplay = true;
    }

    /// <summary>Turns off the menu autoplay bot (e.g. before a manual validation run).</summary>
    public void DisableMenuAutoplay()
    {
        if (!_menuAutoplay)
        {
            return;
        }

        _menuAutoplay = false;
        _bot = DebugFlags.BotMode;
        _autoFire = DebugFlags.AutoFire;
        _autoplayBombs = false;
        _botDir = Cx.Zero;
        _botLastMoveDir = Cx.Zero;
        _botMoveAgeTicks = 0;
        _botDecisionTimer = 0;
        _botHasDecision = false;
        BotBestClearance = 999.0;
    }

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

        _botDir = Cx.Zero;
        _botLastMoveDir = Cx.Zero;
        _botMoveAgeTicks = 0;
        _botDecisionTimer = 0;
        _botHasDecision = false;
        BotBestClearance = 999.0;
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

        Cx direction;

        if (_bot && Bullets != null)
        {
            direction = BotDirection();
            // Autoplay stays in focus mode: slower, precise movement and homing shots.
            IsFocused = true;

            if (_autoplayBombs && IsVulnerable && Bombs > 0)
            {
                Cx arenaMin = new(BotArena.MinX, BotArena.MinY);
                Cx arenaMax = new(BotArena.MaxX, BotArena.MaxY);

                if (Bullets.BotWouldHitNextTick(Pos, direction * Constants.PlayerFocusSpeed,
                        arenaMin, arenaMax))
                {
                    TryBomb();
                }
            }
        }
        else
        {
            IsFocused = DebugFlags.AutoFocus || Input.IsActionPressed(FocusAction);

            double dx = 0.0;
            double dy = 0.0;

            if (Input.IsActionPressed(MoveLeftAction)) dx -= 1.0;
            if (Input.IsActionPressed(MoveRightAction)) dx += 1.0;
            if (Input.IsActionPressed(MoveUpAction)) dy -= 1.0;
            if (Input.IsActionPressed(MoveDownAction)) dy += 1.0;

            direction = new Cx(dx, dy);
            if (direction.Abs > 0)
            {
                direction /= direction.Abs;
            }
        }

        if (!direction.IsZero)
        {
            double speed = IsFocused ? Constants.PlayerFocusSpeed : Constants.PlayerSpeed;
            // Speeds are authored per legacy 60 Hz frame; one physics tick is a
            // fractional step (Sim.TickScale) of that frame.
            Cx delta = direction * (speed * Sim.TickScale);

            if (_bot)
            {
                Pos = BotArena.Clamp(oldPos + delta);
            }
            else
            {
                Cx ofs = new(Constants.PlayerBorderDist, Constants.PlayerBorderDist);
                Cx max = new(Constants.ViewportW - Constants.PlayerBorderDist,
                    Constants.ViewportH - Constants.PlayerBorderDist);
                Pos = Cx.Clamp(oldPos + delta, ofs, max);
            }
        }

        Velocity = Pos - oldPos;
        Position = Pos;

        UpdateAnimation(direction);
        UpdateShooting();
        UpdateFocusVisuals();

        if (Input.IsActionJustPressed(BombAction))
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

    private static bool SameDirection(Cx a, Cx b) => a.X * b.X + a.Y * b.Y > 0.99;

    /// <summary>
    /// Human-ish dodging planner used by <c>SOB_BOT=1</c> and the menu autoplay bot.
    /// It always plays focused, plans in short chunks, can only choose keyboard
    /// directions, accounts for bullet hitboxes and a safety margin, and enforces a
    /// minimum hold time before switching to another movement direction: a tap or
    /// a held direction, never a new angle every few frames.
    /// </summary>
    private Cx BotDirection()
    {
        _botMoveAgeTicks++;

        if (_botDecisionTimer > 0)
        {
            _botDecisionTimer--;
            return _botDir;
        }

        bool casual = DebugFlags.BotLevel >= 2;
        int decisionFrames = casual ? BotCasualDecisionLegacyFrames : BotDecisionLegacyFrames;

        var min = new Cx(BotArena.MinX, BotArena.MinY);
        var max = new Cx(BotArena.MaxX, BotArena.MaxY);

        Bullets!.PrepareBotField(Pos, min, max, BotHorizonFrames, BotSamples,
            BotSafetyMargin, Constants.PlayerFocusSpeed);

        EvaluateBotPlan(min, max, Constants.PlayerFocusSpeed,
            out _, out double chosenClearance, out Cx chosenDir);

        // Hold a movement direction for a human reaction interval before switching
        // to another movement direction. Stopping is always allowed (and safe when
        // the planner wants to wait), but this prevents four-way twitching. While
        // the current direction is no longer comfortable, let the planner escape
        // immediately instead of holding on into danger.
        bool currentMoving = _botDir.Abs2 > 1e-8;
        bool wantsNewDirection = chosenDir.Abs2 > 1e-8
                                 && _botHasDecision
                                 && _botLastMoveDir.Abs2 > 1e-8
                                 && !SameDirection(chosenDir, _botLastMoveDir);

        if (wantsNewDirection
            && chosenDir.Abs2 > 1e-8
            && _botMoveAgeTicks < Sim.ToTicks(BotMinHoldLegacyFrames))
        {
            bool emergency = false;
            double currentClearance = BotComfortClearance;

            if (currentMoving)
            {
                Cx currentStep = _botDir * Constants.PlayerFocusSpeed;
                currentClearance = Bullets.BotPathClearance(Pos, currentStep, min, max,
                    BotClearanceCap);

                // Normally hold the direction like a person would, but let it
                // react immediately when continuing would actually collide or
                // would run into a tight gap while a clearly safer direction
                // exists.
                emergency = Bullets.BotWouldHitNextTick(Pos, currentStep, min, max)
                            || (currentClearance < 12.0
                                && chosenClearance > currentClearance + 8.0);
            }

            if (!emergency)
            {
                chosenDir = currentMoving ? _botDir : Cx.Zero;
                chosenClearance = currentClearance;
            }
        }

        if (chosenDir.Abs2 > 1e-8)
        {
            if (_botLastMoveDir.Abs2 <= 1e-8 || !SameDirection(chosenDir, _botLastMoveDir))
            {
                _botLastMoveDir = chosenDir;
                _botMoveAgeTicks = 0;
            }
        }

        _botDecisionTimer = Sim.ToTicks(decisionFrames) - 1;
        _botDir = chosenDir;
        _botHasDecision = true;
        BotBestClearance = Math.Max(0.0, chosenClearance + BotSafetyMargin);
        return _botDir;
    }

    /// <summary>
    /// Scores the keyboard-achievable directions (plus stay) for one movement mode.
    /// Returns the highest-scoring score, raw clearance and the clamped unit direction.
    /// </summary>
    private void EvaluateBotPlan(Cx min, Cx max, double speed,
        out double bestScore, out double bestClearance, out Cx bestDir)
    {
        bestScore = double.MinValue;
        bestClearance = -999.0;
        bestDir = Cx.Zero;

        for (int i = 0; i < BotDirections.Length; i++)
        {
            Cx dir = BotDirections[i];
            Cx step = dir * speed;
            Cx tickEnd = BotArena.Clamp(Pos + step * BotDecisionLegacyFrames);

            // Keep the original key direction: pushing diagonally into a wall
            // still slides along the wall at the planned diagonal speed, so the
            // prediction and the real movement stay in sync.
            if (!dir.IsZero && (tickEnd - Pos).Abs2 < 1e-8)
            {
                continue;
            }

            double clearance = Bullets!.BotPathClearance(Pos, step, min, max, BotClearanceCap);

            // Safety always comes first. Close to danger each extra pixel of
            // clearance dominates home/habit preferences; a predicted hit is
            // heavily penalised so the bot never walks into the "pretty" path.
            // Above a comfortable gap, all safe spots score the same so the bot
            // is content to stand still instead of chasing maximum clearance.
            double score;
            bool comfortable = clearance >= BotComfortClearance;

            if (clearance <= 0.0)
            {
                // Predicted collision: always worse than any positive-clearance path,
                // while still ranking the least-bad option if everything is boxed in.
                score = -100000.0 + clearance * 100.0;
            }
            else if (!comfortable)
            {
                score = clearance * 4.0;
            }
            else
            {
                score = BotComfortClearance * 4.0;
            }

            // A calm lower-middle home zone: zero penalty inside it, a firmer pull
            // back when outside, and a strong stay bonus inside it so the bot
            // stands happily in one spot instead of jiggling around.
            Cx end = tickEnd;
            double targetX = Math.Clamp(end.X, BotZoneMinX, BotZoneMaxX);
            double targetY = Math.Clamp(end.Y, BotZoneMinY, BotZoneMaxY);
            double homePenalty = Math.Abs(end.X - targetX) * 0.16
                                 + Math.Abs(end.Y - targetY) * 0.16;
            bool inZone = end.X >= BotZoneMinX - 0.01 && end.X <= BotZoneMaxX + 0.01
                          && end.Y >= BotZoneMinY - 0.01 && end.Y <= BotZoneMaxY + 0.01;

            if (comfortable && dir.IsZero && inZone)
            {
                score += 1.5;
            }

            score -= homePenalty * (comfortable ? 1.0 : 0.1);

            // Convex corner penalty: strongest right at an arena corner and fading
            // out toward the middle of each side, so the bot prefers the open lower
            // middle over tucked-away corners. It is switched off while safety
            // margins are tight so it never fights a real escape.
            if (comfortable)
            {
                double edgeX = Math.Min(end.X - min.X, max.X - end.X);
                double edgeY = Math.Min(end.Y - min.Y, max.Y - end.Y);
                double nearCornerX = Math.Clamp(1.0 - edgeX / BotCornerMarginX, 0.0, 1.0);
                double nearCornerY = Math.Clamp(1.0 - edgeY / BotCornerMarginY, 0.0, 1.0);
                score -= nearCornerX * nearCornerY * BotCornerPenalty;
            }

            // Commitment: people do not reverse direction every few frames.
            if (_botHasDecision && dir.Abs2 > 1e-8 && _botDir.Abs2 > 1e-8)
            {
                double dot = dir.X * _botDir.X + dir.Y * _botDir.Y;
                double weight = comfortable ? 0.2 : 0.5;

                if (dot > 0.99)
                {
                    score += 4.0 * weight;
                }
                else if (dot < -0.25)
                {
                    score -= 2.5 * weight;
                }
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestClearance = clearance;
                bestDir = dir;
            }
        }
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

        if (!(_autoFire || Input.IsActionPressed(ShootAction)) || Bullets == null || _shotCooldown > 0)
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
            AcquireTarget,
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
