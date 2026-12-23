using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace SoundOfBullets.Audio;

/// <summary>A lyric record that passed verification.</summary>
public sealed class LyricsMatch
{
    public string Title = string.Empty;
    public string Artist = string.Empty;
    public double Duration;
    public string Lrc = string.Empty;
}

/// <summary>
/// Fetches synced lyrics from LRCLIB (https://lrclib.net).
///
/// <para>LRCLIB is free and needs no key: <c>/api/get</c> takes an exact artist,
/// title and duration, <c>/api/search</c> takes loose keywords. Both return
/// <c>syncedLyrics</c> as LRC, which is exactly what <see cref="Lyrics"/> parses.</para>
///
/// <para>File names are inconsistent ("Artist - Title" in some folders, "Title -
/// Artist" in others), so several candidate requests are tried in order and every
/// result is verified against the parsed names and, most importantly, the track's
/// own duration. A wrong match is worse than none.</para>
///
/// <para>The docs ask clients to identify themselves with a <c>User-Agent</c> and to
/// stay well under a request per second, which an on-demand action easily does.</para>
/// </summary>
public partial class LyricsFetcher : Node
{
    private const string Base = "https://lrclib.net";

    private HttpRequest _request = null!;
    private readonly Queue<string> _pending = new();
    private Action<LyricsMatch?>? _onDone;

    private string _title = string.Empty;
    private string _artist = string.Empty;
    private double _duration;

    public override void _Ready()
    {
        _request = new HttpRequest
        {
            Timeout = 10.0,
            UseThreads = true,
        };

        AddChild(_request);
        _request.RequestCompleted += OnCompleted;
    }

    /// <summary>
    /// Runs the candidate URLs in order until one returns a record that verifies.
    /// <paramref name="artist"/> and <paramref name="title"/> are used only for
    /// scoring; <paramref name="duration"/> is the strongest signal.
    /// </summary>
    public void Fetch(IReadOnlyList<string> candidates, string artist, string title, double duration,
        Action<LyricsMatch?> onDone)
    {
        _pending.Clear();

        foreach (string url in candidates)
        {
            _pending.Enqueue(url);
        }

        _artist = artist;
        _title = title;
        _duration = duration;
        _onDone = onDone;

        Next();
    }

    private void Next()
    {
        if (_pending.Count == 0)
        {
            Finish(null);
            return;
        }

        string url = _pending.Dequeue();

        string[] headers =
        {
            "User-Agent: SoundOfBullets/1.0 (https://github.com/sound-of-bullets)",
            "Accept: application/json",
        };

        if (_request.Request(url, headers, HttpClient.Method.Get) != Error.Ok)
        {
            Next();
        }
    }

    private void OnCompleted(long result, long responseCode, string[] headers, byte[] body)
    {
        _ = result;
        _ = headers;

        if (responseCode == 200)
        {
            LyricsMatch? match = ExtractBest(body);

            if (match != null)
            {
                Finish(match);
                return;
            }
        }

        // 404, rate limited or no acceptable record: try the next strategy.
        Next();
    }

    /// <summary>Parses a record or an array of records and keeps the best verified one.</summary>
    private LyricsMatch? ExtractBest(byte[] body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;

            LyricsMatch? best = null;
            double bestScore = 0.0;

            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement record in root.EnumerateArray())
                {
                    double score = Score(record, out LyricsMatch? match);

                    if (match != null && score > bestScore)
                    {
                        best = match;
                        bestScore = score;
                    }
                }
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                double score = Score(root, out LyricsMatch? match);

                if (match != null)
                {
                    best = match;
                    bestScore = score;
                }
            }

            return bestScore >= 2.0 ? best : null;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"Lyrics: cannot parse response: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Scores a record: duration is worth the most, then title, then artist.
    /// Returns 0 (and a null match) when it cannot be the same song.
    /// </summary>
    private double Score(JsonElement record, out LyricsMatch? match)
    {
        match = null;

        if (record.ValueKind != JsonValueKind.Object)
        {
            return 0.0;
        }

        if (record.TryGetProperty("instrumental", out JsonElement instrumental)
            && instrumental.ValueKind == JsonValueKind.True)
        {
            return 0.0;
        }

        if (!record.TryGetProperty("syncedLyrics", out JsonElement synced)
            || synced.ValueKind != JsonValueKind.String)
        {
            return 0.0;
        }

        string? lrc = synced.GetString();

        if (string.IsNullOrWhiteSpace(lrc) || !lrc.Contains('['))
        {
            return 0.0;
        }

        string trackName = ReadString(record, "trackName");
        string artistName = ReadString(record, "artistName");
        double duration = record.TryGetProperty("duration", out JsonElement d) && d.ValueKind == JsonValueKind.Number
            ? d.GetDouble()
            : 0.0;

        double score = 0.0;

        // When the track's length is known, a record without one cannot be verified
        // and is far more likely to be a different song with the same title.
        if (_duration > 1.0 && duration <= 1.0)
        {
            return 0.0;
        }

        if (_duration > 1.0 && duration > 1.0)
        {
            double diff = Math.Abs(duration - _duration);
            // Tight, length-aware tolerance: same-name tracks can differ by only a
            // few seconds, so 5% was wide enough to accept the wrong recording.
            double tolerance = Math.Clamp(_duration * 0.02, 2.0, 5.0);

            if (diff > tolerance)
            {
                return 0.0;
            }

            score += diff <= 0.8 ? 3.5 : diff <= 2.0 ? 2.5 : diff <= tolerance ? 1.5 : 1.0;
        }

        // Folders disagree about which side of the dash is the artist, so accept a
        // record when the names match either way round. A record whose names do not
        // line up is rejected however close its duration is: a wrong lyric sheet is
        // worse than none.
        bool titleIsTrack = Similar(_title, trackName);
        bool artistIsArtist = Similar(_artist, artistName);
        bool swapped = Similar(_title, artistName) && Similar(_artist, trackName);

        bool namesOk = (titleIsTrack && artistIsArtist)
                       || swapped
                       || (_artist.Length == 0 && titleIsTrack);

        if (!namesOk)
        {
            return 0.0;
        }

        score += titleIsTrack ? 2.0 : 2.5;

        if (_artist.Length > 0)
        {
            score += artistIsArtist || swapped ? 1.0 : 0.0;
        }

        // Exact equality beats a containment match, which is what separates
        // "Slime / Gezebelle Gaburgably" from "Afterparty Gezebelle Gaburgably".
        string titleKey = Normalise(_title);

        if (titleKey == Normalise(trackName) || titleKey == Normalise(artistName))
        {
            score += 1.5;
        }

        if (_artist.Length > 0
            && (Normalise(_artist) == Normalise(artistName) || Normalise(_artist) == Normalise(trackName)))
        {
            score += 1.0;
        }

        match = new LyricsMatch
        {
            Title = trackName,
            Artist = artistName,
            Duration = duration,
            Lrc = lrc,
        };

        return score;
    }

    private static string ReadString(JsonElement record, string property) =>
        record.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    /// <summary>Loose name comparison: exact, containment, or most words shared.</summary>
    private static bool Similar(string a, string b)
    {
        string x = Normalise(a);
        string y = Normalise(b);

        if (x.Length == 0 || y.Length == 0)
        {
            return false;
        }

        if (x == y || x.Contains(y) || y.Contains(x))
        {
            return true;
        }

        string[] left = x.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] right = y.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int shared = 0;

        foreach (string word in left)
        {
            if (Array.IndexOf(right, word) >= 0)
            {
                shared++;
            }
        }

        double jaccard = shared / (double)Math.Max(left.Length, right.Length);
        return jaccard >= 0.6;
    }

    private static string Normalise(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);

        foreach (char c in value.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(c);
            }
            else if (c is ' ' or '-' or '_' or '&' or '\'')
            {
                builder.Append(' ');
            }
        }

        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private void Finish(LyricsMatch? match)
    {
        Action<LyricsMatch?>? callback = _onDone;
        _onDone = null;
        _pending.Clear();
        callback?.Invoke(match);
    }
}
