using System;
using SoundOfBullets.Core;

namespace SoundOfBullets.Game;

/// <summary>
/// Movement bounds for the autoplay bot: an inset playfield rectangle with
/// strongly rounded corners, so the bot can still dodge along the sides and
/// bottom but cannot tuck itself into the dead corners where humans rarely go.
/// Shared by the planner prediction and the actual movement clamp so they agree.
/// </summary>
public static class BotArena
{
    public const double MinX = 56.0;
    public const double MaxX = Constants.ViewportW - 56.0;
    public const double MinY = 120.0;
    public const double MaxY = Constants.ViewportH - 40.0;
    public const double CornerRadius = 150.0;

    public static Cx Clamp(Cx p)
    {
        ClampPoint(p.X, p.Y, out double x, out double y);
        return new Cx(x, y);
    }

    public static void ClampPoint(double x, double y, out double cx, out double cy)
    {
        x = Math.Clamp(x, MinX, MaxX);
        y = Math.Clamp(y, MinY, MaxY);

        const double c = CornerRadius;

        if (x < MinX + c && y > MaxY - c)
        {
            ClampCorner(MinX + c, MaxY - c, ref x, ref y);
        }
        else if (x > MaxX - c && y > MaxY - c)
        {
            ClampCorner(MaxX - c, MaxY - c, ref x, ref y);
        }
        else if (x < MinX + c && y < MinY + c)
        {
            ClampCorner(MinX + c, MinY + c, ref x, ref y);
        }
        else if (x > MaxX - c && y < MinY + c)
        {
            ClampCorner(MaxX - c, MinY + c, ref x, ref y);
        }

        cx = x;
        cy = y;
    }

    private static void ClampCorner(double centerX, double centerY, ref double x, ref double y)
    {
        double dx = x - centerX;
        double dy = y - centerY;
        double distanceSq = dx * dx + dy * dy;

        if (distanceSq <= CornerRadius * CornerRadius)
        {
            return;
        }

        double distance = Math.Sqrt(distanceSq);

        if (distance < 1e-9)
        {
            return;
        }

        x = centerX + dx / distance * CornerRadius;
        y = centerY + dy / distance * CornerRadius;
    }
}
