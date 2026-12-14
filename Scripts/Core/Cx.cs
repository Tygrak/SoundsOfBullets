using System;

namespace SoundOfBullets.Core;

/// <summary>
/// Double-precision 2D vector that is also treated as a complex number.
/// This mirrors Taisei's <c>cmplx</c> type, including the complex-product <c>*</c>
/// operator, because the projectile movement code is written against it.
/// </summary>
public readonly struct Cx : IEquatable<Cx>
{
    public readonly double X;
    public readonly double Y;

    public Cx(double x, double y)
    {
        X = x;
        Y = y;
    }

    public static readonly Cx Zero = new(0, 0);
    /// <summary>Complex multiplicative identity, (1, 0).</summary>
    public static readonly Cx One = new(1, 0);
    /// <summary>Component-wise ones, (1, 1).</summary>
    public static readonly Cx Ones = new(1, 1);
    public static readonly Cx Imaginary = new(0, 1);

    public static Cx FromPolar(double length, double angle) =>
        new(length * Math.Cos(angle), length * Math.Sin(angle));

    /// <summary>Unit complex number for <paramref name="angle"/> (Taisei's <c>cdir</c>).</summary>
    public static Cx Direction(double angle) => new(Math.Cos(angle), Math.Sin(angle));

    public static Cx Exp(Cx z)
    {
        double e = Math.Exp(z.X);
        return new Cx(e * Math.Cos(z.Y), e * Math.Sin(z.Y));
    }

    public double Abs2 => X * X + Y * Y;
    public double Abs => Math.Sqrt(X * X + Y * Y);
    public double Arg => Math.Atan2(Y, X);
    public Cx Conj => new(X, -Y);
    public bool IsZero => X == 0.0 && Y == 0.0;

    public static double Dot(Cx a, Cx b) => a.X * b.X + a.Y * b.Y;
    public static double Cross(Cx a, Cx b) => a.X * b.Y - a.Y * b.X;

    /// <summary>Component-wise clamp (Taisei's <c>cwclamp</c>).</summary>
    public static Cx Clamp(Cx v, Cx min, Cx max) =>
        new(Math.Clamp(v.X, min.X, max.X), Math.Clamp(v.Y, min.Y, max.Y));

    public static Cx Lerp(Cx a, Cx b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    public static Cx operator +(Cx a, Cx b) => new(a.X + b.X, a.Y + b.Y);
    public static Cx operator -(Cx a, Cx b) => new(a.X - b.X, a.Y - b.Y);
    public static Cx operator -(Cx a) => new(-a.X, -a.Y);
    public static Cx operator *(Cx a, double s) => new(a.X * s, a.Y * s);
    public static Cx operator *(double s, Cx a) => new(a.X * s, a.Y * s);
    public static Cx operator /(Cx a, double s) => new(a.X / s, a.Y / s);

    /// <summary>Complex product (Taisei's <c>cmul</c>), not a component-wise one.</summary>
    public static Cx operator *(Cx a, Cx b) => new(a.X * b.X - a.Y * b.Y, a.X * b.Y + a.Y * b.X);

    /// <summary>Complex quotient (Taisei's <c>cdiv</c>).</summary>
    public static Cx operator /(Cx a, Cx b)
    {
        double d = b.Abs2;
        if (d == 0.0)
        {
            return Zero;
        }

        return new Cx((a.X * b.X + a.Y * b.Y) / d, (a.Y * b.X - a.X * b.Y) / d);
    }

    public static implicit operator Godot.Vector2(Cx v) => new((float)v.X, (float)v.Y);

    public bool Equals(Cx other) => X.Equals(other.X) && Y.Equals(other.Y);
    public override bool Equals(object? obj) => obj is Cx other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y);
    public static bool operator ==(Cx a, Cx b) => a.Equals(b);
    public static bool operator !=(Cx a, Cx b) => !a.Equals(b);
    public override string ToString() => $"({X:0.###}, {Y:0.###})";
}
