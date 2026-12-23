using Godot;

namespace SoundOfBullets.UI;

/// <summary>
/// Album-art box in the main-menu hero panel. Shows fetched album/game cover
/// artwork (cover-cropped to the square box) and falls back to a procedural neon
/// jacket while the lookup is running or when no cover can be found.
/// </summary>
public partial class MenuCover : Control
{
    private Texture2D? _cover;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        Resized += QueueRedraw;
        QueueRedraw();
    }

    public void SetCover(Texture2D? texture)
    {
        if (_cover == texture)
        {
            return;
        }

        _cover = texture;
        QueueRedraw();
    }

    public override void _Draw()
    {
        float w = Size.X;
        float h = Size.Y;

        if (w < 4f || h < 4f)
        {
            return;
        }

        if (_cover != null && _cover.GetWidth() > 0 && _cover.GetHeight() > 0)
        {
            DrawCover(_cover, w, h);
        }
        else
        {
            DrawFallback(w, h);
        }

        DrawFrame(w, h);
    }

    private void DrawCover(Texture2D texture, float w, float h)
    {
        DrawRect(new Rect2(0f, 0f, w, h), new Color(0.03f, 0.025f, 0.065f, 1f));

        float tw = texture.GetWidth();
        float th = texture.GetHeight();
        float scale = Mathf.Min(w / tw, h / th);
        float dw = tw * scale;
        float dh = th * scale;
        var dest = new Rect2((w - dw) * 0.5f, (h - dh) * 0.5f, dw, dh);

        // Contain rather than crop: portrait game covers (OMORI) keep their
        // logo and wide Steam headers (Z.A.T.O.) keep their full illustration.
        DrawTextureRect(texture, dest, false, Colors.White);
    }

    private void DrawFallback(float w, float h)
    {
        // Deep indigo base.
        DrawRect(new Rect2(0f, 0f, w, h), new Color(0.075f, 0.055f, 0.16f, 1f));

        // Diagonal magenta / cyan colour blocks.
        DrawColoredPolygon(new[]
        {
            new Vector2(w * 0.5f, 0f), new Vector2(w, 0f), new Vector2(w, h),
        }, new Color(0.95f, 0.2f, 0.52f, 0.9f));

        DrawColoredPolygon(new[]
        {
            new Vector2(0f, h * 0.58f), new Vector2(w * 0.62f, h),
            new Vector2(0f, h),
        }, new Color(0.18f, 0.82f, 0.9f, 0.85f));

        // Record disc, slightly off-centre.
        Vector2 c = new(w * 0.54f, h * 0.47f);
        float r = Mathf.Min(w, h) * 0.3f;
        DrawCircle(c, r, new Color(0.035f, 0.03f, 0.075f, 0.95f), true, -1f, true);
        DrawArc(c, r, 0f, Mathf.Tau, 56, new Color(0.98f, 0.48f, 0.75f, 0.9f), 2f, true);
        DrawArc(c, r * 0.76f, 0f, Mathf.Tau, 44, new Color(0.3f, 0.92f, 0.96f, 0.55f), 1.2f, true);
        DrawArc(c, r * 0.52f, 0f, Mathf.Tau, 36, new Color(0.98f, 0.8f, 0.4f, 0.5f), 1f, true);
        DrawCircle(c, r * 0.18f, new Color(0.98f, 0.88f, 0.62f, 1f), true, -1f, true);

        // Small starburst tick marks in the corner.
        Vector2 burst = new(w * 0.18f, h * 0.18f);

        for (int i = 0; i < 8; i++)
        {
            float a = i * Mathf.Pi / 4f;
            Vector2 d = new(Mathf.Cos(a), Mathf.Sin(a));
            DrawLine(burst + d * 5f, burst + d * 15f, new Color(1f, 0.95f, 0.8f, 0.8f), 1.6f, true);
        }
    }

    private void DrawFrame(float w, float h)
    {
        DrawRect(new Rect2(0f, 0f, w, h), new Color(0.98f, 0.45f, 0.72f, 0.85f), false, 1.5f);
        DrawRect(new Rect2(4f, 4f, w - 8f, h - 8f), new Color(0.25f, 0.9f, 0.95f, 0.28f), false, 1f);
    }
}
