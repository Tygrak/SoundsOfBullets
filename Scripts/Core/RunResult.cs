using System;

namespace SoundOfBullets.Core;

/// <summary>Everything the results screen shows about the run that just ended.</summary>
public sealed class RunResult
{
    public string Song = string.Empty;
    public string SongPath = string.Empty;

    public int Score;
    public int DamagePoints;
    public int Bonus;
    public int Graze;
    public int GrazeCount;
    public int Hits;
    public int HitPenalty;

    /// <summary>How many times the boss bar was emptied.</summary>
    public int Breaks;

    public float Duration;

    /// <summary>Damage points per second, a rough "how well did I shoot" measure.</summary>
    public float DamagePerSecond => Duration > 0.5f ? DamagePoints / Duration : 0f;
}
