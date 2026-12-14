using System;
using System.Collections.Generic;
using System.IO;
using Godot;

namespace SoundOfBullets.Audio;

/// <summary>
/// Finds and stores lyric sidecars: a <c>.lrc</c> next to the audio file, which is
/// the format LRCLIB returns and what karaoke tools write.
/// </summary>
public static class LyricsLibrary
{
    /// <summary>Where the sidecar for a track lives (<c>&lt;dir&gt;/&lt;name&gt;.lrc</c>).</summary>
    public static string PathForSong(string songPath)
    {
        string directory = songPath[..Math.Max(0, songPath.LastIndexOf('/'))];
        string name = System.IO.Path.GetFileNameWithoutExtension(songPath);

        return $"{directory}/{name}.lrc";
    }

    /// <summary>
    /// Splits a file name into artist and title. The order is not reliable in real
    /// folders ("yeule - inferno" is artist-title, "Slime - Gezebelle Gaburgably" is
    /// title-artist), so callers try both.
    /// </summary>
    public static (string Artist, string Title) ParseNames(string songPath)
    {
        string name = System.IO.Path.GetFileNameWithoutExtension(songPath);
        name = Collapse(name.Replace('_', ' ')).Trim();

        foreach (string separator in new[] { " - ", " – ", " — " })
        {
            int index = name.IndexOf(separator, StringComparison.Ordinal);

            if (index > 0)
            {
                string left = name[..index].Trim();
                string right = name[(index + separator.Length)..].Trim();

                if (left.Length > 0 && right.Length > 0)
                {
                    return (left, right);
                }
            }
        }

        // "Title -Artist" or a stray hyphen without spaces.
        int dash = name.IndexOf(" -", StringComparison.Ordinal);

        if (dash > 0)
        {
            return (name[..dash].Trim(), name[(dash + 2)..].Trim());
        }

        return (string.Empty, name);
    }

    /// <summary>Title with trailing brackets removed, for a looser search.</summary>
    public static string CleanTitle(string title)
    {
        int cut = title.IndexOf('(');

        if (cut <= 0)
        {
            cut = title.IndexOf('[');
        }

        return cut > 0 ? title[..cut].Trim() : title;
    }

    private static string Collapse(string value) =>
        string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Loads the sidecar for a track, or null when there is none.</summary>
    public static List<LyricLine>? TryLoad(string songPath, float duration)
    {
        string path = PathForSong(songPath);
        string global = ProjectSettings.GlobalizePath(path);

        if (!File.Exists(global))
        {
            // A track from the project folder may also have lyrics dropped into user data.
            string fallback = ProjectSettings.GlobalizePath(
                $"user://TestData/{System.IO.Path.GetFileNameWithoutExtension(songPath)}.lrc");

            if (!File.Exists(fallback))
            {
                return null;
            }

            global = fallback;
            path = fallback;
        }

        try
        {
            string text = File.ReadAllText(global);
            List<LyricLine> lines = Lyrics.ParseLrc(text);

            if (lines.Count == 0)
            {
                lines = Lyrics.ParsePlain(text, duration);
            }

            GD.Print($"Lyrics: {lines.Count} lines from {path}");
            return lines;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"Lyrics: cannot read {path}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Writes a sidecar next to the song (falls back to user data).</summary>
    public static string Save(string songPath, string lrc, string title = "", string artist = "")
    {
        if (title.Length > 0 || artist.Length > 0)
        {
            lrc = $"[ti:{title}]\n[ar:{artist}]\n{lrc}";
        }

        string preferred = PathForSong(songPath);
        string global = ProjectSettings.GlobalizePath(preferred);

        try
        {
            File.WriteAllText(global, lrc);
            return preferred;
        }
        catch (Exception)
        {
            string fallback = ProjectSettings.GlobalizePath(
                $"user://TestData/{System.IO.Path.GetFileNameWithoutExtension(songPath)}.lrc");

            try
            {
                File.WriteAllText(fallback, lrc);
                return fallback;
            }
            catch (Exception ex)
            {
                GD.PrintErr($"Lyrics: cannot save lyrics: {ex.Message}");
                return string.Empty;
            }
        }
    }

    /// <summary>
    /// Candidate LRCLIB URLs for a track, most specific first. Both name orders are
    /// tried because folders disagree about which side is the artist.
    /// </summary>
    public static List<string> QueryCandidates(string songPath, double duration)
    {
        (string artist, string title) = ParseNames(songPath);
        bool hasNames = artist.Length > 0 && title.Length > 0;
        var urls = new List<string>(6);

        string durationText = duration > 1.0 && duration < 3600.0
            ? "&duration=" + Uri.EscapeDataString(((int)Math.Round(duration)).ToString())
            : string.Empty;

        if (hasNames)
        {
            urls.Add($"{Base}/api/get?artist_name={E(artist)}&track_name={E(title)}{durationText}");
            urls.Add($"{Base}/api/get?artist_name={E(title)}&track_name={E(artist)}{durationText}");
            urls.Add($"{Base}/api/search?track_name={E(title)}&artist_name={E(artist)}");
            urls.Add($"{Base}/api/search?q={E(title + " " + artist)}");
        }

        string clean = CleanTitle(title).Length > 0 ? CleanTitle(title) : title;

        if (clean.Length > 0 && clean != title)
        {
            urls.Add($"{Base}/api/search?q={E(clean)}");
        }

        urls.Add($"{Base}/api/search?q={E(title)}");
        return urls;
    }

    private const string Base = "https://lrclib.net";

    private static string E(string value) => Uri.EscapeDataString(value);
}
