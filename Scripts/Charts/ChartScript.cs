using System;
using System.Collections.Generic;
using System.Globalization;

namespace SoundOfBullets.Charts;

/// <summary>
/// Scripted chart patterns: a block has a start, an end and a pattern whose lines are
/// small programs. The block runs for its duration and every <c>shoot</c> becomes a
/// chart note.
///
/// <code>
/// pattern spiral_rise
///   var angle = 0
///   repeat step=0.09 for=len
///     shoot form=stream from=boss aim=player count=1 speed=2.4 angle=angle sprite=rice
///     set angle = angle + 0.30
///   end
/// end
///
/// pattern drums
///   repeat drums=K,S for=len
///     shoot form=fan from=boss aim=player count=3 spread=16deg speed=2.6 sprite=rice
///   end
/// end
///
/// block 79.0 85.0 spiral_rise lane=0
/// </code>
///
/// <para>Statements: <c>var x = e</c>, <c>set x = e</c>, <c>shoot field=... ...</c>,
/// <c>wait e</c>, <c>repeat step=e for=e ... end</c> or <c>repeat drums=K,S for=e ...
/// end</c> (one pass per detected drum in the block, kinds optional). Expressions
/// accept numbers, variables, <c>+ - * /</c>, parentheses, <c>sin cos abs min max
/// rand</c>; loops expose <c>t</c> (seconds into the loop or drum) and <c>i</c>;
/// every block also has <c>len</c>, <c>start</c> and <c>end</c>.</para>
/// </summary>
public static partial class ChartScript
{
    private abstract class Node
    {
    }

    private sealed class SetNode : Node
    {
        public string Name = string.Empty;
        public string Expr = "0";
    }

    private sealed class ShootNode : Node
    {
        public Dictionary<string, string> Fields = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class WaitNode : Node
    {
        public string Expr = "0";
    }

    private sealed class RepeatNode : Node
    {
        public string Step = "0.1";
        public string Duration = "1";
        public string Drums = string.Empty;
        public readonly List<Node> Body = new();
    }

    public sealed class Pattern
    {
        public required string Name;
        public readonly List<string> Lines = new();
        public readonly Dictionary<string, string> Fields = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>True when this pattern is scripted (in the old or the new language).</summary>
        public bool IsScript
        {
            get
            {
                if (IsModernPattern(this))
                {
                    return true;
                }

                foreach (string line in Lines)
                {
                    string trimmed = line.TrimStart();

                    if (trimmed.StartsWith("var ", StringComparison.OrdinalIgnoreCase)
                        || trimmed.StartsWith("set ", StringComparison.OrdinalIgnoreCase)
                        || trimmed.StartsWith("shoot", StringComparison.OrdinalIgnoreCase)
                        || trimmed.StartsWith("wait", StringComparison.OrdinalIgnoreCase)
                        || trimmed.StartsWith("repeat", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>True when the pattern uses the C#-like script language.</summary>
        public bool IsModern => IsModernPattern(this);
    }

    // ---------------------------------------------------------------------
    // Compilation
    // ---------------------------------------------------------------------

    /// <summary>Rebuilds every block's notes. Notes owned by a block are replaced.</summary>
    public static void Compile(Chart chart)
    {
        chart.Notes.RemoveAll(note => note.Block.Length > 0);
        chart.BossCues.RemoveAll(cue => cue.Block.Length > 0);
        chart.Releases.RemoveAll(release => release.Block.Length > 0);

        foreach (ChartBlock block in chart.Blocks)
        {
            CompileBlock(chart, block);
        }
    }

    public static void CompileBlock(Chart chart, ChartBlock block)
    {
        chart.Notes.RemoveAll(note => note.Block == block.Id);
        chart.BossCues.RemoveAll(cue => cue.Block == block.Id);
        chart.Releases.RemoveAll(release => release.Block == block.Id);

        Pattern? pattern = Find(chart, block.Pattern);

        if (pattern == null)
        {
            return;
        }

        if (!pattern.IsScript)
        {
            // A plain field pattern: one shape at the block start.
            var fields = new Dictionary<string, string>(pattern.Fields, StringComparer.OrdinalIgnoreCase);
            ChartNote note = ChartText.BuildNote(fields, out int count, out float gap);
            note.Time = block.Start;
            note.Block = block.Id;
            Add(chart, note, count, gap, block.Start);
            return;
        }

        if (IsModernPattern(pattern))
        {
            CompileModern(chart, block, pattern);
            return;
        }

        List<Node> body = ParseLines(pattern.Lines);
        var vars = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            // A block's script can use its own length and edges.
            ["len"] = block.End - block.Start,
            ["start"] = block.Start,
            ["end"] = block.End,
        };

        // Deterministic per block, so recompiles give identical rain.
        int seed = 17;

        foreach (char c in block.Pattern)
        {
            seed = unchecked(seed * 31 + c);
        }

        seed ^= (int)(block.Start * 100f);

        var state = new RunState
        {
            Chart = chart,
            Block = block,
            Vars = vars,
            Rng = new Random(seed),
        };

        Execute(state, body, block.Start);
    }

    private static Pattern? Find(Chart chart, string name)
    {
        foreach (Pattern pattern in chart.Patterns)
        {
            if (string.Equals(pattern.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return pattern;
            }
        }

        return null;
    }

    private sealed class RunState
    {
        public required Chart Chart;
        public required ChartBlock Block;
        public required Dictionary<string, double> Vars;
        public required Random Rng;
    }

    private static double Execute(RunState state, List<Node> body, double time)
    {
        foreach (Node node in body)
        {
            switch (node)
            {
                case SetNode set:
                    state.Vars[set.Name] = Eval(set.Expr, state.Vars, state.Rng);
                    break;

                case WaitNode wait:
                    time += Math.Max(0.0, Eval(wait.Expr, state.Vars, state.Rng));
                    break;

                case ShootNode shoot:
                {
                    var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                    foreach ((string key, string value) in shoot.Fields)
                    {
                        fields[key] = Numeric(value, state.Vars, state.Rng);
                    }

                    ChartNote note = ChartText.BuildNote(fields, out int count, out float gap);
                    note.Time = (float)time;
                    note.Block = state.Block.Id;
                    Add(state.Chart, note, count, gap, (float)time);
                    break;
                }

                case RepeatNode repeat:
                {
                    if (repeat.Drums.Length > 0)
                    {
                        // One pass per detected drum inside the block.
                        int index = 0;

                        foreach ((float drumTime, string kind) in state.Chart.Drums)
                        {
                            if (drumTime < state.Block.Start - 0.0001f)
                            {
                                continue;
                            }

                            if (drumTime > state.Block.End + 0.0001f)
                            {
                                break;
                            }

                            if (repeat.Drums.IndexOf(kind, StringComparison.OrdinalIgnoreCase) < 0)
                            {
                                continue;
                            }

                            state.Vars["t"] = drumTime - state.Block.Start;
                            state.Vars["i"] = index++;
                            Execute(state, repeat.Body, drumTime);
                        }

                        break;
                    }

                    double step = Eval(repeat.Step, state.Vars, state.Rng);

                    if (step <= 0.001)
                    {
                        step = 0.1;
                    }

                    double duration = Math.Max(0.0, Eval(repeat.Duration, state.Vars, state.Rng));
                    int iterations = (int)Math.Floor(duration / step);

                    for (int i = 0; i <= iterations; i++)
                    {
                        state.Vars["t"] = i * step;
                        state.Vars["i"] = i;
                        Execute(state, repeat.Body, time + i * step);
                    }

                    time += duration;
                    break;
                }
            }
        }

        return time;
    }

    private static void Add(Chart chart, ChartNote note, int count, float gap, float time)
    {
        if (gap > 0.0001f && count > 1)
        {
            for (int i = 0; i < count; i++)
            {
                ChartNote bullet = note.Clone();
                bullet.Time = time + i * gap;
                bullet.Count = 1;

                if (note.MotionVariants != null && i < note.MotionVariants.Count)
                {
                    bullet.Motion = note.MotionVariants[i];
                }

                if (note.SpeedVariants != null && i < note.SpeedVariants.Count)
                {
                    bullet.Speed = note.SpeedVariants[i];
                }

                bullet.MotionVariants = null;
                bullet.SpeedVariants = null;
                chart.Notes.Add(bullet);
            }

            return;
        }

        chart.Notes.Add(note);
    }

    // ---------------------------------------------------------------------
    // Parsing
    // ---------------------------------------------------------------------

    private static List<Node> ParseLines(List<string> lines)
    {
        int index = 0;
        return ParseBlock(lines, ref index);
    }

    private static List<Node> ParseBlock(List<string> lines, ref int index)
    {
        var body = new List<Node>();

        while (index < lines.Count)
        {
            string line = lines[index].Trim();
            index++;

            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            if (line.Equals("end", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (line.StartsWith("var ", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("set ", StringComparison.OrdinalIgnoreCase))
            {
                int space = line.IndexOf(' ');
                int eq = line.IndexOf('=');

                if (eq > space)
                {
                    body.Add(new SetNode
                    {
                        Name = line[(space + 1)..eq].Trim(),
                        Expr = line[(eq + 1)..].Trim(),
                    });
                }

                continue;
            }

            if (line.StartsWith("wait", StringComparison.OrdinalIgnoreCase))
            {
                body.Add(new WaitNode { Expr = line.Length > 4 ? line[4..].Trim() : "0" });
                continue;
            }

            if (line.StartsWith("repeat", StringComparison.OrdinalIgnoreCase))
            {
                var node = new RepeatNode();

                foreach (string token in line[6..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = token.IndexOf('=');

                    if (eq <= 0)
                    {
                        continue;
                    }

                    string key = token[..eq].ToLowerInvariant();
                    string value = token[(eq + 1)..];

                    if (key == "step")
                    {
                        node.Step = value;
                    }
                    else if (key == "for")
                    {
                        node.Duration = value;
                    }
                    else if (key == "drums")
                    {
                        node.Drums = value.ToUpperInvariant();
                    }
                }

                node.Body.AddRange(ParseBlock(lines, ref index));
                body.Add(node);
                continue;
            }

            if (line.StartsWith("shoot", StringComparison.OrdinalIgnoreCase))
            {
                var node = new ShootNode();

                foreach (string token in line[5..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = token.IndexOf('=');

                    if (eq > 0)
                    {
                        node.Fields[token[..eq].ToLowerInvariant()] = token[(eq + 1)..];
                    }
                }

                body.Add(node);
            }
        }

        return body;
    }

    // ---------------------------------------------------------------------
    // Expressions
    // ---------------------------------------------------------------------

    /// <summary>
    /// Only real expressions are evaluated; words like "player", "boss" or "rice"
    /// must pass through untouched instead of becoming 0 as an unknown variable.
    /// </summary>
    private static bool LooksNumeric(string value, Dictionary<string, double> vars)
    {
        string v = value.Trim();

        if (v.Length == 0)
        {
            return false;
        }

        if (vars.ContainsKey(v)
            || v.Equals("pi", StringComparison.OrdinalIgnoreCase)
            || v.Equals("t", StringComparison.OrdinalIgnoreCase)
            || v.Equals("i", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (v[0] is '-' or '+' or '(')
        {
            return true;
        }

        foreach (char c in v)
        {
            if (char.IsDigit(c) || c is '.' or '*' or '/' or '+' or '(' or ')')
            {
                return true;
            }
        }

        return false;
    }

    private static string Numeric(string value, Dictionary<string, double> vars, Random rng) =>
        LooksNumeric(value, vars) && TryEval(value, vars, rng, out double number)
            ? number.ToString("0.######", CultureInfo.InvariantCulture)
            : value;

    private static double Eval(string text, Dictionary<string, double> vars, Random rng) =>
        TryEval(text, vars, rng, out double value) ? value : 0.0;

    private static bool TryEval(string text, Dictionary<string, double> vars, Random rng, out double value)
    {
        try
        {
            int index = 0;
            value = ParseSum(text, ref index, vars, rng);

            while (index < text.Length && char.IsWhiteSpace(text[index]))
            {
                index++;
            }

            return index >= text.Length;
        }
        catch (Exception)
        {
            value = 0.0;
            return false;
        }
    }

    private static double ParseSum(string text, ref int index, Dictionary<string, double> vars, Random rng)
    {
        double value = ParseProduct(text, ref index, vars, rng);

        while (true)
        {
            Skip(text, ref index);

            if (index >= text.Length)
            {
                return value;
            }

            char op = text[index];

            if (op == '+')
            {
                index++;
                value += ParseProduct(text, ref index, vars, rng);
            }
            else if (op == '-')
            {
                index++;
                value -= ParseProduct(text, ref index, vars, rng);
            }
            else
            {
                return value;
            }
        }
    }

    private static double ParseProduct(string text, ref int index, Dictionary<string, double> vars, Random rng)
    {
        double value = ParseUnary(text, ref index, vars, rng);

        while (true)
        {
            Skip(text, ref index);

            if (index >= text.Length)
            {
                return value;
            }

            char op = text[index];

            if (op == '*')
            {
                index++;
                value *= ParseUnary(text, ref index, vars, rng);
            }
            else if (op == '/')
            {
                index++;
                double divisor = ParseUnary(text, ref index, vars, rng);
                value = Math.Abs(divisor) < 1e-9 ? 0.0 : value / divisor;
            }
            else
            {
                return value;
            }
        }
    }

    private static double ParseUnary(string text, ref int index, Dictionary<string, double> vars, Random rng)
    {
        Skip(text, ref index);

        if (index < text.Length && text[index] == '-')
        {
            index++;
            return -ParseUnary(text, ref index, vars, rng);
        }

        if (index < text.Length && text[index] == '+')
        {
            index++;
        }

        return ParseAtom(text, ref index, vars, rng);
    }

    private static double ParseAtom(string text, ref int index, Dictionary<string, double> vars, Random rng)
    {
        Skip(text, ref index);

        if (index >= text.Length)
        {
            return 0.0;
        }

        if (text[index] == '(')
        {
            index++;
            double value = ParseSum(text, ref index, vars, rng);
            Skip(text, ref index);

            if (index < text.Length && text[index] == ')')
            {
                index++;
            }

            return value;
        }

        if (char.IsDigit(text[index]) || text[index] == '.')
        {
            int start = index;

            while (index < text.Length && (char.IsDigit(text[index]) || text[index] == '.'))
            {
                index++;
            }

            return double.Parse(text[start..index], CultureInfo.InvariantCulture);
        }

        if (char.IsLetter(text[index]) || text[index] == '_')
        {
            int start = index;

            while (index < text.Length && (char.IsLetterOrDigit(text[index]) || text[index] == '_'))
            {
                index++;
            }

            string name = text[start..index];
            Skip(text, ref index);

            if (index < text.Length && text[index] == '(')
            {
                index++;
                var args = new List<double>();

                while (true)
                {
                    args.Add(ParseSum(text, ref index, vars, rng));
                    Skip(text, ref index);

                    if (index < text.Length && text[index] == ',')
                    {
                        index++;
                        continue;
                    }

                    if (index < text.Length && text[index] == ')')
                    {
                        index++;
                    }

                    break;
                }

                return Apply(name, args, rng);
            }

            return name.ToLowerInvariant() switch
            {
                "pi" => Math.PI,
                "t" or "i" => vars.GetValueOrDefault(name.ToLowerInvariant()),
                _ => vars.GetValueOrDefault(name),
            };
        }

        index++;
        return 0.0;
    }

    private static double Apply(string name, List<double> args, Random rng)
    {
        double a = args.Count > 0 ? args[0] : 0.0;
        double b = args.Count > 1 ? args[1] : 0.0;

        return name.ToLowerInvariant() switch
        {
            "sin" => Math.Sin(a),
            "cos" => Math.Cos(a),
            "abs" => Math.Abs(a),
            "min" => Math.Min(a, b),
            "max" => Math.Max(a, b),
            "rand" => a + rng.NextDouble() * (b - a),
            "randi" => RandomInt(a, b, rng),
            _ => 0.0,
        };
    }

    private static double RandomInt(double min, double maxExclusive, Random rng)
    {
        double low = Math.Ceiling(min);
        double high = Math.Ceiling(maxExclusive);

        if (!double.IsFinite(low) || !double.IsFinite(high))
        {
            return 0.0;
        }

        if (high <= low)
        {
            return low;
        }

        double value = low + Math.Floor(rng.NextDouble() * (high - low));
        return Math.Min(value, high - 1.0);
    }

    private static void Skip(string text, ref int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
        {
            index++;
        }
    }
}
