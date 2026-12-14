using System;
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

    public ChartPlayer(BulletField field)
    {
        _field = field;
        _rng.Seed = 0xC0DE_1234;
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
        _clock = startTime;
        FiredNotes = 0;
    }

    /// <summary>
    /// Jumps the play head. Notes before the new time are skipped (they already
    /// "happened"), so scrubbing backwards does not replay the whole chart.
    /// </summary>
    public void Seek(float time)
    {
        _clock = time;
        _cursor = _chart?.NoteIndexAfter(time) ?? 0;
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
        int guard = 0;

        while (_cursor < _chart.Notes.Count && _chart.Notes[_cursor].Time <= due && guard++ < 128)
        {
            Spawn(_chart.Notes[_cursor], playerPos);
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

    private void Spawn(ChartNote note, Cx playerPos)
    {
        BulletProto proto = BulletProto.ByName(note.Proto);
        Cx origin = note.FromBoss && Emitter?.Invoke() is Cx boss
            ? boss + new Cx(note.BossOffsetX, note.BossOffsetY)
            : note.Origin;
        int count = Math.Clamp(note.Count, 1, 96);

        switch (note.Kind)
        {
            case NoteKind.Ring:
            {
                Patterns.Ring(_field, origin, count, note.Speed, note.ColorValue, note.Angle, proto, boost: 1.8);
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

                Patterns.Fan(_field, origin, aim, count, note.Spread, note.Speed, note.ColorValue, proto, boost: 1.6);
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
                double travelFrames = Math.Ceiling(720.0 / Math.Max(0.2, note.Speed)) + 30.0;
                int streamTimeout = (int)Math.Clamp(travelFrames, 150.0, 3200.0);

                for (int i = 0; i < count; i++)
                {
                    double angle = baseAngle + _rng.RandfRange(-note.Spread * 0.5f, note.Spread * 0.5f);
                    _field.Spawn(
                        proto,
                        origin,
                        MoveParams.Linear(Cx.FromPolar(note.Speed, angle)),
                        note.ColorValue,
                        flags: BulletFlags.NoGraze,
                        timeout: streamTimeout);
                }

                break;
            }

            case NoteKind.Homing:
            {
                Func<Cx?> acquire = Target ?? (() => playerPos);
                Cx aim = acquire() ?? playerPos;

                for (int i = 0; i < count; i++)
                {
                    double t = count == 1 ? 0.5 : i / (double)(count - 1);
                    double angle = (aim - origin).Arg + note.AimOffset
                                   - note.Spread * 0.5 + note.Spread * t;

                    Patterns.Steer(
                        _field,
                        proto,
                        origin,
                        MoveParams.Linear(Cx.FromPolar(note.Speed, angle)),
                        acquire,
                        speed: note.Speed,
                        turnRate: note.Turn,
                        homingFrames: (int)note.Life,
                        color: note.ColorValue,
                        timeout: (int)(note.Life * 2.5f));
                }

                break;
            }

            case NoteKind.Bloom:
            {
                for (int arm = 0; arm < count; arm++)
                {
                    double angle = Math.Tau * arm / count + note.Angle;

                    Bullet? bullet = _field.Spawn(
                        proto,
                        origin,
                        MoveParams.Linear(Cx.FromPolar(note.Speed, angle)),
                        note.ColorValue,
                        flags: BulletFlags.NoGraze);

                    if (bullet != null && note.Curve != 0f)
                    {
                        double rate = (arm % 2 == 0 ? 1 : -1) * note.Curve;
                        bullet.Rule = (b, _) => b.Move.Velocity *= Cx.Direction(rate);
                    }
                }

                break;
            }

            case NoteKind.Spiral:
            {
                for (int i = 0; i < count; i++)
                {
                    double angle = note.Angle + note.Spread * i;
                    _field.Spawn(
                        proto,
                        origin,
                        MoveParams.Linear(Cx.FromPolar(note.Speed, angle)),
                        note.ColorValue,
                        flags: BulletFlags.NoGraze);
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
                // Each bullet bursts into a small ring when its timer runs out.
                int pieces = Math.Clamp(note.Count, 2, 16);

                for (int i = 0; i < Math.Max(1, count / 4); i++)
                {
                    double angle = note.Angle + _rng.RandfRange(-note.Spread * 0.5f, note.Spread * 0.5f);
                    Bullet? bullet = _field.Spawn(proto, origin,
                        MoveParams.AsymptoticSimple(Cx.FromPolar(note.Speed, angle), 1.2),
                        note.ColorValue);

                    if (bullet == null)
                    {
                        continue;
                    }

                    bullet.Rule = (b, t) =>
                    {
                        if (t < 45)
                        {
                            return;
                        }

                        b.Alive = false;

                        for (int k = 0; k < pieces; k++)
                        {
                            double a = Math.Tau * k / pieces;
                            _field.Spawn(proto, b.Pos,
                                MoveParams.Linear(Cx.FromPolar(note.Speed * 0.8, a)),
                                note.ColorValue,
                                timeout: 200);
                        }
                    };

                    bullet.Timeout = 46;
                }

                break;
            }

            case NoteKind.Waver:
            {
                for (int i = 0; i < count; i++)
                {
                    double spread = count == 1 ? 0 : note.Spread * (i / (double)(count - 1) - 0.5);
                    double angle = note.Angle + spread;
                    Cx forward = Cx.FromPolar(note.Speed, angle);
                    Cx sideways = forward * Cx.Imaginary;

                    Bullet? bullet = _field.Spawn(proto, origin, MoveParams.Linear(forward), note.ColorValue);

                    if (bullet == null)
                    {
                        continue;
                    }

                    double phase = _rng.Randf() * Math.Tau;
                    double wobble = 0.55 + note.Curve * 40.0;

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
                    Cx velocity = Cx.FromPolar(note.Speed, angle);

                    Bullet? bullet = _field.Spawn(proto, origin, MoveParams.Linear(velocity), note.ColorValue,
                        flags: BulletFlags.NoGraze);

                    if (bullet == null)
                    {
                        continue;
                    }

                    // Reflect off the playfield walls; Taisei has no bouncing bullet,
                    // so this is original, but it is worth having for variety.
                    bullet.Rule = (b2, _) =>
                    {
                        Cx v = b2.Move.Velocity;
                        double margin = b2.CullMargin;

                        if (b2.Pos.X < margin && v.X < 0 || b2.Pos.X > Constants.ViewportW - margin && v.X > 0)
                        {
                            v = new Cx(-v.X, v.Y);
                        }

                        if (b2.Pos.Y < margin && v.Y < 0
                            || b2.Pos.Y > Constants.ViewportH - margin && v.Y > 0)
                        {
                            v = new Cx(v.X, -v.Y);
                        }

                        b2.Move.Velocity = v;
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
                        MoveParams.Linear(Cx.FromPolar(note.Speed, angle)), note.ColorValue);

                    if (bullet == null)
                    {
                        continue;
                    }

                    double growth = note.Curve > 0 ? note.Curve * 30.0 : 0.012;

                    bullet.Rule = (b, t) =>
                    {
                        b.Scale = Math.Min(2.6, 1.0 + t * growth);
                    };
                }

                break;
            }
        }
    }
}
