using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.Game;

/// <summary>
/// Bullet pattern helpers built on Taisei's movement primitives.
///
/// Each helper demonstrates one of the movement types from
/// <see cref="MoveParams"/>:
/// <list type="bullet">
/// <item><description><b>Ring / Fan</b> - <c>move_asymptotic_simple()</c>, the classic danmaku burst that starts fast and settles.</description></item>
/// <item><description><b>CurvedFan</b> - a per-frame rule that rotates the velocity, producing circular arcs.</description></item>
/// <item><description><b>Homing</b> - <c>move_towards()</c> steering, bent by the attraction term.</description></item>
/// <item><description><b>AcceleratingRays</b> - <c>move_accelerated()</c> growth.</description></item>
/// </list>
/// </summary>
public static class Patterns
{
    private static readonly Action<Bullet, int> HomingRule = ApplyHoming;

    private static void ApplyHoming(Bullet bullet, int time)
    {
        if (time > bullet.HomingFrames || bullet.HomingTarget == null)
        {
            return;
        }

        Cx? aim = bullet.HomingTarget.Invoke();

        if (aim == null)
        {
            // Nothing to home in on: fly straight. (Never leave a bullet
            // orbiting a stale point.)
            return;
        }

        Cx delta = aim.Value - bullet.Pos;

        if (delta.Abs2 < 4.0)
        {
            return;
        }

        double current = bullet.Move.Velocity.Arg;
        double wanted = delta.Arg;
        double diff = wanted - current;

        // Wrap to [-PI, PI] so the bullet turns the short way around.
        while (diff > Math.PI) diff -= Math.Tau;
        while (diff < -Math.PI) diff += Math.Tau;

        double step = Math.Clamp(diff, -bullet.HomingTurnRate, bullet.HomingTurnRate);
        bullet.Move.Velocity = Cx.FromPolar(bullet.HomingSpeed, current + step);
    }

    public static void Ring(BulletField field, Cx pos, int count, double speed, Color color,
        double phase = 0.0, BulletProto? proto = null, double boost = 2.0, double scale = 1.0,
        double cullMargin = 0.0, double spawnAgeFrames = 1.0, IReadOnlyList<float>? speeds = null)
    {
        proto ??= BulletProto.Ball;

        for (int i = 0; i < count; i++)
        {
            double shotSpeed = speeds != null && i < speeds.Count ? speeds[i] : speed;
            double angle = phase + Math.Tau * i / count;
            Bullet? bullet = field.Spawn(proto, pos, MoveParams.AsymptoticSimple(Cx.FromPolar(shotSpeed, angle), boost),
                color, scale: scale);

            if (bullet != null && cullMargin > 0)
            {
                bullet.CullMargin = Math.Max(bullet.CullMargin, cullMargin);
            }

            if (spawnAgeFrames != 1.0)
            {
                BulletField.AdjustSpawnTime(bullet, spawnAgeFrames);
            }
        }
    }

    public static void Fan(BulletField field, Cx pos, Cx target, int count, double spread, double speed,
        Color color, BulletProto? proto = null, double boost = 2.0, double scale = 1.0,
        double cullMargin = 0.0, double spawnAgeFrames = 1.0, IReadOnlyList<float>? speeds = null)
    {
        proto ??= BulletProto.Rice;
        double baseAngle = (target - pos).Arg;

        for (int i = 0; i < count; i++)
        {
            double shotSpeed = speeds != null && i < speeds.Count ? speeds[i] : speed;
            double t = count == 1 ? 0.5 : i / (double)(count - 1);
            double angle = baseAngle - spread * 0.5 + spread * t;
            Bullet? bullet = field.Spawn(proto, pos, MoveParams.AsymptoticSimple(Cx.FromPolar(shotSpeed, angle), boost),
                color, scale: scale);

            if (bullet != null && cullMargin > 0)
            {
                bullet.CullMargin = Math.Max(bullet.CullMargin, cullMargin);
            }

            if (spawnAgeFrames != 1.0)
            {
                BulletField.AdjustSpawnTime(bullet, spawnAgeFrames);
            }
        }
    }

    public static void Spiral(BulletField field, Cx pos, double angle, double speed, Color color,
        BulletProto? proto = null, double scale = 1.0)
    {
        proto ??= BulletProto.Ball;
        field.Spawn(proto, pos, MoveParams.Linear(Cx.FromPolar(speed, angle)), color, scale: scale);
    }

    /// <summary>
    /// Bullets whose velocity is rotated by <paramref name="curvature"/> radians
    /// every frame, giving circular arcs. This is the equivalent of Taisei's
    /// custom projectile rule <c>p-&gt;move.velocity *= cdir(k)</c>.
    /// </summary>
    public static void CurvedFan(BulletField field, Cx pos, int count, double spread, double speed,
        double curvature, double baseAngle, Color color, BulletProto? proto = null)
    {
        proto ??= BulletProto.Crystal;
        Cx rotor = Cx.Direction(curvature);

        for (int i = 0; i < count; i++)
        {
            double t = count == 1 ? 0.5 : i / (double)(count - 1);
            double angle = baseAngle - spread * 0.5 + spread * t;

            Bullet? b = field.Spawn(proto, pos, MoveParams.Linear(Cx.FromPolar(speed, angle)), color);
            if (b == null)
            {
                continue;
            }

            b.Rule = (bullet, _) => { bullet.Move.Velocity *= rotor; };
        }
    }

    /// <summary>
    /// Slow, homing bullets that chase the player for a while and then stop steering.
    ///
    /// Steering is <b>rate limited</b> and keeps the bullet's speed constant, so a
    /// bullet can never spiral itself to a standstill: if the target disappears the
    /// bullet simply continues on its current heading.
    /// </summary>
    public static void Homing(BulletField field, Cx pos, Func<Cx?> target, int count, double spread,
        double speed, double turnRate, int homingFrames, Color color, BulletProto? proto = null)
    {
        proto ??= BulletProto.Flea;
        Cx? aim = target?.Invoke();
        double baseAngle = aim.HasValue ? (aim.Value - pos).Arg : Math.PI * 0.5;

        for (int i = 0; i < count; i++)
        {
            double t = count == 1 ? 0.5 : i / (double)(count - 1);
            double angle = baseAngle - spread * 0.5 + spread * t;

            Steer(field, proto, pos, MoveParams.Linear(Cx.FromPolar(speed, angle)), target,
                speed, turnRate, homingFrames, color, BulletFlags.None, 1.0, 0.0);
        }
    }

    /// <summary>
    /// Spawns one projectile that steers towards <paramref name="target"/> with a
    /// maximum turn of <paramref name="turnRate"/> radians per frame while keeping
    /// the speed given by its initial velocity.
    ///
    /// This is the safe way to build a homing shot: <see cref="MoveParams.Towards"/>
    /// pulls on a *fixed* point, which makes a projectile crawl to a halt once it
    /// reaches the point it was aimed at. Rate-limited steering cannot do that, and
    /// when <paramref name="target"/> returns <c>null</c> (no enemy left, player dead)
    /// the projectile just keeps its heading and flies off, rather than stalling.
    /// </summary>
    public static Bullet? Steer(
        BulletField field,
        BulletProto proto,
        Cx pos,
        MoveParams initialMove,
        Func<Cx?>? target,
        double speed,
        double turnRate,
        int homingFrames,
        Color color,
        BulletFlags flags = BulletFlags.None,
        double scale = 1.0,
        double damage = 0.0,
        BulletKind kind = BulletKind.Enemy,
        double timeout = 0.0)
    {
        Bullet? b = field.Spawn(proto, pos, initialMove, color, flags: flags, scale: scale,
            damage: damage, kind: kind, timeout: timeout);

        if (b == null)
        {
            return null;
        }

        b.HomingSpeed = speed;
        b.HomingTarget = target;
        b.HomingTurnRate = turnRate;
        b.HomingFrames = homingFrames;
        // Steering changes the heading, so cancel any rotation baked at spawn.
        b.StaticAngle = false;
        b.Rule = HomingRule;

        return b;
    }

    /// <summary>Rays that keep speeding up (<c>move_accelerated</c>).</summary>
    public static void AcceleratingRays(BulletField field, Cx pos, int count, double speed, double acceleration,
        Color color, double phase = 0.0, BulletProto? proto = null)
    {
        proto ??= BulletProto.Wave;

        for (int i = 0; i < count; i++)
        {
            double angle = phase + Math.Tau * i / count;
            field.Spawn(proto, pos, MoveParams.Accelerated(Cx.FromPolar(speed, angle), Cx.FromPolar(acceleration, angle)), color);
        }
    }

    /// <summary>Delay-free "shotgun" of pellets with slightly random targeting.</summary>
    public static void Scatter(BulletField field, Cx pos, Cx target, int count, double spread, double speed,
        Color color, RandomNumberGenerator rng, BulletProto? proto = null)
    {
        proto ??= BulletProto.Droplet;
        double baseAngle = (target - pos).Arg;

        for (int i = 0; i < count; i++)
        {
            double angle = baseAngle + rng.RandfRange((float)-spread * 0.5f, (float)spread * 0.5f);
            field.Spawn(proto, pos, MoveParams.AsymptoticSimple(Cx.FromPolar(speed, angle), 1.5), color);
        }
    }
}
