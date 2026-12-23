using System;
using System.Collections.Generic;
using Godot;

namespace SoundOfBullets.Core;

/// <summary>
/// Persistent options: master/music/FX volume and key bindings.
///
/// Volumes are stored linearly (0..1) and applied to three audio buses
/// (<c>Master</c>, <c>Music</c>, <c>Sfx</c>), which are created at startup if the
/// project does not define them. Bindings are stored as key names so the file stays
/// readable and editable by hand (<c>user://settings.cfg</c>).
/// </summary>
public static class GameSettings
{
    public const string Path = "user://settings.cfg";

    public const string MusicBus = "Music";
    public const string SfxBus = "Sfx";

    /// <summary>Every rebindable action and the key it uses by default.</summary>
    public static readonly (string Action, Key Default)[] Bindings =
    {
        ("move_left", Key.Left),
        ("move_right", Key.Right),
        ("move_up", Key.Up),
        ("move_down", Key.Down),
        ("focus", Key.Shift),
        ("shoot", Key.Z),
        ("bomb", Key.X),
        ("pause", Key.Escape),
        ("restart", Key.R),
        ("menu", Key.F10),
    };

    public static float MasterVolume { get; private set; } = 0.85f;
    public static float MusicVolume { get; private set; } = 0.85f;
    public static float SfxVolume { get; private set; } = 0.9f;

    /// <summary>Faint boss-X marker on the bottom bar. Enabled by default.</summary>
    public static bool BossPositionBlob { get; private set; } = true;

    /// <summary>Master switch for falling background particles; off hides them even on charts with particle cues.</summary>
    public static bool BackgroundParticles { get; private set; } = true;

    /// <summary>Development-only autoplay toggle shown on the main menu in debug builds.</summary>
    public static bool AutoplayBot { get; private set; }

    private static readonly Dictionary<string, Key> Bound = new(StringComparer.OrdinalIgnoreCase);
    private static bool _loaded;

    /// <summary>Raised when a binding or volume changes (options panels refresh).</summary>
    public static event Action? Changed;

    public static void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        EnsureBuses();
        Load();
        Apply();

        if (OS.GetEnvironment("SOB_SETTINGSTEST") == "2")
        {
            GD.Print($"SETTINGS loaded master={MasterVolume:0.00} music={MusicVolume:0.00} " +
                     $"sfx={SfxVolume:0.00} bomb={GetBinding("bomb")} shoot={GetBinding("shoot")} " +
                     $"buses={AudioServer.GetBusIndex(MusicBus)}/{AudioServer.GetBusIndex(SfxBus)}");
        }
    }

    /// <summary>Creates the Music/Sfx buses, sending to Master.</summary>
    private static void EnsureBuses()
    {
        EnsureBus(MusicBus);
        EnsureBus(SfxBus);
    }

    private static void EnsureBus(string name)
    {
        if (AudioServer.GetBusIndex(name) >= 0)
        {
            return;
        }

        AudioServer.AddBus();
        int index = AudioServer.BusCount - 1;
        AudioServer.SetBusName(index, name);
        AudioServer.SetBusSend(index, "Master");
    }

    private static void Load()
    {
        var config = new ConfigFile();

        if (config.Load(Path) != Error.Ok)
        {
            return;
        }

        MasterVolume = Clamp(config.GetValue("audio", "master", MasterVolume).AsSingle());
        MusicVolume = Clamp(config.GetValue("audio", "music", MusicVolume).AsSingle());
        SfxVolume = Clamp(config.GetValue("audio", "sfx", SfxVolume).AsSingle());
        BossPositionBlob = config.GetValue("display", "boss_blob", BossPositionBlob).AsBool();
        BackgroundParticles = config.GetValue("display", "background_particles", BackgroundParticles).AsBool();
        AutoplayBot = config.GetValue("gameplay", "autoplay_bot", AutoplayBot).AsBool();

        foreach ((string action, Key fallback) in Bindings)
        {
            string stored = config.GetValue("keys", action, string.Empty).AsString();
            Key key = stored.Length > 0 ? OS.FindKeycodeFromString(stored) : fallback;
            Bound[action] = key != Key.None ? key : fallback;
        }
    }

    public static void Save()
    {
        var config = new ConfigFile();
        config.SetValue("audio", "master", MasterVolume);
        config.SetValue("audio", "music", MusicVolume);
        config.SetValue("audio", "sfx", SfxVolume);
        config.SetValue("display", "boss_blob", BossPositionBlob);
        config.SetValue("display", "background_particles", BackgroundParticles);
        config.SetValue("gameplay", "autoplay_bot", AutoplayBot);

        foreach ((string action, Key fallback) in Bindings)
        {
            config.SetValue("keys", action, OS.GetKeycodeString(GetBinding(action, fallback)));
        }

        Error error = config.Save(Path);

        if (error != Error.Ok)
        {
            GD.PrintErr($"GameSettings: cannot save {Path}: {error}");
        }
    }

    private static float Clamp(float value) => Math.Clamp(value, 0f, 1f);

    /// <summary>Pushes volumes to the buses and bindings into the input map.</summary>
    public static void Apply()
    {
        ApplyVolume(0, MasterVolume);
        ApplyVolume(MusicBus, MusicVolume);
        ApplyVolume(SfxBus, SfxVolume);

        foreach ((string action, Key fallback) in Bindings)
        {
            ApplyBinding(action, GetBinding(action, fallback));
        }
    }

    private static void ApplyVolume(int busIndex, float linear)
    {
        if (busIndex < 0)
        {
            return;
        }

        AudioServer.SetBusVolumeLinear(busIndex, Math.Clamp(linear, 0f, 1f));
    }

    private static void ApplyVolume(string busName, float linear) =>
        ApplyVolume(AudioServer.GetBusIndex(busName), linear);

    private static void ApplyBinding(string action, Key key)
    {
        if (!InputMap.HasAction(action))
        {
            InputMap.AddAction(action);
        }

        InputMap.ActionEraseEvents(action);
        InputMap.ActionAddEvent(action, new InputEventKey
        {
            PhysicalKeycode = key,
            Keycode = key,
        });
    }

    public static Key GetBinding(string action, Key fallback = Key.None)
    {
        if (Bound.TryGetValue(action, out Key key) && key != Key.None)
        {
            return key;
        }

        foreach ((string name, Key def) in Bindings)
        {
            if (string.Equals(name, action, StringComparison.OrdinalIgnoreCase))
            {
                return def;
            }
        }

        return fallback;
    }

    /// <summary>Binds <paramref name="key"/> to an action, stealing it from any other one.</summary>
    public static void SetBinding(string action, Key key)
    {
        if (key == Key.None)
        {
            return;
        }

        foreach ((string other, _) in Bindings)
        {
            if (!string.Equals(other, action, StringComparison.OrdinalIgnoreCase)
                && GetBinding(other) == key)
            {
                // Keep the input map unambiguous: give the old action its default.
                Bound[other] = DefaultFor(other);
            }
        }

        Bound[action] = key;
        Apply();
        Save();
        Changed?.Invoke();
    }

    private static Key DefaultFor(string action)
    {
        foreach ((string name, Key def) in Bindings)
        {
            if (string.Equals(name, action, StringComparison.OrdinalIgnoreCase))
            {
                return def;
            }
        }

        return Key.None;
    }

    public static void SetVolume(VolumeChannel channel, float linear)
    {
        linear = Clamp(linear);

        switch (channel)
        {
            case VolumeChannel.Master:
                MasterVolume = linear;
                ApplyVolume(0, linear);
                break;

            case VolumeChannel.Music:
                MusicVolume = linear;
                ApplyVolume(MusicBus, linear);
                break;

            default:
                SfxVolume = linear;
                ApplyVolume(SfxBus, linear);
                break;
        }

        Changed?.Invoke();
    }

    public static float GetVolume(VolumeChannel channel) => channel switch
    {
        VolumeChannel.Master => MasterVolume,
        VolumeChannel.Music => MusicVolume,
        _ => SfxVolume,
    };

    /// <summary>Toggles the faint boss-X blob on the bottom bar.</summary>
    public static void SetBossPositionBlob(bool enabled)
    {
        if (BossPositionBlob == enabled)
        {
            return;
        }

        BossPositionBlob = enabled;
        Save();
        Changed?.Invoke();
    }

    /// <summary>Toggles the master falling-particles switch on the in-game background.</summary>
    public static void SetBackgroundParticles(bool enabled)
    {
        if (BackgroundParticles == enabled)
        {
            return;
        }

        BackgroundParticles = enabled;
        Save();
        Changed?.Invoke();
    }

    /// <summary>Toggles the development-only autoplay bot on the main menu.</summary>
    public static void SetAutoplayBot(bool enabled)
    {
        if (AutoplayBot == enabled)
        {
            return;
        }

        AutoplayBot = enabled;
        Save();
        Changed?.Invoke();
    }

    /// <summary>Human-readable name for a key, used by the options panel.</summary>
    public static string KeyName(Key key)
    {
        string name = OS.GetKeycodeString(key);
        return name.Length > 0 ? name : key.ToString();
    }
}

public enum VolumeChannel
{
    Master,
    Music,
    Sfx,
}
