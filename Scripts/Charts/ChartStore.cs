using System;
using System.Collections.Generic;
using System.IO;
using Godot;

namespace SoundOfBullets.Charts;

/// <summary>
/// Reads and writes chart files.
///
/// <para>Charts are ordinary files on disk. The first location is
/// <c>&lt;project&gt;/Charts/</c> — easy to find, edit in a text editor and keep in
/// version control — with <c>user://Charts/</c> as a fallback for exported builds
/// where the project folder is read-only.</para>
/// </summary>
public static class ChartStore
{
    private static string ChartsDir => ProjectSettings.GlobalizePath("res://Charts");
    private static string UserChartsDir => ProjectSettings.GlobalizePath("user://Charts");

    /// <summary>Where a chart would be written, in the order that is tried.</summary>
    public static IReadOnlyList<string> Roots => new[] { ChartsDir, UserChartsDir };

    /// <summary>File system path a chart with this name is saved to.</summary>
    public static string DefaultPath(string chartName)
    {
        string safe = Sanitise(chartName);

        string project = Path.Combine(ChartsDir, safe + Chart.Extension);

        try
        {
            Directory.CreateDirectory(ChartsDir);

            // Probe writability (a packed project directory is not writable).
            string probe = Path.Combine(ChartsDir, ".write-test");
            File.WriteAllText(probe, "1");
            File.Delete(probe);
            return project;
        }
        catch (Exception)
        {
            Directory.CreateDirectory(UserChartsDir);
            return Path.Combine(UserChartsDir, safe + Chart.Extension);
        }
    }

    /// <summary>
    /// Finds a saved chart for a track. Matching is by file name, so a chart can
    /// carry any <c>song=</c> value and still be found.
    /// </summary>
    public static string? FindChartFile(string songName)
    {
        string safe = Sanitise(songName);

        foreach (string root in new[] { ChartsDir, UserChartsDir })
        {
            string candidate = Path.Combine(root, safe + Chart.Extension);

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static Chart? TryLoad(string path)
    {
        try
        {
            string text = File.ReadAllText(path);
            Chart chart = Chart.Parse(text, Path.GetFileNameWithoutExtension(path));

            if (chart.Notes.Count == 0)
            {
                // A truncated or empty file must not shadow the generator forever.
                GD.PrintErr($"ChartStore: {path} has no notes; ignoring it");
                return null;
            }

            GD.Print($"ChartStore: loaded {path} ({chart.Notes.Count} notes)");
            return chart;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"ChartStore: cannot load {path}: {ex.Message}");
            return null;
        }
    }

    public static Chart? LoadForSong(string songName)
    {
        string? path = FindChartFile(songName);
        return path == null ? null : TryLoad(path);
    }

    /// <summary>Saves the chart next to the project (or in user data). Returns the path.</summary>
    public static string Save(Chart chart, string? path = null)
    {
        path ??= DefaultPath(chart.Name);

        try
        {
            string? directory = Path.GetDirectoryName(path);

            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            bool expand = chart.Edited || string.IsNullOrWhiteSpace(chart.SourceText);
            string text = expand ? chart.Serialise() : chart.SourceText!;

            if (string.IsNullOrWhiteSpace(text))
            {
                text = chart.Serialise();
            }

            File.WriteAllText(path, text);

            if (expand)
            {
                // The file now holds the expanded form; keep it as the source so a
                // second save does not rewrite it differently.
                chart.SourceText = text;
            }

            chart.Edited = false;
            GD.Print($"ChartStore: saved {chart.Notes.Count} notes to {path}");
        }
        catch (Exception ex)
        {
            GD.PrintErr($"ChartStore: cannot save {path}: {ex.Message}");
        }

        return path;
    }

    // ---------------------------------------------------------------------
    // Saved versions: <song>.v1.chart, <song>.v2.chart, ... alongside the main chart
    // ---------------------------------------------------------------------

    /// <summary>Path of version <paramref name="version"/> for a song.</summary>
    public static string VersionPath(string songName, int version)
    {
        string safe = Sanitise(songName);
        string name = $"{safe}.v{version}{Chart.Extension}";

        foreach (string root in new[] { ChartsDir, UserChartsDir })
        {
            if (File.Exists(Path.Combine(root, name)))
            {
                return Path.Combine(root, name);
            }
        }

        // New versions go wherever the main chart lives (or would live).
        string main = DefaultPath(songName);
        return Path.Combine(Path.GetDirectoryName(main) ?? ChartsDir, name);
    }

    /// <summary>All saved versions for a song, ordered by version number.</summary>
    public static List<(int Version, string Path)> ListVersions(string songName)
    {
        string safe = Sanitise(songName);
        var found = new Dictionary<int, string>();

        foreach (string root in new[] { ChartsDir, UserChartsDir })
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (string file in Directory.GetFiles(root, safe + ".v*" + Chart.Extension))
            {
                string stem = Path.GetFileNameWithoutExtension(file);
                string prefix = safe + ".v";

                if (stem.Length > prefix.Length && stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(stem[prefix.Length..], out int version) && version > 0)
                {
                    found[version] = file;
                }
            }
        }

        var list = new List<(int Version, string Path)>();

        foreach ((int version, string path) in found)
        {
            list.Add((version, path));
        }

        list.Sort((a, b) => a.Version.CompareTo(b.Version));
        return list;
    }

    /// <summary>Saves a copy of the chart as the next free version. Returns the new path.</summary>
    public static string SaveVersion(Chart chart, string songName)
    {
        int version = 1;

        foreach ((int existing, string _) in ListVersions(songName))
        {
            version = Math.Max(version, existing + 1);
        }

        string path = VersionPath(songName, version);
        Save(chart, path);
        return path;
    }

    /// <summary>
    /// Updates just the <c>author_score</c> header in an existing chart file,
    /// preserving the rest of the text. Returns false if the file is missing.
    /// </summary>
    public static bool SetAuthorScore(string path, int score)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return false;
            }

            string text = File.ReadAllText(path);
            File.WriteAllText(path, ChartText.SetAuthorScore(text, score));
            GD.Print($"ChartStore: saved author score {score} to {path}");
            return true;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"ChartStore: cannot save author score to {path}: {ex.Message}");
            return false;
        }
    }

    private static string Sanitise(string name)
    {
        var chars = new char[name.Length];
        int n = 0;

        foreach (char c in name)
        {
            if (c == '|' || c == '\n' || c == '\r')
            {
                continue;
            }

            chars[n++] = char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == ' ' || c == '.' || c == '\'' || c == '(' || c == ')'
                ? c
                : '_';
        }

        string result = new string(chars, 0, n).Trim();

        return result.Length == 0 ? "untitled" : result;
    }
}
