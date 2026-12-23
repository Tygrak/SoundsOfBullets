using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Godot;

namespace SoundOfBullets.Charts;

/// <summary>
/// The human-readable chart text format (v2).
///
/// <para>A chart is a list of commands, one per line, with comments and blank lines
/// ignored. Everything is optional and has a sensible default, so a hand-written
/// chart can be as small as <c>at 60 ring count=24 speed=2</c>.</para>
///
/// <code>
/// title   Kantina
/// bpm     109.8
/// offset  0.28
///
/// # reusable pattern
/// pattern intro
///   form=stream
///   aim=player
///   count=10
///   gap=0.11
///   speed=3.2
///   sprite=rice
///   color=#c8a2ff
/// end
///
/// at 2.0 intro
/// at 3.4 intro from=0.3,0.2
///
/// # one-off shapes
/// at 10.0 ring count=20 speed=1.4
/// at 10.5 fan aim=player count=9 spread=40deg
///
/// # individual bullets, or a group of them
/// bullet at=12.5 from=0.5,0.15 aim=player speed=3.0
/// group 14.0
///   bullet from=0.30,0.15 angle=60deg speed=2.0
///   bullet from=0.70,0.15 angle=120deg speed=2.0
/// end
///
/// # eight shots, one per beat
/// repeat 8 every 0.546 start 16.0
///   bullet from=0.5,0.15 aim=player speed=3.2 spread=4deg
/// end
/// </code>
///
/// <para>Field reference: <c>form</c> (ring, fan, stream, homing, spiral,
/// waver, bouncer, grower, splitter), <c>from=x,y</c>, <c>aim=player</c>,
/// <c>count</c>, <c>speed</c> (px/frame), <c>angle</c> and <c>spread</c> (bare =
/// radians, suffix <c>deg</c> accepted), <c>gap</c> (seconds between stream
/// bullets), <c>sprite</c>, <c>color</c>, <c>curve</c>, <c>turn</c>, <c>life</c>.</para>
/// </summary>
public static class ChartText
{
    /// <summary>True when the text uses any of the v2 commands.</summary>
    public static bool LooksLikeV2(string text)
    {
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();

            if (line.StartsWith("chart=2", StringComparison.Ordinal)
                || line.StartsWith("pattern ", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("at ", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("note ", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("bullet", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("group ", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("repeat ", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("title", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // ---------------------------------------------------------------------
    // Parsing
    // ---------------------------------------------------------------------

    public static void Parse(string text, Chart chart)
    {
        var patterns = new Dictionary<string, ChartScript.Pattern>(StringComparer.OrdinalIgnoreCase);
        ChartScript.Pattern? openPattern = null;
        int patternDepth = 0;
        var baseStack = new Stack<List<float>>();
        var bases = new List<float> { 0f };
        int lineNumber = 0;

        foreach (string raw in text.Split('\n'))
        {
            lineNumber++;
            string line = raw.TrimEnd('\r').Trim();

            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            if (line.Equals("end", StringComparison.OrdinalIgnoreCase))
            {
                if (openPattern != null)
                {
                    if (patternDepth > 0)
                    {
                        patternDepth--;
                        openPattern.Lines.Add(line);
                        continue;
                    }

                    // Plain (non-script) patterns list their fields as key=value lines;
                    // scripted patterns get those fields parsed once the body is complete.
                    if (!openPattern.IsScript)
                    {
                        foreach (string bodyLine in openPattern.Lines)
                        {
                            string trimmedLine = bodyLine.Trim();

                            if (trimmedLine.Length == 0 || trimmedLine.StartsWith('#'))
                            {
                                continue;
                            }

                            foreach (string token in trimmedLine.Split((char[]?)null,
                                         StringSplitOptions.RemoveEmptyEntries))
                            {
                                if (TryField(token, out string fieldKey, out string fieldValue))
                                {
                                    openPattern.Fields[fieldKey] = fieldValue;
                                }
                            }
                        }
                    }

                    patterns[openPattern.Name] = openPattern;
                    chart.Patterns.Add(openPattern);
                    openPattern = null;
                }
                else if (baseStack.Count > 0)
                {
                    bases = baseStack.Pop();
                }

                continue;
            }

            string[] tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            string command = tokens[0].ToLowerInvariant();

            // Everything inside a pattern block belongs to the pattern: statements for a
            // scripted pattern, key=value fields for a plain one.
            if (openPattern != null && command != "pattern")
            {
                openPattern.Lines.Add(line);

                if (command is "repeat" or "group")
                {
                    patternDepth++;
                }

                continue;
            }

            switch (command)
            {
                case "pattern":
                {
                    if (tokens.Length < 2)
                    {
                        Warn(lineNumber, "pattern needs a name");
                        break;
                    }

                    openPattern = new ChartScript.Pattern { Name = tokens[1] };
                    patternDepth = 0;

                    // Optional pattern-level defaults: `pattern spiral color=red speed=2.4`.
                    // Values may be quoted when they contain spaces (`desc="..."`).
                    List<string> headerTokens = SplitQuoted(line);

                    for (int i = 2; i < headerTokens.Count; i++)
                    {
                        if (TryField(headerTokens[i], out string headerKey, out string headerValue))
                        {
                            openPattern.Fields[headerKey] = headerValue;
                        }
                    }

                    break;
                }

                case "drums":
                {
                    // drums 0.372:K 1.256:K 1.302:H ...
                    var parts = new List<string>();

                    for (int i = 1; i < tokens.Length; i++)
                    {
                        parts.AddRange(tokens[i].Split(',', StringSplitOptions.RemoveEmptyEntries));
                    }

                    foreach (string part in parts)
                    {
                        int colon = part.IndexOf(':');

                        if (colon > 0 && float.TryParse(part[..colon], NumberStyles.Float,
                                CultureInfo.InvariantCulture, out float drumTime))
                        {
                            chart.Drums.Add((drumTime, part[(colon + 1)..].ToUpperInvariant()));
                        }
                    }

                    break;
                }

                case "boss":
                {
                    // boss <time> patrol | stay | move <x>,<y> [speed=px/frame]
                    if (tokens.Length < 3
                        || !float.TryParse(tokens[1], NumberStyles.Float, CultureInfo.InvariantCulture,
                            out float bossTime))
                    {
                        Warn(lineNumber, "boss needs a time and a mode (patrol/stay/move)");
                        break;
                    }

                    string bossKind = tokens[2].ToLowerInvariant();
                    var cue = new BossCue { Time = bossTime, Kind = BossCueKind.Move };

                    if (bossKind == "patrol")
                    {
                        cue.Kind = BossCueKind.Patrol;
                    }
                    else if (bossKind == "stay")
                    {
                        cue.Kind = BossCueKind.Stay;
                    }
                    else if (bossKind == "move")
                    {
                        cue.Kind = BossCueKind.Move;

                        if (tokens.Length >= 4 && !tokens[3].Contains('='))
                        {
                            string[] pos = tokens[3].Split(',');
                            cue.X = pos.Length == 2 ? ParseFloat(pos[0], cue.X) : cue.X;
                            cue.Y = pos.Length == 2 ? ParseFloat(pos[1], cue.Y) : cue.Y;
                        }
                    }
                    else
                    {
                        Warn(lineNumber, $"unknown boss mode '{bossKind}'");
                        break;
                    }

                    for (int i = 3; i < tokens.Length; i++)
                    {
                        if (TryField(tokens[i], out string key, out string value))
                        {
                            switch (key)
                            {
                                case "speed":
                                    cue.Speed = ParseFloat(value, cue.Speed);
                                    break;
                                case "x":
                                    cue.X = ParseFloat(value, cue.X);
                                    break;
                                case "y":
                                    cue.Y = ParseFloat(value, cue.Y);
                                    break;
                                case "amp_x":
                                case "ax":
                                    cue.PatrolAmpX = ParseFloat(value, cue.PatrolAmpX);
                                    break;
                                case "amp_y":
                                case "ay":
                                    cue.PatrolAmpY = ParseFloat(value, cue.PatrolAmpY);
                                    break;
                                case "freq_x":
                                case "fx":
                                    cue.PatrolFreqX = ParseFloat(value, cue.PatrolFreqX);
                                    break;
                                case "freq_y":
                                case "fy":
                                    cue.PatrolFreqY = ParseFloat(value, cue.PatrolFreqY);
                                    break;
                            }
                        }
                    }

                    chart.BossCues.Add(cue);
                    break;
                }

                case "block":
                {                    // block <start> <end> <pattern> [lane=n]
                    if (tokens.Length < 4)
                    {
                        Warn(lineNumber, "block needs start, end and a pattern name");
                        break;
                    }

                    var block = new ChartBlock
                    {
                        Start = ParseFloat(tokens[1], 0f),
                        End = ParseFloat(tokens[2], 0f),
                        Pattern = tokens[3],
                        Id = $"b{chart.Blocks.Count}",
                    };

                    for (int i = 4; i < tokens.Length; i++)
                    {
                        if (TryField(tokens[i], out string key, out string value) && key == "lane")
                        {
                            block.Lane = Math.Clamp((int)ParseFloat(value, 0f), 0, 11);
                        }
                    }

                    if (block.End < block.Start)
                    {
                        (block.Start, block.End) = (block.End, block.Start);
                    }

                    chart.Blocks.Add(block);
                    break;
                }

                case "group":
                {
                    float at = tokens.Length > 1 ? ParseFloat(tokens[1], 0f) : 0f;
                    baseStack.Push(bases);
                    bases = Shift(bases, at);
                    break;
                }

                case "repeat":
                {
                    // repeat <count> every <seconds> [start <time>]
                    int count = tokens.Length > 1 ? (int)ParseFloat(tokens[1], 1f) : 1;
                    float every = 0.5f;
                    float start = 0f;

                    for (int i = 2; i + 1 < tokens.Length; i++)
                    {
                        if (tokens[i].Equals("every", StringComparison.OrdinalIgnoreCase))
                        {
                            every = ParseFloat(tokens[i + 1], every);
                            i++;
                        }
                        else if (tokens[i].Equals("start", StringComparison.OrdinalIgnoreCase))
                        {
                            start = ParseFloat(tokens[i + 1], start);
                            i++;
                        }
                    }

                    baseStack.Push(bases);
                    var repeated = new List<float>(bases.Count * Math.Max(1, count));

                    foreach (float basis in bases)
                    {
                        for (int i = 0; i < count; i++)
                        {
                            repeated.Add(basis + start + i * every);
                        }
                    }

                    bases = repeated;
                    break;
                }

                case "at":
                {
                    if (tokens.Length < 2)
                    {
                        Warn(lineNumber, "at needs a time");
                        break;
                    }

                    float at = ParseFloat(tokens[1], 0f);
                    var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    string? patternName = null;

                    for (int i = 2; i < tokens.Length; i++)
                    {
                        if (TryField(tokens[i], out string key, out string value))
                        {
                            fields[key] = value;
                        }
                        else if (patternName == null)
                        {
                            patternName = tokens[i];
                        }
                    }

                    Emit(chart, patterns, patternName, fields, Shift(bases, at));
                    break;
                }

                case "note":
                case "bullet":                {
                    var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    float offset = 0f;

                    for (int i = 1; i < tokens.Length; i++)
                    {
                        if (TryField(tokens[i], out string key, out string value))
                        {
                            if (key == "at" || key == "time")
                            {
                                offset = ParseFloat(value, 0f);
                            }
                            else
                            {
                                fields[key] = value;
                            }
                        }
                        else if (i == 1 && float.TryParse(tokens[i], NumberStyles.Float,
                                     CultureInfo.InvariantCulture, out float bare))
                        {
                            offset = bare;
                        }
                    }

                    Emit(chart, patterns, null, fields, Shift(bases, offset), single: true);
                    break;
                }

                case "section":
                {
                    // section <time> <name>   or   section=<time>|<name>
                    if (tokens.Length >= 2 && tokens[1].Contains('|'))
                    {
                        AddSection(chart, tokens[1]);
                    }
                    else if (tokens.Length >= 2)
                    {
                        float time = ParseFloat(tokens[1], 0f);
                        string name = tokens.Length > 2 ? string.Join(' ', tokens[2..]) : "section";
                        chart.Sections.Add((time, name));
                    }

                    break;
                }

                case "lyric":
                {
                    // lyric <time> <words>
                    if (tokens.Length >= 2 && tokens[1].Contains('|'))
                    {
                        AddLyric(chart, tokens[1]);
                    }
                    else if (tokens.Length >= 2)
                    {
                        float time = ParseFloat(tokens[1], 0f);
                        string words = tokens.Length > 2 ? string.Join(' ', tokens[2..]) : string.Empty;
                        chart.Lyrics.Add((time, words));
                    }

                    break;
                }

                case "background":
                case "bg":
                {
                    // background <time> [color=#rrggbb] [particles=on|off] [fade=1.5]
                    // Legacy particle fields (style/speed/size/count) are still accepted
                    // here, but the new `particles` command is the separate particle line.
                    if (tokens.Length < 3 || !float.TryParse(tokens[1], NumberStyles.Float,
                            CultureInfo.InvariantCulture, out float bgTime))
                    {
                        Warn(lineNumber, "background needs a time and at least one field");
                        break;
                    }

                    var cue = new BackgroundCue { Time = bgTime };
                    int fieldsSeen = 0;

                    for (int i = 2; i < tokens.Length; i++)
                    {
                        if (!TryField(tokens[i], out string bgKey, out string bgValue))
                        {
                            Warn(lineNumber, $"background: expected key=value, got '{tokens[i]}'");
                            continue;
                        }

                        switch (bgKey)
                        {
                            case "color":
                                cue.HasColor = true;
                                cue.Color = ParseColor(bgValue, Colors.Black);
                                fieldsSeen++;
                                break;
                            case "particles":
                                if (TryParseOnOff(bgValue, out bool enabled))
                                {
                                    cue.Particles = enabled;
                                    fieldsSeen++;
                                }
                                else
                                {
                                    Warn(lineNumber, $"background: particles must be on/off, got '{bgValue}'");
                                }
                                break;
                            case "fade":
                                cue.Fade = Math.Clamp(ParseFloat(bgValue, BackgroundTrack.DefaultFade), 0f, 30f);
                                fieldsSeen++;
                                break;
                            default:
                                if (ApplyParticleField(cue, bgKey, bgValue, lineNumber, "background"))
                                {
                                    fieldsSeen++;
                                }
                                break;
                        }
                    }

                    if (fieldsSeen > 0)
                    {
                        chart.BackgroundCues.Add(cue);
                    }

                    break;
                }

                case "particles":
                case "particle":
                {
                    // particles <time> [style=stars|snow] [count=130] [scale=1]
                    //           [speed=1] [fade=1.5]
                    if (tokens.Length < 3 || !float.TryParse(tokens[1], NumberStyles.Float,
                            CultureInfo.InvariantCulture, out float particleTime))
                    {
                        Warn(lineNumber, "particles needs a time and at least one field");
                        break;
                    }

                    var cue = new BackgroundCue { Time = particleTime, IsParticles = true };
                    int fieldsSeen = 0;

                    for (int i = 2; i < tokens.Length; i++)
                    {
                        if (!TryField(tokens[i], out string particleKey, out string particleValue))
                        {
                            Warn(lineNumber, $"particles: expected key=value, got '{tokens[i]}'");
                            continue;
                        }

                        if (particleKey == "fade")
                        {
                            cue.Fade = Math.Clamp(ParseFloat(particleValue, BackgroundTrack.DefaultFade), 0f, 30f);
                            fieldsSeen++;
                        }
                        else if (ApplyParticleField(cue, particleKey, particleValue, lineNumber, "particles"))
                        {
                            fieldsSeen++;
                        }
                    }

                    if (fieldsSeen > 0)
                    {
                        chart.BackgroundCues.Add(cue);
                    }

                    break;
                }

                default:
                    ParseHeader(line, chart, lineNumber);
                    break;
            }
        }

        // The chart player walks notes in order with a cursor, so a hand-written file
        // whose commands are grouped by section (not by time) has to be sorted here.
        // Blocks expand into notes; compile before sorting so the play order is right.
        ChartScript.Compile(chart);
        chart.Sort();
    }

    private static void Emit(Chart chart, Dictionary<string, ChartScript.Pattern> patterns, string? patternName,
        Dictionary<string, string> overrides, List<float> times, bool single = false)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (patternName != null && patterns.TryGetValue(patternName, out ChartScript.Pattern? pattern))
        {
            foreach ((string key, string value) in pattern.Fields)
            {
                fields[key] = value;
            }
        }

        foreach ((string key, string value) in overrides)
        {
            fields[key] = value;
        }

        ChartNote note = BuildNote(fields, out int streamCount, out float gap, single);

        if (single && !fields.ContainsKey("count"))
        {
            streamCount = 1;
        }

        foreach (float baseTime in times)
        {
            if (gap > 0.0001f && streamCount > 1)
            {
                for (int i = 0; i < streamCount; i++)
                {
                    ChartNote bullet = note.Clone();
                    bullet.Time = baseTime + i * gap;
                    bullet.Count = 1;
                    chart.Notes.Add(bullet);
                }

                continue;
            }

            ChartNote made = note.Clone();
            made.Time = baseTime;
            chart.Notes.Add(made);
        }
    }

    public static ChartNote BuildNote(Dictionary<string, string> fields, out int streamCount, out float gap,
        bool single = false)
    {
        var note = new ChartNote();
        streamCount = 1;
        gap = 0f;

        if (fields.TryGetValue("form", out string? form))
        {
            note.Kind = ChartNote.ParseKind(form);
        }
        else if (single)
        {
            // "bullet ..." is one bullet, not a default ring.
            note.Kind = NoteKind.Stream;
            note.Count = 1;
        }

        if (fields.TryGetValue("from", out string? from))
        {
            if (from.Equals("boss", StringComparison.OrdinalIgnoreCase))
            {
                note.FromBoss = true;
            }
            else if (from.Equals("player", StringComparison.OrdinalIgnoreCase))
            {
                note.FromPlayer = true;
            }
            else
            {
                string[] parts = from.Split(',');

                if (parts.Length == 2)
                {
                    note.X = ParseFloat(parts[0], note.X);
                    note.Y = ParseFloat(parts[1], note.Y);
                }
            }
        }

        if (fields.TryGetValue("boss_offset", out string? bossOffset))
        {
            string[] parts = bossOffset.Split(',');

            if (parts.Length == 2)
            {
                note.BossOffsetX = ParseFloat(parts[0], 0f);
                note.BossOffsetY = ParseFloat(parts[1], 0f);
            }
        }

        if (fields.TryGetValue("player_offset", out string? playerOffset))
        {
            string[] parts = playerOffset.Split(',');

            if (parts.Length == 2)
            {
                note.PlayerOffsetX = ParseFloat(parts[0], 0f);
                note.PlayerOffsetY = ParseFloat(parts[1], 0f);
            }
        }

        if (fields.TryGetValue("cull_margin", out string? cullMargin))
        {
            note.CullMargin = ParseFloat(cullMargin, 0f);
        }

        if (fields.TryGetValue("x", out string? x))
        {
            note.X = ParseFloat(x, note.X);
        }

        if (fields.TryGetValue("y", out string? y))
        {
            note.Y = ParseFloat(y, note.Y);
        }

        if (fields.TryGetValue("angle", out string? angle))
        {
            note.Angle = ParseAngle(angle);
        }

        if (fields.TryGetValue("aim", out string? aim))
        {
            note.AimPlayer = aim.Equals("player", StringComparison.OrdinalIgnoreCase) || aim == "1";
        }

        if (fields.TryGetValue("offset", out string? offset))
        {
            note.AimOffset = ParseAngle(offset);
        }

        if (fields.TryGetValue("count", out string? count))
        {
            note.Count = Math.Max(1, (int)Math.Round(ParseFloat(count, note.Count)));
            streamCount = note.Count;
        }

        if (fields.TryGetValue("speed", out string? speed))
        {
            note.Speed = ParseFloat(speed, note.Speed);
        }

        if (fields.TryGetValue("spread", out string? spread))
        {
            note.Spread = ParseAngle(spread);
        }

        if (fields.TryGetValue("gap", out string? gapText))
        {
            gap = Math.Max(0f, ParseFloat(gapText, 0f));
        }

        if (fields.TryGetValue("color", out string? color))
        {
            note.ColorValue = ParseColor(color, note.ColorValue);
        }

        if (fields.TryGetValue("sprite", out string? sprite))
        {
            note.Proto = sprite;
        }

        if (fields.TryGetValue("scale", out string? scaleText))
        {
            note.Scale = Math.Max(0.05f, ParseFloat(scaleText, note.Scale));
        }

        if (fields.TryGetValue("split_scale", out string? splitScaleText))
        {
            note.HasSplitScale = true;
            note.SplitScale = Math.Max(0.05f, ParseFloat(splitScaleText, note.SplitScale));
        }

        if (fields.TryGetValue("split_sprite", out string? splitSprite))
        {
            note.SplitSprite = splitSprite.Trim().ToLowerInvariant();
        }

        if (fields.TryGetValue("split_color", out string? splitColor))
        {
            note.HasSplitColor = true;
            note.SplitColorValue = ParseColor(splitColor, note.ColorValue);
        }

        if (fields.TryGetValue("curve", out string? curve))
        {
            note.Curve = ParseFloat(curve, note.Curve);
        }

        if (fields.TryGetValue("turn", out string? turn))
        {
            note.Turn = ParseFloat(turn, note.Turn);
        }

        if (fields.TryGetValue("life", out string? life))
        {
            note.Life = ParseFloat(life, note.Life);
        }
        else if (note.Kind == NoteKind.Splitter)
        {
            // Historical splitter default: burst after 45 frames. Explicit
            // life= now delays the burst without changing old charts.
            note.Life = 45f;
        }

        if (fields.TryGetValue("bounce", out string? bounceText))
        {
            note.Bounce = bounceText.Trim().ToLowerInvariant() switch
            {
                "left" or "left_only" or "left_wall" or "left_only_wall" or "l" => "left",
                "right" or "right_only" or "right_wall" or "right_only_wall" or "r" => "right",
                "sides" or "side" or "horizontal" or "left_right" or "left-right" or "left/right" or "lr" => "sides",
                "no_bottom" or "nobottom" => "no_bottom",
                _ => "all",
            };
        }

        string? bounceLimitText = fields.TryGetValue("bounces", out string? bouncesField)
            ? bouncesField
            : fields.TryGetValue("bounce_count", out string? bounceCountField) ? bounceCountField : null;

        if (bounceLimitText != null)
        {
            float parsed = ParseFloat(bounceLimitText, -1f);
            note.Bounces = parsed < 0f ? -1 : (int)Math.Round(parsed);
        }

        if (fields.TryGetValue("growth", out string? growth))
        {
            note.Growth = ParseFloat(growth, note.Growth);
        }

        if (fields.TryGetValue("max_scale", out string? maxScale))
        {
            note.MaxScale = Math.Max(1.0f, ParseFloat(maxScale, note.MaxScale));
        }

        if (fields.TryGetValue("width", out string? width))
        {
            note.Width = ParseFloat(width, note.Width);
        }

        if (fields.TryGetValue("warn", out string? warn))
        {
            note.Warn = ParseFloat(warn, note.Warn);
        }

        note.Time = 0f;
        return note;
    }

    private static List<float> Shift(List<float> bases, float amount)
    {
        var shifted = new List<float>(bases.Count);

        foreach (float basis in bases)
        {
            shifted.Add(basis + amount);
        }

        return shifted;
    }

    private static void AddSection(Chart chart, string value)
    {
        string[] parts = value.Split('|');

        if (float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float time))
        {
            chart.Sections.Add((time, parts.Length > 1 ? parts[1] : "section"));
        }
    }

    private static void AddLyric(Chart chart, string value)
    {
        string[] parts = value.Split('|');

        if (float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float time))
        {
            chart.Lyrics.Add((time, parts.Length > 1 ? parts[1] : string.Empty));
        }
    }

    private static void ParseHeader(string line, Chart chart, int lineNumber)
    {
        int space = line.IndexOf(' ');
        int eq = line.IndexOf('=');
        string key;
        string value;

        if (eq > 0)
        {
            key = line[..eq].Trim();
            value = line[(eq + 1)..].Trim();
        }
        else if (space > 0)
        {
            key = line[..space].Trim();
            value = line[(space + 1)..].Trim();
        }
        else
        {
            Warn(lineNumber, $"ignored '{line}'");
            return;
        }

        switch (key.ToLowerInvariant())
        {
            case "chart": break;
            case "title":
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
        }
    }

    /// <summary>
    /// Splits a header line on whitespace, keeping quoted values together and removing
    /// the quotes (so <c>desc="slow rain"</c> becomes one <c>desc=slow rain</c> token).
    /// </summary>
    private static List<string> SplitQuoted(string text)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        bool hasToken = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (quoted)
            {
                if (c == '\\' && i + 1 < text.Length)
                {
                    current.Append(text[++i]);
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
                hasToken = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
            }
            else
            {
                current.Append(c);
                hasToken = true;
            }
        }

        if (hasToken)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    private static bool TryField(string token, out string key, out string value)
    {
        int eq = token.IndexOf('=');

        if (eq <= 0)
        {
            key = string.Empty;
            value = string.Empty;
            return false;
        }

        key = token[..eq].ToLowerInvariant();
        value = token[(eq + 1)..];
        return true;
    }

    private static float ParseFloat(string text, float fallback) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : fallback;

    private static float ParseAngle(string text)
    {
        string trimmed = text.Trim();

        if (trimmed.EndsWith("deg", StringComparison.OrdinalIgnoreCase))
        {
            return ParseFloat(trimmed[..^3], 0f) * MathF.PI / 180f;
        }

        if (trimmed.EndsWith("rad", StringComparison.OrdinalIgnoreCase))
        {
            return ParseFloat(trimmed[..^3], 0f);
        }

        return ParseFloat(trimmed, 0f);
    }

    private static bool TryParseOnOff(string text, out bool value)
    {
        if (text.Equals("on", StringComparison.OrdinalIgnoreCase)
            || text.Equals("true", StringComparison.OrdinalIgnoreCase)
            || text == "1"
            || text.Equals("yes", StringComparison.OrdinalIgnoreCase))
        {
            value = true;
            return true;
        }

        if (text.Equals("off", StringComparison.OrdinalIgnoreCase)
            || text.Equals("false", StringComparison.OrdinalIgnoreCase)
            || text == "0"
            || text.Equals("no", StringComparison.OrdinalIgnoreCase))
        {
            value = false;
            return true;
        }

        value = false;
        return false;
    }

    /// <summary>
    /// Parses one particle-shape field (<c>style</c>, <c>count</c>/<c>number</c>,
    /// <c>scale</c>/<c>size</c>, <c>speed</c>) used by both <c>particles</c> and
    /// legacy particle fields on a <c>background</c> line.
    /// </summary>
    private static bool ApplyParticleField(BackgroundCue cue, string key, string value, int lineNumber,
        string command)
    {
        switch (key)
        {
            case "style":
            case "particle_style":
                if (value.Equals("stars", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("star", StringComparison.OrdinalIgnoreCase))
                {
                    cue.Style = "stars";
                    return true;
                }

                if (value.Equals("snow", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("snowflake", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("snowflakes", StringComparison.OrdinalIgnoreCase))
                {
                    cue.Style = "snow";
                    return true;
                }

                Warn(lineNumber, $"{command}: style must be stars/snow, got '{value}'");
                return false;

            case "count":
            case "number":
            case "amount":
                cue.Count = Math.Clamp((int)Math.Round(ParseFloat(value, BackgroundLook.DefaultParticleCount)),
                    0, 512);
                return true;

            case "scale":
            case "size":
                cue.Scale = Math.Clamp(ParseFloat(value, 1f), 0.1f, 6f);
                return true;

            case "speed":
                cue.Speed = Math.Clamp(ParseFloat(value, 1f), 0f, 6f);
                return true;

            case "color":
            case "colour":
            case "particle_color":
                cue.HasParticleColor = true;
                cue.ParticleColor = ParseColor(value, new Color(0.9f, 0.95f, 1f, 1f));
                return true;

            default:
                Warn(lineNumber, $"{command}: unknown field '{key}'");
                return false;
        }
    }

    private static Color ParseColor(string text, Color fallback)
    {
        try
        {
            return new Color(text);
        }
        catch (Exception)
        {
            return fallback;
        }
    }

    private static void Warn(int line, string message) =>
        GD.PrintErr($"Chart: line {line}: {message}");

    // ---------------------------------------------------------------------
    // Writing
    // ---------------------------------------------------------------------

    /// <summary>
    /// Returns a chart's raw text with its <c>author_score</c> header set, preserving
    /// all other text and formatting (used when accepting a validation score).
    /// </summary>
    public static string SetAuthorScore(string text, int score)
    {
        string newline = text.Contains("\r\n") ? "\r\n" : "\n";
        string[] rawLines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var lines = new List<string>();
        string value = "author_score " + Math.Max(0, score).ToString(CultureInfo.InvariantCulture);
        bool written = false;
        int lastHeader = -1;

        foreach (string raw in rawLines)
        {
            string trimmed = raw.Trim();
            string key = HeaderKey(trimmed);

            if (key == "author_score")
            {
                if (!written)
                {
                    lines.Add(value);
                    written = true;
                }

                continue;
            }

            lines.Add(raw);

            if (key is "title" or "name" or "chart" or "song" or "bpm" or "offset"
                or "beats" or "generator" or "volume" or "boss_hp" or "boss_sprite"
                or "boss_sprite_fps" or "boss_sprite_scale")
            {
                lastHeader = lines.Count - 1;
            }
        }

        if (!written)
        {
            lines.Insert(lastHeader + 1, value);
        }

        return string.Join(newline, lines);
    }

    private static string HeaderKey(string trimmed)
    {
        if (trimmed.Length == 0 || trimmed[0] == '#' || trimmed.Contains('|'))
        {
            return string.Empty;
        }

        int space = trimmed.IndexOf(' ');
        int eq = trimmed.IndexOf('=');
        int end;

        if (space < 0)
        {
            end = eq;
        }
        else if (eq < 0)
        {
            end = space;
        }
        else
        {
            end = Math.Min(space, eq);
        }

        return end > 0 ? trimmed[..end].Trim().ToLowerInvariant() : string.Empty;
    }

    public static string Write(Chart chart)
    {
        var sb = new StringBuilder(chart.Notes.Count * 110 + 512);

        sb.Append("# Sound of Bullets chart v2\n");
        sb.Append("# Readable and hand-editable: run `dotnet build` then play, or open it in\n");
        sb.Append("# the in-game editor (pause menu > Edit chart) and press Save to rewrite it.\n");
        sb.Append("#\n");
        sb.Append("# Commands:  at <time> <pattern> [fields]   |  note/bullet [at=<time>] [fields]\n");
        sb.Append("#            group <time> ... end          |  repeat <n> every <s> [start <t>] ... end\n");
        sb.Append("#            pattern <name> ... end        |  section <time> <name> | lyric <time> <text>\n");
        sb.Append("#            volume <linear gain>          (1 = unchanged; adjust track loudness)\n");
        sb.Append("#            boss_hp <health>               (boss health bar, default 1000000)\n");
        sb.Append("#            boss_sprite <name|paths>       (cirno|hina|kurumi|scuttle, one image, or frame1.png,frame2.png)\n");
        sb.Append("#            boss_sprite_fps <fps>          (0 = static first frame; default 5.5)\n");
        sb.Append("#            boss_sprite_scale <factor>     (0 = automatic; custom images default 1.0)\n");
        sb.Append("#            background <time> [color=#rrggbb] [particles=on|off] [fade=1.5]\n");
        sb.Append("#            particles <time> [style=stars|snow] [count=130] [scale=1]\n");
        sb.Append("#                             [speed=1] [color=#rrggbb] [fade=1.5]\n");
        sb.Append("#            author_score <score>           (validation score with hit penalties removed)\n");
        sb.Append("# Fields:    form=ring|fan|stream|homing|spiral|waver|bouncer|grower\n");
        sb.Append("#            from=x,y  aim=player  count=N  speed=px  angle=deg  spread=deg\n");
        sb.Append("#            gap=seconds  sprite=name  color=#rrggbb  curve=  turn=  life=\n");
        sb.Append("#\n");
        sb.Append("title ").Append(chart.Name).Append('\n');
        sb.Append("song ").Append(chart.SongPath).Append('\n');
        sb.Append("bpm ").Append(F(chart.Bpm)).Append('\n');
        sb.Append("offset ").Append(F(chart.Offset)).Append('\n');
        sb.Append("beats ").Append(chart.BeatsPerBar.ToString(CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("volume ").Append(F(chart.Volume)).Append('\n');
        sb.Append("boss_hp ").Append(chart.BossHp.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');

        if (!string.IsNullOrWhiteSpace(chart.BossSprite))
        {
            sb.Append("boss_sprite ").Append(chart.BossSprite.Trim()).Append('\n');

            if (Math.Abs(chart.BossSpriteFps - Chart.DefaultBossSpriteFps) > 0.0001f)
            {
                sb.Append("boss_sprite_fps ").Append(F(chart.BossSpriteFps)).Append('\n');
            }

            if (chart.BossSpriteScale > 0.0001f)
            {
                sb.Append("boss_sprite_scale ").Append(F(chart.BossSpriteScale)).Append('\n');
            }
        }

        if (chart.AuthorScore > 0)
        {
            sb.Append("author_score ").Append(chart.AuthorScore.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        sb.Append("generator ").Append(chart.Generator).Append('\n');

        foreach ((float time, string mood) in chart.Sections)
        {
            sb.Append('\n').Append("section ").Append(F(time)).Append(' ').Append(mood).Append('\n');
        }

        foreach ((float time, string text) in chart.Lyrics)
        {
            sb.Append("lyric ").Append(F(time)).Append(' ').Append(text.Replace('\n', ' ')).Append('\n');
        }

        if (chart.BackgroundCues.Count > 0)
        {
            var orderedBackground = new List<BackgroundCue>(chart.BackgroundCues);
            orderedBackground.Sort((a, b) => a.Time.CompareTo(b.Time));

            foreach (BackgroundCue cue in orderedBackground)
            {
                sb.Append(cue.IsParticles ? "particles " : "background ").Append(F(cue.Time));

                if (!cue.IsParticles)
                {
                    if (cue.HasColor)
                    {
                        sb.Append(" color=").Append(cue.Color.ToHtml(false));
                    }

                    if (cue.Particles.HasValue)
                    {
                        sb.Append(" particles=").Append(cue.Particles.Value ? "on" : "off");
                    }
                }

                // Legacy background cues may still carry particle fields; keep them
                // instead of losing data when a chart is rewritten.
                if (cue.Style.Length > 0)
                {
                    sb.Append(" style=").Append(cue.Style);
                }

                if (cue.HasParticleColor)
                {
                    sb.Append(" color=").Append(cue.ParticleColor.ToHtml(false));
                }

                if (cue.Count.HasValue)
                {
                    sb.Append(" count=").Append(cue.Count.Value.ToString(CultureInfo.InvariantCulture));
                }

                if (cue.Scale.HasValue)
                {
                    sb.Append(" scale=").Append(F(cue.Scale.Value));
                }

                if (cue.Speed.HasValue)
                {
                    sb.Append(" speed=").Append(F(cue.Speed.Value));
                }

                if (Math.Abs(cue.Fade - BackgroundTrack.DefaultFade) > 0.0001f)
                {
                    sb.Append(" fade=").Append(F(cue.Fade));
                }

                sb.Append('\n');
            }
        }

        if (chart.Drums.Count > 0)
        {
            sb.Append("drums");

            foreach ((float time, string kind) in chart.Drums)
            {
                sb.Append(' ').Append(F(time)).Append(':').Append(kind);
            }

            sb.Append('\n');
        }

        // Boss-movement cues by time; cues owned by script blocks are regenerated.
        var orderedBoss = new List<BossCue>();

        foreach (BossCue cue in chart.BossCues)
        {
            if (cue.Block.Length == 0)
            {
                orderedBoss.Add(cue);
            }
        }

        orderedBoss.Sort((a, b) => a.Time.CompareTo(b.Time));

        foreach (BossCue cue in orderedBoss)
        {
            sb.Append("boss ").Append(F(cue.Time)).Append(' ');

            switch (cue.Kind)
            {
                case BossCueKind.Patrol:
                    sb.Append("patrol");

                    if (Math.Abs(cue.X - BossTrack.DefaultCenterX) > 0.0001f)
                    {
                        sb.Append(" x=").Append(F(cue.X));
                    }

                    if (Math.Abs(cue.Y - BossTrack.DefaultCenterY) > 0.0001f)
                    {
                        sb.Append(" y=").Append(F(cue.Y));
                    }

                    if (Math.Abs(cue.PatrolAmpX - BossTrack.DefaultAmpX) > 0.0001f)
                    {
                        sb.Append(" amp_x=").Append(F(cue.PatrolAmpX));
                    }

                    if (Math.Abs(cue.PatrolAmpY - BossTrack.DefaultAmpY) > 0.0001f)
                    {
                        sb.Append(" amp_y=").Append(F(cue.PatrolAmpY));
                    }

                    if (Math.Abs(cue.PatrolFreqX - BossTrack.DefaultFreqX) > 0.0001f)
                    {
                        sb.Append(" freq_x=").Append(F(cue.PatrolFreqX));
                    }

                    if (Math.Abs(cue.PatrolFreqY - BossTrack.DefaultFreqY) > 0.0001f)
                    {
                        sb.Append(" freq_y=").Append(F(cue.PatrolFreqY));
                    }

                    if (Math.Abs(cue.Speed - BossTrack.DefaultSpeed) > 0.0001f)
                    {
                        sb.Append(" speed=").Append(F(cue.Speed));
                    }

                    break;
                case BossCueKind.Stay:
                    sb.Append("stay");
                    break;
                default:
                    sb.Append("move ").Append(F(cue.X)).Append(',').Append(F(cue.Y))
                      .Append(" speed=").Append(F(cue.Speed));
                    break;
            }

            sb.Append('\n');
        }

        sb.Append('\n');

        foreach (ChartScript.Pattern pattern in chart.Patterns)
        {
            sb.Append("pattern ").Append(pattern.Name);

            if (pattern.IsScript)
            {
                // Pattern-level defaults live on the pattern header line.
                foreach ((string key, string value) in pattern.Fields)
                {
                    sb.Append(' ').Append(key).Append('=').Append(value);
                }
            }

            sb.Append('\n');

            if (pattern.IsScript)
            {
                foreach (string line in pattern.Lines)
                {
                    sb.Append("    ").Append(line).Append('\n');
                }
            }
            else
            {
                foreach ((string key, string value) in pattern.Fields)
                {
                    sb.Append("    ").Append(key).Append('=').Append(value).Append('\n');
                }
            }

            sb.Append("end\n\n");
        }

        // Write blocks by start time (then end, lane) so the file reads like a
        // timeline, no matter in which order they were added or dragged.
        var orderedBlocks = new List<ChartBlock>(chart.Blocks);
        orderedBlocks.Sort((a, b) =>
        {
            int byStart = a.Start.CompareTo(b.Start);

            if (byStart != 0)
            {
                return byStart;
            }

            int byEnd = a.End.CompareTo(b.End);
            return byEnd != 0 ? byEnd : a.Lane.CompareTo(b.Lane);
        });

        foreach (ChartBlock block in orderedBlocks)
        {
            sb.Append("block ").Append(F(block.Start)).Append(' ').Append(F(block.End))
              .Append(' ').Append(block.Pattern).Append(" lane=")
              .Append(block.Lane.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        sb.Append('\n');

        // Same for hand-placed notes: stable sort by time, so equal timestamps keep
        // their relative order.
        ChartNote[] notesByTime = chart.Notes.ToArray();
        var noteOrder = new int[notesByTime.Length];

        for (int i = 0; i < noteOrder.Length; i++)
        {
            noteOrder[i] = i;
        }

        Array.Sort(noteOrder, (a, b) =>
        {
            int byTime = notesByTime[a].Time.CompareTo(notesByTime[b].Time);
            return byTime != 0 ? byTime : a.CompareTo(b);
        });

        foreach (int noteIndex in noteOrder)
        {
            ChartNote note = notesByTime[noteIndex];

            if (note.Block.Length > 0)
            {
                // Owned by a block: the script reproduces it.
                continue;
            }

            sb.Append("note at=").Append(F(note.Time))
              .Append(" form=").Append(note.KindName)
              .Append(" from=").Append(note.FromBoss
                  ? "boss"
                  : note.FromPlayer
                      ? "player"
                      : F(note.X) + "," + F(note.Y))
              .Append(" count=").Append(note.Count.ToString(CultureInfo.InvariantCulture))
              .Append(" speed=").Append(F(note.Speed))
              .Append(" angle=").Append(Deg(note.Angle))
              .Append(" spread=").Append(Deg(note.Spread));

            if (note.FromBoss && (Math.Abs(note.BossOffsetX) > 0.00001f || Math.Abs(note.BossOffsetY) > 0.00001f))
            {
                sb.Append(" boss_offset=").Append(F(note.BossOffsetX)).Append(',').Append(F(note.BossOffsetY));
            }

            if (note.FromPlayer && (Math.Abs(note.PlayerOffsetX) > 0.00001f || Math.Abs(note.PlayerOffsetY) > 0.00001f))
            {
                sb.Append(" player_offset=").Append(F(note.PlayerOffsetX)).Append(',').Append(F(note.PlayerOffsetY));
            }

            if (note.CullMargin > 0.00001f)
            {
                sb.Append(" cull_margin=").Append(F(note.CullMargin));
            }

            if (note.AimPlayer)
            {
                sb.Append(" aim=player");
            }

            if (Math.Abs(note.AimOffset) > 0.00001f)
            {
                sb.Append(" offset=").Append(Deg(note.AimOffset));
            }

            sb.Append(" color=").Append(note.ColorValue.ToHtml(false));
            sb.Append(" sprite=").Append(note.Proto);

            if (Math.Abs(note.Curve) > 0.00001f)
            {
                sb.Append(" curve=").Append(F(note.Curve));
            }

            if (note.Kind == NoteKind.Homing)
            {
                sb.Append(" turn=").Append(F(note.Turn)).Append(" life=").Append(F(note.Life));
            }

            if (note.Kind is NoteKind.Bouncer or NoteKind.Splitter)
            {
                sb.Append(" life=").Append(F(note.Life));
            }

            if (note.Kind == NoteKind.Bouncer && note.Bounce != "all")
            {
                sb.Append(" bounce=").Append(note.Bounce);
            }

            if (note.Kind == NoteKind.Bouncer && note.Bounces >= 0)
            {
                sb.Append(" bounces=").Append(note.Bounces.ToString(CultureInfo.InvariantCulture));
            }

            if (note.Kind == NoteKind.Grower && note.Growth >= 0f)
            {
                sb.Append(" growth=").Append(F(note.Growth));
            }

            if (note.Kind == NoteKind.Grower && Math.Abs(note.MaxScale - 2.6f) > 0.00001f)
            {
                sb.Append(" max_scale=").Append(F(note.MaxScale));
            }

            if (Math.Abs(note.Scale - 1f) > 0.00001f)
            {
                sb.Append(" scale=").Append(F(note.Scale));
            }

            if (note.Kind == NoteKind.Splitter)
            {
                if (note.HasSplitScale)
                {
                    sb.Append(" split_scale=").Append(F(note.SplitScale));
                }

                if (note.SplitSprite.Length > 0)
                {
                    sb.Append(" split_sprite=").Append(note.SplitSprite);
                }

                if (note.HasSplitColor)
                {
                    sb.Append(" split_color=").Append(note.SplitColorValue.ToHtml(false));
                }
            }

            if (note.Kind is NoteKind.Laser or NoteKind.Sweep or NoteKind.Curve)
            {
                sb.Append(" width=").Append(F(note.Width)).Append(" warn=").Append(F(note.Warn));
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    private static string F(float value) =>
        value.ToString("0.####", CultureInfo.InvariantCulture);

    private static string Deg(float radians) =>
        (radians * 180f / MathF.PI).ToString("0.##", CultureInfo.InvariantCulture) + "deg";
}
