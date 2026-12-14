using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.Charts;

/// <summary>
/// Imports rhythm-game charts into the danmaku chart format.
///
/// <para>Supported inputs: osu! beatmaps (<c>.osu</c>, standard and mania), StepMania /
/// Etterna (<c>.sm</c>, <c>.ssc</c>) and Quaver (<c>.qua</c>). Online converters such as
/// Cascade or UBE can turn other formats (BMS, Malody, osu! packs) into one of these.
/// Every hit becomes a single aimed bullet from its column at the top of the field, so
/// the rhythm of the original chart becomes the rhythm of the danmaku and the result
/// can be edited like any other chart.</para>
/// </summary>
public static class ChartImporter
{
    private readonly struct Hit
    {
        public readonly float Time;
        public readonly float Lane;
        public readonly bool Hold;

        public Hit(float time, float lane, bool hold)
        {
            Time = time;
            Lane = lane;
            Hold = hold;
        }
    }

    private sealed class SongData
    {
        public readonly List<Hit> Hits = new();
        public float Bpm = 120f;
        public float Offset;
        public int Keys = 4;
        public string Format = string.Empty;
        public float Duration;
    }

    public static bool CanImport(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".osu" or ".sm" or ".ssc" or ".qua";
    }

    /// <summary>Parses a rhythm-game chart and returns a playable danmaku chart, or null.</summary>
    public static Chart? Import(string path, string chartName)
    {
        try
        {
            string text = File.ReadAllText(path);
            string ext = Path.GetExtension(path).ToLowerInvariant();

            SongData? data = ext switch
            {
                ".osu" => ParseOsu(text),
                ".sm" or ".ssc" => ParseStepmania(text),
                ".qua" => ParseQuaver(text),
                _ => null,
            };

            if (data == null || data.Hits.Count == 0)
            {
                GD.PrintErr($"ChartImporter: no notes found in {path}");
                return null;
            }

            Chart chart = Build(data, chartName, Path.GetFileName(path));
            GD.Print($"ChartImporter: imported {data.Hits.Count} hits ({data.Format}, {data.Keys}K, " +
                     $"{data.Bpm:0.##} BPM) from {Path.GetFileName(path)}");
            return chart;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"ChartImporter: cannot import {path}: {ex.Message}");
            return null;
        }
    }

    private static Chart Build(SongData data, string chartName, string source)
    {
        var chart = new Chart
        {
            Name = chartName,
            Bpm = Math.Clamp(data.Bpm, 20f, 400f),
            Offset = data.Offset,
            Generator = $"imported-{data.Format} ({source})",
        };

        Color[] palette = { Palette.Pink, Palette.Teal, Palette.Orange, Palette.Violet, Palette.Blue, Palette.Green };

        foreach (Hit hit in data.Hits)
        {
            float fraction = data.Keys > 1 ? hit.Lane / (data.Keys - 1f) : 0.5f;
            Color colour = palette[Math.Abs((int)MathF.Round(hit.Lane)) % palette.Length];

            chart.Notes.Add(new ChartNote
            {
                Time = Math.Max(0f, hit.Time),
                Kind = NoteKind.Stream,
                FromBoss = false,
                X = 0.12f + 0.76f * fraction,
                Y = 0.03f,
                Angle = MathF.PI * 0.5f,
                AimPlayer = true,
                Count = 1,
                Speed = 1.7f + 0.25f * fraction,
                Spread = 0.02f,
                Proto = "rice",
                ColorValue = colour,
            });
        }

        chart.Notes.Sort((a, b) => a.Time.CompareTo(b.Time));
        return chart;
    }

    // ---------------------------------------------------------------------
    // osu! (.osu)
    // ---------------------------------------------------------------------

    private static SongData ParseOsu(string text)
    {
        var data = new SongData { Format = "osu" };
        string section = string.Empty;
        bool gotTiming = false;

        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();

            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1];
                continue;
            }

            if (section == "Difficulty")
            {
                string[] pair = line.Split(':', 2);

                if (pair.Length == 2 && pair[0].Trim() == "CircleSize"
                    && float.TryParse(pair[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float cs))
                {
                    data.Keys = Math.Clamp((int)MathF.Round(cs), 1, 18);
                }
            }
            else if (section == "Events")
            {
                // Nothing to do.
            }
            else if (section == "TimingPoints" && !gotTiming)
            {
                string[] parts = line.Split(',');

                if (parts.Length >= 7 && parts[6].Trim() == "1"
                    && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float ms)
                    && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float beatLength)
                    && beatLength > 0f)
                {
                    data.Offset = ms / 1000f;
                    data.Bpm = 60000f / beatLength;
                    gotTiming = true;
                }
            }
            else if (section == "HitObjects")
            {
                string[] parts = line.Split(',');

                if (parts.Length >= 4
                    && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                    && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float ms)
                    && int.TryParse(parts[3], out int type))
                {
                    int flags = type & 0b1011; // circle, slider, spinner, mania hold

                    if ((type & 1) == 0 && (type & 2) == 0 && (type & 128) == 0)
                    {
                        continue; // spinner
                    }

                    float lane = Math.Clamp(x / 512f, 0f, 0.9999f) * data.Keys;
                    bool hold = (type & 128) != 0;
                    data.Hits.Add(new Hit(ms / 1000f, MathF.Floor(lane), hold));
                    data.Duration = Math.Max(data.Duration, ms / 1000f);
                    _ = flags;
                }
            }
        }

        return data;
    }

    // ---------------------------------------------------------------------
    // StepMania / Etterna (.sm, .ssc)
    // ---------------------------------------------------------------------

    private static SongData ParseStepmania(string text)
    {
        var data = new SongData { Format = "stepmania" };
        var bpms = new List<(float Beat, float Bpm)>();

        MatchCollection matches = Regex.Matches(text, @"#([A-Z]+):([^;]*);", RegexOptions.Singleline);

        foreach (Match match in matches)
        {
            string tag = match.Groups[1].Value.ToUpperInvariant();
            string value = match.Groups[2].Value.Trim();

            if (tag == "OFFSET"
                && float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float offset))
            {
                data.Offset = -offset;
            }
            else if (tag == "BPMS")
            {
                foreach (string piece in value.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] pair = piece.Split('=');

                    if (pair.Length == 2
                        && float.TryParse(pair[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float beat)
                        && float.TryParse(pair[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float bpm)
                        && bpm > 0f)
                    {
                        bpms.Add((beat, bpm));
                    }
                }
            }
        }

        bpms.Sort((a, b) => a.Beat.CompareTo(b.Beat));

        if (bpms.Count == 0)
        {
            bpms.Add((0f, 120f));
        }

        data.Bpm = bpms[0].Bpm;

        foreach (Match match in matches)
        {
            if (match.Groups[1].Value.ToUpperInvariant() != "NOTES")
            {
                continue;
            }

            // #NOTES: type : description : difficulty : meter : radar : note data ;
            string[] parts = match.Groups[2].Value.Split(':');

            if (parts.Length < 6)
            {
                continue;
            }

            string noteData = parts[5];
            string[] measures = noteData.Split(',');

            for (int m = 0; m < measures.Length; m++)
            {
                string[] rows = measures[m].Split('\n', StringSplitOptions.RemoveEmptyEntries);

                var cleaned = new List<string>();

                foreach (string row in rows)
                {
                    string trimmed = row.Trim();

                    if (trimmed.Length > 0 && !trimmed.StartsWith("//", StringComparison.Ordinal))
                    {
                        cleaned.Add(trimmed);
                    }
                }

                if (cleaned.Count == 0)
                {
                    continue;
                }

                if (m == 0)
                {
                    data.Keys = Math.Max(data.Keys, cleaned[0].Length);
                }

                for (int r = 0; r < cleaned.Count; r++)
                {
                    float beat = m * 4f + r * 4f / cleaned.Count;
                    string row = cleaned[r];

                    for (int lane = 0; lane < row.Length; lane++)
                    {
                        char c = row[lane];

                        if (c is '1' or '2' or '4')
                        {
                            float time = BeatToTime(bpms, beat) + data.Offset;
                            data.Hits.Add(new Hit(time, lane, c != '1'));
                            data.Duration = Math.Max(data.Duration, time);
                        }
                    }
                }
            }

            break; // first difficulty is enough
        }

        return data;
    }

    private static float BeatToTime(List<(float Beat, float Bpm)> bpms, float beat)
    {
        float time = 0f;
        float cursor = 0f;
        float bpm = bpms[0].Bpm;

        foreach ((float at, float next) in bpms)
        {
            if (at >= beat)
            {
                break;
            }

            time += (at - cursor) * 60f / bpm;
            cursor = at;
            bpm = next;
        }

        return time + (beat - cursor) * 60f / bpm;
    }

    // ---------------------------------------------------------------------
    // Quaver (.qua)
    // ---------------------------------------------------------------------

    private static SongData ParseQuaver(string text)
    {
        var data = new SongData { Format = "quaver" };
        string section = string.Empty;
        double? pendingTime = null;
        bool readBpm = false;
        int maxLane = 0;

        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();

            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (!line.StartsWith('-') && line.EndsWith(':'))
            {
                section = line[..^1];
                continue;
            }

            Match time = Regex.Match(line, @"StartTime:\s*(-?\d+)");

            if (section == "TimingPoints")
            {
                if (time.Success)
                {
                    pendingTime = double.Parse(time.Groups[1].Value, CultureInfo.InvariantCulture) / 1000.0;

                    if (!readBpm)
                    {
                        data.Offset = (float)pendingTime.Value;
                    }
                }

                Match bpm = Regex.Match(line, @"Bpm:\s*([0-9.]+)");

                if (bpm.Success && !readBpm
                    && float.TryParse(bpm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float b))
                {
                    data.Bpm = b;
                    readBpm = true;
                }
            }
            else if (section == "HitObjects" && time.Success)
            {
                pendingTime = double.Parse(time.Groups[1].Value, CultureInfo.InvariantCulture) / 1000.0;
            }
            else if (section == "HitObjects" && pendingTime.HasValue)
            {
                Match lane = Regex.Match(line, @"Lane:\s*(\d+)");

                if (lane.Success && int.TryParse(lane.Groups[1].Value, out int l))
                {
                    maxLane = Math.Max(maxLane, l + 1);
                    data.Hits.Add(new Hit((float)pendingTime.Value, l, false));
                    data.Duration = Math.Max(data.Duration, (float)pendingTime.Value);
                    pendingTime = null;
                }
            }
        }

        data.Keys = Math.Max(1, maxLane);
        return data;
    }
}
