using System;
using Godot;

namespace SoundOfBullets.UI;

/// <summary>
/// Faint blob on the strip below the playfield indicating the boss's X position.
/// Drawn in the HUD so it sits outside the clipped playfield, in a colour only
/// slightly lighter than the surrounding bottom bar.
/// </summary>
public partial class BossPositionBlob : Control
{
    private const int Segments = 28;

    private float _bossX = 240f;
    private bool _drawn;
    private readonly Vector2[] _points = new Vector2[Segments];

    public float BossXForTest => _bossX;

    public void SetBossX(float x)
    {
        float clamped = Mathf.Clamp(x, 0f, Math.Max(1f, Size.X));

        if (_drawn && Math.Abs(clamped - _bossX) < 0.05f)
        {
            return;
        }

        _bossX = clamped;
        _drawn = true;
        QueueRedraw();
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _Draw()
    {
        Vector2 centre = new(_bossX, Size.Y * 0.5f);

        // Two soft ellipses: an almost-bottom-bar halo and a slightly brighter core.
        DrawBlob(centre, 17f, 6.5f, new Color(0.09f, 0.10f, 0.14f, 0.16f));
        DrawBlob(centre, 13f, 4.5f, new Color(0.11f, 0.12f, 0.17f, 0.34f));
    }

    private void DrawBlob(Vector2 centre, float radiusX, float radiusY, Color color)
    {
        for (int i = 0; i < Segments; i++)
        {
            float angle = MathF.Tau * i / Segments;
            _points[i] = centre + new Vector2(MathF.Cos(angle) * radiusX, MathF.Sin(angle) * radiusY);
        }

        DrawColoredPolygon(_points, color);
    }
}
