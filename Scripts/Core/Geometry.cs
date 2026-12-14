using System;
using SoundOfBullets.Core;

namespace SoundOfBullets.Core;

/// <summary>
/// Two-dimensional collision helpers, ported from Taisei's
/// <c>src/util/geometry.c</c> (MIT licensed).
///
/// Taisei models an enemy bullet as an <em>ellipse</em> whose axes are the
/// projectile's collision size and whose rotation follows the sprite. The player
/// is a point, but both the player and the bullet move every frame, so the test
/// is a swept segment against the ellipse.
/// </summary>
public static class Geometry
{
    /// <summary>
    /// Returns true when the segment [a, b] intersects the ellipse centred at the
    /// origin (Taisei passes projectile-relative coordinates).
    /// </summary>
    public static bool LineSegEllipseIntersect(Cx a, Cx b, Cx axes, double angle)
    {
        if (axes.X == axes.Y)
        {
            return LineSegCircleIntersect(a, b, axes.X * 0.5);
        }

        if (axes.X == 0.0 || axes.Y == 0.0 || double.IsNaN(axes.X) || double.IsNaN(axes.Y))
        {
            return false;
        }

        // Transform so the ellipse becomes a circle with the X axis as its diameter.
        double ratio = axes.X / axes.Y;
        Cx rotation = Cx.Direction(-angle);

        Cx ta = a * rotation;
        Cx tb = b * rotation;
        ta = new Cx(ta.X, ta.Y * ratio);
        tb = new Cx(tb.X, tb.Y * ratio);

        return ClosestPointDistanceSquared(ta, tb, Cx.Zero) <= (axes.X * 0.5) * (axes.X * 0.5);
    }

    public static bool LineSegCircleIntersect(Cx a, Cx b, double radius) =>
        ClosestPointDistanceSquared(a, b, Cx.Zero) <= radius * radius;

    /// <summary>Squared distance from the closest point on segment [a, b] to <paramref name="p"/>.</summary>
    public static double ClosestPointDistanceSquared(Cx a, Cx b, Cx p)
    {
        double f = ClosestFactor(b - a, a - p);
        Cx closest = Cx.Lerp(a, b, f);
        return (closest - p).Abs2;
    }

    /// <summary>
    /// Taisei's <c>lineseg_closest_factor_impl</c>: given the segment vector
    /// <paramref name="m"/> (a-&gt;b) and the vector <paramref name="v"/> from the
    /// point of interest to A, returns the clamped projection factor.
    /// </summary>
    private static double ClosestFactor(Cx m, Cx v)
    {
        double lm2 = m.Abs2;

        if (lm2 == 0.0)
        {
            return 0.0;
        }

        double f = -Cx.Dot(v, m) / lm2;
        return Math.Clamp(f, 0.0, 1.0);
    }
}
