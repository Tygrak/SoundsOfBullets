using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Godot;
using SoundOfBullets.Core;
using SoundOfBullets.Game;

namespace SoundOfBullets.Charts;

/// <summary>The shape a single chart note produces when it fires.</summary>
public enum NoteKind
{
    /// <summary>A full circle of bullets (Taisei's <c>move_asymptotic_simple</c> burst).</summary>
    Ring = 0,

    /// <summary>A cone of bullets, either aimed at the player or at a fixed angle.</summary>
    Fan = 1,

    /// <summary>A short burst along <see cref="ChartNote.Angle"/>, like a hi-hat stream.</summary>
    Stream = 2,

    /// <summary>Slow bullets that steer towards the player for a while.</summary>
    Homing = 3,

    /// <summary>Bullets spread evenly over a fan and slowly curving.</summary>
    Spiral = 4,

    /// <summary>A straight beam.</summary>
    Laser = 5,

    /// <summary>A beam that rotates as it fires.</summary>
    Sweep = 6,

    /// <summary>A beam that bends into an arc.</summary>
    Curve = 7,

    /// <summary>Bullets that burst into a small ring when they expire.</summary>
    Splitter = 8,

    /// <summary>Bullets that snake sideways while travelling.</summary>
    Waver = 9,

    /// <summary>Bullets that bounce off the playfield edges.</summary>
    Bouncer = 10,

    /// <summary>Bullets that grow while they fly.</summary>
    Grower = 11,
}

/// <summary>
/// One editable note of a chart: what to spawn, where from and when.
///
/// <para>All numeric fields are optional in the file format, so a note can be
/// written by hand as little more than a time and a kind. Positions are
/// normalised to the playfield (0..1 on both axes).</para>
/// </summary>
public sealed class ChartNote
{
    /// <summary>Time in seconds from the start of the track.</summary>
    public float Time;

    public NoteKind Kind = NoteKind.Ring;

    /// <summary>Emitter position, normalised to the 480x560 playfield.</summary>
    public float X = 0.5f;
    public float Y = 0.18f;

    /// <summary>Base direction in radians (0 = right, PI/2 = down).</summary>
    public float Angle;

    /// <summary>When true the pattern is aimed at the player at play time.</summary>
    public bool AimPlayer;

    /// <summary>When true the note spawns from the conductor boss instead of (X, Y).</summary>
    public bool FromBoss;

    /// <summary>Pixel offset from the boss (e.g. <c>boss + &lt;5, -3&gt;</c>) when FromBoss is set.</summary>
    public float BossOffsetX;
    public float BossOffsetY;

    /// <summary>When true the note spawns from the player's current position instead of (X, Y).</summary>
    public bool FromPlayer;

    /// <summary>Pixel offset from the player (e.g. <c>player + &lt;62, 0&gt;</c>) when FromPlayer is set.</summary>
    public float PlayerOffsetX;
    public float PlayerOffsetY;

    /// <summary>
    /// Extra pixels beyond the playfield before bullets are culled (0 uses the
    /// sprite's own margin). Used by patterns that fire from off-screen, e.g. the
    /// player-centred rings converted from voidentropy.
    /// </summary>
    public float CullMargin;

    /// <summary>Optional per-bullet motion timeline (from the pattern's <c>motion=</c>).</summary>
    public BulletMotion? Motion;

    /// <summary>
    /// Per-bullet base speeds for a multi-bullet note whose script <c>speed=</c>
    /// expression contains <c>rand(...)</c>/<c>random(...)</c>. Empty/null means
    /// every bullet uses <see cref="Speed"/>.
    /// </summary>
    public List<float>? SpeedVariants;

    /// <summary>
    /// Per-bullet variants of <see cref="Motion"/> when a multi-bullet shot evaluates
    /// a motion expression containing randomness: entry i belongs to bullet i.
    /// </summary>
    public List<BulletMotion>? MotionVariants;

    /// <summary>Group name used by <c>hold()</c> segments and released by <c>release(name)</c>.</summary>
    public string Group = string.Empty;

    /// <summary>
    /// Radians added to the aim direction. Aimed-but-offset bullets deliberately pass
    /// wide of a stationary player, so they have to be dodged by moving.
    /// </summary>
    public float AimOffset;

    public int Count = 12;
    public float Speed = 1.2f;

    /// <summary>Angular width of the shape in radians (default 0: no spread unless set).</summary>
    public float Spread;

    public Color ColorValue = Palette.Pink;

    /// <summary>Sprite name; see <see cref="BulletProto.ByName"/>.</summary>
    public string Proto = "ball";

    /// <summary>Visual/collision scale multiplier for spawned bullets (default 1).</summary>
    public float Scale = 1f;

    /// <summary>Optional scale multiplier for the pieces spawned by a <see cref="NoteKind.Splitter"/>.</summary>
    public bool HasSplitScale;
    public float SplitScale = 1f;

    /// <summary>Optional sprite override for the pieces spawned by a <see cref="NoteKind.Splitter"/>.</summary>
    public string SplitSprite = string.Empty;

    /// <summary>Optional colour override for the pieces spawned by a <see cref="NoteKind.Splitter"/>.</summary>
    public bool HasSplitColor;
    public Color SplitColorValue = Palette.Pink;

    /// <summary>Shape parameter for curving, wavering and legacy grower notes.</summary>
    public float Curve;

    /// <summary>Radians per frame a homing note may turn.</summary>
    public float Turn = 0.035f;

    /// <summary>
    /// Scale gained per second by a <see cref="NoteKind.Grower"/> (negative = unset,
    /// which keeps the legacy default/curve behaviour).
    /// </summary>
    public float Growth = -1f;

    /// <summary>Upper scale multiplier for a <see cref="NoteKind.Grower"/> (default 2.6x).</summary>
    public float MaxScale = 2.6f;

    /// <summary>Half-width of a laser beam.</summary>
    public float Width = 9f;

    /// <summary>Frames of warning (thin line) before a laser becomes dangerous.</summary>
    public float Warn = 42f;

    /// <summary>Frames a homing note keeps steering, a bouncer lives, or a splitter travels before bursting.</summary>
    public float Life = 150f;

    /// <summary>
    /// Which walls a <see cref="NoteKind.Bouncer"/> reflects from: <c>all</c> (default),
    /// <c>sides</c> (<c>left_right</c>, left and right walls only), <c>left</c> (left
    /// wall only), <c>right</c> (right wall only), or <c>no_bottom</c> (top and sides,
    /// but not the bottom edge).
    /// </summary>
    public string Bounce = "all";

    /// <summary>
    /// Maximum wall reflections for a <see cref="NoteKind.Bouncer"/>: -1 means
    /// unlimited (the legacy default), 0 means no reflection at all.
    /// </summary>
    public int Bounces = -1;

    public ChartNote Clone()
    {
        var copy = (ChartNote)MemberwiseClone();

        if (SpeedVariants != null)
        {
            copy.SpeedVariants = new List<float>(SpeedVariants);
        }

        if (MotionVariants != null)
        {
            copy.MotionVariants = new List<BulletMotion>(MotionVariants);
        }

        return copy;
    }

    /// <summary>Id of the duration block that owns this note (empty for hand-placed notes).</summary>
    public string Block = string.Empty;

    public Cx Origin => new(X * Constants.ViewportW, Y * Constants.ViewportH);

    public string KindName => Kind.ToString().ToLowerInvariant();

    public static NoteKind ParseKind(string text) => text.ToLowerInvariant() switch
    {
        "fan" => NoteKind.Fan,
        "stream" => NoteKind.Stream,
        "homing" => NoteKind.Homing,
        "spiral" => NoteKind.Spiral,
        "laser" => NoteKind.Laser,
        "sweep" => NoteKind.Sweep,
        "curve" => NoteKind.Curve,
        "splitter" => NoteKind.Splitter,
        "waver" => NoteKind.Waver,
        "bouncer" => NoteKind.Bouncer,
        "grower" => NoteKind.Grower,
        _ => NoteKind.Ring,
    };
}

/// <summary>
/// A duration block in a chart: a pattern placed on a lane between two times. The
/// editor drags its start/end, and <see cref="ChartScript"/> expands it into notes.
/// </summary>
public sealed class ChartBlock
{
    public float Start;
    public float End;

    /// <summary>Name of the pattern that fills this block.</summary>
    public string Pattern = string.Empty;

    /// <summary>Timeline lane the block sits on (blocks on different lanes overlap).</summary>
    public int Lane;

    /// <summary>Stable id, used to replace the notes this block produced.</summary>
    public string Id = string.Empty;
}

/// <summary>
/// A chart: the editable danmaku timeline generated from a track's analysis.
///
/// <para>The file format is deliberately plain text so charts can be diffed,
/// hand-edited and regenerated:</para>
/// <code>
/// # Sound of Bullets chart v1
/// name=ld50-finalwithend
/// song=res://TestData/ld50-finalwithend.mp3
/// bpm=125.847
/// offset=0.047
/// beats=4
/// notes=912
/// #
/// # t|x|y|kind|angle|aim|count|speed|spread|color|proto|curve|turn|life
/// 0.523|0.52|0.18|ring|0.10|0|24|1.20|6.2832|#ff7fd2|ball|0.0000|0.0350|150
/// </code>
/// </summary>
public sealed class Chart
{
    public const string FormatVersion = "1";
    public const string Extension = ".chart";

    public string Name = "untitled";
    public string SongPath = string.Empty;
    public float Bpm = 120f;
    public float Offset;
    public int BeatsPerBar = 4;
    public string Generator = "automatic";

    /// <summary>
    /// Per-track linear playback gain from the chart's <c>volume</c> header.
    /// 1 is unchanged; generated charts set this from the track's perceived
    /// loudness so tracks sit near the same level.
    /// </summary>
    public float Volume = 1f;

    /// <summary>Default boss health when a chart does not override <c>boss_hp</c>.</summary>
    public const double DefaultBossHp = 1_000_000.0;

    /// <summary>
    /// Maximum health of the conductor boss, from the chart's <c>boss_hp</c> header.
    /// Does not scale with song length or note count.
    /// </summary>
    public double BossHp = DefaultBossHp;

    /// <summary>
    /// Boss character sprite from the chart's <c>boss_sprite</c> header: a built-in
    /// id (<c>cirno</c>, <c>hina</c>, <c>kurumi</c>, <c>scuttle</c>), one custom
    /// image path (static), or comma-separated image paths for an animation. Empty
    /// picks one automatically from a hash of the song name.
    /// </summary>
    public string BossSprite = string.Empty;

    /// <summary>
    /// Animation frame rate for <see cref="BossSprite"/>; 0 holds the first frame
    /// (static). Defaults to the built-in idle animation rate.
    /// </summary>
    public const float DefaultBossSpriteFps = 5.5f;

    public float BossSpriteFps = DefaultBossSpriteFps;

    /// <summary>
    /// Draw scale for a custom <see cref="BossSprite"/>; 0 means automatic
    /// (built-ins keep their atlas scale, custom images draw 1:1).
    /// </summary>
    public float BossSpriteScale;

    /// <summary>
    /// Score achieved by the chart author during validation, with hit penalties
    /// ignored. 0 means the chart has no validated author score yet.
    /// </summary>
    public int AuthorScore;

    public readonly List<ChartNote> Notes = new();

    /// <summary>Duration blocks, shown on the editor's lanes and expanded into notes.</summary>
    public readonly List<ChartBlock> Blocks = new();

    /// <summary>Pattern definitions (scripted or plain) referenced by blocks.</summary>
    public readonly List<ChartScript.Pattern> Patterns = new();

    /// <summary>
    /// Drum onsets stored in the chart file ("K"/"S"/"H"/"O"), so block scripts can
    /// place shots on detected drums without re-analysing the track.
    /// </summary>
    public readonly List<(float Time, string Kind)> Drums = new();

    /// <summary>Boss-movement cues (default patrol when empty).</summary>
    public readonly List<BossCue> BossCues = new();

    /// <summary>Timeline background colour/particle cues (base values come from options).</summary>
    public readonly List<BackgroundCue> BackgroundCues = new();

    /// <summary>Group-release events emitted by pattern scripts' <c>release(...)</c> calls.</summary>
    public readonly List<ChartRelease> Releases = new();

    /// <summary>The exact text the chart was loaded from, kept so an untouched chart
    /// can be saved back without expanding its patterns into individual notes.</summary>
    public string? SourceText;

    /// <summary>Set when a note is changed in the editor, so Save writes the expanded form.</summary>
    public bool Edited;

    /// <summary>
    /// Section boundaries from the analysis (time + the generator's pattern family).
    /// Purely informational: the editor draws them and they are saved as comments so
    /// a hand edit keeps the structure visible.
    /// </summary>
    public readonly List<(float Time, string Mood)> Sections = new();

    /// <summary>Lyric lines (time + words) used when the chart was generated.</summary>
    public readonly List<(float Time, string Text)> Lyrics = new();

    public float Duration => Notes.Count > 0 ? Notes[^1].Time : 0f;

    /// <summary>Beat length in seconds.</summary>
    public float BeatSeconds => 60f / Math.Max(1f, Bpm);

    /// <summary>Index of the first note at or after <paramref name="time"/>.</summary>
    public int NoteIndexAfter(float time)
    {
        int lo = 0;
        int hi = Notes.Count;

        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;

            if (Notes[mid].Time < time)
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
    /// Stable sort by time. Stability matters: notes that share a timestamp (a kick
    /// and a downbeat ring, say) must keep their order across a save/load cycle.
    /// </summary>
    public void Sort()
    {
        if (BossCues.Count > 1)
        {
            BossCue[] cues = BossCues.ToArray();
            int[] cueOrder = new int[cues.Length];

            for (int i = 0; i < cueOrder.Length; i++)
            {
                cueOrder[i] = i;
            }

            Array.Sort(cueOrder, (a, b) =>
            {
                int byTime = cues[a].Time.CompareTo(cues[b].Time);
                return byTime != 0 ? byTime : a.CompareTo(b);
            });

            for (int i = 0; i < cueOrder.Length; i++)
            {
                BossCues[i] = cues[cueOrder[i]];
            }
        }

        if (BackgroundCues.Count > 1)
        {
            BackgroundCue[] bgCues = BackgroundCues.ToArray();
            int[] bgOrder = new int[bgCues.Length];

            for (int i = 0; i < bgOrder.Length; i++)
            {
                bgOrder[i] = i;
            }

            Array.Sort(bgOrder, (a, b) =>
            {
                int byTime = bgCues[a].Time.CompareTo(bgCues[b].Time);
                return byTime != 0 ? byTime : a.CompareTo(b);
            });

            for (int i = 0; i < bgOrder.Length; i++)
            {
                BackgroundCues[i] = bgCues[bgOrder[i]];
            }
        }

        if (Releases.Count > 1)
        {
            ChartRelease[] releases = Releases.ToArray();
            int[] releaseOrder = new int[releases.Length];

            for (int i = 0; i < releaseOrder.Length; i++)
            {
                releaseOrder[i] = i;
            }

            Array.Sort(releaseOrder, (a, b) =>
            {
                int byTime = releases[a].Time.CompareTo(releases[b].Time);
                return byTime != 0 ? byTime : a.CompareTo(b);
            });

            for (int i = 0; i < releaseOrder.Length; i++)
            {
                Releases[i] = releases[releaseOrder[i]];
            }
        }

        if (Notes.Count < 2)
        {
            return;
        }

        ChartNote[] sorted = Notes.ToArray();
        int[] order = new int[sorted.Length];

        for (int i = 0; i < order.Length; i++)
        {
            order[i] = i;
        }

        Array.Sort(order, (a, b) =>
        {
            int byTime = sorted[a].Time.CompareTo(sorted[b].Time);
            return byTime != 0 ? byTime : a.CompareTo(b);
        });

        for (int i = 0; i < order.Length; i++)
        {
            Notes[i] = sorted[order[i]];
        }
    }

    /// <summary>Nearest note to a time, or -1 when the chart is empty.</summary>
    public int NearestIndex(float time)
    {
        if (Notes.Count == 0)
        {
            return -1;
        }

        int index = NoteIndexAfter(time);

        if (index >= Notes.Count)
        {
            return Notes.Count - 1;
        }

        if (index == 0)
        {
            return 0;
        }

        return time - Notes[index - 1].Time <= Notes[index].Time - time ? index - 1 : index;
    }

    /// <summary>Snaps a time to the beat grid when it is close, else leaves it alone.</summary>
    public float Quantise(float time, float division = 0.25f)
    {
        float step = BeatSeconds * division;
        float snapped = Offset + (float)Math.Round((time - Offset) / step) * step;
        return Math.Abs(snapped - time) < step * 0.45f ? snapped : time;
    }

    // ---------------------------------------------------------------------
    // Serialisation
    // ---------------------------------------------------------------------

    public string Serialise() => ChartText.Write(this);

    /// <summary>Parses a chart file. Never throws: bad lines are skipped.</summary>
    public static Chart Parse(string text, string fallbackName)
    {
        var chart = new Chart
        {
            Name = fallbackName,
            SourceText = string.IsNullOrWhiteSpace(text) ? null : text,
        };

        if (ChartText.LooksLikeV2(text))
        {
            ChartText.Parse(text, chart);
            return chart;
        }

        bool inNotes = false;
        int lineNumber = 0;

        foreach (string rawLine in text.Split('\n'))
        {
            lineNumber++;
            string line = rawLine.TrimEnd('\r').Trim();

            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            if (line.StartsWith("lyric=", StringComparison.Ordinal))
            {
                int bar = line.IndexOf('|');
                string timeText = bar > 0 ? line[6..bar] : line[6..];
                string words = bar > 0 ? line[(bar + 1)..] : string.Empty;

                if (float.TryParse(timeText, NumberStyles.Float, CultureInfo.InvariantCulture,
                        out float lyricTime))
                {
                    chart.Lyrics.Add((lyricTime, words));
                }

                continue;
            }

            if (line.StartsWith("section=", StringComparison.Ordinal))
            {
                int bar = line.IndexOf('|');
                string timeText = bar > 0 ? line[8..bar] : line[8..];
                string mood = bar > 0 ? line[(bar + 1)..] : "section";

                if (float.TryParse(timeText, NumberStyles.Float, CultureInfo.InvariantCulture,
                        out float sectionTime))
                {
                    chart.Sections.Add((sectionTime, mood));
                }

                continue;
            }

            if (!inNotes)
            {
                // Lenient: a hand-written file may omit the "notes=" header, so any
                // pipe-separated line is treated as a note.
                if (line.Contains('|'))
                {
                    ChartNote? loose = ParseNote(line);

                    if (loose != null)
                    {
                        inNotes = true;
                        chart.Notes.Add(loose);
                        continue;
                    }
                }

                int eq = line.IndexOf('=');

                if (eq <= 0)
                {
                    continue;
                }

                string key = line[..eq].Trim();
                string value = line[(eq + 1)..].Trim();

                switch (key)
                {
                    case "name": chart.Name = value; break;
                    case "song": chart.SongPath = value; break;
                    case "bpm": chart.Bpm = ParseFloat(value, chart.Bpm); break;
                    case "offset": chart.Offset = ParseFloat(value, chart.Offset); break;
                    case "beats": chart.BeatsPerBar = (int)ParseFloat(value, chart.BeatsPerBar); break;
                    case "generator": chart.Generator = value; break;
                    case "volume": chart.Volume = Math.Clamp(ParseFloat(value, chart.Volume), 0f, 4f); break;
                    case "boss_hp":
                        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture,
                                out double bossHp))
                        {
                            chart.BossHp = Math.Max(1.0, bossHp);
                        }
                        break;
                    case "boss_sprite":
                        chart.BossSprite = value.Trim();
                        break;
                    case "boss_sprite_fps":
                        chart.BossSpriteFps = Math.Max(0f, ParseFloat(value, chart.BossSpriteFps));
                        break;
                    case "boss_sprite_scale":
                        chart.BossSpriteScale = Math.Max(0f, ParseFloat(value, chart.BossSpriteScale));
                        break;
                    case "author_score":
                        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture,
                                out int authorScore))
                        {
                            chart.AuthorScore = Math.Max(0, authorScore);
                        }
                        break;

                    case "section":
                    {
                        int bar = value.IndexOf('|');
                        string timeText = bar > 0 ? value[..bar] : value;
                        string mood = bar > 0 ? value[(bar + 1)..] : "section";

                        if (float.TryParse(timeText, NumberStyles.Float, CultureInfo.InvariantCulture,
                                out float sectionTime))
                        {
                            chart.Sections.Add((sectionTime, mood));
                        }

                        break;
                    }
                    case "notes":
                        // The count is informational; the reader trusts the lines.
                        inNotes = true;
                        break;
                }

                continue;
            }

            ChartNote? note = ParseNote(line);

            if (note == null)
            {
                GD.PrintErr($"Chart: skipping malformed note on line {lineNumber}");
                continue;
            }

            chart.Notes.Add(note);
        }

        chart.Sort();
        return chart;
    }

    private static ChartNote? ParseNote(string line)
    {
        string[] parts = line.Split('|');

        if (parts.Length < 4)
        {
            return null;
        }

        var note = new ChartNote
        {
            Time = ParseFloat(parts[0], float.NaN),
        };

        if (float.IsNaN(note.Time))
        {
            return null;
        }

        note.X = ParseFloat(At(parts, 1), note.X);
        note.Y = ParseFloat(At(parts, 2), note.Y);
        note.Kind = ChartNote.ParseKind(At(parts, 3));
        note.Angle = ParseFloat(At(parts, 4), note.Angle);
        note.AimPlayer = At(parts, 5) is "1" or "true";
        note.Count = (int)ParseFloat(At(parts, 6), note.Count);
        note.Speed = ParseFloat(At(parts, 7), note.Speed);
        note.Spread = ParseFloat(At(parts, 8), note.Spread);

        string color = At(parts, 9);

        if (color.Length >= 6)
        {
            // Charts are written without the leading '#', but accept both.
            note.ColorValue = Color.FromHtml(color.StartsWith('#') ? color : "#" + color);
        }

        string proto = At(parts, 10);
        note.Proto = proto.Length > 0 ? proto : note.Proto;

        note.Curve = ParseFloat(At(parts, 11), note.Curve);
        note.Turn = ParseFloat(At(parts, 12), note.Turn);
        note.Life = ParseFloat(At(parts, 13), note.Life);
        note.Width = ParseFloat(At(parts, 14), note.Width);
        note.Warn = ParseFloat(At(parts, 15), note.Warn);

        return note;
    }

    private static string At(string[] parts, int index) => index < parts.Length ? parts[index].Trim() : string.Empty;

    private static float ParseFloat(string text, float fallback) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : fallback;

    /// <summary>Invariant formatting: the game may run under a comma-decimal locale.</summary>
    private static string F(float value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
