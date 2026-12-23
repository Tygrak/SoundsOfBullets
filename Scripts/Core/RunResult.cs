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

    /// <summary>How many times the player continued after dying this run.</summary>
    public int Continues;

    /// <summary>Score lost to continues (50% of the score at each continue).</summary>
    public int ContinuePenalty;

    /// <summary>Bonus awarded for using no bombs and taking no hits.</summary>
    public int PerfectionBonus;

    /// <summary>Bombs used during the run.</summary>
    public int BombsUsed;

    /// <summary>How many times the boss bar was emptied.</summary>
    public int Breaks;

    /// <summary>Length of the run in seconds (the track length at completion).</summary>
    public float Duration;

    /// <summary>Author score stored on the chart at the time of this run (0 = none).</summary>
    public int AuthorScore;

    /// <summary>
    /// For validation runs: the candidate author score, i.e. this run's score with
    /// all hit penalties added back.
    /// </summary>
    public int AuthorScoreCandidate;

    /// <summary>True when this run was started from the editor's Validate button.</summary>
    public bool IsValidation;

    /// <summary>True when the development autoplay bot played this run (never saved as a high score).</summary>
    public bool IsAutoplay;

    /// <summary>Chart file this run belongs to, so the result screen can save its score.</summary>
    public string ChartPath = string.Empty;

    /// <summary>Damage points per second, a rough "how well did I shoot" measure.</summary>
    public float DamagePerSecond => Duration > 0.5f ? DamagePoints / Duration : 0f;

    /// <summary>Letter grade for a score against the chart's author score.</summary>
    public static string GradeForScore(int score, int authorScore)
    {
        if (authorScore <= 0)
        {
            return string.Empty;
        }

        double ratio = score / (double)authorScore;

        if (ratio > 1.0) return "S+";
        if (ratio >= 0.98) return "S";
        if (ratio >= 0.90) return "A";
        if (ratio >= 0.80) return "B";
        if (ratio >= 0.70) return "C";
        if (ratio >= 0.60) return "D";
        if (ratio >= 0.50) return "E";
        return "F";
    }

    public string Grade => GradeForScore(Score, AuthorScore);

    /// <summary>Whole-number percentage of the author score (0 when unset).</summary>
    public static int PercentOfAuthor(int score, int authorScore) =>
        authorScore > 0 ? (int)Math.Round(score * 100.0 / authorScore) : 0;

    public int AuthorPercent => PercentOfAuthor(Score, AuthorScore);
}
