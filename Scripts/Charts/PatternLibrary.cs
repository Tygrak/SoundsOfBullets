using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.Charts;

/// <summary>
/// One reusable pattern from the common pattern library. Library files use the same
/// <c>pattern &lt;name&gt; ... end</c> syntax as chart files; one <c>.sob</c> file in
/// <c>Patterns/</c> (project) or <c>user://Patterns</c> can hold several patterns.
/// Library-only properties go inside the block before the script:
/// <code>
/// pattern full_width_slow_rain
/// colors:#9fd0ff,#b7e3ff,#ff7fd2
/// tags:common,calm,rain
/// family:full_width_slow_rain   // optional variation group
/// desc:"Slow rain across the full width..."
/// default:
///   shot(boss, 0, form=ring, count=14, speed=1.6, sprite=wave, color={color1})
///   ...
/// end
/// </code>
/// <c>{color1}</c> ... <c>{color8}</c> are replaced when the pattern is
/// previewed or copied into a chart, so each use can be recoloured independently.
/// A <c>family:</c> property groups patterns as variations of one idea (the
/// generator scores the family once and rotates its members); a pattern without
/// an explicit family is its own single-member family.
/// Any pattern header fields (such as <c>speed=</c> or <c>color=</c>) are kept as
/// pattern defaults when the pattern is copied.
/// </summary>
public sealed class PatternLibraryEntry
{
    public const int MaxColors = 8;

    public string Name = "pattern";
    public string Description = string.Empty;
    public string Tags = string.Empty;

    /// <summary>
    /// Optional variation-family label. Patterns with the same family are treated as
    /// interchangeable variations of one idea: the generator picks the family by how
    /// well it fits the music, then rotates through its variations over time. An empty
    /// family means the pattern is its own single-member family.
    /// </summary>
    public string Family = string.Empty;

    public string FamilyKey => string.IsNullOrWhiteSpace(Family) ? Name : Family.Trim();

    public string File = string.Empty;

    public readonly Color[] Colors =
    {
        new("#ff7fd2"),
        new("#5ef0d8"),
        new("#ffc94a"),
        new("#9ad7ff"),
        new("#ff8c42"),
        new("#7dff6a"),
        new("#b48cff"),
        new("#ffffff"),
    };

    public readonly List<string> Lines = new();

    /// <summary>Non-metadata pattern header fields, carried over into chart copies.</summary>
    public readonly Dictionary<string, string> Defaults = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Returns the pattern body with up to eight colour slots substituted. Any
    /// supplied colours override the entry's defaults; omitted slots fall back to
    /// <see cref="Colors"/>.
    /// </summary>
    public List<string> RenderLines(params Color[] colors)
    {
        var rendered = new List<string>(Lines.Count);
        var replacements = new string[MaxColors];

        for (int i = 0; i < MaxColors; i++)
        {
            Color c = colors.Length > i ? colors[i] : Colors[i];
            replacements[i] = "#" + c.ToHtml(false);
        }

        foreach (string line in Lines)
        {
            string current = line;

            for (int i = 0; i < MaxColors; i++)
            {
                current = current.Replace("{color" + (i + 1) + "}", replacements[i]);
            }

            rendered.Add(current);
        }

        return rendered;
    }

    public List<string> RenderLines() => RenderLines(Array.Empty<Color>());
}

public static class PatternLibrary
{
    public static string ProjectDir => ProjectSettings.GlobalizePath("res://Patterns");
    public static string UserDir => ProjectSettings.GlobalizePath("user://Patterns");

    /// <summary>Loads every library pattern, user patterns overriding project ones by name.</summary>
    public static List<PatternLibraryEntry> LoadAll()
    {
        var byName = new Dictionary<string, PatternLibraryEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (string root in new[] { ProjectDir, UserDir })
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            string[] files;

            try
            {
                files = Directory.GetFiles(root, "*.sob");
            }
            catch (Exception)
            {
                continue;
            }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            foreach (string file in files)
            {
                foreach (PatternLibraryEntry entry in TryLoadFile(file))
                {
                    byName[entry.Name] = entry;
                }
            }
        }

        var list = new List<PatternLibraryEntry>(byName.Values);
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    public static PatternLibraryEntry? Find(string name)
    {
        foreach (PatternLibraryEntry entry in LoadAll())
        {
            if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>
    /// Cheap change stamp over every library file (path + last write time + size),
    /// used by the pattern test room to reload when a .sob file is edited on disk.
    /// </summary>
    public static string ComputeStamp()
    {
        var parts = new List<string>();

        foreach (string root in new[] { ProjectDir, UserDir })
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            string[] files;

            try
            {
                files = Directory.GetFiles(root, "*.sob");
            }
            catch (Exception)
            {
                continue;
            }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            foreach (string file in files)
            {
                try
                {
                    var info = new FileInfo(file);
                    parts.Add($"{file}:{info.LastWriteTimeUtc.Ticks}:{info.Length}");
                }
                catch (Exception)
                {
                    // A file removed mid-scan will be noticed on the next poll.
                }
            }
        }

        return string.Join("|", parts);
    }

    /// <summary>
    /// Reads every <c>pattern ... end</c> block in one library file using the normal
    /// chart text parser. A file can hold any number of patterns, and a file with no
    /// <c>pattern</c> header is treated as one pattern named after the file.
    /// </summary>
    private static List<PatternLibraryEntry> TryLoadFile(string path)
    {
        var result = new List<PatternLibraryEntry>();

        try
        {
            string text = System.IO.File.ReadAllText(path);
            var chart = new Chart();
            ChartText.Parse(text, chart);

            foreach (ChartScript.Pattern pattern in chart.Patterns)
            {
                if (pattern.Lines.Count == 0)
                {
                    continue;
                }

                var entry = new PatternLibraryEntry
                {
                    Name = pattern.Name,
                    File = path,
                };
                bool bodyStarted = false;

                foreach (string rawLine in pattern.Lines)
                {
                    string line = rawLine.Trim();

                    if (line.Length == 0)
                    {
                        continue;
                    }

                    // Library properties live inside the block before the script.
                    if (!bodyStarted && TryReadProperty(line, entry))
                    {
                        continue;
                    }

                    bodyStarted = true;
                    entry.Lines.Add(line);
                }

                if (entry.Lines.Count == 0)
                {
                    continue;
                }

                // Keep ordinary pattern header fields (speed=, color=, ...) as defaults.
                foreach ((string key, string value) in pattern.Fields)
                {
                    entry.Defaults[key] = value;
                }

                result.Add(entry);
            }

            if (result.Count == 0)
            {
                // Fallback for a bare script file without a `pattern` header.
                var fallback = new PatternLibraryEntry
                {
                    Name = Path.GetFileNameWithoutExtension(path),
                    File = path,
                };

                foreach (string raw in text.Split('\n'))
                {
                    string line = raw.Trim();

                    if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    fallback.Lines.Add(line);
                }

                if (fallback.Lines.Count > 0)
                {
                    result.Add(fallback);
                }
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"PatternLibrary: cannot read {path}: {ex.Message}");
        }

        return result;
    }

    /// <summary>Reads one inline library property (`colors:...`, `tags:...`, `desc:...`).</summary>
    private static bool TryReadProperty(string line, PatternLibraryEntry entry)
    {
        int colon = line.IndexOf(':');

        if (colon <= 0)
        {
            return false;
        }

        string key = line[..colon].Trim().ToLowerInvariant();
        string value = line[(colon + 1)..].Trim();

        switch (key)
        {
            case "colors":
            case "colours":
                int slot = 0;

                foreach (string part in value.Split(new[] { ',', ' ', '\t' },
                             StringSplitOptions.RemoveEmptyEntries))
                {
                    if (slot >= entry.Colors.Length)
                    {
                        break;
                    }

                    if (TryParseColor(part, out Color colour))
                    {
                        entry.Colors[slot++] = colour;
                    }
                }

                return true;
            case "tags":
                entry.Tags = value;
                return true;
            case "family":
            case "family_name":
            case "variation_of":
            case "variant_of":
                entry.Family = Unquote(value).Trim();
                return true;
            case "desc":
            case "description":
                entry.Description = Unquote(value);
                return true;
            default:
                return false;
        }
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            value = value[1..^1];
            value = value.Replace("\\\"", "\"").Replace("\\\\", "\\");
        }

        return value;
    }

    private static bool TryParseColor(string text, out Color colour)
    {
        colour = default;

        if (text.Length == 0)
        {
            return false;
        }

        try
        {
            colour = text.StartsWith('#') || text.Contains(',')
                ? new Color(text)
                : ParseColorName(text);
            colour.A = 1f;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static Color ParseColorName(string name) => name.ToLowerInvariant() switch
    {
        "red" => Palette.Red,
        "orange" => Palette.Orange,
        "yellow" => Palette.Yellow,
        "green" => Palette.Green,
        "teal" => Palette.Teal,
        "blue" => Palette.Blue,
        "violet" or "purple" => Palette.Violet,
        "pink" or "magenta" => Palette.Pink,
        "amber" => Palette.Amber,
        "white" => Palette.White,
        _ => Palette.Pink,
    };
}
