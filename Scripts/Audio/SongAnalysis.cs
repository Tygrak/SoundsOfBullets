using System;
using System.Collections.Generic;

namespace SoundOfBullets.Audio;

/// <summary>Which part of the kit produced an onset.</summary>
public enum DrumKind
{
    Kick,
    Snare,
    Hat,
    Other,
}

/// <summary>One detected musical event, in seconds from the start of the track.</summary>
public readonly struct MusicEvent
{
    public readonly float Time;
    public readonly float Strength;
    public readonly DrumKind Kind;

    /// <summary>Beat index inside the bar (0 = downbeat), or -1 if off-grid.</summary>
    public readonly int BeatInBar;

    /// <summary>Dominant pitch at the onset in MIDI note numbers, 0 when unknown.</summary>
    public readonly float Midi;

    public MusicEvent(float time, float strength, DrumKind kind, int beatInBar, float midi = 0f)
    {
        Time = time;
        Strength = strength;
        Kind = kind;
        BeatInBar = beatInBar;
        Midi = midi;
    }

    public bool IsDownbeat => BeatInBar == 0;
}

/// <summary>
/// The result of analysing a track: tempo, beat grid, drum onsets, loudness and
/// brightness curves, key and per-bar intensity. Everything the danmaku generator
/// needs in order to react to the music.
/// </summary>
public sealed class SongAnalysis
{
    public required string SongName { get; init; }

    /// <summary>Analysis frames per second (sample rate / hop).</summary>
    public required int FrameRate { get; init; }

    public required float Duration { get; init; }

    /// <summary>Estimated tempo in beats per minute.</summary>
    public required float Bpm { get; init; }

    public required int BeatsPerBar { get; init; }

    /// <summary>Beat times in seconds, starting at the first detected beat.</summary>
    public required float[] BeatTimes { get; init; }

    /// <summary>RMS loudness per analysis frame, 0..1.</summary>
    public required float[] Rms { get; init; }

    /// <summary>Integrated K-weighted perceived loudness in LUFS (mono BS.1770-style).</summary>
    public float IntegratedLufs { get; init; } = -70f;

    /// <summary>Highest absolute decoded sample value, 0..1 (or higher if clipped).</summary>
    public float Peak { get; init; } = 1f;

    /// <summary>Spectral centroid in Hz per analysis frame.</summary>
    public required float[] Centroid { get; init; }

    /// <summary>Normalised intensity per bar (0..1).</summary>
    public required float[] BarIntensity { get; init; }

    /// <summary>Detected onsets, sorted by time.</summary>
    public required MusicEvent[] Events { get; init; }

    /// <summary>Average chroma (12 pitch classes).</summary>
    public required float[] Chroma { get; init; }

    /// <summary>Rough genre guess from tempo, spectrum and density.</summary>
    public string Genre { get; init; } = "unknown";

    public required string KeyName { get; init; }

    public required int KickCount { get; init; }
    public required int SnareCount { get; init; }
    public required int HatCount { get; init; }

    /// <summary>
    /// Stretches of the track with a distinct character. Sections drive the pattern
    /// family the generator uses, so a chorus does not look like the verse.
    /// </summary>
    public SongSection[] Sections { get; init; } = Array.Empty<SongSection>();

    /// <summary>Moments where a band/instrument became prominent.</summary>
    public InstrumentEntrance[] Entrances { get; init; } = Array.Empty<InstrumentEntrance>();

    /// <summary>Moments where a whole new layer started and stayed (piano entering, etc.).</summary>
    public LayerChange[] LayerChanges { get; init; } = Array.Empty<LayerChange>();

    /// <summary>Section containing <paramref name="seconds"/> (never null once analysed).</summary>
    public SongSection? SectionAt(float seconds)
    {
        for (int i = 0; i < Sections.Length; i++)
        {
            if (Sections[i].Contains(seconds))
            {
                return Sections[i];
            }
        }

        return Sections.Length > 0 ? Sections[^1] : null;
    }

    public int FrameFor(float seconds) => (int)(seconds * FrameRate);

    public float RmsAt(float seconds)
    {
        int i = FrameFor(seconds);
        return (uint)i < (uint)Rms.Length ? Rms[i] : 0f;
    }

    /// <summary>0..1 loudness at a point in time, smoothed over ~200 ms.</summary>
    public float LoudnessAt(float seconds)
    {
        int centre = FrameFor(seconds);
        int radius = Math.Max(1, FrameRate / 8);
        float sum = 0f;
        int count = 0;

        for (int i = centre - radius; i <= centre + radius; i++)
        {
            if ((uint)i < (uint)Rms.Length)
            {
                sum += Rms[i];
                count++;
            }
        }

        return count == 0 ? 0f : sum / count;
    }

    /// <summary>Brightness 0..1 (spectral centroid mapped to a musical range).</summary>
    public float BrightnessAt(float seconds)
    {
        int i = FrameFor(seconds);
        if ((uint)i >= (uint)Centroid.Length)
        {
            return 0.5f;
        }

        return Math.Clamp((float)(Math.Log2(Math.Max(60.0, Centroid[i]) / 200.0) / 5.0), 0f, 1f);
    }

    /// <summary>Intensity of the bar that contains <paramref name="seconds"/>.</summary>
    public float BarIntensityAt(float seconds)
    {
        if (BeatTimes.Length == 0 || BarIntensity.Length == 0)
        {
            return 0.5f;
        }

        float barSeconds = (float)(BeatsPerBar * 60.0 / Math.Max(1f, Bpm));
        int bar = (int)((seconds - BeatTimes[0]) / Math.Max(0.001f, barSeconds));

        return BarIntensity[Math.Clamp(bar, 0, BarIntensity.Length - 1)];
    }

    /// <summary>Dominant pitch class, used to pick a colour.</summary>
    public int DominantPitchClass()
    {
        int best = 0;
        float bestValue = -1f;

        for (int i = 0; i < Chroma.Length; i++)
        {
            if (Chroma[i] > bestValue)
            {
                bestValue = Chroma[i];
                best = i;
            }
        }

        return best;
    }

    /// <summary>Index of the event that starts at or after <paramref name="seconds"/>.</summary>
    public int EventIndexAfter(float seconds)
    {
        int lo = 0;
        int hi = Events.Length;

        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;

            if (Events[mid].Time < seconds)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    public string Summary()
    {
        var moods = new System.Collections.Generic.List<string>(Sections.Length);

        foreach (SongSection section in Sections)
        {
            moods.Add($"{section.Mood}@{section.Start:0}s");
        }

        return $"{Bpm:0.0} BPM, {KeyName}, {Genre}, {Events.Length} onsets " +
               $"({KickCount} kick / {SnareCount} snare / {HatCount} hat), " +
               $"{Duration:0.0}s, {BeatTimes.Length} beats, " +
               $"{Sections.Length} sections [{string.Join(" ", moods)}], " +
               $"{Entrances.Length} entrances";
    }
}
