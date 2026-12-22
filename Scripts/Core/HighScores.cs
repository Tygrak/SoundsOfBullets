using System;
using System.Collections.Generic;
using Godot;

namespace SoundOfBullets.Core;

/// <summary>
/// Per-song best scores, stored separately from charts so editing a chart never
/// changes or resets the player's best run. The file is a small ConfigFile
/// (<c>user://highscores.cfg</c>) keyed by song name.
/// </summary>
public static class HighScores
{
    public const string DefaultPath = "user://highscores.cfg";
    private const string Section = "scores";

    /// <summary>Storage location; tests may point this at a temporary file.</summary>
    public static string StoragePath { get; set; } = DefaultPath;

    private static readonly Dictionary<string, int> Best = new(StringComparer.OrdinalIgnoreCase);
    private static bool _loaded;
    private static string _loadedPath = string.Empty;

    /// <summary>Reloads from disk on the next lookup (used after tests swap paths).</summary>
    public static void Reload()
    {
        _loaded = false;
        Best.Clear();
    }

    private static void EnsureLoaded()
    {
        if (_loaded && string.Equals(_loadedPath, StoragePath, StringComparison.Ordinal))
        {
            return;
        }

        _loaded = true;
        _loadedPath = StoragePath;
        Best.Clear();

        var config = new ConfigFile();

        if (config.Load(StoragePath) != Error.Ok || !config.HasSection(Section))
        {
            return;
        }

        foreach (string key in config.GetSectionKeys(Section))
        {
            int value = config.GetValue(Section, key, 0).AsInt32();

            if (value > 0)
            {
                Best[key] = value;
            }
        }
    }

    /// <summary>Best saved score for a song name, or 0 when there is none yet.</summary>
    public static int GetBest(string song)
    {
        if (string.IsNullOrWhiteSpace(song))
        {
            return 0;
        }

        EnsureLoaded();
        return Best.TryGetValue(song, out int score) ? score : 0;
    }

    /// <summary>Stores <paramref name="score"/> if it beats the saved best.</summary>
    public static bool Record(string song, int score)
    {
        if (string.IsNullOrWhiteSpace(song) || score <= 0)
        {
            return false;
        }

        EnsureLoaded();

        if (Best.TryGetValue(song, out int existing) && existing >= score)
        {
            return false;
        }

        Best[song] = score;
        Save();
        return true;
    }

    private static void Save()
    {
        var config = new ConfigFile();

        foreach ((string song, int score) in Best)
        {
            config.SetValue(Section, song, score);
        }

        Error error = config.Save(StoragePath);

        if (error != Error.Ok)
        {
            GD.PrintErr($"HighScores: cannot save {StoragePath}: {error}");
        }
    }
}
