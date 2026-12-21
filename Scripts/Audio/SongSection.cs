using System;

namespace SoundOfBullets.Audio;

/// <summary>A stretch of the track that sounds like one thing (verse, drop, break...).</summary>
public sealed class SongSection
{
    public float Start;
    public float End;

    /// <summary>Pattern family the generator uses for this section.</summary>
    public string Mood = "pulse";

    /// <summary>0..1, how loud/busy the section is.</summary>
    public float Energy;

    /// <summary>Measured 0..1 spectral brightness (-1 when not computed).</summary>
    public float Brightness = -1f;

    /// <summary>Measured 0..1 onset density relative to the track (-1 when not computed).</summary>
    public float Density = -1f;

    /// <summary>Measured shares of spectral-flux activity. Sum to ~1.</summary>
    public float KickMix = -1f;
    public float SnareMix = -1f;
    public float HatMix = -1f;
    public float MelodicMix = -1f;

    /// <summary>Index in the song, used to vary colours.</summary>
    public int Index;

    public bool Contains(float time) => time >= Start && time < End;

    public override string ToString() => $"{Start:0.0}-{End:0.0}s {Mood} (e={Energy:0.00})";
}

/// <summary>An instrument (or band) becoming prominent after being quiet.</summary>
public readonly struct InstrumentEntrance
{
    public readonly float Time;

    /// <summary>0 = low, 1 = low-mid, 2 = mid, 3 = high, 4 = air.</summary>
    public readonly int Band;

    public InstrumentEntrance(float time, int band)
    {
        Time = time;
        Band = band;
    }

    public string BandName => Band switch
    {
        0 => "bass",
        1 => "low",
        2 => "mid",
        3 => "high",
        _ => "air",
    };
}

/// <summary>
/// A new sustained layer in the mix: an instrument starting on top of what is already
/// playing. Unlike <see cref="InstrumentEntrance"/> this does not require the band to
/// have been quiet first, so it catches a piano entering over an existing bed.
/// </summary>
public readonly struct LayerChange
{
    public readonly float Time;

    /// <summary>Centre of the strongest rising quarter-octave band, in Hz.</summary>
    public readonly float CentreHz;

    /// <summary>Total rise across the rising bands, in log10 units.</summary>
    public readonly float Strength;

    public LayerChange(float time, float centreHz, float strength)
    {
        Time = time;
        CentreHz = centreHz;
        Strength = strength;
    }

    /// <summary>Coarse band 0..4, matching <see cref="InstrumentEntrance.Band"/>.</summary>
    public int Band => CentreHz switch
    {
        < 120f => 0,
        < 500f => 1,
        < 2000f => 2,
        < 6000f => 3,
        _ => 4,
    };
}
