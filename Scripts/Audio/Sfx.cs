using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.Audio;

/// <summary>
/// Tiny sound-effect player: a fixed pool of <see cref="AudioStreamPlayer"/>s and a
/// lazily loaded cache of streams, so a bomb or a wave of enemy deaths never
/// allocates during play.
///
/// <para>The clips are Taisei's own sound effects (MIT, see
/// <c>THIRD_PARTY/README.md</c>), converted from Opus to Ogg Vorbis because that is
/// the compressed format Godot decodes.</para>
/// </summary>
public static class Sfx
{
    private const int Voices = 12;

    private static readonly string[] Names =
    {
        "bomb_reimu_a",
        "enemydeath",
        "death",
        "drum_kick",
        "drum_snare",
        "drum_hat",
        "drum_openhat",
        "drum_clap",
    };

    private static readonly Dictionary<string, AudioStream> Streams = new(StringComparer.OrdinalIgnoreCase);
    private static readonly AudioStreamPlayer[] Players = new AudioStreamPlayer[Voices];
    private static int _nextVoice;

    private static readonly Dictionary<string, float> Volume = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enemydeath"] = -9f,
        ["bomb_reimu_a"] = -4f,
        ["death"] = -3f,
        ["drum_kick"] = -3f,
        ["drum_snare"] = -6f,
        ["drum_hat"] = -11f,
        ["drum_openhat"] = -11f,
        ["drum_clap"] = -6f,
    };

    public static bool Ready => Players[0] != null && GodotObject.IsInstanceValid(Players[0]);

    /// <summary>
    /// Creates the voice pool. Called from the game scene every time it loads: the
    /// players belong to that scene, so returning to the menu and back must build a
    /// fresh pool rather than reuse freed nodes.
    /// </summary>
    public static void Init(Node parent)
    {
        for (int i = 0; i < Voices; i++)
        {
            var player = new AudioStreamPlayer
            {
                Bus = GameSettings.SfxBus,
                // Silence for automated runs is handled by the bus mute.
                MaxPolyphony = 2,
            };

            parent.AddChild(player);
            Players[i] = player;
        }

        _nextVoice = 0;
    }

    public static void Bomb() => Play("bomb_reimu_a");
    public static void EnemyDeath() => Play("enemydeath");
    public static void PlayerDeath() => Play("death");

    /// <summary>Plays a test-room drum hit ("K" kick, "S" snare, "H" hat, "O" clap).</summary>
    public static void Drum(string kind)
    {
        switch (kind.ToUpperInvariant())
        {
            case "K":
                Play("drum_kick");
                break;
            case "S":
                Play("drum_snare");
                break;
            case "H":
                Play("drum_hat");
                break;
            case "O":
                Play("drum_clap");
                break;
        }
    }

    public static void Play(string name)
    {
        if (!Ready)
        {
            return;
        }

        AudioStream? stream = Load(name);

        if (stream == null)
        {
            return;
        }

        // Round-robin over the voices; the oldest one gets reused.
        AudioStreamPlayer player = Players[_nextVoice];
        _nextVoice = (_nextVoice + 1) % Voices;

        player.Stream = stream;
        player.VolumeDb = Volume.TryGetValue(name, out float db) ? db : -4f;
        player.Play();
    }

    private static AudioStream? Load(string name)
    {
        if (Streams.TryGetValue(name, out AudioStream? cached))
        {
            return cached;
        }

        string path = name.StartsWith("drum_", StringComparison.OrdinalIgnoreCase)
            ? $"res://Assets/Sfx/Drums/{name[5..]}.wav"
            : $"res://Assets/Sfx/{name}.ogg";
        AudioStream? stream = ResourceLoader.Exists(path) ? GD.Load<AudioStream>(path) : null;

        if (stream == null)
        {
            GD.PrintErr($"Sfx: missing {path}");
        }

        Streams[name] = stream!;
        return stream;
    }

    /// <summary>Drops cached streams and the pool (used when leaving the game scene).</summary>
    public static void Unload()
    {
        Streams.Clear();

        for (int i = 0; i < Players.Length; i++)
        {
            AudioStreamPlayer? player = Players[i];

            if (player != null && GodotObject.IsInstanceValid(player))
            {
                player.Stop();
                player.Stream = null;
            }

            Players[i] = null!;
        }
    }

    public static IReadOnlyList<string> Available => Names;
}
