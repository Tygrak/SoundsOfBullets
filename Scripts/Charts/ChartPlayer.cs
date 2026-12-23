using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Core;
using SoundOfBullets.Game;

namespace SoundOfBullets.Charts;

/// <summary>
/// Plays a <see cref="Chart"/>: every note whose time has passed is turned into
/// projectiles. The clock is supplied from outside (the audio playback position,
/// or the editor's scrub position), which makes the same code path work for
/// normal play, chart preview and scrubbing in the editor.
/// </summary>
public sealed class ChartPlayer
{
    private readonly BulletField _field;
    private readonly RandomNumberGenerator _rng = new();

    private Chart? _chart;
    private int _cursor;
    private double _clock;
    private int _releaseCursor;
    private double _clockNow;
    private readonly Dictionary<string, double> _lastReleaseTime = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<double> _directions = new(64);
    private readonly Action<Bullet, double> _controlledMotionRule;
    private readonly Func<string, double, bool> _groupReleasedCheck;

    public ChartPlayer(BulletField field)
    {
        _field = field;
        _rng.Seed = 0xC0DE_1234;
        _controlledMotionRule = UpdateControlledMotion;
        _groupReleasedCheck = IsGroupReleasedAfter;
    }

    public Chart? Chart => _chart;

    /// <summary>Notes fired since the chart started (diagnostics / editor UI).</summary>
    public int FiredNotes { get; private set; }

    /// <summary>Live player position for aimed notes (null when the player is gone).</summary>
    public Func<Cx?>? Target { get; set; }

    /// <summary>Conductor position, for notes authored with <c>from=boss</c>.</summary>
    public Func<Cx?>? Emitter { get; set; }

    /// <summary>Laser field, when the scene has one.</summary>
    public LaserField? Lasers { get; set; }

    /// <summary>Frame clock, for laser lifetimes.</summary>
    public int Frame { get; set; }

    /// <summary>Frames of lead time, so notes appear exactly on the beat.</summary>
    public float Lead { get; set; }

    public void Load(Chart? chart, float startTime)
    {
        _chart = chart;
        _cursor = chart?.NoteIndexAfter(startTime) ?? 0;
        _releaseCursor = FindReleaseIndex(chart, startTime);
        _lastReleaseTime.Clear();
        _clock = startTime;
        _clockNow = startTime;
        FiredNotes = 0;
    }

    private static int FindReleaseIndex(Chart? chart, float time)
    {
        if (chart == null)
        {
            return 0;
        }

        int index = 0;

        while (index < chart.Releases.Count && chart.Releases[index].Time < time - 0.0001f)
        {
            index++;
        }

        return index;
    }

    /// <summary>
    /// Jumps the play head. Notes before the new time are skipped (they already
    /// "happened"), so scrubbing backwards does not replay the whole chart.
    /// </summary>
    public void Seek(float time)
    {
        _clock = time;
        _clockNow = time;
        _cursor = _chart?.NoteIndexAfter(time) ?? 0;
        _releaseCursor = FindReleaseIndex(_chart, time);
        _lastReleaseTime.Clear();
    }

    /// <summary>Advances to <paramref name="time"/> and fires every due note.</summary>
    public void Update(float time, Cx playerPos)
    {
        _clock = time;

        if (_chart == null)
        {
            return;
        }

        float due = time + Lead;
        _clockNow = due;

        while (_releaseCursor < _chart.Releases.Count && _chart.Releases[_releaseCursor].Time <= due + 0.0001f)
        {
            ChartRelease release = _chart.Releases[_releaseCursor++];

            if (release.Group.Length > 0)
            {
                _lastReleaseTime[ReleaseKey(release.Block, release.Group)] = release.Time;
            }
        }

        int guard = 0;

        while (_cursor < _chart.Notes.Count && _chart.Notes[_cursor].Time <= due && guard++ < 128)
        {
            // How far into this 60 Hz frame the note actually came due. Spawning at
            // the exact fractional age keeps short-sleep patterns smooth instead of
            // alternating 1- and 2-frame emission gaps.
            ChartNote note = _chart.Notes[_cursor];
            double ageFrames = Math.Clamp((due - note.Time) * 60.0, 0.0, 8.0);
            Spawn(note, playerPos, ageFrames);
            _cursor++;
            FiredNotes++;
        }
    }

    public double Clock => _clock;

    /// <summary>Spawning lasers: straight, sweeping or curving, possibly in a fan.</summary>
    private void SpawnLasers(ChartNote note, Cx origin, int count)
    {
        if (Lasers == null)
        {
            return;
        }

        int beams = Math.Clamp(count, 1, 8);
        int warning = (int)Math.Clamp(note.Warn, 6f, 240f);
        int active = (int)Math.Clamp(note.Life, 6f, 600f);

        for (int i = 0; i < beams; i++)
        {
            double offset = beams == 1 ? 0 : note.Spread * (i / (double)(beams - 1) - 0.5);
            double angle = note.Kind == NoteKind.Laser || note.Kind == NoteKind.Sweep
                ? note.Angle + offset
                : note.Angle + offset;

            // Curve is expressed as a gentle bend: 0.2 rad per 100 px at "curve = 1",
            // i.e. a quarter turn over the length of the beam. It used to be scaled
            // into a coil, which looked like a knot and covered the field.
            double curve = note.Kind == NoteKind.Curve ? Math.Max(0.01, note.Curve * 0.2) : 0.0;
            double sweep = note.Kind == NoteKind.Sweep ? note.Speed : 0.0;

            Lasers.Spawn(
                origin,
                angle,
                note.ColorValue,
                width: note.Width,
                curve: curve,
                angleSpeed: sweep,
                warningFrames: warning,
                activeFrames: active,
                segments: curve != 0.0 ? 20 : 2,
                birthFrame: Frame);
        }
    }

    // ---------------------------------------------------------------------
    // Note spawning
    // ---------------------------------------------------------------------

    /// <summary>
    /// Moves a bullet that has a compiled <see cref="BulletMotion"/> timeline by
    /// advancing its segments, updating direction/speed and releasing group holds.
    /// </summary>
    private void UpdateControlledMotion(Bullet bullet, double dtSeconds)
    {
        BulletMotionState? state = bullet.MotionState;

        if (state == null)
        {
            return;
        }

        BulletMotionRunner.Advance(state, dtSeconds, _clockNow, _groupReleasedCheck);
        // Applied before this tick's movement (MoveParams.Update scales the legacy
        // speed by Sim.TickScale).
        bullet.Move.Velocity = Cx.FromPolar(state.BaseSpeed * state.SpeedFactor, state.Direction);
        bullet.Move.Acceleration = Cx.Zero;
        bullet.Move.Retention = Cx.One;
        bullet.Move.Attraction = Cx.Zero;
        bullet.Move.AttractionPoint = Cx.Zero;
    }

    private static void ApplyCullMargin(Bullet? bullet, float cullMargin)
    {
        if (bullet != null && cullMargin > 0f)
        {
            bullet.CullMargin = Math.Max(bullet.CullMargin, cullMargin);
        }
    }

    private static string ReleaseKey(string block, string group) => block + "\u0001" + group;

    private bool IsGroupReleasedAfter(string groupKey, double holdStartClock)
    {
        if (groupKey.Length == 0)
        {
            return false;
        }

        if (!_lastReleaseTime.TryGetValue(groupKey, out double releaseTime))
        {
            return false;
        }

        return releaseTime >= holdStartClock - 0.0005 && releaseTime <= _clockNow + 0.0005;
    }

    private static double SpeedAt(ChartNote note, int index)
    {
        return note.SpeedVariants != null && index >= 0 && index < note.SpeedVariants.Count
            ? note.SpeedVariants[index]
            : note.Speed;
    }

    private void SpawnControlled(ChartNote note, Cx origin, BulletProto proto, Cx playerPos, double ageFrames)
    {
        BulletMotion motion = note.Motion!;
        int count = Math.Max(1, note.Count);
        List<double> directions = _directions;
        directions.Clear();

        switch (note.Kind)
        {
            case NoteKind.Ring:
                for (int i = 0; i < count; i++)
                {
                    directions.Add(note.Angle + Math.Tau * i / count);
                }

                break;

            case NoteKind.Fan:
            {
                Cx aim = note.AimPlayer && Target?.Invoke() is Cx live
                    ? live
                    : origin + Cx.FromPolar(100, note.Angle);

                if (note.AimOffset != 0f)
                {
                    aim = origin + Cx.FromPolar(100, (aim - origin).Arg + note.AimOffset);
                }

                double baseAngle = (aim - origin).Arg;

                for (int i = 0; i < count; i++)
                {
                    double t = count == 1 ? 0.5 : i / (double)(count - 1);
                    directions.Add(baseAngle - note.Spread * 0.5 + note.Spread * t);
                }

                break;
            }

            case NoteKind.Spiral:
                for (int i = 0; i < count; i++)
                {
                    directions.Add(note.Angle + note.Spread * i);
                }

                break;

            case NoteKind.Homing:
            {
                Cx aim = Target?.Invoke() ?? playerPos;

                for (int i = 0; i < count; i++)
                {
                    double t = count == 1 ? 0.5 : i / (double)(count - 1);
                    directions.Add((aim - origin).Arg + note.AimOffset
                                   - note.Spread * 0.5 + note.Spread * t);
                }

                break;
            }

            case NoteKind.Stream:
            {
                double baseAngle = note.Angle;

                if (note.AimPlayer && Target?.Invoke() is Cx streamAim)
                {
                    baseAngle = (streamAim - origin).Arg;
                }

                baseAngle += note.AimOffset;

                for (int i = 0; i < count; i++)
                {
                    directions.Add(baseAngle + _rng.RandfRange(-note.Spread * 0.5f, note.Spread * 0.5f));
                }

                break;
            }

            default:
            {
                double baseAngle = note.Angle + note.AimOffset;

                if (note.AimPlayer && Target?.Invoke() is Cx aimLive)
                {
                    baseAngle = (aimLive - origin).Arg + note.AimOffset;
                }

                for (int i = 0; i < count; i++)
                {
                    double t = count == 1 ? 0.5 : i / (double)(count - 1);
                    directions.Add(baseAngle - note.Spread * 0.5 + note.Spread * t);
                }

                break;
            }
        }

        BulletFlags flags = note.Kind is NoteKind.Stream or NoteKind.Spiral
            ? BulletFlags.NoGraze
            : BulletFlags.None;
        string groupKey = note.Group.Length > 0 ? ReleaseKey(note.Block, note.Group) : string.Empty;

        for (int bulletIndex = 0; bulletIndex < directions.Count; bulletIndex++)
        {
            double direction = directions[bulletIndex];
            double speed = SpeedAt(note, bulletIndex);
            BulletMotion bulletMotion = note.MotionVariants != null && bulletIndex < note.MotionVariants.Count
                ? note.MotionVariants[bulletIndex]
                : motion;
            Bullet? bullet = _field.Spawn(proto, origin, MoveParams.Linear(Cx.FromPolar(speed, direction)),
                note.ColorValue, flags: flags, scale: note.Scale);

            if (bullet == null)
            {
                continue;
            }

            ApplyCullMargin(bullet, note.CullMargin);

            BulletField.AdjustSpawnTime(bullet, ageFrames);
            // A motion script can turn the bullet; its heading is no longer fixed.
            bullet.StaticAngle = false;

            BulletMotionState state = _field.RentMotionState();
            state.Program = bulletMotion;
            state.Index = 0;
            state.Elapsed = 0.0;
            state.Direction = direction;
            state.BaseSpeed = speed;
            state.SpeedFactor = 1.0;
            state.Holding = false;
            state.HoldStartClock = 0.0;
            state.GroupKey = groupKey;
            bullet.MotionState = state;
            bullet.MotionRule = _controlledMotionRule;
        }
    }

    private void Spawn(ChartNote note, Cx playerPos, double ageFrames)
    {
        BulletProto proto = BulletProto.ByName(note.Proto);
        Cx origin;

        if (note.FromBoss && Emitter?.Invoke() is Cx boss)
        {
            origin = boss + new Cx(note.BossOffsetX, note.BossOffsetY);
        }
        else if (note.FromPlayer)
        {
            origin = playerPos + new Cx(note.PlayerOffsetX, note.PlayerOffsetY);
        }
        else
        {
            origin = note.Origin;
        }

        if (note.Motion != null)
        {
            SpawnControlled(note, origin, proto, playerPos, ageFrames);
            return;
        }

        int count = Math.Max(1, note.Count);

        switch (note.Kind)
        {
            case NoteKind.Ring:
            {
                Patterns.Ring(_field, origin, count, note.Speed, note.ColorValue, note.Angle, proto, boost: 1.8,
                    scale: note.Scale, cullMargin: note.CullMargin, spawnAgeFrames: ageFrames,
                    speeds: note.SpeedVariants);
                break;
            }

            case NoteKind.Fan:
            {
                Cx aim = note.AimPlayer && Target?.Invoke() is Cx live
                    ? live
                    : origin + Cx.FromPolar(100, note.Angle);

                if (note.AimOffset != 0f)
                {
                    aim = origin + Cx.FromPolar(100, (aim - origin).Arg + note.AimOffset);
                }

                Patterns.Fan(_field, origin, aim, count, note.Spread, note.Speed, note.ColorValue, proto, boost: 1.6,
                    scale: note.Scale, cullMargin: note.CullMargin, spawnAgeFrames: ageFrames,
                    speeds: note.SpeedVariants);
                break;
            }

            case NoteKind.Stream:
            {
                // An aimed stream is the "streaming" dodge: every shot is aimed at the
                // player where they are now, so moving steadily leaves a tidy trail.
                double baseAngle = note.Angle;

                if (note.AimPlayer && Target?.Invoke() is Cx streamAim)
                {
                    baseAngle = (streamAim - origin).Arg;
                }

                baseAngle += note.AimOffset;

                // Lifetime is based on how long it takes to cross the playfield at
                // this speed: a fixed 240 frames cut slow streams (like calm rain at
                // 0.9 px/frame) off in mid-air before they reach the bottom.
                for (int i = 0; i < count; i++)
                {
                    double speed = SpeedAt(note, i);
                    double travelFrames = Math.Ceiling(720.0 / Math.Max(0.2, speed)) + 30.0;
                    int streamTimeout = (int)Math.Clamp(travelFrames, 150.0, 3200.0);
                    double angle = baseAngle + _rng.RandfRange(-note.Spread * 0.5f, note.Spread * 0.5f);
                    Bullet? bullet = _field.Spawn(
                        proto,
                        origin,
                        MoveParams.Linear(Cx.FromPolar(speed, angle)),
                        note.ColorValue,
                        flags: BulletFlags.NoGraze,
                        timeout: streamTimeout,
                        scale: note.Scale);

                    ApplyCullMargin(bullet, note.CullMargin);
                    BulletField.AdjustSpawnTime(bullet, ageFrames);
                }

                break;
            }

            case NoteKind.Homing:
            {
                Func<Cx?> acquire = Target ?? (() => playerPos);
                Cx aim = acquire() ?? playerPos;

                for (int i = 0; i < count; i++)
                {
                    double speed = SpeedAt(note, i);
                    double t = count == 1 ? 0.5 : i / (double)(count - 1);
                    double angle = (aim - origin).Arg + note.AimOffset
                                   - note.Spread * 0.5 + note.Spread * t;

                    Bullet? steered = Patterns.Steer(
                        _field,
                        proto,
                        origin,
                        MoveParams.Linear(Cx.FromPolar(speed, angle)),
                        acquire,
                        speed: speed,
                        turnRate: note.Turn,
                        homingFrames: (int)note.Life,
                        color: note.ColorValue,
                        scale: note.Scale,
                        timeout: (int)(note.Life * 2.5f));
                    ApplyCullMargin(steered, note.CullMargin);
                    BulletField.AdjustSpawnTime(steered, ageFrames);
                }

                break;
            }

            case NoteKind.Spiral:
            {
                for (int i = 0; i < count; i++)
                {
                    double angle = note.Angle + note.Spread * i;
                    Bullet? bullet = _field.Spawn(
                        proto,
                        origin,
                        MoveParams.Linear(Cx.FromPolar(SpeedAt(note, i), angle)),
                        note.ColorValue,
                        flags: BulletFlags.NoGraze,
                        scale: note.Scale);
                    ApplyCullMargin(bullet, note.CullMargin);
                    BulletField.AdjustSpawnTime(bullet, ageFrames);
                }

                break;
            }

            case NoteKind.Laser:
            case NoteKind.Sweep:
            case NoteKind.Curve:
            {
                SpawnLasers(note, origin, count);
                break;
            }

            case NoteKind.Splitter:
            {
                // Each bullet bursts into a small ring after `life` frames (default 45).
                int pieces = Math.Max(2, note.Count);
                int burstFrames = (int)Math.Clamp(note.Life > 0f ? note.Life : 45f, 6f, 600f);
                int pieceTimeout = (int)Math.Clamp(
                    Math.Ceiling(720.0 / Math.Max(0.2, note.Speed * 0.8)) + 30.0, 150.0, 1600.0);
                BulletProto pieceProto = note.SplitSprite.Length > 0
                    ? BulletProto.ByName(note.SplitSprite)
                    : proto;
                Color pieceColor = note.HasSplitColor ? note.SplitColorValue : note.ColorValue;
                double pieceScale = note.HasSplitScale ? note.SplitScale : note.Scale;

                for (int i = 0; i < 1; i++)
                {
                    // Pattern shots spawn one splitter parent per call; count= is
                    // the number of pieces it bursts into, not how many parents spawn.
                    double angle = note.Angle;
                    Bullet? bullet = _field.Spawn(proto, origin,
                        MoveParams.AsymptoticSimple(Cx.FromPolar(note.Speed, angle), 1.2),
                        note.ColorValue, scale: note.Scale);

                    if (bullet == null)
                    {
                        continue;
                    }

                    ApplyCullMargin(bullet, note.CullMargin);
                    BulletField.AdjustSpawnTime(bullet, ageFrames);

                    bullet.Rule = (b, t) =>
                    {
                        if (t < burstFrames)
                        {
                            return;
                        }

                        b.Alive = false;

                        // Rotate the piece ring with the parent's heading so one
                        // piece continues forward and the rest fan out around it.
                        double baseAngle = b.Angle;

                        for (int k = 0; k < pieces; k++)
                        {
                            double a = baseAngle + Math.Tau * k / pieces;
                            Bullet? piece = _field.Spawn(pieceProto, b.Pos,
                                MoveParams.Linear(Cx.FromPolar(note.Speed * 0.8, a)),
                                pieceColor,
                                timeout: pieceTimeout,
                                scale: pieceScale);
                            ApplyCullMargin(piece, note.CullMargin);
                        }
                    };

                    bullet.Timeout = burstFrames + 1;
                }

                break;
            }

            case NoteKind.Waver:
            {
                for (int i = 0; i < count; i++)
                {
                    double spread = count == 1 ? 0 : note.Spread * (i / (double)(count - 1) - 0.5);
                    double angle = note.Angle + spread;
                    Cx forward = Cx.FromPolar(SpeedAt(note, i), angle);
                    Cx sideways = forward * Cx.Imaginary;

                    Bullet? bullet = _field.Spawn(proto, origin, MoveParams.Linear(forward), note.ColorValue,
                        scale: note.Scale);

                    if (bullet == null)
                    {
                        continue;
                    }

                    BulletField.AdjustSpawnTime(bullet, ageFrames);
                    ApplyCullMargin(bullet, note.CullMargin);

                    double phase = _rng.Randf() * Math.Tau;
                    double wobble = 0.55 + note.Curve * 40.0;
                    bullet.StaticAngle = false;

                    bullet.Rule = (b, t) =>
                    {
                        double offset = Math.Sin(t * 0.12 + phase) * wobble;
                        b.Move.Velocity = forward + sideways * offset;
                    };
                }

                break;
            }

            case NoteKind.Bouncer:
            {
                for (int i = 0; i < count; i++)
                {
                    double spread = count == 1 ? 0 : note.Spread * (i / (double)(count - 1) - 0.5);
                    double angle = note.Angle + spread;
                    Cx velocity = Cx.FromPolar(SpeedAt(note, i), angle);

                    Bullet? bullet = _field.Spawn(proto, origin, MoveParams.Linear(velocity), note.ColorValue,
                        flags: BulletFlags.NoGraze, scale: note.Scale);

                    if (bullet == null)
                    {
                        continue;
                    }

                    BulletField.AdjustSpawnTime(bullet, ageFrames);
                    ApplyCullMargin(bullet, note.CullMargin);

                    // Reflect off the playfield walls; Taisei has no bouncing bullet,
                    // so this is original, but it is worth having for variety.
                    // sides = left+right only; left/right = just that single wall;
                    // no_bottom also reflects the top but never the bottom.
                    string bounceMode = note.Bounce.ToLowerInvariant();
                    bool bounceLeft = bounceMode is "all" or "sides" or "left" or "no_bottom";
                    bool bounceRight = bounceMode is "all" or "sides" or "right" or "no_bottom";
                    bool bounceTop = bounceMode is "all" or "no_bottom";
                    bool bounceBottom = bounceMode == "all";
                    int bouncesLeft = note.Bounces;
                    // Bounces change the velocity direction, so the sprite angle must follow it.
                    bullet.StaticAngle = false;

                    bullet.Rule = (b2, _) =>
                    {
                        if (bouncesLeft == 0)
                        {
                            return;
                        }

                        Cx v = b2.Move.Velocity;
                        double margin = b2.CullMargin;
                        bool changed = false;

                        if ((bounceLeft && b2.Pos.X < margin && v.X < 0)
                            || (bounceRight && b2.Pos.X > Constants.ViewportW - margin && v.X > 0))
                        {
                            v = new Cx(-v.X, v.Y);
                            changed = true;

                            if (bouncesLeft > 0)
                            {
                                bouncesLeft--;
                            }
                        }

                        if (bouncesLeft != 0)
                        {
                            if (bounceTop && b2.Pos.Y < margin && v.Y < 0)
                            {
                                v = new Cx(v.X, -v.Y);
                                changed = true;

                                if (bouncesLeft > 0)
                                {
                                    bouncesLeft--;
                                }
                            }

                            if (bouncesLeft != 0 && bounceBottom && b2.Pos.Y > Constants.ViewportH - margin && v.Y > 0)
                            {
                                v = new Cx(v.X, -v.Y);
                                changed = true;

                                if (bouncesLeft > 0)
                                {
                                    bouncesLeft--;
                                }
                            }
                        }

                        if (changed)
                        {
                            b2.Move.Velocity = v;
                        }
                    };

                    bullet.Timeout = note.Life > 0 ? note.Life : 300;
                }

                break;
            }

            case NoteKind.Grower:
            {
                for (int i = 0; i < Math.Max(1, count / 4); i++)
                {
                    double angle = note.Angle + _rng.RandfRange(-note.Spread * 0.5f, note.Spread * 0.5f);
                    Bullet? bullet = _field.Spawn(proto, origin,
                        MoveParams.Linear(Cx.FromPolar(SpeedAt(note, i), angle)), note.ColorValue, scale: note.Scale);

                    if (bullet == null)
                    {
                        continue;
                    }

                    BulletField.AdjustSpawnTime(bullet, ageFrames);
                    ApplyCullMargin(bullet, note.CullMargin);

                    // growth= is scale gained per second (converted to legacy 60 Hz
                    // frames here). Without growth=, keep the historical default or
                    // legacy curve= rate (curve * 30 per frame).
                    double growth = note.Growth >= 0f
                        ? note.Growth / 60.0
                        : (note.Curve > 0 ? note.Curve * 30.0 : 0.012);

                    double baseScale = note.Scale > 0f ? note.Scale : 1.0;
                    double maxScale = baseScale * (note.MaxScale >= 1f ? note.MaxScale : 2.6);

                    bullet.Rule = (b, t) =>
                    {
                        b.Scale = Math.Min(maxScale, baseScale * (1.0 + t * growth));
                    };
                }

                break;
            }
        }
    }
}
