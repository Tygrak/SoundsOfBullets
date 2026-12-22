using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Godot;
using SoundOfBullets.Audio;

namespace SoundOfBullets.Charts;

/// <summary>
/// Turns an analysed track into an editable pattern-driven chart by reusing the
/// pattern library (<c>Patterns/common.sob</c>, <c>Patterns/common2.sob</c>, ...).
///
/// <para>For every detected song section the generator picks a fitting library
/// pattern, renders its colour slots with a palette derived from the song's key
/// and the section's energy, and makes a section-specific variation by slightly
/// adjusting cadence (<c>sleep</c> times) and bullet <c>speed=</c> to match the
/// section's energy/brightness. The resulting chart contains compact
/// <c>pattern ... end</c> + <c>block ...</c> + <c>drums ...</c> data, so a human
/// can tweak the actual generated patterns in the editor instead of editing
/// thousands of expanded notes.</para>
///
/// <para>Short accent blocks mark section changes / instrument entrances / layer
/// changes, and lyrics become a separate block lane.</para>
/// </summary>
public static class ChartGenerator
{
    private sealed class SectionProfile
    {
        public int Index;
        public float Start;
        public float End;
        public float Length;
        public string Kind = "pulse";
        public float Energy;
        public float Bright;
        public float Density;
        public float Sparse;
        public float KickMix = 0.25f;
        public float SnareMix = 0.25f;
        public float HatMix = 0.25f;
        public float MelodicMix = 0.25f;
        public float BaseHue;
        public Color Main;
        public Color Accent;
    }

    /// <summary>
    /// Measured character of a library pattern, used to match it against a song
    /// section's measured energy/brightness/density and kick/snare/hat/melodic mix.
    /// </summary>
    private sealed class PatternProfile
    {
        public float Energy;
        public float Bright;
        public float Density;
        public float Kick = 0.25f;
        public float Snare = 0.25f;
        public float Hat = 0.25f;
        public float Melodic = 0.25f;
        public string Mood = "pulse";
    }

    /// <summary>
    /// All library patterns sharing a <c>family:</c> label (or a pattern's own name
    /// when it has no explicit family). Selection scores the family, then its
    /// entries rotate as variants.
    /// </summary>
    private sealed class PatternFamily
    {
        public string Key = string.Empty;
        public readonly List<PatternLibraryEntry> Entries = new();
        public PatternProfile Profile = new();
    }

    private sealed class FamilyRotation
    {
        public int Index;
        public float UsedSeconds;
    }

    private static readonly Dictionary<string, PatternProfile> Profiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["full_width_slow_rain"] = new PatternProfile
        {
            Energy = 0.15f, Bright = 0.50f, Density = 0.25f,
            Kick = 0.10f, Snare = 0.10f, Hat = 0.65f, Melodic = 0.15f, Mood = "hush",
        },
        ["calm_double_ring_rain"] = new PatternProfile
        {
            Energy = 0.22f, Bright = 0.50f, Density = 0.32f,
            Kick = 0.15f, Snare = 0.15f, Hat = 0.55f, Melodic = 0.15f, Mood = "hush",
        },
        ["crystal_lace_counter_spiral"] = new PatternProfile
        {
            Energy = 0.82f, Bright = 0.72f, Density = 0.85f,
            Kick = 0.20f, Snare = 0.20f, Hat = 0.50f, Melodic = 0.10f, Mood = "spiral",
        },
        ["rising_spiral"] = new PatternProfile
        {
            Energy = 0.78f, Bright = 0.62f, Density = 0.82f,
            Kick = 0.30f, Snare = 0.20f, Hat = 0.40f, Melodic = 0.10f, Mood = "spiral",
        },
        ["spiraling_time_rays"] = new PatternProfile
        {
            Energy = 0.90f, Bright = 0.65f, Density = 0.95f,
            Kick = 0.15f, Snare = 0.15f, Hat = 0.60f, Melodic = 0.10f, Mood = "spiral",
        },
        ["cirno_icicle_curtain"] = new PatternProfile
        {
            Energy = 0.48f, Bright = 0.62f, Density = 0.48f,
            Kick = 0.15f, Snare = 0.20f, Hat = 0.45f, Melodic = 0.20f, Mood = "weave",
        },
        ["flandre_four_of_a_kind"] = new PatternProfile
        {
            Energy = 0.68f, Bright = 0.52f, Density = 0.62f,
            Kick = 0.30f, Snare = 0.25f, Hat = 0.30f, Melodic = 0.15f, Mood = "pulse",
        },
        ["maze_of_love"] = new PatternProfile
        {
            Energy = 0.82f, Bright = 0.60f, Density = 0.80f,
            Kick = 0.20f, Snare = 0.25f, Hat = 0.40f, Melodic = 0.15f, Mood = "weave",
        },
        ["meiling_rainbow_wind"] = new PatternProfile
        {
            Energy = 0.52f, Bright = 0.60f, Density = 0.52f,
            Kick = 0.15f, Snare = 0.25f, Hat = 0.35f, Melodic = 0.25f, Mood = "weave",
        },
        ["patchouli_royal_flare"] = new PatternProfile
        {
            Energy = 0.48f, Bright = 0.50f, Density = 0.45f,
            Kick = 0.30f, Snare = 0.25f, Hat = 0.25f, Melodic = 0.20f, Mood = "wall",
        },
        ["perfect_freeze"] = new PatternProfile
        {
            Energy = 0.62f, Bright = 0.65f, Density = 0.62f,
            Kick = 0.25f, Snare = 0.25f, Hat = 0.35f, Melodic = 0.15f, Mood = "wall",
        },
        ["player_orbit_pulse"] = new PatternProfile
        {
            Energy = 0.42f, Bright = 0.58f, Density = 0.38f,
            Kick = 0.20f, Snare = 0.25f, Hat = 0.20f, Melodic = 0.35f, Mood = "pulse",
        },
        ["sakuya_time_stop"] = new PatternProfile
        {
            Energy = 0.64f, Bright = 0.62f, Density = 0.55f,
            Kick = 0.20f, Snare = 0.30f, Hat = 0.35f, Melodic = 0.15f, Mood = "pulse",
        },
        ["scarlet_shoot"] = new PatternProfile
        {
            Energy = 0.78f, Bright = 0.75f, Density = 0.75f,
            Kick = 0.15f, Snare = 0.30f, Hat = 0.40f, Melodic = 0.15f, Mood = "needle",
        },
        ["starbow_rainbow"] = new PatternProfile
        {
            Energy = 0.72f, Bright = 0.72f, Density = 0.70f,
            Kick = 0.20f, Snare = 0.25f, Hat = 0.40f, Melodic = 0.15f, Mood = "spiral",
        },
    };

    // Base sleep scales: dense library patterns are slowed so they still read as
    // a pattern in a song rather than a wall of bullets. Section energy scales
    // this further (busy sections run a little faster, quiet ones slower).
    private static readonly Dictionary<string, float> BaseCadence = new(StringComparer.OrdinalIgnoreCase)
    {
        ["full_width_slow_rain"] = 1.0f,
        ["calm_double_ring_rain"] = 1.0f,
        ["crystal_lace_counter_spiral"] = 3.6f,
        ["rising_spiral"] = 2.4f,
        ["spiraling_time_rays"] = 5.0f,
        ["cirno_icicle_curtain"] = 1.0f,
        ["flandre_four_of_a_kind"] = 1.15f,
        ["maze_of_love"] = 1.6f,
        ["meiling_rainbow_wind"] = 1.0f,
        ["patchouli_royal_flare"] = 1.0f,
        ["perfect_freeze"] = 1.7f,
        ["player_orbit_pulse"] = 1.0f,
        ["sakuya_time_stop"] = 1.0f,
        ["scarlet_shoot"] = 1.8f,
        ["starbow_rainbow"] = 1.3f,
    };

    public static Chart Generate(SongAnalysis song, string songPath, List<LyricLine>? lyrics = null)
    {
        List<PatternLibraryEntry> library = PatternLibrary.LoadAll();
        var byName = new Dictionary<string, PatternLibraryEntry>(StringComparer.OrdinalIgnoreCase);
        var familiesByKey = new Dictionary<string, PatternFamily>(StringComparer.OrdinalIgnoreCase);
        var families = new List<PatternFamily>();

        foreach (PatternLibraryEntry entry in library)
        {
            if (byName.ContainsKey(entry.Name))
            {
                continue;
            }

            byName[entry.Name] = entry;

            bool voidentropy = entry.Tags.Contains("voidentropy", StringComparison.OrdinalIgnoreCase);
            bool demo = entry.Name.StartsWith("motion_", StringComparison.OrdinalIgnoreCase);

            if (voidentropy || demo)
            {
                continue;
            }

            string key = entry.FamilyKey;

            if (!familiesByKey.TryGetValue(key, out PatternFamily? family))
            {
                family = new PatternFamily { Key = key };
                familiesByKey[key] = family;
                families.Add(family);
            }

            family.Entries.Add(entry);
        }

        foreach (PatternFamily family in families)
        {
            // The base pattern (whose name equals the family key) comes first, then
            // variants alphabetically so rotation is deterministic.
            family.Entries.Sort((a, b) =>
            {
                bool aBase = string.Equals(a.Name, family.Key, StringComparison.OrdinalIgnoreCase);
                bool bBase = string.Equals(b.Name, family.Key, StringComparison.OrdinalIgnoreCase);

                if (aBase != bBase)
                {
                    return aBase ? -1 : 1;
                }

                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            family.Profile = Describe(family.Entries[0]);
        }

        families.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase));

        var chart = new Chart
        {
            Name = song.SongName,
            SongPath = songPath,
            Bpm = song.Bpm,
            Offset = song.BeatTimes.Length > 0 ? song.BeatTimes[0] : 0f,
            BeatsPerBar = song.BeatsPerBar,
            Volume = ApparentLoudness.NormalisedGain(song.IntegratedLufs, song.Peak),
            Generator = $"automatic library patterns ({song.Bpm:0.0} BPM, {song.KeyName}, {song.Genre}, " +
                        $"{song.Sections.Length} sections" +
                        $"{(lyrics != null ? $", {lyrics.Count} lyric lines" : string.Empty)})",
        };

        foreach (MusicEvent drum in song.Events)
        {
            chart.Drums.Add((RoundTime(drum.Time), drum.Kind switch
            {
                DrumKind.Kick => "K",
                DrumKind.Snare => "S",
                DrumKind.Hat => "H",
                _ => "O",
            }));
        }

        List<SongSection> sections = BuildSections(song);
        var profiles = new List<SectionProfile>(sections.Count);

        for (int i = 0; i < sections.Count; i++)
        {
            profiles.Add(BuildProfile(song, sections[i], i, sections.Count));
        }

        // Color drift is tied to measured change: sections that sound very similar
        // keep nearly the same palette, while a real musical change can shift the
        // hue by a couple of semitones.
        int keyPitch = song.DominantPitchClass();
        float paletteHue = (keyPitch % 12) / 12f;

        for (int i = 0; i < profiles.Count; i++)
        {
            if (i > 0)
            {
                SectionProfile previous = profiles[i - 1];
                SectionProfile current = profiles[i];
                float change = Math.Clamp(
                    1.2f * MathF.Abs(current.Energy - previous.Energy)
                    + 1.0f * MathF.Abs(current.Bright - previous.Bright)
                    + 1.0f * MathF.Abs(current.Density - previous.Density),
                    0f, 1f);
                float stepSemitones = 0.3f + 1.5f * change;
                paletteHue = (paletteHue + stepSemitones / 12f) % 1f;
            }

            profiles[i].BaseHue = paletteHue;
            profiles[i].Main = Color.FromHsv(paletteHue, 0.62f, 0.96f);
            profiles[i].Accent = Color.FromHsv((paletteHue + 0.13f + (i % 2) * 0.06f) % 1f, 0.68f, 1f);
        }

        var familyRotations = new Dictionary<string, FamilyRotation>(StringComparer.OrdinalIgnoreCase);
        PatternLibraryEntry? forcedEntry = null;
        string forced = OS.GetEnvironment("SOB_GENFORCE");

        if (!string.IsNullOrEmpty(forced) && byName.TryGetValue(forced, out PatternLibraryEntry? forcedMatch))
        {
            forcedEntry = forcedMatch;
        }

        // Pick families for every section up front so each block can see whether the
        // next main block belongs to the same family (and skip the lead-out gap when
        // one variation is flowing straight into another).
        var sectionFamilies = new PatternFamily?[sections.Count];
        var sectionBest = new float[sections.Count];
        var sectionPrevious = new float[sections.Count];
        var sectionKept = new bool[sections.Count];
        string? familyCursor = null;

        for (int i = 0; i < sections.Count; i++)
        {
            if (forcedEntry != null)
            {
                familiesByKey.TryGetValue(forcedEntry.FamilyKey, out PatternFamily? forcedFamily);
                sectionFamilies[i] = forcedFamily;
                sectionBest[i] = 0f;
                sectionPrevious[i] = 0f;
                sectionKept[i] = familyCursor != null
                    && string.Equals(familyCursor, forcedEntry.FamilyKey, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                sectionFamilies[i] = PickLibraryFamily(profiles[i], families, familiesByKey, familyCursor,
                    out sectionBest[i], out sectionPrevious[i], out sectionKept[i]);
            }

            if (sectionFamilies[i] != null)
            {
                familyCursor = sectionFamilies[i]!.Key;
            }
        }

        // Name each chart section after the library pattern family it uses.
        for (int i = 0; i < sections.Count; i++)
        {
            string sectionName = sectionFamilies[i]?.Key ?? forcedEntry?.Name ?? "fallback";
            chart.Sections.Add((RoundTime(sections[i].Start), sectionName));
        }

        for (int i = 0; i < sections.Count; i++)
        {
            SongSection section = sections[i];
            SectionProfile profile = profiles[i];
            PatternFamily? family = sectionFamilies[i];
            float bestScore = sectionBest[i];
            float previousScore = sectionPrevious[i];
            bool keptPrevious = sectionKept[i];

            string sourceName = forcedEntry?.Name ?? family?.Key ?? "fallback";
            List<(float Start, float End)> chunks = family != null && forcedEntry == null
                && family.Entries.Count > 1
                ? SectionChunks(section, i, sections.Count, song)
                : new List<(float Start, float End)>
                {
                    (section.Start, BlockEnd(section, i, sections.Count)),
                };

            if (OS.GetEnvironment("SOB_SCRIPTDEBUG") == "1")
            {
                string mode = family == null ? "" : keptPrevious ? " kept" : " switch";
                string scores = family == null || forcedEntry != null ? "" :
                    previousScore >= float.MaxValue * 0.5f
                        ? $" best={bestScore:0.00}"
                        : $" best={bestScore:0.00} prev={previousScore:0.00}";
                GD.Print($"CHART section {i} '{sourceName}' {profile.Kind} {profile.Start:0.0}-{profile.End:0.0}s " +
                         $"energy={profile.Energy:0.00} bright={profile.Bright:0.00} " +
                         $"dens={profile.Density:0.00} mix K/S/H/M=" +
                         $"{profile.KickMix:0.00}/{profile.SnareMix:0.00}/{profile.HatMix:0.00}/{profile.MelodicMix:0.00}" +
                         $" -> {sourceName}{mode}{scores} chunks={chunks.Count}");
            }

            for (int c = 0; c < chunks.Count; c++)
            {
                (float chunkStart, float chunkEnd) = chunks[c];
                PatternLibraryEntry? entry;
                int variantIndex = 0;

                if (forcedEntry != null)
                {
                    entry = forcedEntry;
                }
                else if (family != null)
                {
                    entry = NextVariant(family, familyRotations, chunkEnd - chunkStart, out variantIndex);
                }
                else
                {
                    entry = null;
                }

                string mainName = c == 0
                    ? $"auto_s{i}_{profile.Kind}"
                    : $"auto_s{i}_{profile.Kind}_{c + 1}";

                float blockEnd = chunkEnd;
                bool hasNextMain = c + 1 < chunks.Count || i + 1 < sections.Count;
                string? nextFamilyKey = c + 1 < chunks.Count
                    ? family?.Key
                    : i + 1 < sections.Count ? sectionFamilies[i + 1]?.Key : null;
                bool nextIsSameFamily = family != null && nextFamilyKey != null
                    && string.Equals(family.Key, nextFamilyKey, StringComparison.OrdinalIgnoreCase);
                float cadence = 1f;
                float speedScale = 1f;

                if (entry != null)
                {
                    cadence = CadenceFor(entry, profile, song.Bpm);
                    float tempo = Mathf.Clamp((song.Bpm - 70f) / 130f, 0f, 1f);
                    speedScale = Math.Clamp(
                        Mathf.Lerp(0.94f, 1.06f, profile.Energy)
                        * (0.98f + 0.04f * profile.Bright)
                        * Mathf.Lerp(0.975f, 1.025f, tempo),
                        0.92f, 1.08f);
                    Color[] palette = SectionPalette(profile, variantIndex);

                    // Cap the slowdown from the library cadence class: at most 2x when
                    // bullets also travel faster, otherwise at most 1.5x.
                    float cadenceCap = speedScale > 1.0f ? 2.0f : 1.5f;
                    cadence = Math.Min(cadence, cadenceCap);
                    var pattern = new ChartScript.Pattern { Name = mainName };

                    foreach ((string key, string value) in entry.Defaults)
                    {
                        pattern.Fields[key] = value;
                    }

                    List<string> adaptedLines = AdaptLibraryLines(entry, palette, profile, cadence,
                        speedScale, song.Bpm);
                    pattern.Lines.AddRange(adaptedLines);
                    chart.Patterns.Add(pattern);

                    // Slow-bullet patterns need a lead-out before a different family
                    // takes over. Within the same family the next variation flows
                    // straight on, so the block runs to its full end.
                    if (hasNextMain && !nextIsSameFamily)
                    {
                        float lead = LeadOutSeconds(adaptedLines, chunkEnd - chunkStart);

                        if (lead > 0f)
                        {
                            blockEnd = Math.Max(chunkStart + 0.05f, RoundTime(chunkEnd - lead));
                        }
                    }
                }
                else
                {
                    AddFallbackPattern(chart, mainName, profile);
                }

                chart.Blocks.Add(new ChartBlock
                {
                    Start = chunkStart,
                    End = blockEnd,
                    Pattern = mainName,
                    Lane = 0,
                });

                if (OS.GetEnvironment("SOB_SCRIPTDEBUG") == "1" && entry != null)
                {
                    string gap = blockEnd < chunkEnd
                        ? $" (stops {chunkEnd - blockEnd:0.00}s early, before {chunkEnd:0.0}s)"
                        : string.Empty;
                    GD.Print($"CHART variation s{i}c{c} {chunkStart:0.0}-{blockEnd:0.0}s{gap} -> " +
                             $"{entry.Name} cadence x{cadence:0.00} speed x{speedScale:0.00}");
                }
            }
        }

        AddSectionFlourishBlocks(chart, song, profiles, sections);
        AddAccentBlocks(chart, song, profiles, sections);
        AddLyricBlocks(chart, song, lyrics);

        chart.Blocks.Sort((a, b) =>
        {
            int byStart = a.Start.CompareTo(b.Start);

            if (byStart != 0)
            {
                return byStart;
            }

            int byEnd = a.End.CompareTo(b.End);
            return byEnd != 0 ? byEnd : a.Lane.CompareTo(b.Lane);
        });

        for (int i = 0; i < chart.Blocks.Count; i++)
        {
            chart.Blocks[i].Id = $"b{i}";
        }

        ChartScript.Compile(chart);
        chart.Sort();

        if (OS.GetEnvironment("SOB_ANALYZE") == "1")
        {
            GD.Print($"CHART patterns={chart.Patterns.Count} blocks={chart.Blocks.Count} " +
                     $"drums={chart.Drums.Count} notes={chart.Notes.Count} sections={sections.Count}");
        }

        return chart;
    }

    // ---------------------------------------------------------------------
    // Section profiles and selection
    // ---------------------------------------------------------------------

    private static List<SongSection> BuildSections(SongAnalysis song)
    {
        var list = new List<SongSection>();

        if (song.Sections.Length > 0)
        {
            foreach (SongSection section in song.Sections)
            {
                list.Add(new SongSection
                {
                    Start = RoundTime(section.Start),
                    End = RoundTime(Math.Max(section.Start + 0.05f, section.End)),
                    Mood = section.Mood,
                    Energy = section.Energy,
                    Index = section.Index,
                });
            }

            return list;
        }

        list.Add(new SongSection
        {
            Start = 0f,
            End = Math.Max(1f, song.Duration),
            Mood = "pulse",
            Energy = 0.5f,
            Index = 0,
        });
        return list;
    }

    private static SectionProfile BuildProfile(SongAnalysis song, SongSection section,
        int index, int sectionCount)
    {
        float length = Math.Max(0.1f, section.End - section.Start);
        const float step = 0.25f;
        float sumIntensity = 0f;
        float sumBright = 0f;
        float sumLoud = 0f;
        float sparseSeconds = 0f;
        int samples = 0;

        for (float t = section.Start; t < section.End; t += step)
        {
            float loud = song.LoudnessAt(t);
            float rate = LocalRate(song, t);
            sumIntensity += song.BarIntensityAt(t);
            sumBright += song.BrightnessAt(t);
            sumLoud += loud;

            if (loud < 0.30f || rate < 2.0f)
            {
                sparseSeconds += step;
            }

            samples++;
        }

        float inv = samples > 0 ? 1f / samples : 0f;
        float avgIntensity = sumIntensity * inv;
        float brightness = Math.Clamp(sumBright * inv, 0f, 1f);
        float avgLoud = sumLoud * inv;
        float sparse = Math.Clamp(sparseSeconds / length, 0f, 1f);

        int kickCount = 0;
        int snareCount = 0;
        int hatCount = 0;
        int melodicCount = 0;

        foreach (MusicEvent e in song.Events)
        {
            if (e.Time >= section.Start && e.Time < section.End)
            {
                switch (e.Kind)
                {
                    case DrumKind.Kick: kickCount++; break;
                    case DrumKind.Snare: snareCount++; break;
                    case DrumKind.Hat: hatCount++; break;
                    default: melodicCount++; break;
                }
            }
        }

        int eventCount = kickCount + snareCount + hatCount + melodicCount;
        float density = section.Density >= 0f
            ? section.Density
            : Math.Clamp(eventCount / length / 6f, 0f, 1f);
        float energy = Math.Clamp(0.45f * avgIntensity + 0.35f * avgLoud + 0.20f * section.Energy, 0f, 1f);

        if (section.Brightness >= 0f)
        {
            brightness = Math.Clamp(section.Brightness, 0f, 1f);
        }

        bool quiet = energy < 0.28f || sparse > 0.52f || density < 0.18f;
        string kind = quiet
            ? index == 0 ? "intro" : index == sectionCount - 1 ? "outro" : "hush"
            : section.Mood switch
            {
                "spiral" or "weave" or "wall" or "needle" or "pulse" => section.Mood,
                _ => "pulse",
            };

        int pitch = song.DominantPitchClass();
        float hue = ((pitch + index * 4) % 12) / 12f;

        float invEvents = eventCount > 0 ? 1f / eventCount : 0f;

        return new SectionProfile
        {
            Index = index,
            Start = section.Start,
            End = section.End,
            Length = length,
            Kind = kind,
            Energy = energy,
            Bright = brightness,
            Density = density,
            Sparse = sparse,
            KickMix = section.KickMix >= 0f ? section.KickMix : eventCount > 0 ? kickCount * invEvents : 0.25f,
            SnareMix = section.SnareMix >= 0f ? section.SnareMix : eventCount > 0 ? snareCount * invEvents : 0.25f,
            HatMix = section.HatMix >= 0f ? section.HatMix : eventCount > 0 ? hatCount * invEvents : 0.25f,
            MelodicMix = section.MelodicMix >= 0f ? section.MelodicMix : eventCount > 0 ? melodicCount * invEvents : 0.25f,
            Main = Color.FromHsv(hue, 0.62f, 0.96f),
            Accent = Color.FromHsv((hue + 0.13f + (index % 2) * 0.06f) % 1f, 0.68f, 1f),
        };
    }

    // How much worse the previous pattern family may match before a new section
    // switches away from it. Small enough that a real change still picks a new
    // family, large enough that a mild continuation keeps developing the same one.
    private const float ContinuityMargin = 0.35f;

    private static PatternFamily? PickLibraryFamily(SectionProfile profile,
        List<PatternFamily> families, Dictionary<string, PatternFamily> byKey,
        string? previousFamilyKey, out float bestScore, out float previousScore, out bool keptPrevious)
    {
        bestScore = float.MaxValue;
        previousScore = float.MaxValue;
        keptPrevious = false;

        if (families.Count == 0)
        {
            return null;
        }

        var scored = new List<(PatternFamily Family, float Score)>(families.Count);

        foreach (PatternFamily family in families)
        {
            scored.Add((family, MatchScore(profile, family.Profile)));
        }

        scored.Sort((a, b) =>
        {
            int byScore = a.Score.CompareTo(b.Score);
            return byScore != 0 ? byScore
                : string.Compare(a.Family.Key, b.Family.Key, StringComparison.OrdinalIgnoreCase);
        });

        if (OS.GetEnvironment("SOB_SCRIPTDEBUG") == "1")
        {
            var top = new List<string>(3);

            for (int k = 0; k < Math.Min(3, scored.Count); k++)
            {
                top.Add($"{scored[k].Family.Key}={scored[k].Score:0.00} [{scored[k].Family.Entries.Count} var]");
            }

            GD.Print($"CHART candidates: {string.Join(" ", top)}");
        }

        bestScore = scored[0].Score;

        if (previousFamilyKey != null && byKey.TryGetValue(previousFamilyKey, out PatternFamily? previousFamily))
        {
            previousScore = MatchScore(profile, previousFamily.Profile);

            if (previousScore <= bestScore + ContinuityMargin)
            {
                keptPrevious = true;
                return previousFamily;
            }
        }

        return scored[0].Family;
    }

    // How long one variation stays active before the family advances to the next
    // variant. Short sections keep developing the same variation; a long chunk or a
    // return to the family after enough use rotates to the next one.
    private const float MinVariationSeconds = 20f;

    /// <summary>
    /// Advances the variation cursor for a family once the current variation has been
    /// used for at least <see cref="MinVariationSeconds"/> seconds. Short sections
    /// reuse the current variation, and long/repeated families only step through their
    /// variants after they have had time to establish themselves.
    /// </summary>
    private static PatternLibraryEntry NextVariant(PatternFamily family,
        Dictionary<string, FamilyRotation> rotations, float chunkSeconds, out int variantIndex)
    {
        if (!rotations.TryGetValue(family.Key, out FamilyRotation? state))
        {
            state = new FamilyRotation();
            rotations[family.Key] = state;
        }

        if (family.Entries.Count > 1 && state.UsedSeconds >= MinVariationSeconds)
        {
            state.Index = (state.Index + 1) % family.Entries.Count;
            state.UsedSeconds = 0f;
        }

        if (family.Entries.Count <= 1)
        {
            state.Index = 0;
        }
        else
        {
            state.Index %= family.Entries.Count;
        }

        variantIndex = state.Index;
        state.UsedSeconds += Math.Max(0f, chunkSeconds);
        return family.Entries[variantIndex];
    }

    private static PatternProfile Describe(PatternLibraryEntry entry)
    {
        if (Profiles.TryGetValue(entry.Name, out PatternProfile? known))
        {
            return known;
        }

        if (!string.IsNullOrWhiteSpace(entry.Family)
            && Profiles.TryGetValue(entry.Family, out PatternProfile? familyKnown))
        {
            return familyKnown;
        }

        // Unknown/user-added library pattern: neutral descriptor, slightly biased
        // by common tags so it can still be chosen sensibly.
        var profile = new PatternProfile();

        if (entry.Tags.Contains("calm", StringComparison.OrdinalIgnoreCase)
            || entry.Tags.Contains("rain", StringComparison.OrdinalIgnoreCase))
        {
            profile.Energy = 0.3f;
            profile.Mood = "hush";
        }
        else if (entry.Tags.Contains("spiral", StringComparison.OrdinalIgnoreCase))
        {
            profile.Mood = "spiral";
        }

        return profile;
    }

    private static float MatchScore(SectionProfile section, PatternProfile pattern)
    {
        // The mix fields are measured and logged for diagnostics, but the hand-set
        // per-pattern mix numbers are too coarse to steer selection. Energy,
        // brightness and density are directly measurable on both sides.
        float score = 2.2f * MathF.Abs(section.Energy - pattern.Energy)
                      + 1.4f * MathF.Abs(section.Bright - pattern.Bright)
                      + 1.8f * MathF.Abs(section.Density - pattern.Density);

        string sectionMood = section.Kind is "intro" or "outro" or "hush"
            ? "hush"
            : section.Kind;

        if (!string.Equals(sectionMood, pattern.Mood, StringComparison.OrdinalIgnoreCase))
        {
            score += 0.20f;
        }

        return score;
    }

    private static float CadenceFor(PatternLibraryEntry entry, SectionProfile profile, float bpm)
    {
        float baseScale = 1.25f;

        if (!BaseCadence.TryGetValue(entry.Name, out baseScale)
            && !BaseCadence.TryGetValue(entry.FamilyKey, out baseScale))
        {
            baseScale = 1.25f;
        }

        // Keep song-driven energy/density/tempo adjustments within ±8% of the library
        // pattern's cadence so it keeps its authored pace.
        float energyScale = Mathf.Lerp(1.06f, 0.94f, profile.Energy);
        float densityScale = Mathf.Lerp(1.025f, 0.975f, Math.Clamp(profile.Density, 0f, 1f));
        float tempo = Mathf.Clamp((bpm - 70f) / 130f, 0f, 1f);
        float tempoScale = Mathf.Lerp(1.02f, 0.98f, tempo);
        float variation = Math.Clamp(energyScale * densityScale * tempoScale, 0.92f, 1.08f);
        return baseScale * variation;
    }

    private static Color[] SectionPalette(SectionProfile profile, int variantIndex)
    {
        float baseHue = (profile.BaseHue + variantIndex * 0.045f) % 1f;
        var colors = new Color[PatternLibraryEntry.MaxColors];
        float value = 0.90f + 0.08f * profile.Bright;

        for (int i = 0; i < colors.Length; i++)
        {
            float hue = (baseHue + i * 0.117f + (i % 2) * 0.03f) % 1f;
            float saturation = Mathf.Lerp(0.42f, 0.72f, profile.Energy) * (i % 2 == 0 ? 1f : 0.85f);
            colors[i] = Color.FromHsv(hue, saturation, value);
        }

        return colors;
    }

    // ---------------------------------------------------------------------
    // Library pattern adaptation
    // ---------------------------------------------------------------------

    private static List<string> AdaptLibraryLines(PatternLibraryEntry entry, Color[] palette,
        SectionProfile profile, float cadenceScale, float speedScale, float bpm)
    {
        List<string> rendered = entry.RenderLines(palette);
        var lines = new List<string>
        {
            $"// Variation of library pattern '{entry.Name}' for section {profile.Index} ({profile.Kind})",
            $"// measured: energy={F(profile.Energy, "0.00")}, brightness={F(profile.Bright, "0.00")}, " +
            $"density={F(profile.Density, "0.0")}/s, onsets K/S/H/M=" +
            $"{F(profile.KickMix, "0.00")}/{F(profile.SnareMix, "0.00")}/" +
            $"{F(profile.HatMix, "0.00")}/{F(profile.MelodicMix, "0.00")}, bpm={F(bpm, "0.0")}",
            $"// variation: cadence x{F(cadenceScale)}, speed x{F(speedScale)}",
        };

        foreach (string raw in rendered)
        {
            string line = raw.TrimEnd();
            string trimmed = line.TrimStart();

            if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal)
                || trimmed.StartsWith('#'))
            {
                lines.Add(line);
                continue;
            }

            string? comment = null;
            int commentIndex = line.IndexOf("//", StringComparison.Ordinal);

            if (commentIndex >= 0)
            {
                comment = line[commentIndex..];
                line = line[..commentIndex].TrimEnd();
                trimmed = line.TrimStart();
            }

            if (trimmed.StartsWith("sleep ", StringComparison.Ordinal)
                || trimmed.StartsWith("sleep\t", StringComparison.Ordinal))
            {
                Match match = Regex.Match(line, @"^(\s*)sleep\s+(.+)$");

                if (match.Success)
                {
                    // Modern's `sleep (...)` syntax consumes only the parenthesised
                    // expression, so double-wrap to apply the cadence multiplier.
                    line = $"{match.Groups[1].Value}sleep (({match.Groups[2].Value}) * {F(cadenceScale)})";
                }
            }

            line = Regex.Replace(line, @"\bspeed=(-?\d+(?:\.\d+)?)", match =>
            {
                if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out double value))
                {
                    return match.Value;
                }

                return "speed=" + F(value * speedScale);
            });

            if (comment != null)
            {
                line = line.Length > 0 ? line + " " + comment : comment;
            }

            lines.Add(line);
        }

        return lines;
    }

    private static void AddFallbackPattern(Chart chart, string name, SectionProfile profile)
    {
        string hex = Hex(profile.Main);
        var lines = new List<string>
        {
            "// Fallback pattern (no library patterns found).",
            "start:",
            $"  a = {F((profile.Index * 37) % 180)}",
            "default:",
            $"  shot(boss, a, form=ring, count={Count(10 + 8 * profile.Energy)}, " +
            $"speed={F(1.2 + 0.5 * profile.Energy)}, sprite=ball, color={hex})",
            $"  a += {F(17 + 9 * profile.Energy)}",
            $"  sleep {F(1.4 - 0.4 * profile.Energy)}",
        };

        var pattern = new ChartScript.Pattern { Name = name };
        pattern.Lines.AddRange(lines);
        chart.Patterns.Add(pattern);
    }

    // ---------------------------------------------------------------------
    // Accent, flourish and lyric blocks
    // ---------------------------------------------------------------------

    private static readonly Regex BulletSpeedPattern = new(
        @"\bspeed\s*=\s*(?:(?:rand|random)\s*\(\s*(-?\d+(?:\.\d+)?)\s*,\s*(-?\d+(?:\.\d+)?)\s*\)|(-?\d+(?:\.\d+)?))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// How long before the next main pattern the current pattern should stop
    /// spawning because it contains slow bullets. Uses the slowest literal/random
    /// <c>speed=</c> in the adapted script and scales with how long such a bullet
    /// needs to cross the playfield; patterns without slow bullets get no lead-out.
    /// </summary>
    private static float LeadOutSeconds(List<string> lines, float blockSeconds)
    {
        if (blockSeconds <= 0.05f)
        {
            return 0f;
        }

        float slowest = float.MaxValue;

        foreach (string raw in lines)
        {
            string line = raw;
            int comment = line.IndexOf("//", StringComparison.Ordinal);

            if (comment >= 0)
            {
                line = line[..comment];
            }

            if (line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            foreach (Match match in BulletSpeedPattern.Matches(line))
            {
                float speed;

                if (match.Groups[1].Success && match.Groups[2].Success)
                {
                    if (!float.TryParse(match.Groups[1].Value, NumberStyles.Float,
                            CultureInfo.InvariantCulture, out float a)
                        || !float.TryParse(match.Groups[2].Value, NumberStyles.Float,
                            CultureInfo.InvariantCulture, out float b))
                    {
                        continue;
                    }

                    speed = Math.Min(a, b);
                }
                else if (match.Groups[3].Success)
                {
                    if (!float.TryParse(match.Groups[3].Value, NumberStyles.Float,
                            CultureInfo.InvariantCulture, out speed))
                    {
                        continue;
                    }
                }
                else
                {
                    continue;
                }

                if (speed > 0.05f)
                {
                    slowest = Math.Min(slowest, speed);
                }
            }
        }

        // Fast shots clear the field quickly anyway; only slow patterns need the
        // lead-out gap.
        if (slowest >= 2.4f || slowest == float.MaxValue)
        {
            return 0f;
        }

        const float travelDistance = 620f;
        float travelSeconds = travelDistance / (slowest * 60f);
        float lead = Math.Clamp(travelSeconds * 0.30f, 0.25f, 2.75f);
        return Math.Min(lead, blockSeconds * 0.30f);
    }

    private static float BlockEnd(SongSection section, int index, int count)
    {
        float end = index + 1 < count ? section.End - 0.001f : section.End;
        return Math.Max(section.Start + 0.05f, RoundTime(end));
    }

    /// <summary>
    /// Splits a very long section into shorter main-pattern blocks (about sixteen bars
    /// each; sections up to ~twenty bars stay whole) so variations of the same family
    /// can take over during a long groove instead of replaying one pattern unchanged
    /// for the whole section.
    /// </summary>
    private static List<(float Start, float End)> SectionChunks(SongSection section, int index,
        int count, SongAnalysis song)
    {
        float end = BlockEnd(section, index, count);
        float start = section.Start;
        float span = Math.Max(0.05f, end - start);
        float barSeconds = Math.Max(0.25f, song.BeatsPerBar * 60f / Math.Max(1f, song.Bpm));
        float maxChunk = 16f * barSeconds;
        int chunks = span > maxChunk * 1.25f ? (int)Math.Ceiling(span / maxChunk) : 1;
        var list = new List<(float Start, float End)>();

        if (chunks <= 1)
        {
            list.Add((RoundTime(start), end));
            return list;
        }

        float offset = song.BeatTimes.Length > 0 ? song.BeatTimes[0] : 0f;
        var cuts = new List<float> { start };

        for (int c = 1; c < chunks; c++)
        {
            float target = start + span * c / chunks;
            float snapped = target;

            if (target > offset)
            {
                float candidate = offset + MathF.Round((target - offset) / barSeconds) * barSeconds;

                if (candidate > start + 1.0f && candidate < end - 1.0f)
                {
                    snapped = candidate;
                }
            }

            float minLen = Math.Max(0.75f, Math.Min(2.5f, span / (chunks * 2f)));

            if (snapped <= cuts[^1] + minLen)
            {
                snapped = target;
            }

            if (snapped >= end - minLen)
            {
                snapped = end - minLen;
            }

            if (snapped <= cuts[^1] + 0.05f)
            {
                snapped = cuts[^1] + (end - cuts[^1]) / (chunks - c + 1);
            }

            cuts.Add(RoundTime(snapped));
        }

        for (int c = 0; c < chunks; c++)
        {
            float chunkStart = RoundTime(cuts[c]);
            float chunkEnd = c + 1 < chunks
                ? Math.Max(chunkStart + 0.05f, RoundTime(cuts[c + 1] - 0.001f))
                : end;
            list.Add((chunkStart, chunkEnd));
        }

        return list;
    }

    private static void AddPattern(Chart chart, string name, List<string> lines)
    {
        foreach (ChartScript.Pattern existing in chart.Patterns)
        {
            if (string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        var pattern = new ChartScript.Pattern { Name = name };
        pattern.Lines.AddRange(lines);
        chart.Patterns.Add(pattern);
    }

    private static void AddSectionFlourishBlocks(Chart chart, SongAnalysis song,
        List<SectionProfile> profiles, List<SongSection> sections)
    {
        foreach (SectionProfile profile in profiles)
        {
            if (profile.Index == 0 || profile.Kind is "intro" or "outro" or "hush")
            {
                continue;
            }

            string name = $"auto_flourish_{profile.Index}";
            string hex = Hex(profile.Main);
            string accentHex = Hex(profile.Accent);
            int count = Math.Clamp(Count(10 + 6 * profile.Energy), 8, 20);
            var lines = new List<string>
            {
                "// Section-change flourish.",
                "start:",
                $"  shot(boss, time * {F(23 + profile.Index * 5)}, form=ring, count={count}, " +
                $"speed={F(1.5 + 0.45 * profile.Energy)}, sprite=crystal, color={hex})",
                $"  shot(boss, time * {F(15 + profile.Index * 3)} + 110, form=ring, count=" +
                $"{Count(4 + 2 * profile.Energy)}, speed={F(0.95 + 0.35 * profile.Energy)}, " +
                $"sprite=crystal, color={accentHex}, " +
                "motion=motion(move(0.25), curve(55, 1.2, 0.85), move()))",
            };

            AddPattern(chart, name, lines);
            chart.Blocks.Add(new ChartBlock
            {
                Start = profile.Start,
                End = RoundTime(Math.Min(song.Duration, profile.Start + 0.5f)),
                Pattern = name,
                Lane = 2,
            });
        }
    }

    private static void AddAccentBlocks(Chart chart, SongAnalysis song,
        List<SectionProfile> profiles, List<SongSection> sections)
    {
        var events = new List<(float Time, int Band, bool Layer, float Strength)>(
            song.Entrances.Length + song.LayerChanges.Length);

        foreach (InstrumentEntrance entrance in song.Entrances)
        {
            events.Add((entrance.Time, entrance.Band, false, 1f));
        }

        foreach (LayerChange change in song.LayerChanges)
        {
            events.Add((change.Time, change.Band, true, Math.Clamp(change.Strength / 2f, 0.5f, 1.5f)));
        }

        events.Sort((a, b) => a.Time.CompareTo(b.Time));
        float lastTime = -99f;
        int accentIndex = 0;

        foreach ((float time, int band, bool layer, float strength) in events)
        {
            if (time <= 0.2f || time >= song.Duration - 0.2f || time - lastTime < 1.6f)
            {
                continue;
            }

            SectionProfile? profile = ProfileAt(profiles, sections, time);

            if (profile != null && profile.Kind is "intro" or "outro" or "hush")
            {
                continue;
            }

            float accentTime = RoundTime(time);
            lastTime = time;
            bool strong = layer && strength > 1.0f;
            Color colour = Color.FromHsv((band + 0.15f) / 5f, 0.58f, 1f);
            string hex = Hex(colour);
            string sprite = band >= 3 ? "diamond" : "ball";
            string name = $"auto_accent_{accentIndex++}";
            var lines = new List<string>
            {
                $"// {(layer ? "layer change" : "instrument entrance")} in band {band}",
                "start:",
                $"  shot(boss, time * {F(17 + band * 4)}, form=ring, count={(strong ? 12 : 8)}, " +
                $"speed={F(strong ? 2.1 : 1.9)}, sprite={sprite}, color={hex})",
            };

            if (strong)
            {
                lines.Add($"  shot(boss, time * 0.7 + 45, form=ring, count=5, speed=1.3, " +
                          $"sprite=crystal, color={hex}, " +
                          "motion=motion(move(0.2), curve(75, 1.0, 0.8), move()))");
            }

            AddPattern(chart, name, lines);
            chart.Blocks.Add(new ChartBlock
            {
                Start = accentTime,
                End = RoundTime(Math.Min(song.Duration, accentTime + 0.5f)),
                Pattern = name,
                Lane = 2,
            });
        }
    }

    private static SectionProfile? ProfileAt(List<SectionProfile> profiles,
        List<SongSection> sections, float time)
    {
        for (int i = 0; i < sections.Count; i++)
        {
            if (time >= sections[i].Start && time < sections[i].End)
            {
                return profiles[i];
            }
        }

        return null;
    }

    private static void AddLyricBlocks(Chart chart, SongAnalysis song, List<LyricLine>? lyrics)
    {
        if (lyrics == null || lyrics.Count == 0)
        {
            return;
        }

        var defined = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (LyricLine line in lyrics)
        {
            if (line.Time <= 0.2f || line.Time >= song.Duration - 0.5f)
            {
                continue;
            }

            float sentiment = Math.Clamp(line.Sentiment, -1f, 1f);
            bool warm = sentiment >= 0f;
            bool strong = Math.Abs(sentiment) > 0.35f || line.Text.Length > 28;
            string name = $"auto_lyric_{(warm ? "warm" : "cold")}_{(strong ? "strong" : "soft")}";
            string colour = warm ? (strong ? "#ffb347" : "#ffcb66") : (strong ? "#8f8cff" : "#6fb8ff");

            if (defined.Add(name))
            {
                var lines = new List<string>
                {
                    $"// Lyric accent layer ({(warm ? "warm" : "cold")}, {(strong ? "strong" : "soft")})",
                    "start:",
                };

                if (strong)
                {
                    lines.Add($"  shot(boss, time * 46, form=ring, count=7, speed=1.45, " +
                              $"sprite=crystal, color={colour}, " +
                              "motion=motion(move(0.25), curve(60, 1.15, 0.85), move()))");
                    lines.Add($"  shot(boss, time * 30 + 90, form=ring, count=8, speed=1.5, " +
                              $"sprite=ball, color={colour})");
                }
                else
                {
                    lines.Add($"  shot(boss, time * 46, form=ring, count=4, speed=1.1, " +
                              $"sprite=crystal, color={colour}, " +
                              "motion=motion(move(0.25), curve(55, 1.2, 0.85), move()))");
                }

                AddPattern(chart, name, lines);
            }

            string words = line.Text.Length > 42 ? line.Text[..42] : line.Text;
            float lyricTime = RoundTime(line.Time);
            chart.Lyrics.Add((lyricTime, words));
            chart.Blocks.Add(new ChartBlock
            {
                Start = lyricTime,
                End = RoundTime(Math.Min(song.Duration, lyricTime + 0.4f)),
                Pattern = name,
                Lane = 3,
            });
        }
    }

    // ---------------------------------------------------------------------
    // Small helpers
    // ---------------------------------------------------------------------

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

    private static float RoundTime(float time) => MathF.Round(time, 4);

    private static string Hex(Color colour) => "#" + colour.ToHtml(false);

    private static int Count(double value) => (int)Math.Round(value);

    private static string F(double value, string format = "0.###") =>
        value.ToString(format, CultureInfo.InvariantCulture);
}
