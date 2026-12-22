using System;
using System.Collections.Generic;
using Godot;

namespace SoundOfBullets.Game;

/// <summary>The four boss characters shipped with Taisei that are used here.</summary>
public enum BossStyle
{
    Cirno,
    Hina,
    Kurumi,
    Scuttle,
}

/// <summary>
/// One resolved boss sprite: either a built-in character or a custom image /
/// numbered set of animation frames from a chart's <c>boss_sprite</c> header.
/// </summary>
public sealed class BossSpriteSet
{
    public string Key = string.Empty;
    public Texture2D[] Frames = Array.Empty<Texture2D>();
    public float Fps = BossSprites.DefaultFrameRate;
    public float DrawScale = BossSprites.DrawScale;
    public bool IsCustom;
}

/// <summary>
/// Loads Taisei's boss character sprites and chart-supplied custom sprites.
///
/// Taisei ships eight bosses (cirno, elly, hina, iku, kurumi, scuttle, wriggle,
/// wriggleex). Four of them are included here, each with the six frames of its
/// "main" idle animation (<c>main = d5/d6 0 1 2 3 4 5</c> in the <c>.ani</c> files),
/// and a track picks one from a hash of its name so songs look different.
///
/// A chart can override this with <c>boss_sprite</c>: a built-in name, one image
/// path (static), or a comma-separated list of image paths (one per animation
/// frame). Image paths can be <c>user://</c> files (writable in a published game),
/// <c>res://</c> resources, or absolute filesystem paths.
/// </summary>
public static class BossSprites
{
    private const int FrameCount = 6;

    private static readonly string[] Names = { "cirno", "hina", "kurumi", "scuttle" };

    /// <summary>All supported built-in boss sprite ids, in enum order.</summary>
    public static IReadOnlyList<string> AllNames => Names;

    private static readonly Texture2D[][] BuiltInFrames = new Texture2D[4][];
    private static readonly BossSpriteSet?[] BuiltInSets = new BossSpriteSet?[4];
    private static readonly Dictionary<string, BossSpriteSet> SetCache = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Texture2D?> FileCache = new(StringComparer.OrdinalIgnoreCase);

    static BossSprites()
    {
        for (int s = 0; s < Names.Length; s++)
        {
            BuiltInFrames[s] = new Texture2D[FrameCount];

            for (int i = 0; i < FrameCount; i++)
            {
                BuiltInFrames[s][i] = GD.Load<Texture2D>($"res://Assets/Bosses/{Names[s]}_{i}.png");
            }
        }
    }

    public static Texture2D Frame(BossStyle style, int index) =>
        BuiltInFrames[(int)style][index % FrameCount];

    /// <summary>Stable choice of boss for a track: the same song always gets the same one.</summary>
    public static BossStyle ForSong(string songName)
    {
        unchecked
        {
            uint hash = 2166136261;

            foreach (char c in songName)
            {
                hash = (hash ^ c) * 16777619;
            }

            return (BossStyle)(hash % Names.Length);
        }
    }

    /// <summary>Parses a built-in boss sprite id (e.g. <c>cirno</c>) or display name.</summary>
    public static bool TryParse(string? text, out BossStyle style)
    {
        string value = (text ?? string.Empty).Trim().ToLowerInvariant();

        for (int i = 0; i < Names.Length; i++)
        {
            if (value == Names[i] || value == DisplayName((BossStyle)i).ToLowerInvariant())
            {
                style = (BossStyle)i;
                return true;
            }
        }

        style = BossStyle.Cirno;
        return false;
    }

    /// <summary>Chart sprite id for a built-in style (<c>cirno</c>, <c>hina</c>, ...).</summary>
    public static string Id(BossStyle style) => Names[(int)style];

    /// <summary>Uses the chart's explicit built-in boss sprite, falling back to the song hash.</summary>
    public static BossStyle Resolve(string? chartSprite, string songName) =>
        TryParse(chartSprite, out BossStyle style) ? style : ForSong(songName);

    /// <summary>
    /// Resolves a chart's full boss visual. Built-in ids select the shipped sprite;
    /// any other non-empty value is treated as a custom image path or a comma-separated
    /// frame list. Invalid paths fall back to the song-hash character.
    /// </summary>
    public static BossSpriteSet ResolveSet(string? chartSprite, float fps, float scale, string songName)
    {
        float effectiveFps = fps >= 0f ? fps : DefaultFrameRate;
        string spec = (chartSprite ?? string.Empty).Trim();

        if (TryParse(spec, out BossStyle builtIn))
        {
            return BuiltInSet(builtIn, effectiveFps, scale);
        }

        if (spec.Length > 0)
        {
            float customScale = scale > 0f ? scale : CustomDrawScale;
            string key = $"custom|{spec}|{effectiveFps:0.###}|{customScale:0.###}";

            if (SetCache.TryGetValue(key, out BossSpriteSet? cached))
            {
                return cached;
            }

            BossSpriteSet? custom = LoadCustomSet(spec, effectiveFps, customScale);

            if (custom != null)
            {
                SetCache[key] = custom;
                return custom;
            }

            GD.PrintErr($"BossSprites: cannot load custom boss sprite '{spec}'; using auto");
        }

        return BuiltInSet(ForSong(songName), effectiveFps, scale);
    }

    private static BossSpriteSet BuiltInSet(BossStyle style, float fps, float scale)
    {
        float effectiveScale = scale > 0f ? scale : DrawScale;

        if (Math.Abs(fps - DefaultFrameRate) < 0.0001f && Math.Abs(effectiveScale - DrawScale) < 0.0001f)
        {
            return BuiltInSets[(int)style] ??= new BossSpriteSet
            {
                Key = $"builtin|{Id(style)}",
                Frames = BuiltInFrames[(int)style],
                Fps = DefaultFrameRate,
                DrawScale = DrawScale,
                IsCustom = false,
            };
        }

        string key = $"builtin|{Id(style)}|{fps:0.###}|{effectiveScale:0.###}";

        if (SetCache.TryGetValue(key, out BossSpriteSet? cached))
        {
            return cached;
        }

        var set = new BossSpriteSet
        {
            Key = key,
            Frames = BuiltInFrames[(int)style],
            Fps = fps,
            DrawScale = effectiveScale,
            IsCustom = false,
        };
        SetCache[key] = set;
        return set;
    }

    private static BossSpriteSet? LoadCustomSet(string spec, float fps, float scale)
    {
        string[] parts = spec.Split(',');
        var frames = new List<Texture2D>();

        foreach (string raw in parts)
        {
            string path = raw.Trim();

            if (path.Length == 0)
            {
                continue;
            }

            Texture2D? texture = LoadTexture(path);

            if (texture != null)
            {
                frames.Add(texture);
            }
        }

        if (frames.Count == 0)
        {
            return null;
        }

        return new BossSpriteSet
        {
            Key = $"custom|{spec}|{fps:0.###}|{scale:0.###}",
            Frames = frames.ToArray(),
            Fps = fps,
            DrawScale = scale,
            IsCustom = true,
        };
    }

    private static Texture2D? LoadTexture(string path)
    {
        if (FileCache.TryGetValue(path, out Texture2D? cached))
        {
            return cached;
        }

        Texture2D? texture = null;

        // Imported project resources are normal Godot textures.
        if (ResourceLoader.Exists(path))
        {
            texture = GD.Load<Texture2D>(path);
        }

        if (texture == null)
        {
            string global = path.StartsWith("res://", StringComparison.OrdinalIgnoreCase)
                            || path.StartsWith("user://", StringComparison.OrdinalIgnoreCase)
                ? ProjectSettings.GlobalizePath(path)
                : path;

            if (System.IO.File.Exists(global))
            {
                Image? image = Image.LoadFromFile(global);

                if (image != null && !image.IsEmpty())
                {
                    texture = ImageTexture.CreateFromImage(image);
                }
            }
        }

        if (texture == null)
        {
            GD.PrintErr($"BossSprites: cannot load boss image '{path}'");
        }

        FileCache[path] = texture;
        return texture;
    }

    /// <summary>Boss sprites are drawn at roughly 80% of their atlas size.</summary>
    public const float DrawScale = 0.78f;

    /// <summary>Default custom sprite scale (one image pixel per playfield pixel).</summary>
    public const float CustomDrawScale = 1.0f;

    /// <summary>Frames per second of the idle animation (Taisei's <c>d5</c>/<c>d6</c>).</summary>
    public const float DefaultFrameRate = 5.5f;

    /// <summary>Legacy alias for <see cref="DefaultFrameRate"/>.</summary>
    public const float FrameRate = DefaultFrameRate;

    public static string DisplayName(BossStyle style) => style switch
    {
        BossStyle.Cirno => "Cirno",
        BossStyle.Hina => "Hina",
        BossStyle.Kurumi => "Kurumi",
        _ => "Scuttle",
    };
}
