using System;
using System.Collections.Generic;
using System.IO;
using Godot;

namespace SoundOfBullets.Audio;

/// <summary>
/// Loads audio files that may not have been imported by Godot (anything dropped
/// into <c>user://</c> while the game is running) by decoding the raw bytes with
/// the format-specific loaders.
/// </summary>
public static class AudioStreamLoader
{
    public static AudioStream? Load(string path)
    {
        // Imported project resources (res://TestData/*) go through the normal loader.
        if (ResourceLoader.Exists(path))
        {
            var loaded = GD.Load<AudioStream>(path);

            if (loaded != null)
            {
                return loaded;
            }
        }

        // user:// files are not imported; read them directly.
        byte[] data;

        try
        {
            data = Godot.FileAccess.GetFileAsBytes(path);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"AudioStreamLoader: cannot read {path}: {ex.Message}");
            return null;
        }

        if (data.Length == 0)
        {
            GD.PrintErr($"AudioStreamLoader: {path} is empty");
            return null;
        }

        string extension = Path.GetExtension(path).ToLowerInvariant();

        try
        {
            switch (extension)
            {
                case ".mp3":
                    return AudioStreamMP3.LoadFromBuffer(data);
                case ".ogg":
                    return AudioStreamOggVorbis.LoadFromBuffer(data);
                case ".wav":
                    return AudioStreamWav.LoadFromBuffer(data, new Godot.Collections.Dictionary());
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"AudioStreamLoader: cannot decode {path}: {ex.Message}");
        }

        return null;
    }
}
