using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Audio;
using SoundOfBullets.Core;
using SoundOfBullets.Game;

namespace SoundOfBullets.Charts;

/// <summary>
/// Builds a chart from an analysed track.
///
/// <para>This is the "automatic authoring" half of the pipeline: it decides
/// <i>which</i> notes to place and with what parameters, but it emits plain
/// <see cref="ChartNote"/> data. Nothing here talks to the bullet field, so the
/// result can be saved, reopened in the editor and changed by hand.</para>
///
/// <para>Authoring is section aware. The analyser splits the track into stretches
/// with a distinct character (<see cref="SongSection"/>) and the generator gives
/// each section its own <b>pattern family</b>, so a chorus does not look like the
/// verse:</para>
/// <list type="bullet">
/// <item><description><b>pulse</b> — rings on the kick, aimed fans on the snare,
/// side streams on the hats (the classic danmaku reading).</description></item>
/// <item><description><b>spiral</b> — rotating arm bursts, big slow blooms on the
/// downbeat, single spiral ticks on the hats.</description></item>
/// <item><description><b>weave</b> — everything comes from the left and right edges
/// and crosses the field.</description></item>
/// <item><description><b>wall</b> — dense, slow, heavy bullets: fewer notes that
/// each place a lot, with the hats mostly silent.</description></item>
/// <item><description><b>needle</b> — fast thin rings, narrow aimed fans and rapid
/// stream ticks.</description></item>
/// </list>
///
/// <para>On top of that, each section change gets a transition flourish, and a band
/// becoming prominent (a new instrument entering) adds a one-off accent ring.</para>
/// </summary>
public static class ChartGenerator
{
    /// <summary>Spiral-layer notes per second at full intensity.</summary>
    private const float SpiralRate = 3.2f;

    public static Chart Generate(SongAnalysis song, string songPath, List<LyricLine>? lyrics = null)
    {
        var chart = new Chart
        {
            Name = song.SongName,
            SongPath = songPath,
            Bpm = song.Bpm,
            Offset = song.BeatTimes.Length > 0 ? song.BeatTimes[0] : 0f,
            BeatsPerBar = song.BeatsPerBar,
            Volume = ApparentLoudness.NormalisedGain(song.IntegratedLufs, song.Peak),
            Generator = $"automatic ({song.Bpm:0.0} BPM, {song.KeyName}, {song.Genre}, " +
                        $"{song.Sections.Length} sections" +
                        $"{(lyrics != null ? $", {lyrics.Count} lyric lines" : string.Empty)})",
        };

        foreach (SongSection section in song.Sections)
        {
            chart.Sections.Add((section.Start, section.Mood));
        }

        var rng = new RandomNumberGenerator { Seed = 0x5011D0 };

        int melodicCounter = 0;
        int sideCursor = 0;

        // Sparse passages are authored as melodic chains; these track the phrase.
        int chainSide = 0;
        float lastChainTime = -99f;
        int chainIndex = 0;
        int chainNotes = 0;

        foreach (MusicEvent e in song.Events)
        {
            SongSection? section = song.SectionAt(e.Time);
            string mood = section?.Mood ?? "pulse";
            int index = section?.Index ?? 0;

            float intensity = song.BarIntensityAt(e.Time);
            float strength = Math.Clamp(e.Strength, 0f, 1f);

            Color palette = MoodColour(song, index, 0.58f);
            Color accent = MoodColour(song, index + 2, 0.62f);

            // A quiet, thin stretch is the melody's moment: no section family, no
            // filler, just a chain the player streams. Pauses stay empty.
            if (IsSparse(song, e.Time))
            {
                // A real silence stays silent, even if the onset picker caught a
                // reverb tail or a click.
                if (strength >= 0.2f && song.LoudnessAt(e.Time) >= 0.10f)
                {
                    Chain(e, intensity, palette);
                }

                continue;
            }

            switch (mood)
            {
                case "spiral":
                    spiral(song, e, ref melodicCounter, ref sideCursor);
                    break;

                case "weave":
                    weave(song, e, intensity, strength, palette, accent, ref sideCursor);
                    break;

                case "wall":
                    wall(song, e, intensity, strength, palette, accent);
                    break;

                case "needle":
                    needle(song, e, intensity, strength, palette, accent, ref sideCursor);
                    break;

                default:
                    pulse(song, e, intensity, strength, palette, accent, ref melodicCounter, ref sideCursor);
                    break;
            }

            if (e.IsDownbeat)
            {
                Downbeat(chart, mood, e, intensity, accent, index);
            }
        }

        // One bullet per onset, from alternating sides, placed by pitch. Successive
        // notes draw the melody as a line the player streams along; when the phrase
        // stops, the chain stops.
        void Chain(MusicEvent e, float intensity, Color palette)
        {
            if (e.Time - lastChainTime > 0.6f)
            {
                chainSide ^= 1;
                chainIndex = 0;
            }

            lastChainTime = e.Time;
            chainIndex++;

            // Breathe on very fast runs: every other note keeps the chain readable.
            if (LocalRate(song, e.Time, 0.75f) > 9f && chainIndex % 2 == 0)
            {
                return;
            }

            float midi = e.Midi > 0f ? Math.Clamp(e.Midi, 40f, 88f) : 60f;

            // Keep the chain in the upper-middle of the field: it has to be visible and
            // dodgeable, not a free hit on a player resting at the bottom.
            float y = Math.Clamp(0.50f - (midi - 45f) / 43f * 0.38f, 0.12f, 0.52f);
            bool left = chainSide == 0;

            chart.Notes.Add(new ChartNote
            {
                Time = e.Time,
                Kind = NoteKind.Stream,
                X = left ? 0.07f : 0.93f,
                Y = y,
                Angle = left ? 0.10f : (float)(Math.PI - 0.10),
                Count = 1,
                Speed = 3.2f + 1.2f * intensity,
                Spread = 0.03f,
                ColorValue = palette,
                Proto = "rice",
            });

            chainNotes++;
        }

        void spiral(SongAnalysis song, MusicEvent e, ref int melodic, ref int side)        {
            float intensity = song.BarIntensityAt(e.Time);
            Color palette = MoodColour(song, song.SectionAt(e.Time)?.Index ?? 0, 0.58f);
            Color accent = MoodColour(song, song.SectionAt(e.Time)?.Index ?? 0, 0.72f);

            switch (e.Kind)
            {
                case DrumKind.Kick:
                {
                    int arms = 3;
                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Spiral,
                        X = 0.5f,
                        Y = 0.16f,
                        Angle = e.Time * 2.4f,
                        Count = arms,
                        Speed = 1.5f + 1.1f * intensity,
                        Spread = (float)Math.Tau / arms,
                        ColorValue = palette,
                        Proto = "diamond",
                    });

                    break;
                }

                case DrumKind.Snare:
                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Bloom,
                        X = 0.5f,
                        Y = 0.16f,
                        Angle = e.Time * 0.9f,
                        Count = 6,
                        Speed = 1.0f + 0.7f * intensity,
                        Spread = (float)Math.Tau,
                        Curve = 0.014f,
                        ColorValue = MoodColour(song, song.SectionAt(e.Time)?.Index ?? 0, 0.7f),
                        Proto = "crystal",
                    });
                    break;

                case DrumKind.Hat:
                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Stream,
                        X = 0.5f,
                        Y = 0.16f,
                        Angle = e.Time * 3.1f,
                        Count = 1,
                        Speed = 2.6f + intensity,
                        Spread = 0.08f,
                        ColorValue = palette,
                        Proto = "rice",
                    });
                    break;

                default:
                    if (++melodic % 4 == 0)
                    {
                        chart.Notes.Add(HomingNote(e, 0.5f, 0.16f, intensity, palette, "flea"));
                    }

                    break;
            }

            side++;
        }

        void weave(SongAnalysis song, MusicEvent e, float intensity, float strength, Color palette, Color accent, ref int side)
        {
            bool left = side++ % 2 == 0;
            float x = left ? 0.07f : 0.93f;
            float inward = left ? 0.55f : (float)(Math.PI - 0.55);

            switch (e.Kind)
            {
                case DrumKind.Kick:
                    // Opposite fans from both edges, crossing the field.
                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Fan,
                        X = 0.07f,
                        Y = 0.2f,
                        Angle = 0.55f,
                        Count = (int)Math.Clamp(4 + 4 * intensity, 2, 12),
                        Speed = 2.0f + intensity,
                        Spread = 0.5f,
                        ColorValue = palette,
                        Proto = "ball",
                    });

                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Fan,
                        X = 0.93f,
                        Y = 0.2f,
                        Angle = (float)(Math.PI - 0.55),
                        Count = (int)Math.Clamp(4 + 4 * intensity, 2, 12),
                        Speed = 2.0f + intensity,
                        Spread = 0.5f,
                        ColorValue = accent,
                        Proto = "ball",
                    });

                    break;

                case DrumKind.Snare:
                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Fan,
                        X = x,
                        Y = 0.18f,
                        Angle = inward,
                        AimPlayer = true,
                        Count = (int)Math.Clamp(3 + 5 * intensity, 2, 11),
                        Speed = 2.4f + intensity,
                        Spread = 0.7f + 0.5f * intensity,
                        ColorValue = accent,
                        Proto = strength > 0.6f ? "rice" : "thickrice",
                    });

                    break;

                case DrumKind.Hat:
                {
                    float speed = 3.4f + 1.2f * intensity;

                    for (int i = 0; i < 2; i++)
                    {
                        bool fromLeft = (side + i) % 2 == 0;

                        chart.Notes.Add(new ChartNote
                        {
                            Time = e.Time,
                            Kind = NoteKind.Stream,
                            X = fromLeft ? 0.05f : 0.95f,
                            Y = 0.14f + 0.05f * (side % 3),
                            Angle = fromLeft ? 0.5f : (float)(Math.PI - 0.5),
                            Count = 1,
                            Speed = speed,
                            Spread = 0.12f,
                            ColorValue = palette,
                            Proto = "rice",
                        });
                    }

                    break;
                }
            }
        }

        void wall(SongAnalysis song, MusicEvent e, float intensity, float strength, Color palette, Color accent)
        {
            switch (e.Kind)
            {
                case DrumKind.Kick:
                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Ring,
                        X = 0.5f,
                        Y = 0.16f,
                        Angle = e.Time * 0.8f,
                        Count = (int)Math.Clamp(10 + 10 * intensity, 6, 24),
                        Speed = 1.15f + 0.55f * intensity,
                        Spread = (float)Math.Tau,
                        ColorValue = palette,
                        Proto = "bigball",
                    });

                    break;

                case DrumKind.Snare when (int)(e.Time * 2f) % 3 == 1:
                    // Growing bullets: they start small and swell into obstacles.
                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Grower,
                        X = 0.5f,
                        Y = 0.16f,
                        AimPlayer = true,
                        Count = 4 + (int)(4 * intensity),
                        Speed = 1.1f + 0.4f * intensity,
                        Spread = 1.1f,
                        ColorValue = accent,
                        Proto = "plainball",
                        Curve = 0.01f,
                    });
                    break;

                case DrumKind.Snare:
                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Fan,
                        X = 0.5f,
                        Y = 0.16f,
                        AimPlayer = true,
                        Count = (int)Math.Clamp(3 + 3 * intensity, 2, 9),
                        Speed = 1.6f + 0.7f * intensity,
                        Spread = 0.9f + 0.5f * intensity,
                        ColorValue = accent,
                        Proto = "plainball",
                    });
                    break;

                case DrumKind.Hat:
                    // Deliberately sparse: the wall family is about big slow bullets.
                    if (strength > 0.75f)
                    {
                        chart.Notes.Add(new ChartNote
                        {
                            Time = e.Time,
                            Kind = NoteKind.Stream,
                            X = 0.5f,
                            Y = 0.1f,
                            Angle = 1.2f + 0.8f * intensity,
                            Count = 1,
                            Speed = 1.8f,
                            Spread = 0.1f,
                            ColorValue = palette,
                            Proto = "droplet",
                        });
                    }

                    break;
            }
        }

        void needle(SongAnalysis song, MusicEvent e, float intensity, float strength, Color palette, Color accent, ref int side)
        {
            switch (e.Kind)
            {
                case DrumKind.Kick:
                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Ring,
                        X = 0.5f,
                        Y = 0.16f,
                        Angle = e.Time * 1.9f,
                        Count = (int)Math.Clamp(10 + 12 * intensity, 6, 40),
                        Speed = 2.0f + 1.1f * intensity,
                        Spread = (float)Math.Tau,
                        ColorValue = palette,
                        Proto = "rice",
                    });

                    break;

                case DrumKind.Snare:
                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Fan,
                        X = 0.5f,
                        Y = 0.16f,
                        AimPlayer = true,
                        Count = (int)Math.Clamp(4 + 5 * intensity, 2, 12),
                        Speed = 3.0f + 1.2f * intensity,
                        Spread = 0.28f + 0.2f * intensity,
                        ColorValue = accent,
                        Proto = "rice",
                    });

                    break;

                case DrumKind.Hat:
                {
                    bool left = side++ % 2 == 0;

                    // Every few hats, a snaking bullet instead of a straight one.
                    if ((int)(e.Time * 8f) % 5 == 0)
                    {
                        chart.Notes.Add(new ChartNote
                        {
                            Time = e.Time,
                            Kind = NoteKind.Waver,
                            X = left ? 0.06f : 0.94f,
                            Y = 0.16f,
                            Angle = left ? 0.55f : (float)(Math.PI - 0.55),
                            Count = 2,
                            Speed = 2.8f + intensity,
                            Spread = 0.35f,
                            ColorValue = accent,
                            Proto = "droplet",
                        });

                        break;
                    }

                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Stream,
                        X = left ? 0.06f : 0.94f,
                        Y = 0.16f,
                        Angle = left ? 0.45f : (float)(Math.PI - 0.45),
                        Count = intensity > 0.55f ? 3 : 2,
                        Speed = 3.6f + 1.4f * intensity,
                        Spread = 0.2f,
                        ColorValue = palette,
                        Proto = "rice",
                    });

                    break;
                }
            }
        }

        void pulse(SongAnalysis song, MusicEvent e, float intensity, float strength, Color palette,
            Color accent, ref int melodic, ref int side)
        {
            switch (e.Kind)
            {
                case DrumKind.Kick:
                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Ring,
                        X = 0.5f,
                        Y = 0.16f,
                        Angle = e.Time * 1.7f,
                        Count = (int)Math.Clamp(9 + 15 * intensity * (0.65f + 0.6f * strength), 4, 40),
                        Speed = 0.85f + 0.75f * intensity,
                        Spread = (float)Math.Tau,
                        ColorValue = palette,
                        Proto = BrightProto(song, e.Time),
                    });

                    break;

                case DrumKind.Snare:
                {
                    bool mirror = (int)(e.Time * 8f) % 2 == 1;

                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Fan,
                        X = 0.5f,
                        Y = 0.16f,
                        Angle = mirror ? (float)(Math.PI / 2 + (rng.Randf() - 0.5f) * 0.9) : 0f,
                        AimPlayer = !mirror,
                        Count = (int)Math.Clamp(3 + 5 * intensity, 2, 11),
                        Speed = 2.1f + 1.4f * intensity,
                        Spread = 0.3f + 0.45f * intensity,
                        ColorValue = accent,
                        Proto = strength > 0.6f ? "rice" : "thickrice",
                    });

                    break;
                }

                case DrumKind.Hat:
                {
                    bool left = side++ % 2 == 0;

                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Stream,
                        X = left ? 0.06f : 0.94f,
                        Y = 0.16f,
                        Angle = left ? 0.45f : (float)(Math.PI - 0.45),
                        Count = intensity > 0.55f ? 2 : 1,
                        Speed = 3.0f + 1.6f * intensity,
                        Spread = 0.16f,
                        ColorValue = palette,
                        Proto = "rice",
                    });

                    break;
                }

                default:
                    if (++melodic % 3 == 0)
                    {
                        chart.Notes.Add(HomingNote(e, 0.5f, 0.16f, intensity, palette, "flea"));
                    }

                    break;
            }
        }

        AddSpiralLayer(chart, song);
        AddSectionTransitions(chart, song);
        AddInstrumentAccents(chart, song);

        if (lyrics != null && lyrics.Count > 0)
        {
            AddLyricNotes(chart, song, lyrics);
        }

        chart.Sort();
        LimitLasers(chart);
        LimitDensity(chart);

        foreach (MusicEvent drum in song.Events)
        {
            chart.Drums.Add((drum.Time, drum.Kind switch
            {
                DrumKind.Kick => "K",
                DrumKind.Snare => "S",
                DrumKind.Hat => "H",
                _ => "O",
            }));
        }

        if (OS.GetEnvironment("SOB_ANALYZE") == "1")
        {
            float sparse = 0f;

            for (float t = 0; t < song.Duration; t += 0.25f)
            {
                if (IsSparse(song, t))
                {
                    sparse += 0.25f;
                }
            }

            GD.Print($"CHART sparse={sparse:0.0}s/{song.Duration:0.0}s chains={chainNotes} " +
                     $"notes={chart.Notes.Count}");

            float maxGap = 0f;
            int gaps = 0;

            for (int i = 1; i < song.Events.Length; i++)
            {
                float gap = song.Events[i].Time - song.Events[i - 1].Time;

                if (gap > maxGap)
                {
                    maxGap = gap;
                }

                if (gap > 0.5f)
                {
                    gaps++;
                }
            }

            GD.Print($"CHART gaps>0.5s={gaps} max={maxGap:0.00}s");
        }

        return chart;
    }

    /// <summary>Onsets per second within <paramref name="window"/> seconds of <paramref name="time"/>.</summary>
    private static float LocalRate(SongAnalysis song, float time, float window = 1.5f)
    {
        MusicEvent[] events = song.Events;
        int lo = LowerBound(events, time - window);
        int hi = LowerBound(events, time + window);
        return (hi - lo) / (2f * window);
    }

    private static int LowerBound(MusicEvent[] events, float time)
    {
        int lo = 0;
        int hi = events.Length;

        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;

            if (events[mid].Time < time)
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

    /// <summary>
    /// True in a quiet, thin stretch: an intro, a breakdown, the gap before a drop.
    /// These are authored as melodic chains instead of a section family, which is what
    /// lets the pauses stay empty and the melody be the thing you see.
    /// </summary>
    private static bool IsSparse(SongAnalysis song, float time) =>
        song.LoudnessAt(time) < 0.30f || LocalRate(song, time) < 2.0f;

    private static ChartNote HomingNote(MusicEvent e, float x, float y, float intensity, Color colour, string proto) => new()    {
        Time = e.Time,
        Kind = NoteKind.Homing,
        X = x,
        Y = y,
        Count = intensity > 0.6f ? 3 : 2,
        Speed = 1.5f,
        Spread = 0.9f,
        ColorValue = colour,
        Proto = proto,
        Turn = 0.035f,
        Life = 150f,
    };

    /// <summary>Bigger shapes on the downbeat, tailored to the section family.</summary>
    private static void Downbeat(Chart chart, string mood, MusicEvent e, float intensity, Color accent, int index)
    {
        switch (mood)
        {
            case "wall":
                // Two heavy rings, the second offset so they interleave.
                chart.Notes.Add(new ChartNote
                {
                    Time = e.Time,
                    Kind = NoteKind.Ring,
                    X = 0.5f,
                    Y = 0.16f,
                    Angle = 0f,
                    Count = (int)Math.Clamp(14 + 10 * intensity, 8, 30),
                    Speed = 0.62f,
                    Spread = (float)Math.Tau,
                    ColorValue = accent,
                    Proto = "bigball",
                });

                chart.Notes.Add(new ChartNote
                {
                    Time = e.Time + 0.12f,
                    Kind = NoteKind.Ring,
                    X = 0.5f,
                    Y = 0.16f,
                    Angle = 0.18f,
                    Count = (int)Math.Clamp(8 + 6 * intensity, 4, 18),
                    Speed = 1.15f,
                    Spread = (float)Math.Tau,
                    ColorValue = accent,
                    Proto = "plainball",
                });
                break;

            case "needle":
for (int arm = 0; arm < 2; arm++)
                {
                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Spiral,
                        X = 0.5f,
                        Y = 0.16f,
                        Angle = arm * MathF.PI + e.Time * 1.3f,
                        Count = 4,
                        Speed = 3.2f,
                        Spread = (float)(Math.Tau / 4),
                        ColorValue = accent,
                        Proto = "rice",
                    });
                }

                break;

            case "weave":
                for (int arm = 0; arm < 2; arm++)
                {
                    chart.Notes.Add(new ChartNote
                    {
                        Time = e.Time,
                        Kind = NoteKind.Fan,
                        X = 0.5f,
                        Y = 0.16f,
                        Angle = arm * MathF.PI,
                        Count = 5,
                        Speed = 2.2f + intensity,
                        Spread = 0.55f,
                        ColorValue = accent,
                        Proto = "ball",
                    });
                }

                break;

            default:
                chart.Notes.Add(new ChartNote
                {
                    Time = e.Time,
                    Kind = NoteKind.Bloom,
                    X = 0.5f,
                    Y = 0.16f,
                    Angle = e.Time * 0.6f,
                    Count = 5 + index % 3,
                    Speed = 1.0f + 0.9f * intensity,
                    Spread = (float)Math.Tau,
                    Curve = 0.012f,
                    ColorValue = accent,
                    Proto = "crystal",
                });
                break;
        }
    }

    /// <summary>
    /// The always-on layer: fixed-rate spiral bursts whose density follows the
    /// track's loudness. Emitted only in the families where a steady pulse helps.
    /// </summary>
    private static void AddSpiralLayer(Chart chart, SongAnalysis song)
    {
        float step = 1f / SpiralRate;

        for (float t = 0.5f; t < song.Duration - 1f; t += step)
        {
            SongSection? section = song.SectionAt(t);
            string mood = section?.Mood ?? "pulse";

            if (mood is "wall" or "weave")
            {
                continue;
            }

            if (IsSparse(song, t))
            {
                continue;
            }

            float intensity = song.BarIntensityAt(t);

            if (intensity < 0.18f)
            {
                continue;
            }

            float loudness = Math.Clamp(song.LoudnessAt(t) * 6f, 0f, 1f);
            int arms = mood == "spiral" ? 2 + (int)(loudness * 2f) : 1 + (int)(loudness * 2f);

            chart.Notes.Add(new ChartNote
            {
                Time = chart.Quantise(t, 0.125f),
                Kind = NoteKind.Spiral,
                X = 0.5f,
                Y = 0.16f,
                Angle = t * (float)Math.Tau / (chart.BeatSeconds * 4f),
                Count = arms,
                Speed = 1.3f + 1.1f * intensity,
                Spread = (float)Math.Tau / arms,
                ColorValue = MoodColour(song, section?.Index ?? 0, 0.58f),
                Proto = mood == "spiral" ? "diamond" : song.BrightnessAt(t) > 0.55f ? "diamond" : "rice",
            });
        }
    }

    /// <summary>A flourish at every section change so the switch is audible/visible.</summary>
    private static void AddSectionTransitions(Chart chart, SongAnalysis song)
    {
        foreach (SongSection section in song.Sections)
        {
            if (section.Index == 0)
            {
                continue;
            }

            // Do not punctuate a section change that lands in a quiet passage: the
            // silence there is the point.
            if (IsSparse(song, section.Start))
            {
                continue;
            }

            float time = section.Start;
            Color colour = MoodColour(song, section.Index, 0.7f);

            chart.Notes.Add(new ChartNote
            {
                Time = time,
                Kind = NoteKind.Ring,
                X = 0.5f,
                Y = 0.18f,
                Angle = time,
                Count = 20,
                Speed = 1.6f,
                Spread = (float)Math.Tau,
                ColorValue = colour,
                Proto = "crystal",
            });

            chart.Notes.Add(new ChartNote
            {
                Time = time + 0.05f,
                Kind = NoteKind.Bloom,
                X = 0.5f,
                Y = 0.18f,
                Angle = time * 0.5f,
                Count = 6,
                Speed = 1.2f,
                Spread = (float)Math.Tau,
                Curve = 0.02f,
                ColorValue = colour,
                Proto = "crystal",
            });
        }
    }

    /// <summary>
    /// One-off accents where an instrument comes in. Two signals feed this: an
    /// entrance (a band returning after being quiet) and a layer change (a new part
    /// starting on top of a busy mix, e.g. a piano over a guitar bed). Both mean
    /// "something was added", so both add extra shapes on top of the section's
    /// pattern without changing its family.
    /// </summary>
    private static void AddInstrumentAccents(Chart chart, SongAnalysis song)
    {
        var events = new List<(float Time, int Band, bool Layer, float Strength)>(
            song.Entrances.Length + song.LayerChanges.Length);

        foreach (InstrumentEntrance entrance in song.Entrances)
        {
            events.Add((entrance.Time, entrance.Band, false, 1f));
        }

        foreach (LayerChange change in song.LayerChanges)
        {
            events.Add((change.Time, change.Band, true,
                Math.Clamp(change.Strength / 2f, 0.5f, 1.5f)));
        }

        events.Sort((a, b) => a.Time.CompareTo(b.Time));

        float lastTime = -99f;

        foreach ((float time, int band, bool layer, float strength) in events)
        {
            if (time - lastTime < 1.6f)
            {
                continue;
            }

            lastTime = time;

            float hue = band / 5f;
            var colour = Color.FromHsv(hue, 0.6f, 1f);
            bool strong = layer && strength > 1.0f;

            chart.Notes.Add(new ChartNote
            {
                Time = time,
                Kind = NoteKind.Ring,
                X = 0.5f,
                Y = 0.16f,
                Angle = time * 1.1f,
                Count = strong ? 12 : 8,
                Speed = strong ? 2.1f : 1.9f,
                Spread = (float)Math.Tau,
                ColorValue = colour,
                Proto = band >= 3 ? "diamond" : "ball",
            });

            if (strong)
            {
                // A strong layer change gets a second, slower shape so it reads like a
                // new part joining the mix rather than a stray accent.
                chart.Notes.Add(new ChartNote
                {
                    Time = time + 0.12f,
                    Kind = NoteKind.Fan,
                    X = 0.5f,
                    Y = 0.16f,
                    Angle = time * 0.7f,
                    Count = 5,
                    Speed = 1.3f,
                    Spread = 2.4f,
                    ColorValue = colour,
                    Proto = "crystal",
                });
            }
        }
    }

    /// <summary>
    /// Keeps the number of bullets on screen roughly constant.
    ///
    /// Each family gets its own counts, and without a global budget a slow heavy
    /// section stacks up until the screen is solid while a fast section looks empty.
    /// This walks the chart, tracks how many bullets are still alive (estimated from
    /// each note's speed), and trims or drops notes that would overshoot the budget.
    /// </summary>
    private static void LimitDensity(Chart chart, float budget = 260f)
    {
        var expiries = new List<(float Time, int Count)>();
        int head = 0;
        float live = 0f;

        foreach (ChartNote note in chart.Notes)
        {
            while (head < expiries.Count && expiries[head].Time <= note.Time)
            {
                live -= expiries[head].Count;
                head++;
            }

            if (live > budget * 1.6f)
            {
                note.Count = 0;
                continue;
            }

            if (live > budget)
            {
                int allowed = (int)MathF.Max(1f, budget - live + note.Count * 0.25f);
                note.Count = Math.Min(note.Count, Math.Max(1, allowed));
            }

            float speed = MathF.Max(0.4f, note.Speed);
            float lifetime = Math.Clamp(560f / speed / 60f, 1.2f, 8f);

            expiries.Add((note.Time + lifetime, note.Count));
            live += note.Count;
        }

        chart.Notes.RemoveAll(n => n.Count <= 0);
    }

    /// <summary>
    /// Lyrics give the chart a vocal layer: every sung line starts with a bloom whose
    /// size follows the line's length, and whose colour follows its sentiment — warm
    /// gold for positive lines, cold blue for negative ones. The words are also saved
    /// with the chart so the editor can show where lines land.
    /// </summary>
    private static void AddLyricNotes(Chart chart, SongAnalysis song, List<LyricLine> lyrics)
    {
        foreach (LyricLine line in lyrics)
        {
            if (line.Time <= 0.2f || line.Time >= song.Duration - 0.5f)
            {
                continue;
            }

            float sentiment = Math.Clamp(line.Sentiment, -1f, 1f);
            float hue = sentiment >= 0f
                ? Mathf.Lerp(0.13f, 0.05f, 1f - sentiment)   // gold -> orange
                : Mathf.Lerp(0.58f, 0.72f, -sentiment);      // blue -> violet

            var colour = Color.FromHsv(hue, 0.55f, 1f);

            int arms = Math.Clamp(3 + (int)(line.Length * 2f), 3, 8);
            float strength = 0.8f + Math.Abs(sentiment) * 0.8f;

            chart.Notes.Add(new ChartNote
            {
                Time = line.Time,
                Kind = NoteKind.Bloom,
                X = 0.5f,
                Y = 0.16f,
                Angle = line.Time * 0.8f,
                Count = arms,
                Speed = 1.1f * strength,
                Spread = (float)Math.Tau,
                Curve = 0.016f,
                ColorValue = colour,
                Proto = "crystal",
            });

            // Emphasis: a strong line also throws a small ring.
            if (Math.Abs(sentiment) > 0.35f)
            {
                chart.Notes.Add(new ChartNote
                {
                    Time = line.Time + 0.08f,
                    Kind = NoteKind.Ring,
                    X = 0.5f,
                    Y = 0.16f,
                    Angle = line.Time,
                    Count = 8,
                    Speed = 1.5f + 0.5f * Math.Abs(sentiment),
                    Spread = (float)Math.Tau,
                    ColorValue = colour,
                    Proto = "ball",
                });
            }

            string words = line.Text.Length > 42 ? line.Text[..42] : line.Text;
            chart.Lyrics.Add((line.Time, words));
        }
    }

    /// <summary>
    /// Keeps beams fair. Only one beam may be on screen at a time, its rotation is
    /// capped so it can always be walked around, wide beams get a long warning, and
    /// overlapping groups are dropped. Without this a busy section could stack three
    /// sweeps into the same half second and make the screen unwinnable.
    /// </summary>
    private static void LimitLasers(Chart chart)
    {
        float previousEnd = -99f;

        foreach (ChartNote note in chart.Notes)
        {
            if (note.Kind is not (NoteKind.Laser or NoteKind.Sweep or NoteKind.Curve))
            {
                continue;
            }

            note.Warn = Math.Max(note.Warn, 55f);
            note.Width = Math.Min(note.Width, 10f);
            note.Count = Math.Clamp(note.Count, 1, 2);
            note.Spread = Math.Min(note.Spread, 0.45f);

            float active = Math.Clamp(note.Life, 8f, 90f);
            note.Life = active;

            // At most ~0.85 rad of travel over the beam's life.
            float maxSpeed = 0.85f / (active / 60f);
            note.Speed = Math.Clamp(note.Speed, -maxSpeed, maxSpeed);

            float start = note.Time;
            float end = start + (note.Warn + active) / 60f;

            if (start < previousEnd + 0.3f)
            {
                // Another beam is still on screen: drop this one.
                note.Count = 0;
                continue;
            }

            previousEnd = end;
        }

        chart.Notes.RemoveAll(n => n.Count <= 0);
    }

    /// <summary>Section colour: the track's key, shifted a major third per section.</summary>
    private static Color MoodColour(SongAnalysis song, int sectionIndex, float lightness)
    {
        int pc = song.DominantPitchClass();
        float hue = ((pc + sectionIndex * 4) % 12) / 12f;
        return Color.FromHsv(hue, 0.62f, Math.Clamp(lightness + 0.3f, 0f, 1f));
    }

    /// <summary>Sprite choice from the track's brightness.</summary>
    private static string BrightProto(SongAnalysis song, float time)
    {
        float brightness = song.BrightnessAt(time);

        if (brightness < 0.35f)
        {
            return "bigball";
        }

        if (brightness < 0.6f)
        {
            return "plainball";
        }

        return "ball";
    }
}
