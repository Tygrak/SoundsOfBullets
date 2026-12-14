using System;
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
/// Loads Taisei's boss character sprites.
///
/// Taisei ships eight bosses (cirno, elly, hina, iku, kurumi, scuttle, wriggle,
/// wriggleex). Four of them are included here, each with the six frames of its
/// "main" idle animation (<c>main = d5/d6 0 1 2 3 4 5</c> in the <c>.ani</c> files),
/// and a track picks one from a hash of its name so songs look different.
/// </summary>
public static class BossSprites
{
    private const int FrameCount = 6;

    private static readonly string[] Names = { "cirno", "hina", "kurumi", "scuttle" };

    private static readonly Texture2D[][] Frames = new Texture2D[4][];

    static BossSprites()
    {
        for (int s = 0; s < Names.Length; s++)
        {
            Frames[s] = new Texture2D[FrameCount];

            for (int i = 0; i < FrameCount; i++)
            {
                Frames[s][i] = GD.Load<Texture2D>($"res://Assets/Bosses/{Names[s]}_{i}.png");
            }
        }
    }

    public static Texture2D Frame(BossStyle style, int index) => Frames[(int)style][index % FrameCount];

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

    /// <summary>Boss sprites are drawn at roughly 80% of their atlas size.</summary>
    public const float DrawScale = 0.78f;

    /// <summary>Frames per second of the idle animation (Taisei's <c>d5</c>/<c>d6</c>).</summary>
    public const float FrameRate = 5.5f;

    public static string DisplayName(BossStyle style) => style switch
    {
        BossStyle.Cirno => "Cirno",
        BossStyle.Hina => "Hina",
        BossStyle.Kurumi => "Kurumi",
        _ => "Scuttle",
    };
}
