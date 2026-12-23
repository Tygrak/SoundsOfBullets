using System;
using Godot;

namespace SoundOfBullets.UI;

/// <summary>
/// Small vector cogwheel drawn for the main menu's Options button, so the icon
/// does not depend on an emoji/symbol glyph from the UI font.
/// </summary>
public partial class GearIcon : Control
{
    private static readonly Color Ink = new(0.84f, 0.91f, 0.98f, 0.96f);
    private static readonly Color Hole = new(0.07f, 0.10f, 0.16f, 1f);

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _Draw()
    {
        Vector2 centre = Size * 0.5f;
        const float ringRadius = 5.8f;
        const float toothOuter = 8.8f;
        const float toothWidth = 2.7f;
        const int teeth = 8;

        for (int i = 0; i < teeth; i++)
        {
            float angle = MathF.Tau * i / teeth;
            Vector2 direction = new(MathF.Cos(angle), MathF.Sin(angle));
            DrawLine(centre + direction * 4.8f, centre + direction * toothOuter,
                Ink, toothWidth, antialiased: true);
        }

        DrawCircle(centre, ringRadius, Ink, filled: true, antialiased: true);
        DrawCircle(centre, 2.35f, Hole, filled: true, antialiased: true);
    }
}
