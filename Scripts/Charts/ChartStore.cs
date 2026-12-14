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
