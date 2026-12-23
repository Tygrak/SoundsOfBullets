using Godot;

namespace SoundOfBullets.UI;

/// <summary>
/// Animated vector backdrop for the main menu: a dense neon rhythm-game
/// dashboard with drifting speed bands, rotating record rings, shimmering
/// halftone dots, beat-grid hairlines, floating particles and marquee pulses.
/// Everything is drawn procedurally so it stays crisp at 800x600.
/// </summary>
public partial class MenuBackdrop : Control
{
    private float _time;
    private readonly Vector2[] _band1 = new Vector2[4];
    private readonly Vector2[] _band2 = new Vector2[4];
    private readonly Vector2[] _band3 = new Vector2[4];

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        Resized += QueueRedraw;
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree())
        {
            return;
        }

        _time = (_time + (float)delta) % 3600f;
        QueueRedraw();
    }

    public override void _Draw()
    {
        Vector2 s = Size;

        if (s.X < 1f || s.Y < 1f)
        {
            return;
        }

        float t = _time;
        DrawRect(new Rect2(Vector2.Zero, s), new Color(0.035f, 0.03f, 0.075f, 1f));

        // Slow ambient glow pockets behind the panels.
        float glow = 0.5f + 0.5f * Mathf.Sin(t * 0.7f);
        DrawCircle(new Vector2(s.X * 0.86f, s.Y * 0.16f), 230f + glow * 12f,
            new Color(0.95f, 0.22f, 0.58f, 0.045f + glow * 0.018f), true, -1f, true);
        DrawCircle(new Vector2(s.X * 0.08f, s.Y * 0.86f), 190f + (1f - glow) * 10f,
            new Color(0.2f, 0.82f, 0.95f, 0.04f + (1f - glow) * 0.015f), true, -1f, true);

        DrawSpeedBands(s, t);
        DrawRecordRings(s, t);
        DrawHalftone(s, t);
        DrawBeatGrid(s, t);
        DrawParticles(s, t);

        // Clean static edge accents.
        DrawRect(new Rect2(0f, 0f, s.X, 4f), new Color(1f, 0.3f, 0.58f, 0.85f));
        DrawRect(new Rect2(0f, s.Y - 4f, s.X, 4f), new Color(0.25f, 0.9f, 0.92f, 0.75f));
    }

    private void DrawSpeedBands(Vector2 s, float t)
    {
        float drift1 = Mathf.Sin(t * 0.42f) * 20f;
        float drift2 = Mathf.Sin(t * 0.31f + 1.2f) * 26f;
        float drift3 = Mathf.Cos(t * 0.46f) * 16f;
        float pulse = 0.5f + 0.5f * Mathf.Sin(t * 0.9f);

        _band1[0] = new Vector2(s.X * 0.52f + drift1, 0f);
        _band1[1] = new Vector2(s.X + drift1, 0f);
        _band1[2] = new Vector2(s.X + drift1, s.Y * 0.62f);
        _band1[3] = new Vector2(s.X * 0.78f + drift1, s.Y * 0.62f);
        DrawColoredPolygon(_band1, new Color(0.98f, 0.16f, 0.5f, 0.13f + pulse * 0.045f));

        _band2[0] = new Vector2(s.X * 0.34f + drift2, 0f);
        _band2[1] = new Vector2(s.X * 0.43f + drift2, 0f);
        _band2[2] = new Vector2(s.X * 0.9f + drift2, s.Y);
        _band2[3] = new Vector2(s.X * 0.81f + drift2, s.Y);
        DrawColoredPolygon(_band2, new Color(0.25f, 0.9f, 0.95f, 0.085f + (1f - pulse) * 0.035f));

        _band3[0] = new Vector2(0f, s.Y * 0.52f + drift3);
        _band3[1] = new Vector2(s.X * 0.3f + drift3, s.Y * 0.52f + drift3);
        _band3[2] = new Vector2(s.X * 0.14f + drift3, s.Y + drift3);
        _band3[3] = new Vector2(0f, s.Y + drift3);
        DrawColoredPolygon(_band3, new Color(0.25f, 0.9f, 0.95f, 0.1f + pulse * 0.04f));
    }

    private void DrawRecordRings(Vector2 s, float t)
    {
        Vector2 disc = new(s.X * 0.9f, s.Y * 0.27f);

        DrawRing(disc, 250f, 84, t * 0.18f, 4, 0.42f,
            new Color(0.98f, 0.3f, 0.68f, 0.14f), 2f);
        DrawRing(disc, 196f, 72, -t * 0.27f, 3, 0.55f,
            new Color(0.3f, 0.9f, 0.97f, 0.14f), 1.4f);
        DrawRing(disc, 130f, 56, t * 0.38f, 3, 0.7f,
            new Color(0.98f, 0.78f, 0.38f, 0.12f), 1.2f);
        DrawRing(disc, 62f, 40, -t * 0.55f, 2, 0.9f,
            new Color(0.98f, 0.3f, 0.68f, 0.17f), 1.2f);

        // Orbiting pinpoints on each record groove.
        DrawOrbit(disc, 250f, t * 0.18f + 0.4f,
            new Color(1f, 0.55f, 0.82f, 0.55f), 3.2f);
        DrawOrbit(disc, 196f, -t * 0.27f + 2.1f,
            new Color(0.45f, 0.95f, 1f, 0.5f), 2.6f);
        DrawOrbit(disc, 130f, t * 0.38f + 4.2f,
            new Color(1f, 0.85f, 0.5f, 0.45f), 2.2f);
    }

    private void DrawRing(Vector2 centre, float radius, int points, float rotation,
        int segments, float arcFraction, Color color, float width)
    {
        float sweep = Mathf.Tau / segments;

        for (int i = 0; i < segments; i++)
        {
            float start = rotation + i * sweep;
            DrawArc(centre, radius, start, start + sweep * arcFraction, points / segments + 8,
                color, width, true);
        }
    }

    private void DrawOrbit(Vector2 centre, float radius, float angle, Color color, float dot)
    {
        Vector2 p = centre + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
        DrawCircle(p, dot * 3.2f, new Color(color.R, color.G, color.B, color.A * 0.18f), true, -1f, true);
        DrawCircle(p, dot, color, true, -1f, true);
    }

    private void DrawHalftone(Vector2 s, float t)
    {
        for (int gy = 0; gy < 6; gy++)
        {
            for (int gx = 0; gx < 9; gx++)
            {
                float wave = 0.5f + 0.5f * Mathf.Sin(t * 2.1f - gx * 0.38f - gy * 0.27f);
                float x = s.X - 24f - gx * 22f + Mathf.Sin(t * 0.5f + gy * 0.4f) * 2.2f;
                float y = 70f + gy * 22f + Mathf.Cos(t * 0.45f + gx * 0.3f) * 1.8f;
                float r = Mathf.Max(0.9f, (3.2f - gx * 0.24f) * (0.72f + wave * 0.45f));
                DrawCircle(new Vector2(x, y), r,
                    new Color(0.95f, 0.35f, 0.72f, 0.08f + wave * 0.15f), true, -1f, true);
            }
        }
    }

    private void DrawBeatGrid(Vector2 s, float t)
    {
        float slide = (t * 26f) % 72f;
        float pulse = 0.5f + 0.5f * Mathf.Sin(t * 1.6f);

        for (int i = -2; i < 10; i++)
        {
            float x = i * 72f + slide;
            Vector2 a = new(x, s.Y * 0.5f);
            Vector2 b = new(x + 170f, s.Y);
            DrawLine(a, b, new Color(0.65f, 0.55f, 1f, 0.045f + pulse * 0.04f), 1f);
        }
    }

    private void DrawParticles(Vector2 s, float t)
    {
        float spanY = s.Y + 80f;

        for (int i = 0; i < 30; i++)
        {
            float speed = 8f + (i % 5) * 4.2f;
            float y = s.Y + 40f - ((t * speed + i * 61.7f) % spanY);
            float xBase = 30f + (i * 127.3f) % Mathf.Max(80f, s.X - 60f);
            float x = xBase + Mathf.Sin(t * 0.42f + i * 1.71f) * 16f;

            if (i % 5 == 0)
            {
                float r = 3.4f + Mathf.Sin(t * 1.3f + i) * 0.8f;
                DrawCircle(new Vector2(x, y), r * 3.6f,
                    new Color(0.95f, 0.35f, 0.72f, 0.055f), true, -1f, true);
                DrawCircle(new Vector2(x, y), r,
                    new Color(1f, 0.58f, 0.82f, 0.42f), true, -1f, true);
            }
            else
            {
                bool pink = i % 2 == 0;
                Color c = pink
                    ? new Color(1f, 0.45f, 0.75f, 0.24f)
                    : new Color(0.35f, 0.9f, 0.98f, 0.22f);
                DrawCircle(new Vector2(x, y), 1.2f + (i % 3) * 0.4f, c, true, -1f, true);
            }
        }
    }

}
