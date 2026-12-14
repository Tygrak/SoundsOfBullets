using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;

namespace SoundOfBullets.Audio;

/// <summary>One timed lyric line.</summary>
public sealed class LyricLine
{
    public float Time;

    /// <summary>Start of the last syllable, when the file has word timings.</summary>
    public float End;

    public string Text = string.Empty;

    /// <summary>-1 (sad/angry) .. +1 (happy/bright), from a small word list.</summary>
    public float Sentiment;

    /// <summary>Length in seconds, used as an emphasis measure.</summary>
    public float Length => Math.Max(0f, End - Time);
}

/// <summary>
/// Song lyrics: parses LRC files and estimates a crude sentiment per line.
///
/// <para>LRC is what LRCLIB returns (<c>[00:17.12] text</c>), what most karaoke
/// players use, and what a synced-lyrics sidecar is, so supporting it directly
/// covers every source worth having. Lines without timestamps are still accepted
/// and distributed over the track so the words are available for sentiment even
/// when nobody timed them.</para>
/// </summary>
public static class Lyrics
{
    /// <summary>Small valence lexicon; enough to tell a love song from a break-up.</summary>
    private static readonly Dictionary<string, float> Lexicon = new(StringComparer.OrdinalIgnoreCase)
    {
        ["love"] = 0.8f, ["happy"] = 0.8f, ["smile"] = 0.7f, ["light"] = 0.5f,
        ["bright"] = 0.6f, ["dream"] = 0.4f, ["shine"] = 0.6f, ["free"] = 0.6f,
        ["alive"] = 0.6f, ["good"] = 0.5f, ["sun"] = 0.5f, ["warm"] = 0.5f,
        ["home"] = 0.5f, ["laugh"] = 0.7f, ["fly"] = 0.5f, ["gold"] = 0.5f,
        ["high"] = 0.3f, ["together"] = 0.6f, ["forever"] = 0.4f, ["friends"] = 0.6f,
        ["okay"] = 0.3f, ["fine"] = 0.3f, ["yes"] = 0.4f, ["win"] = 0.5f,
        ["hate"] = -0.9f, ["sad"] = -0.7f, ["cry"] = -0.7f, ["tears"] = -0.7f,
        ["pain"] = -0.8f, ["dark"] = -0.5f, ["cold"] = -0.4f, ["die"] = -0.9f,
        ["dead"] = -0.9f, ["fear"] = -0.7f, ["lost"] = -0.6f, ["alone"] = -0.7f,
        ["broken"] = -0.8f, ["fall"] = -0.5f, ["fade"] = -0.5f, ["end"] = -0.4f,
        ["no"] = -0.4f, ["never"] = -0.4f, ["burn"] = -0.5f, ["war"] = -0.8f,
        ["scream"] = -0.6f, ["bleed"] = -0.8f, ["empty"] = -0.6f, ["sick"] = -0.7f,
        ["run"] = -0.2f, ["sleep"] = -0.2f, ["grey"] = -0.4f, ["static"] = -0.4f,
    };

    /// <summary>Parses LRC. Returns lines sorted by time (empty when nothing parses).</summary>
    public static List<LyricLine> ParseLrc(string text)
    {
        var lines = new List<LyricLine>();

        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            int close = line.IndexOf(']');

            if (line.Length == 0 || line[0] != '[' || close <= 1)
            {
                continue;
            }

            string body = line[(close + 1)..].Trim();

            if (body.Length == 0)
            {
                continue;
            }

            float time = ParseTimestamp(line[1..close]);

            if (time < 0f)
            {
                // [ar:...] and friends.
                continue;
            }

            lines.Add(new LyricLine { Time = time, Text = body, End = time + 3f });
        }

        lines.Sort((a, b) => a.Time.CompareTo(b.Time));

        for (int i = 0; i < lines.Count; i++)
        {
            float next = i + 1 < lines.Count ? lines[i + 1].Time : lines[i].Time + 4f;
            lines[i].End = Math.Max(lines[i].Time + 0.4f, Math.Min(next, lines[i].Time + 6f));
            lines[i].Sentiment = ScoreSentiment(lines[i].Text);
        }

        return lines;
    }

    /// <summary>Untimed lyrics distributed over the track, for sentiment only.</summary>
    public static List<LyricLine> ParsePlain(string text, float duration)
    {
        var raw = new List<string>();

        foreach (string line in text.Split('\n'))
        {
            string trimmed = line.Trim();

            if (trimmed.Length > 0)
            {
                raw.Add(trimmed);
            }
        }

        var lines = new List<LyricLine>(raw.Count);
        float step = raw.Count > 0 ? duration / (raw.Count + 1) : 1f;

        for (int i = 0; i < raw.Count; i++)
        {
            lines.Add(new LyricLine
            {
                Time = step * (i + 1),
                End = step * (i + 2),
                Text = raw[i],
                Sentiment = ScoreSentiment(raw[i]),
            });
        }

        return lines;
    }

    private static float ParseTimestamp(string value)
    {
        // mm:ss.xx or mm:ss:xx
        int colon = value.IndexOf(':');

        if (colon <= 0)
        {
            return -1f;
        }

        string minutes = value[..colon];
        string rest = value[(colon + 1)..].Replace(':', '.');

        if (!double.TryParse(minutes, NumberStyles.Integer, CultureInfo.InvariantCulture, out double m)
            || !double.TryParse(rest, NumberStyles.Float, CultureInfo.InvariantCulture, out double s))
        {
            return -1f;
        }

        return (float)(m * 60.0 + s);
    }

    /// <summary>Mean lexicon valence of the line's words, clamped to [-1, 1].</summary>
    public static float ScoreSentiment(string text)
    {
        float total = 0f;
        int words = 0;

        foreach (string word in text.Split(new[] { ' ', '\t', ',', '.', '!', '?', '\'', '"', '(', ')', '-' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            words++;

            if (Lexicon.TryGetValue(word, out float value))
            {
                total += value;
            }
        }

        if (words == 0)
        {
            return 0f;
        }

        return Math.Clamp(total / Math.Max(1f, words / 2f), -1f, 1f);
    }

    /// <summary>Average sentiment of a span, used for section colouring.</summary>
    public static float SentimentAt(List<LyricLine> lines, float time)
    {
        if (lines.Count == 0)
        {
            return 0f;
        }

        int index = -1;

        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Time <= time)
            {
                index = i;
            }
            else
            {
                break;
            }
        }

        return index < 0 ? 0f : lines[index].Sentiment;
    }
}
