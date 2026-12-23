using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.Game;

/// <summary>
/// A Taisei projectile prototype: a sprite plus its display size and collision
/// size. The numbers are copied verbatim from Taisei's
/// <c>src/projectile_prototypes/basic.inc.h</c> and <c>player.inc.h</c>
/// (width, height, collision width, collision height, in playfield pixels).
///
/// Sizes are unaffected by the sprite's drawing scale: Taisei's sprites are
/// authored at 4x resolution and drawn at scale 0.25.
/// </summary>
public sealed class BulletProto
{
    private static int _nextId;

    public string Name { get; }
    public Cx Size { get; }
    public Cx CollisionSize { get; }
    public string TexturePath { get; }
    public double DrawScale { get; }
    public int FrameCount { get; }
    public double FrameRate { get; }

    /// <summary>Dense id, used to key the render batches cheaply.</summary>
    public int Id { get; }

    /// <summary>Enemy bullets use the mask-looking bullet shader; player shots are ordinary sprites.</summary>
    public bool UsesBulletShader { get; }

    private Texture2D? _texture;
    private Texture2D? _batchTexture;
    private readonly Dictionary<int, Texture2D> _frameTextures = new();
    private Vector2 _pixelSize = Vector2.Zero;
    private readonly Dictionary<Color, ShaderMaterial> _materials = new();

    private BulletProto(string name, Cx size, Cx collisionSize, double drawScale, bool bulletShader,
        int frameCount = 1, double frameRate = 0.0)
    {
        Id = _nextId++;
        Name = name;
        Size = size;
        CollisionSize = collisionSize;
        DrawScale = drawScale;
        UsesBulletShader = bulletShader;
        FrameCount = frameCount;
        FrameRate = frameRate;
        TexturePath = $"res://Assets/Bullets/{name}.webp";
    }

    public Texture2D Texture
    {
        get
        {
            if (_texture == null)
            {
                // Bullet masks ship as webp; the player-shot sprites are png.
                string path = ResourceLoader.Exists(TexturePath)
                    ? TexturePath
                    : TexturePath[..^5] + ".png";
                _texture = GD.Load<Texture2D>(path);
            }

            return _texture;
        }
    }

    /// <summary>Texture for one frame of an animated bullet (static bullets return <see cref="Texture"/>).</summary>
    public Texture2D TextureForFrame(int frame)
    {
        if (FrameCount <= 1 || frame <= 0)
        {
            return Texture;
        }

        frame %= FrameCount;

        if (!_frameTextures.TryGetValue(frame, out Texture2D? texture))
        {
            texture = GD.Load<Texture2D>($"res://Assets/Bullets/{Name}_{frame}.png");
            _frameTextures[frame] = texture;
        }

        return texture;
    }

    /// <summary>
    /// One texture for a whole render batch: the single sprite for static bullets, or
    /// all animation frames packed horizontally into one atlas so animated bullets can
    /// share a batch (and therefore a stable draw order) while only their UVs change.
    /// </summary>
    public Texture2D BatchTexture
    {
        get
        {
            if (FrameCount <= 1)
            {
                return Texture;
            }

            if (_batchTexture != null)
            {
                return _batchTexture;
            }

            Image? first = TextureForFrame(0).GetImage();

            if (first == null || first.IsEmpty())
            {
                return Texture;
            }

            int frameWidth = first.GetWidth();
            int frameHeight = first.GetHeight();
            Image.Format format = first.GetFormat();
            Image atlas = Image.CreateEmpty(frameWidth * FrameCount, frameHeight, false, format);
            atlas.Fill(new Color(0, 0, 0, 0));

            for (int f = 0; f < FrameCount; f++)
            {
                Image? frame = f == 0 ? first : TextureForFrame(f).GetImage();

                if (frame == null || frame.IsEmpty())
                {
                    continue;
                }

                if (frame.GetFormat() != format)
                {
                    frame.Convert(format);
                }

                int width = Math.Min(frameWidth, frame.GetWidth());
                int height = Math.Min(frameHeight, frame.GetHeight());
                atlas.BlitRect(frame, new Rect2I(0, 0, width, height), new Vector2I(f * frameWidth, 0));
            }

            _batchTexture = ImageTexture.CreateFromImage(atlas);
            return _batchTexture;
        }
    }

    /// <summary>Source texture size in pixels (Taisei's sprites are authored at 4x).</summary>
    public Vector2 PixelSize
    {
        get
        {
            if (_pixelSize == Vector2.Zero)
            {
                _pixelSize = Texture.GetSize();
            }

            return _pixelSize;
        }
    }

    /// <summary>
    /// Builds (and caches) the ShaderMaterial for a bullet colour. Follows
    /// Taisei's <c>projectile_shader_params()</c>: white core, and two hue-shifted
    /// edge colours 0.08 apart.
    /// </summary>
    public ShaderMaterial MaterialFor(Color color)
    {
        if (_materials.TryGetValue(color, out ShaderMaterial? cached))
        {
            return cached;
        }

        Shader shader = BulletMaterials.BulletShader;
        var mat = new ShaderMaterial { Shader = shader };

        ColorUtil.ToHsl(color, out float h, out float s, out float l);

        Color shifted0 = ColorUtil.FromHsl(Wrap01(h - 0.08f), s, l, color.A);
        Color shifted1 = ColorUtil.FromHsl(Wrap01(h + 0.08f), s, l, color.A);
        float shadowBrightness = Mathf.Lerp(1.0f, 0.25f, color.A);

        mat.SetShaderParameter("edge_color", color);
        mat.SetShaderParameter("core_color", Colors.White);
        mat.SetShaderParameter("shifted_color0", shifted0);
        mat.SetShaderParameter("shifted_color1", shifted1);
        mat.SetShaderParameter("shadow_threshold", 0.5f);
        mat.SetShaderParameter("shadow_strength", 0.35f);
        mat.SetShaderParameter("shadow_brightness", shadowBrightness);
        mat.SetShaderParameter("opacity", 1.0f);
        mat.SetShaderParameter("frame_count", FrameCount);

        _materials[color] = mat;
        return mat;
    }

    private static float Wrap01(float v) => v - Mathf.Floor(v);

    private static Cx S(double w, double h) => new(w, h);

    // basic.inc.h: PP_BASIC(sprite, w, h, cw, ch)
    public static readonly BulletProto Ball = new("ball", S(28, 28), S(12.60, 12.60), 0.25, true);
    public static readonly BulletProto BigBall = new("bigball", S(40, 40), S(18.00, 18.00), 0.25, true);
    public static readonly BulletProto Bullet = new("bullet", S(12, 20), S(6.75, 13.75), 0.25, true);
    public static readonly BulletProto Card = new("card", S(17, 20), S(9.00, 10.00), 0.25, true);
    public static readonly BulletProto Crystal = new("crystal", S(10, 20), S(6.00, 12.00), 0.25, true);
    public static readonly BulletProto Flea = new("flea", S(12, 12), S(7.00, 7.00), 0.25, true);
    public static readonly BulletProto PlainBall = new("plainball", S(25, 25), S(12.00, 12.00), 0.25, true);
    public static readonly BulletProto Rice = new("rice", S(10, 20), S(6.00, 12.00), 0.25, true);
    public static readonly BulletProto Soul = new("soul", S(80, 80), S(36.00, 36.00), 0.25, true);
    public static readonly BulletProto ThickRice = new("thickrice", S(10, 14), S(6.00, 8.40), 0.25, true);
    public static readonly BulletProto Wave = new("wave", S(23, 25), S(9.00, 12.00), 0.25, true);
    public static readonly BulletProto Pointer = new("pointer", S(20, 25), S(6.00, 16.00), 0.25, true);
    public static readonly BulletProto Droplet = new("droplet", S(15, 20), S(6.00, 9.00), 0.25, true);
    public static readonly BulletProto Pill = new("pill", S(25, 62), S(10.00, 25.00), 0.25, true);
    public static readonly BulletProto Diamond = new("diamond", S(16, 24), S(6.00, 9.00), 0.25, true);
    public static readonly BulletProto Apple = new("apple", S(32, 32), S(14.40, 14.40), 0.5715, true);

    // Extra bullet art from Azulene (MIT, https://github.com/phsonh/azulene),
    // converted from its coloured cells into Taisei-style R/G/B masks.
    // fire is its 12-frame animated strip (fire.png is frame 0, fire_1..11.png
    // are the remaining frames, anchored in the same 136x136 cell with the
    // stationary white head at the texture centre so the circular head is the hitbox).
    public static readonly BulletProto Fire = new("fire", S(16, 38), S(7.00, 7.00), 0.29, true, 12, 15.0);
    public static readonly BulletProto Knife = new("knife", S(14, 27), S(6.00, 18.00), 0.42, true);
    public static readonly BulletProto Kunai = new("kunai", S(15, 26), S(6.50, 18.00), 0.8125, true);
    public static readonly BulletProto Arrow = new("arrow", S(10, 26), S(5.00, 18.00), 0.43, true);
    public static readonly BulletProto Heart = new("heart", S(23, 23), S(11.00, 11.00), 0.36, true);
    public static readonly BulletProto Butterfly = new("butterfly", S(26, 26), S(12.00, 12.00), 0.42, true);
    public static readonly BulletProto Star = new("star", S(25, 25), S(10.00, 10.00), 0.40, true);
    public static readonly BulletProto StarSmall = new("star_small", S(15, 16), S(7.00, 7.00), 0.48, true);
    public static readonly BulletProto Scale = new("scale", S(18, 18), S(7.00, 7.00), 0.56, true);

    // player.inc.h: PP_PLAYER(sprite, w, h) - collision size is unused (0, 0).
    public static readonly BulletProto Ofuda = new("ofuda", S(16, 26), Cx.Zero, 0.25, false);
    public static readonly BulletProto Needle = new("needle", S(14, 72), Cx.Zero, 0.5, false);

    /// <summary>Every enemy bullet, in a stable order (charts refer to these by name).</summary>
    public static readonly BulletProto[] EnemyBullets =
    {
        Apple, Ball, BigBall, Bullet, Card, Crystal, Flea, PlainBall, Rice,
        Soul, ThickRice, Wave, Pointer, Droplet, Pill, Diamond,
        Fire, Knife, Kunai, Arrow, Heart, Butterfly, Star, StarSmall, Scale,
    };

    /// <summary>Looks a prototype up by its sprite name; falls back to <see cref="Ball"/>.</summary>
    public static BulletProto ByName(string name)
    {
        foreach (BulletProto proto in EnemyBullets)
        {
            if (string.Equals(proto.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return proto;
            }
        }

        return Ball;
    }

    /// <summary>Name of a prototype, for writing charts.</summary>
    public static string NameOf(BulletProto proto) => proto.Name;
}

/// <summary>Lazily loaded shared resources for bullets.</summary>
internal static class BulletMaterials
{
    private static Shader? _bulletShader;

    public static Shader BulletShader => _bulletShader ??= GD.Load<Shader>("res://Shaders/bullet.gdshader");
}

/// <summary>HSL conversion that matches Taisei's <c>color_hsla()</c> / <c>color_get_hsl()</c>.</summary>
public static class ColorUtil
{
    public static void ToHsl(Color c, out float h, out float s, out float l)
    {
        float max = Mathf.Max(c.R, Mathf.Max(c.G, c.B));
        float min = Mathf.Min(c.R, Mathf.Min(c.G, c.B));
        float delta = max - min;

        l = (max + min) * 0.5f;

        if (delta == 0.0f)
        {
            h = 0.0f;
            s = 0.0f;
            return;
        }

        s = l <= 0.5f ? delta / (max + min) : delta / (2.0f - max - min);

        if (max == c.R)
        {
            h = (c.G - c.B) / delta + (c.G < c.B ? 6.0f : 0.0f);
        }
        else if (max == c.G)
        {
            h = (c.B - c.R) / delta + 2.0f;
        }
        else
        {
            h = (c.R - c.G) / delta + 4.0f;
        }

        h /= 6.0f;
    }

    public static Color FromHsl(float h, float s, float l, float a = 1.0f)
    {
        if (s <= 0.0f)
        {
            return new Color(l, l, l, a);
        }

        float v = l <= 0.5f ? l * (1.0f + s) : l + s - l * s;
        float p = 2.0f * l - v;

        return new Color(
            HueToRgb(p, v, h + 1.0f / 3.0f),
            HueToRgb(p, v, h),
            HueToRgb(p, v, h - 1.0f / 3.0f),
            a);
    }

    private static float HueToRgb(float p, float v, float h)
    {
        if (h < 0.0f) h += 1.0f;
        if (h > 1.0f) h -= 1.0f;

        if (h * 6.0f < 1.0f) return p + (v - p) * 6.0f * h;
        if (h * 2.0f < 1.0f) return v;
        if (h * 3.0f < 2.0f) return p + (v - p) * (2.0f / 3.0f - h) * 6.0f;
        return p;
    }
}
