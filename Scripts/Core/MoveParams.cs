using System;
using SoundOfBullets.Core;

namespace SoundOfBullets.Core;

/// <summary>
/// Generalized projectile movement, ported 1:1 from Taisei's <c>src/move.c</c>
/// (MIT licensed, see THIRD_PARTY/taisei-COPYING.txt).
///
/// Every projectile advances by its current velocity, then the velocity is
/// updated as:
/// <code>
/// velocity = acceleration + retention * velocity
/// velocity += attraction * (attraction_point - pos)
/// </code>
/// A trajectory is therefore fully described by these six values.
/// </summary>
public struct MoveParams
{
    public Cx Velocity;
    public Cx Acceleration;
    public Cx Retention;
    public Cx Attraction;
    public Cx AttractionPoint;
    public double AttractionExponent;

    /// <summary>Constant velocity.</summary>
    public static MoveParams Linear(Cx velocity) => new()
    {
        Velocity = velocity,
        Retention = Cx.One,
    };

    /// <summary>Constant acceleration (velocity grows without bound).</summary>
    public static MoveParams Accelerated(Cx velocity, Cx acceleration) => new()
    {
        Velocity = velocity,
        Acceleration = acceleration,
        Retention = Cx.One,
    };

    /// <summary>
    /// Velocity exponentially approaches <paramref name="targetVelocity"/> while
    /// <paramref name="retention"/> is applied each frame.
    /// </summary>
    public static MoveParams Asymptotic(Cx velocity, Cx targetVelocity, Cx retention) => new()
    {
        Velocity = velocity,
        Acceleration = targetVelocity * (Cx.One - retention),
        Retention = retention,
    };

    /// <summary>Asymptotic movement that halves the distance to the target velocity every <paramref name="halflife"/> frames.</summary>
    public static MoveParams AsymptoticHalflife(Cx velocity, Cx targetVelocity, double halflife)
    {
        double retention = Math.Pow(2.0, -1.0 / halflife);
        return Asymptotic(velocity, targetVelocity, new Cx(retention, 0));
    }

    /// <summary>
    /// The classic danmaku "burst": the projectile starts faster than its target
    /// velocity (by <paramref name="boostFactor"/>) and settles into it with the
    /// historical retention of 0.8.
    /// </summary>
    public static MoveParams AsymptoticSimple(Cx velocity, double boostFactor)
    {
        const double retention = 0.8;
        return Asymptotic(velocity * (1.0 + boostFactor), velocity, new Cx(retention, 0));
    }

    /// <summary>Steer towards a (usually moving) point. This is Taisei's homing movement.</summary>
    public static MoveParams Towards(Cx velocity, Cx target, Cx attraction) => new()
    {
        Velocity = velocity,
        Attraction = attraction,
        AttractionPoint = target,
        AttractionExponent = 1.0,
    };

    /// <summary>Like <see cref="Towards"/> but the first step is already applied (used when the origin is known).</summary>
    public static MoveParams FromTowards(Cx origin, Cx target, Cx attraction)
    {
        MoveParams m = Towards(Cx.Zero, target, attraction);
        m.Update(ref origin);
        return m;
    }

    /// <summary><see cref="Towards"/> with a configurable falloff exponent.</summary>
    public static MoveParams TowardsExp(Cx velocity, Cx target, Cx attraction, double exponent) => new()
    {
        Velocity = velocity,
        Attraction = attraction,
        AttractionPoint = target,
        AttractionExponent = exponent,
    };

    /// <summary>Just bleed off speed (retention &lt; 1) without an explicit target.</summary>
    public static MoveParams Dampen(Cx velocity, Cx retention) => new()
    {
        Velocity = velocity,
        Retention = retention,
    };

    /// <summary>
    /// Advance <paramref name="pos"/> by one physics tick. All rates inside
    /// MoveParams are in legacy 60 Hz frames (px/frame, retention per frame); with
    /// physics at 120 Hz the tick is a fractional <see cref="Sim.TickScale"/> step,
    /// using the exact fractional recurrence for asymptotic/linear motion so real
    /// time and the 60 Hz trajectory are preserved.
    /// </summary>
    public Cx Update(ref Cx pos)
    {
        double dt = Sim.TickScale;

        if (!Attraction.IsZero)
        {
            // Homing / steering: a smooth fractional update in legacy frame units.
            Cx appliedAttract = Velocity * dt;
            pos += appliedAttract;

            Cx rDt = Pow(Retention, dt);
            Velocity = Acceleration * dt + rDt * Velocity;
            Cx toTarget = AttractionPoint - pos;

            if (AttractionExponent == 1.0)
            {
                Velocity += Attraction * toTarget;
            }
            else if (!toTarget.IsZero)
            {
                double m = Math.Pow(toTarget.Abs2, 0.5 * AttractionExponent - 0.5);
                Velocity += Attraction * (toTarget * m);
            }

            return appliedAttract;
        }

        Cx oneMinusR = Cx.One - Retention;

        if (oneMinusR.Abs2 < 1e-12)
        {
            // Linear, or linear with constant acceleration.
            Cx appliedLinear = Velocity * dt;
            pos += appliedLinear;

            if (!Acceleration.IsZero)
            {
                Velocity += Acceleration * dt;
            }

            return appliedLinear;
        }

        if (Retention.Abs2 < 1e-12)
        {
            // Dampen-to-zero per frame: settle smoothly over the tick.
            Cx appliedDamp = Velocity * dt;
            pos += appliedDamp;
            Velocity = Acceleration * dt;
            return appliedDamp;
        }

        // General asymptotic motion: v* = A/(1-R), v(t)=v* + R^t (v-v*),
        // displacement over dt = dt*v* + (1-R^dt)/(1-R) (v-v*).
        Cx vStar = Acceleration / oneMinusR;
        Cx dv = Velocity - vStar;
        Cx rDtGeneral = Pow(Retention, dt);
        Cx factor = (Cx.One - rDtGeneral) / oneMinusR;
        Cx applied = vStar * dt + dv * factor;
        pos += applied;
        Velocity = vStar + dv * rDtGeneral;
        return applied;
    }

    private static Cx Pow(Cx value, double exponent)
    {
        if (Math.Abs(value.Y) < 1e-12 && value.X >= 0.0)
        {
            return new Cx(Math.Pow(value.X, exponent), 0.0);
        }

        if (value.IsZero)
        {
            return Cx.Zero;
        }

        double magnitude = Math.Pow(value.Abs, exponent);
        double angle = value.Arg * exponent;
        return new Cx(magnitude * Math.Cos(angle), magnitude * Math.Sin(angle));
    }

    /// <summary>Legacy full 60 Hz frame step (used by diagnostics/tests).</summary>
    public Cx UpdateLegacyFrame(ref Cx pos)
    {
        Cx appliedVelocity = Velocity;
        pos += appliedVelocity;

        Velocity = Acceleration + Retention * Velocity;

        if (!Attraction.IsZero)
        {
            Cx toTarget = AttractionPoint - pos;

            if (AttractionExponent == 1.0)
            {
                Velocity += Attraction * toTarget;
            }
            else if (!toTarget.IsZero)
            {
                double m = Math.Pow(toTarget.Abs2, 0.5 * AttractionExponent - 0.5);
                Velocity += Attraction * (toTarget * m);
            }
        }

        return appliedVelocity;
    }
}
