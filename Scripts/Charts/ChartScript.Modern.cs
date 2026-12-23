using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.Charts;

/// <summary>
/// The C#-like pattern language ("modern" scripts).
///
/// <code>
/// start:                 // runs once when the block starts
///   a = 69
///   color = red
///
/// default:               // a looping coroutine (repeats until the block ends)
///   shot(boss, 0 + a, color=red)
///   shot(boss, 90 + a, color=black)
///   a += 7.7
///   sleep 0.3
///
/// default2:              // more defaults run concurrently, each with its own sleeps
///   shot_aimed(boss, player)
///   sleep 1.5
///
/// kick:                  // fired every time a kick drum onset happens in the block
///   b += 37
///   shot(boss, b, size=small)
/// </code>
///
/// <para>Angles are degrees relative to straight down from the boss: 0 = down,
/// 90 = left, 180 = up, 270 = right. Statements are separated by newlines or
/// semicolons. Supported control flow: <c>if/else</c>, <c>for</c>, <c>while</c>,
/// <c>break</c>, <c>continue</c>. Functions: <c>shot(from, angle, named...)</c>,
/// <c>shot_aimed(from, target, named...)</c>, <c>sleep seconds</c>. Named arguments
/// include color, size, sprite, speed, form, count, spread, gap, offset, x, y,
/// curve, turn, life, width, warn. Built-in variables: <c>len</c> (block length),
/// <c>start</c>/<c>end</c> (block bounds in chart time), <c>time</c> (seconds since
/// the chart/song started playing, absolute chart time - e.g.
/// <c>a += 10.6+sin(time/6)*6</c>), <c>beat</c> (beats since the block start),
/// <c>color</c>, <c>size</c>, <c>speed</c>.
/// Bullet motion scripts: <c>shot(..., motion=motion(move(0.25), speed(0.1, 1.0),
/// move()))</c>. Segments: <c>move([s])</c>, <c>speed(factor[, s])</c>,
/// <c>stop([s])</c>, <c>hold()</c> (wait for <c>release(name)</c> on bullets with
/// <c>group=name</c>), <c>turn(deg[, s[, factor]])</c> and
/// <c>curve(deg, s[, factor])</c>.
/// If a pattern has no <c>default</c> and no <c>start</c>, its statements loop as
/// the default.</para>
/// </summary>
public static partial class ChartScript
{
    // ---------------------------------------------------------------------
    // Dialect detection
    // ---------------------------------------------------------------------

    public static bool IsModernPattern(Pattern pattern)
    {
        bool legacy = false;
        bool spacedAssignment = false;

        foreach (string raw in pattern.Lines)
        {
            string line = raw.Trim();

            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal)
                || line.StartsWith('#'))
            {
                continue;
            }

            if (IsLabelLine(line, out _))
            {
                return true;
            }

            if (line.Contains("shot(", StringComparison.OrdinalIgnoreCase)
                || line.Contains("shot_aimed(", StringComparison.OrdinalIgnoreCase)
                || line.Contains(';')
                || line.Contains("+=", StringComparison.Ordinal)
                || line.Contains("-=", StringComparison.Ordinal)
                || line.Contains("*=", StringComparison.Ordinal)
                || line.Contains("/=", StringComparison.Ordinal)
                || line.Contains("++", StringComparison.Ordinal)
                || line.Contains("--", StringComparison.Ordinal)
                || line.Contains("==", StringComparison.Ordinal)
                || line.Contains("!=", StringComparison.Ordinal)
                || line.Contains("&&", StringComparison.Ordinal)
                || line.Contains("||", StringComparison.Ordinal)
                || line.StartsWith('{') || line.StartsWith('}'))
            {
                return true;
            }

            string lower = line.ToLowerInvariant();

            foreach (string keyword in new[] { "if", "else", "for", "while", "sleep", "break", "continue" })
            {
                if (lower == keyword || lower.StartsWith(keyword + " ", StringComparison.Ordinal)
                    || lower.StartsWith(keyword + "(", StringComparison.Ordinal)
                    || lower.StartsWith(keyword + "{", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            if (lower.StartsWith("var ", StringComparison.Ordinal)
                || lower.StartsWith("set ", StringComparison.Ordinal)
                || lower.StartsWith("shoot ", StringComparison.Ordinal)
                || lower.StartsWith("shoot(", StringComparison.Ordinal)
                || lower.StartsWith("wait", StringComparison.Ordinal)
                || lower.StartsWith("repeat ", StringComparison.Ordinal))
            {
                legacy = true;
            }

            if (line.Contains(" = ", StringComparison.Ordinal))
            {
                spacedAssignment = true;
            }
        }

        return spacedAssignment && !legacy;
    }

    private static bool IsIdentifier(string text)
    {
        if (text.Length == 0 || !(char.IsLetter(text[0]) || text[0] == '_'))
        {
            return false;
        }

        foreach (char c in text)
        {
            if (!(char.IsLetterOrDigit(c) || c == '_'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>True when a trimmed line is exactly "name:" (a top-level label).</summary>
    private static bool IsLabelLine(string line, out string label)
    {
        label = string.Empty;

        if (!line.EndsWith(':'))
        {
            return false;
        }

        string head = line[..^1].Trim();
        bool hasSpace = false;

        foreach (char c in head)
        {
            if (char.IsWhiteSpace(c))
            {
                hasSpace = true;
                break;
            }
        }

        if (hasSpace || !IsIdentifier(head))
        {
            return false;
        }

        label = head.ToLowerInvariant();
        return true;
    }

    // ---------------------------------------------------------------------
    // Tokens
    // ---------------------------------------------------------------------

    private enum MTok
    {
        Word,
        Number,
        Symbol,
        NewLine,
        End,
    }

    private struct MToken
    {
        public MTok Kind;
        public string Text;
        public double Num;
    }

    private static List<MToken> TokenizeModern(string source)
    {
        var tokens = new List<MToken>();
        int i = 0;
        int depth = 0;

        while (i < source.Length)
        {
            char c = source[i];

            if (c == '\r')
            {
                i++;
                continue;
            }

            if (c == '\n')
            {
                if (depth <= 0)
                {
                    tokens.Add(new MToken { Kind = MTok.NewLine, Text = "\n" });
                }

                i++;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n')
                {
                    i++;
                }

                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                i += 2;

                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                {
                    i++;
                }

                i = Math.Min(source.Length, i + 2);
                continue;
            }

            // "#rrggbb" is a colour; anything else starting with # is a comment.
            if (c == '#')
            {
                int end = i + 1;

                while (end < source.Length && Uri.IsHexDigit(source[end]))
                {
                    end++;
                }

                if (end - i - 1 >= 3)
                {
                    tokens.Add(new MToken { Kind = MTok.Word, Text = source[i..end] });
                    i = end;
                    continue;
                }

                while (i < source.Length && source[i] != '\n')
                {
                    i++;
                }

                continue;
            }

            if (char.IsDigit(c) || (c == '.' && i + 1 < source.Length && char.IsDigit(source[i + 1])))
            {
                int start = i;

                while (i < source.Length && (char.IsDigit(source[i]) || source[i] == '.'))
                {
                    i++;
                }

                double.TryParse(source[start..i], NumberStyles.Float, CultureInfo.InvariantCulture, out double num);
                tokens.Add(new MToken { Kind = MTok.Number, Text = source[start..i], Num = num });
                continue;
            }

            if (char.IsLetter(c) || c == '_')
            {
                int start = i;

                while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_'))
                {
                    i++;
                }

                tokens.Add(new MToken { Kind = MTok.Word, Text = source[start..i] });
                continue;
            }

            if (i + 1 < source.Length)
            {
                string two = source.Substring(i, 2);

                if (two is "+=" or "-=" or "*=" or "/=" or "%=" or "==" or "!=" or "<=" or ">="
                    or "&&" or "||" or "++" or "--")
                {
                    tokens.Add(new MToken { Kind = MTok.Symbol, Text = two });
                    i += 2;
                    continue;
                }
            }

            if (c == '(' || c == '[')
            {
                depth++;
            }
            else if (c == ')' || c == ']')
            {
                depth = Math.Max(0, depth - 1);
            }

            tokens.Add(new MToken { Kind = MTok.Symbol, Text = c.ToString() });
            i++;
        }

        tokens.Add(new MToken { Kind = MTok.End, Text = string.Empty });
        return tokens;
    }

    // ---------------------------------------------------------------------
    // AST
    // ---------------------------------------------------------------------

    private abstract class MStmt
    {
    }

    private sealed class MAssign : MStmt
    {
        public string Name = string.Empty;
        public string Op = "=";
        public MExpr Value = new MNum();
    }

    private sealed class MExprStmt : MStmt
    {
        public MExpr Expr = new MNum();
    }

    private sealed class MSleep : MStmt
    {
        public MExpr Seconds = new MNum();
    }

    private sealed class MIf : MStmt
    {
        public MExpr Cond = new MNum();
        public List<MStmt> Then = new();
        public List<MStmt> Else = new();
    }

    private sealed class MWhile : MStmt
    {
        public MExpr Cond = new MNum();
        public List<MStmt> Body = new();
    }

    private sealed class MFor : MStmt
    {
        public readonly List<MStmt> Init = new();
        public MExpr? Cond;
        public readonly List<MStmt> Step = new();
        public readonly List<MStmt> Body = new();
    }

    private sealed class MBlock : MStmt
    {
        public readonly List<MStmt> Body = new();
    }

    private sealed class MBreak : MStmt
    {
    }

    private sealed class MContinue : MStmt
    {
    }

    private abstract class MExpr
    {
    }

    private sealed class MNum : MExpr
    {
        public double Value;
    }

    private sealed class MName : MExpr
    {
        public string Name = string.Empty;
    }

    private sealed class MUnary : MExpr
    {
        public string Op = string.Empty;
        public MExpr Operand = new MNum();
    }

    private sealed class MBinary : MExpr
    {
        public string Op = string.Empty;
        public MExpr Left = new MNum();
        public MExpr Right = new MNum();
    }

    private sealed class MCall : MExpr
    {
        public string Name = string.Empty;
        public readonly List<MExpr> Positional = new();
        public readonly List<(string Name, MExpr Value)> Named = new();
    }

    /// <summary>A 2D vector literal: {x, y}. Coordinates are percentages of the playfield.</summary>
    private sealed class MVector : MExpr
    {
        public MExpr X = new MNum();
        public MExpr Y = new MNum();
    }

    /// <summary>An angle-bracket vector literal: &lt;dx, dy&gt;. Values are pixels.</summary>
    private sealed class MPixelVector : MExpr
    {
        public MExpr X = new MNum();
        public MExpr Y = new MNum();
    }

    private sealed class ModernProgram
    {
        public readonly List<MStmt> Top = new();
        public readonly List<MStmt> Start = new();
        public bool HasStart;
        public readonly List<List<MStmt>> Defaults = new();
        public readonly List<(string Kinds, List<MStmt> Body)> Drums = new();
    }

    // ---------------------------------------------------------------------
    // Parser
    // ---------------------------------------------------------------------

    private sealed class ModernParser
    {
        private readonly List<MToken> _tokens;
        private int _pos;

        public ModernParser(List<MToken> tokens)
        {
            _tokens = tokens;
        }

        private MToken Cur => _tokens[Math.Min(_pos, _tokens.Count - 1)];

        private MToken Peek(int offset)
        {
            int index = Math.Min(_pos + offset, _tokens.Count - 1);
            return _tokens[Math.Max(0, index)];
        }

        private bool IsSymbol(string text) => Cur.Kind == MTok.Symbol && Cur.Text == text;

        private bool IsWord(string text) =>
            Cur.Kind == MTok.Word && Cur.Text.Equals(text, StringComparison.OrdinalIgnoreCase);

        private void SkipNewLines()
        {
            while (Cur.Kind == MTok.NewLine)
            {
                _pos++;
            }
        }

        private void SkipSeparators()
        {
            while (Cur.Kind == MTok.NewLine || IsSymbol(";"))
            {
                _pos++;
            }
        }

        private bool LabelAhead(out string label)
        {
            label = string.Empty;

            if (Cur.Kind == MTok.Word && Peek(1).Kind == MTok.Symbol && Peek(1).Text == ":")
            {
                label = Cur.Text.ToLowerInvariant();
                return true;
            }

            return false;
        }

        public ModernProgram Parse()
        {
            var program = new ModernProgram();

            while (true)
            {
                SkipSeparators();

                if (Cur.Kind == MTok.End)
                {
                    break;
                }

                if (LabelAhead(out string label))
                {
                    _pos += 2;
                    List<MStmt> body = ParseStatements(true);
                    Register(program, label, body);
                    continue;
                }

                int before = _pos;
                MStmt? stmt = ParseStatement();

                if (stmt != null)
                {
                    program.Top.Add(stmt);
                }

                if (_pos == before)
                {
                    _pos++;
                }
            }

            return program;
        }

        private static void Register(ModernProgram program, string label, List<MStmt> body)
        {
            if (label == "start")
            {
                program.HasStart = true;
                program.Start.AddRange(body);
                return;
            }

            if (label.StartsWith("default", StringComparison.Ordinal))
            {
                program.Defaults.Add(body);
                return;
            }

            if (TryDrumKinds(label, out string kinds))
            {
                for (int i = 0; i < program.Drums.Count; i++)
                {
                    if (program.Drums[i].Kinds == kinds)
                    {
                        program.Drums[i].Body.AddRange(body);
                        return;
                    }
                }

                program.Drums.Add((kinds, body));
                return;
            }

            // Unknown labels behave like extra default loops.
            program.Defaults.Add(body);
        }

        private static bool TryDrumKinds(string label, out string kinds)
        {
            if (label.StartsWith("on_", StringComparison.Ordinal))
            {
                label = label[3..];
            }

            kinds = label switch
            {
                "kick" or "k" or "basedrum" or "bass" => "K",
                "snare" or "s" => "S",
                "hat" or "hihat" or "hi_hat" or "h" or "cymbal" or "ride" => "H",
                "other" or "o" or "onset" or "crash" or "tom" or "clap" => "O",
                "drum" or "drums" or "hit" or "hits" or "all" => "KSHO",
                _ => string.Empty,
            };

            return kinds.Length > 0;
        }

        private List<MStmt> ParseStatements(bool topLevel)
        {
            var list = new List<MStmt>();

            while (true)
            {
                SkipSeparators();

                if (Cur.Kind == MTok.End)
                {
                    break;
                }

                if (topLevel && LabelAhead(out _))
                {
                    break;
                }

                if (!topLevel && IsSymbol("}"))
                {
                    break;
                }

                int before = _pos;
                MStmt? stmt = ParseStatement();

                if (stmt != null)
                {
                    list.Add(stmt);
                }

                if (_pos == before)
                {
                    _pos++;
                }
            }

            return list;
        }

        private List<MStmt> ParseBody()
        {
            SkipNewLines();

            if (IsSymbol("{"))
            {
                _pos++;
                List<MStmt> body = ParseStatements(false);

                if (IsSymbol("}"))
                {
                    _pos++;
                }

                return body;
            }

            int before = _pos;
            MStmt? single = ParseStatement();

            if (single != null)
            {
                return new List<MStmt> { single };
            }

            if (_pos == before)
            {
                _pos++;
            }

            return new List<MStmt>();
        }

        private MStmt? ParseStatement()
        {
            SkipNewLines();
            int before = _pos;

            if (IsSymbol("{"))
            {
                _pos++;
                List<MStmt> body = ParseStatements(false);

                if (IsSymbol("}"))
                {
                    _pos++;
                }

                var block = new MBlock();
                block.Body.AddRange(body);
                return block;
            }

            if (Cur.Kind == MTok.Word)
            {
                string word = Cur.Text.ToLowerInvariant();

                if (word == "if")
                {
                    _pos++;
                    return ParseIfRest();
                }

                if (word == "while")
                {
                    _pos++;
                    return ParseWhileRest();
                }

                if (word == "for")
                {
                    _pos++;
                    return ParseForRest();
                }

                if (word == "break")
                {
                    _pos++;
                    SkipSeparators();
                    return new MBreak();
                }

                if (word == "continue")
                {
                    _pos++;
                    SkipSeparators();
                    return new MContinue();
                }

                if (word == "sleep")
                {
                    _pos++;

                    if (IsSymbol("("))
                    {
                        _pos++;
                        MExpr inner = ParseExpr();

                        if (IsSymbol(")"))
                        {
                            _pos++;
                        }

                        return new MSleep { Seconds = inner };
                    }

                    return new MSleep { Seconds = ParseExpr() };
                }

                if (word is "var" or "let" or "int" or "float" or "double" or "number" or "bool"
                    or "string" or "const")
                {
                    if (Peek(1).Kind == MTok.Word)
                    {
                        _pos++;
                    }
                }
            }

            MStmt? simple = ParseSimpleStatement();

            if (simple != null)
            {
                return simple;
            }

            if (_pos == before)
            {
                _pos++;
            }

            return null;
        }

        private MStmt? ParseSimpleStatement()
        {
            if (Cur.Kind == MTok.Word && Peek(1).Kind == MTok.Symbol)
            {
                string op = Peek(1).Text;

                if (op is "=" or "+=" or "-=" or "*=" or "/=" or "%=")
                {
                    string name = Cur.Text;
                    _pos += 2;
                    MExpr value = ParseExpr();
                    return new MAssign { Name = name, Op = op, Value = value };
                }

                if (op is "++" or "--")
                {
                    string name = Cur.Text;
                    _pos += 2;
                    return new MAssign
                    {
                        Name = name,
                        Op = "+=",
                        Value = new MNum { Value = op == "++" ? 1 : -1 },
                    };
                }
            }

            if (Cur.Kind == MTok.Word && Peek(1).Kind == MTok.Symbol && Peek(1).Text == "(")
            {
                return new MExprStmt { Expr = ParseExpr() };
            }

            return null;
        }

        private MIf ParseIfRest()
        {
            var node = new MIf();
            SkipNewLines();

            if (IsSymbol("("))
            {
                _pos++;
                node.Cond = ParseExpr();

                if (IsSymbol(")"))
                {
                    _pos++;
                }
            }
            else
            {
                node.Cond = ParseExpr();
            }

            node.Then.AddRange(ParseBody());
            SkipNewLines();

            if (IsWord("else"))
            {
                _pos++;
                SkipNewLines();

                if (IsWord("if"))
                {
                    _pos++;
                    node.Else.Add(ParseIfRest());
                }
                else
                {
                    node.Else.AddRange(ParseBody());
                }
            }

            return node;
        }

        private MWhile ParseWhileRest()
        {
            var node = new MWhile();
            SkipNewLines();

            if (IsSymbol("("))
            {
                _pos++;
                node.Cond = ParseExpr();

                if (IsSymbol(")"))
                {
                    _pos++;
                }
            }
            else
            {
                node.Cond = ParseExpr();
            }

            node.Body.AddRange(ParseBody());
            return node;
        }

        private MFor ParseForRest()
        {
            var node = new MFor();
            SkipNewLines();

            if (IsSymbol("("))
            {
                _pos++;
            }

            while (Cur.Kind != MTok.End && !IsSymbol(";"))
            {
                MStmt? part = ParseSimpleStatement();

                if (part == null)
                {
                    break;
                }

                node.Init.Add(part);

                if (IsSymbol(","))
                {
                    _pos++;
                    continue;
                }

                break;
            }

            if (IsSymbol(";"))
            {
                _pos++;
            }

            if (!IsSymbol(";"))
            {
                node.Cond = ParseExpr();
            }

            if (IsSymbol(";"))
            {
                _pos++;
            }

            while (Cur.Kind != MTok.End && !IsSymbol(")"))
            {
                MStmt? part = ParseSimpleStatement();

                if (part == null)
                {
                    break;
                }

                node.Step.Add(part);

                if (IsSymbol(","))
                {
                    _pos++;
                    continue;
                }

                break;
            }

            if (IsSymbol(")"))
            {
                _pos++;
            }

            node.Body.AddRange(ParseBody());
            return node;
        }

        private MExpr ParseExpr() => ParseOr();

        private MExpr ParseOr()
        {
            MExpr left = ParseAnd();

            while (IsSymbol("||"))
            {
                _pos++;
                SkipNewLines();
                left = new MBinary { Op = "||", Left = left, Right = ParseAnd() };
            }

            return left;
        }

        private MExpr ParseAnd()
        {
            MExpr left = ParseEquality();

            while (IsSymbol("&&"))
            {
                _pos++;
                SkipNewLines();
                left = new MBinary { Op = "&&", Left = left, Right = ParseEquality() };
            }

            return left;
        }

        private MExpr ParseEquality()
        {
            MExpr left = ParseComparison();

            while (IsSymbol("==") || IsSymbol("!="))
            {
                string op = Cur.Text;
                _pos++;
                SkipNewLines();
                left = new MBinary { Op = op, Left = left, Right = ParseComparison() };
            }

            return left;
        }

        private MExpr ParseComparison()
        {
            MExpr left = ParseAdd();

            while (IsSymbol("<") || IsSymbol("<=") || IsSymbol(">") || IsSymbol(">="))
            {
                string op = Cur.Text;
                _pos++;
                SkipNewLines();
                left = new MBinary { Op = op, Left = left, Right = ParseAdd() };
            }

            return left;
        }

        private MExpr ParseAdd()
        {
            MExpr left = ParseMul();

            while (IsSymbol("+") || IsSymbol("-"))
            {
                string op = Cur.Text;
                _pos++;
                SkipNewLines();
                left = new MBinary { Op = op, Left = left, Right = ParseMul() };
            }

            return left;
        }

        private MExpr ParseMul()
        {
            MExpr left = ParseUnary();

            while (IsSymbol("*") || IsSymbol("/") || IsSymbol("%"))
            {
                string op = Cur.Text;
                _pos++;
                SkipNewLines();
                left = new MBinary { Op = op, Left = left, Right = ParseUnary() };
            }

            return left;
        }

        private MExpr ParseUnary()
        {
            if (IsSymbol("-") || IsSymbol("+") || IsSymbol("!"))
            {
                string op = Cur.Text;
                _pos++;
                SkipNewLines();
                return new MUnary { Op = op, Operand = ParseUnary() };
            }

            return ParsePrimary();
        }

        private MExpr ParsePrimary()
        {
            if (Cur.Kind == MTok.Number)
            {
                double value = Cur.Num;
                _pos++;
                return new MNum { Value = value };
            }

            if (Cur.Kind == MTok.Word)
            {
                string name = Cur.Text;
                _pos++;

                if (IsSymbol("("))
                {
                    _pos++;
                    var call = new MCall { Name = name };

                    while (Cur.Kind != MTok.End && !IsSymbol(")"))
                    {
                        if (Cur.Kind == MTok.Word && Peek(1).Kind == MTok.Symbol && Peek(1).Text == "=")
                        {
                            string argName = Cur.Text.ToLowerInvariant();
                            _pos += 2;
                            call.Named.Add((argName, ParseExpr()));
                        }
                        else
                        {
                            call.Positional.Add(ParseExpr());
                        }

                        if (IsSymbol(","))
                        {
                            _pos++;
                            continue;
                        }

                        break;
                    }

                    if (IsSymbol(")"))
                    {
                        _pos++;
                    }

                    return call;
                }

                return new MName { Name = name };
            }

            if (IsSymbol("{"))
            {
                _pos++;
                // Components stop before comparisons so "}" is never part of an expression.
                var vector = new MVector { X = ParseAdd() };

                if (IsSymbol(","))
                {
                    _pos++;
                    vector.Y = ParseAdd();
                }

                if (IsSymbol("}"))
                {
                    _pos++;
                }

                return vector;
            }

            if (IsSymbol("<"))
            {
                _pos++;
                // Arithmetic only here: a full expression would swallow the closing ">"
                // as a greater-than comparison.
                var pixelVector = new MPixelVector { X = ParseAdd() };

                if (IsSymbol(","))
                {
                    _pos++;
                    pixelVector.Y = ParseAdd();
                }

                if (IsSymbol(">"))
                {
                    _pos++;
                }

                return pixelVector;
            }

            if (IsSymbol("("))
            {
                _pos++;
                MExpr inner = ParseExpr();

                if (IsSymbol(")"))
                {
                    _pos++;
                }

                return inner;
            }

            if (Cur.Kind != MTok.End)
            {
                _pos++;
            }

            return new MNum();
        }
    }

    // ---------------------------------------------------------------------
    // Values and evaluation
    // ---------------------------------------------------------------------

    private enum MVecKind
    {
        None,
        Percent,
        Pixels,
        BossOffset,
        PlayerOffset,
    }

    private readonly struct MValue
    {
        private readonly double _num;
        private readonly string? _text;
        private readonly MVecKind _vec;
        private readonly double _vx;
        private readonly double _vy;
        private readonly object? _obj;

        private MValue(double num, string? text, MVecKind vec = MVecKind.None, double vx = 0, double vy = 0,
            object? obj = null)
        {
            _num = num;
            _text = text;
            _vec = vec;
            _vx = vx;
            _vy = vy;
            _obj = obj;
        }

        public bool IsText => _text != null;

        public bool IsVector => _vec != MVecKind.None;

        public bool IsObject => _obj != null;

        public bool IsMotionSegment => _obj is BulletMotionSegment;

        public bool IsMotion => _obj is BulletMotion;

        public BulletMotionSegment? SegmentObj => _obj as BulletMotionSegment;

        public BulletMotion? MotionObj => _obj as BulletMotion;

        public bool IsPercentVector => _vec == MVecKind.Percent;

        public bool IsPixelVector => _vec == MVecKind.Pixels;

        public bool IsBossOffset => _vec == MVecKind.BossOffset;

        public bool IsPlayerOffset => _vec == MVecKind.PlayerOffset;

        public double VecX => _vx;

        public double VecY => _vy;

        public double AsNumber
        {
            get
            {
                if (IsVector || _obj != null)
                {
                    return 0.0;
                }

                if (_text == null)
                {
                    return _num;
                }

                return double.TryParse(_text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
                    ? n
                    : 0.0;
            }
        }

        public string AsText => IsVector
            ? Fmt(_vx) + "," + Fmt(_vy)
            : (_obj != null ? "motion" : (_text ?? _num.ToString("0.######", CultureInfo.InvariantCulture)));

        public bool Truthy => _obj != null ? true
            : (_text != null ? _text.Length > 0 : (IsVector ? true : Math.Abs(_num) > 1e-9));

        public static MValue Of(double value) => new(value, null);

        public static MValue Of(string text) => new(0, text);

        public static MValue OfVector(double x, double y) => new(0, null, MVecKind.Percent, x, y);

        public static MValue OfPixels(double x, double y) => new(0, null, MVecKind.Pixels, x, y);

        public static MValue OfBossOffset(double x, double y) => new(0, null, MVecKind.BossOffset, x, y);

        public static MValue OfPlayerOffset(double x, double y) => new(0, null, MVecKind.PlayerOffset, x, y);

        public static MValue OfObject(object value) => new(0, null, MVecKind.None, 0, 0, value);
    }

    private sealed class ModernContext
    {
        public required Chart Chart;
        public required ChartBlock Block;
        public required Pattern Pattern;
        public readonly Dictionary<string, MValue> Env = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Per-coroutine local variables for the runner currently executing: loop
        /// counters and variables first created inside a default are independent
        /// between concurrent defaults; variables defined in start/top-level stay
        /// shared in <see cref="Env"/>.
        /// </summary>
        public Dictionary<string, MValue>? Locals;
        public double Now;
        public int Steps;
        public long Order;
        public bool Aborted;
        public uint RandState = 0x9e3779b9u;
        public readonly List<string> Warnings = new();
    }

    private static MValue EvalModern(MExpr expr, ModernContext ctx)
    {
        switch (expr)
        {
            case MNum num:
                return MValue.Of(num.Value);

            case MName name:
            {
                if (ctx.Locals != null && ctx.Locals.TryGetValue(name.Name, out MValue local))
                {
                    return local;
                }

                if (ctx.Env.TryGetValue(name.Name, out MValue found))
                {
                    return found;
                }

                return name.Name.ToLowerInvariant() switch
                {
                    "pi" => MValue.Of(Math.PI),
                    "tau" => MValue.Of(Math.PI * 2.0),
                    "true" => MValue.Of(1.0),
                    "false" => MValue.Of(0.0),
                    _ => MValue.Of(name.Name),
                };
            }

            case MUnary unary:
            {
                MValue v = EvalModern(unary.Operand, ctx);

                return unary.Op switch
                {
                    "-" => MValue.Of(-v.AsNumber),
                    "+" => MValue.Of(v.AsNumber),
                    "!" => MValue.Of(v.Truthy ? 0.0 : 1.0),
                    _ => v,
                };
            }

            case MBinary binary:
            {
                if (binary.Op == "&&")
                {
                    return MValue.Of(EvalModern(binary.Left, ctx).Truthy
                                     && EvalModern(binary.Right, ctx).Truthy ? 1.0 : 0.0);
                }

                if (binary.Op == "||")
                {
                    return MValue.Of(EvalModern(binary.Left, ctx).Truthy
                                     || EvalModern(binary.Right, ctx).Truthy ? 1.0 : 0.0);
                }

                MValue l = EvalModern(binary.Left, ctx);
                MValue r = EvalModern(binary.Right, ctx);

                if (binary.Op is "+" or "-" && TryAddVectors(l, r, binary.Op == "-" ? -1.0 : 1.0, out MValue sum))
                {
                    return sum;
                }

                switch (binary.Op)
                {
                    case "+":
                        return l.IsText && r.IsText
                            ? MValue.Of(l.AsText + r.AsText)
                            : MValue.Of(l.AsNumber + r.AsNumber);
                    case "-":
                        return MValue.Of(l.AsNumber - r.AsNumber);
                    case "*":
                        return MValue.Of(l.AsNumber * r.AsNumber);
                    case "/":
                        return MValue.Of(Math.Abs(r.AsNumber) < 1e-12 ? 0.0 : l.AsNumber / r.AsNumber);
                    case "%":
                        return MValue.Of(Math.Abs(r.AsNumber) < 1e-12 ? 0.0 : l.AsNumber % r.AsNumber);
                    case "==":
                        return MValue.Of(l.IsText || r.IsText
                            ? (string.Equals(l.AsText, r.AsText, StringComparison.OrdinalIgnoreCase) ? 1.0 : 0.0)
                            : (Math.Abs(l.AsNumber - r.AsNumber) < 1e-9 ? 1.0 : 0.0));
                    case "!=":
                        return MValue.Of(l.IsText || r.IsText
                            ? (string.Equals(l.AsText, r.AsText, StringComparison.OrdinalIgnoreCase) ? 0.0 : 1.0)
                            : (Math.Abs(l.AsNumber - r.AsNumber) < 1e-9 ? 0.0 : 1.0));
                    case "<":
                        return MValue.Of(l.AsNumber < r.AsNumber ? 1.0 : 0.0);
                    case "<=":
                        return MValue.Of(l.AsNumber <= r.AsNumber ? 1.0 : 0.0);
                    case ">":
                        return MValue.Of(l.AsNumber > r.AsNumber ? 1.0 : 0.0);
                    case ">=":
                        return MValue.Of(l.AsNumber >= r.AsNumber ? 1.0 : 0.0);
                    default:
                        return MValue.Of(0.0);
                }
            }

            case MVector vector:
                return MValue.OfVector(
                    EvalModern(vector.X, ctx).AsNumber,
                    EvalModern(vector.Y, ctx).AsNumber);

            case MPixelVector pixels:
                return MValue.OfPixels(
                    EvalModern(pixels.X, ctx).AsNumber,
                    EvalModern(pixels.Y, ctx).AsNumber);

            case MCall call:
                return EvalModernCall(call, ctx);

            default:
                return MValue.Of(0.0);
        }
    }

    private static void AddBossCommand(ModernContext ctx, string name, MCall call, List<MValue>? positional)
    {
        string kind = name == "boss_patrol" ? "patrol" : (name == "boss_stay" ? "stay" : "move");
        var cue = new BossCue
        {
            Time = (float)ctx.Now,
            Kind = kind == "patrol" ? BossCueKind.Patrol
                : (kind == "stay" ? BossCueKind.Stay : BossCueKind.Move),
            Block = ctx.Block.Id,
        };

        if (cue.Kind == BossCueKind.Stay)
        {
            ctx.Chart.BossCues.Add(cue);
            return;
        }

        var pos = new List<MValue>();
        var named = new Dictionary<string, MValue>(StringComparer.OrdinalIgnoreCase);

        foreach (MExpr arg in call.Positional)
        {
            pos.Add(EvalModern(arg, ctx));
        }

        foreach ((string argName, MExpr value) in call.Named)
        {
            named[argName] = EvalModern(value, ctx);
        }

        double x = BossTrack.DefaultCenterX;
        double y = BossTrack.DefaultCenterY;
        double speed = BossTrack.DefaultSpeed;

        if (pos.Count > 0 && pos[0].IsVector)
        {
            if (pos[0].IsPixelVector)
            {
                x = pos[0].VecX / Constants.ViewportW;
                y = pos[0].VecY / Constants.ViewportH;
            }
            else
            {
                x = pos[0].VecX / 100.0;
                y = pos[0].VecY / 100.0;
            }

            if (pos.Count > 1)
            {
                speed = pos[1].AsNumber;
            }
        }
        else if (pos.Count >= 2)
        {
            // Bare numbers use the same percentage scale as {x, y} vectors.
            x = pos[0].AsNumber / 100.0;
            y = pos[1].AsNumber / 100.0;

            if (pos.Count > 2)
            {
                speed = pos[2].AsNumber;
            }
        }

        if (named.TryGetValue("center", out MValue center) && center.IsVector)
        {
            x = center.IsPixelVector ? center.VecX / Constants.ViewportW : center.VecX / 100.0;
            y = center.IsPixelVector ? center.VecY / Constants.ViewportH : center.VecY / 100.0;
        }

        if (named.TryGetValue("x", out MValue nx))
        {
            x = nx.AsNumber;
        }

        if (named.TryGetValue("y", out MValue ny))
        {
            y = ny.AsNumber;
        }

        if (named.TryGetValue("speed", out MValue ns))
        {
            speed = ns.AsNumber;
        }

        cue.X = (float)Math.Clamp(x, 0.0, 1.0);
        cue.Y = (float)Math.Clamp(y, 0.0, 1.0);
        cue.Speed = (float)Math.Max(0.0, speed);

        if (cue.Kind == BossCueKind.Patrol)
        {
            if (named.TryGetValue("amp_x", out MValue nax) || named.TryGetValue("ax", out nax))
            {
                cue.PatrolAmpX = (float)Math.Max(0.0, nax.AsNumber);
            }

            if (named.TryGetValue("amp_y", out MValue nay) || named.TryGetValue("ay", out nay))
            {
                cue.PatrolAmpY = (float)Math.Max(0.0, nay.AsNumber);
            }

            if (named.TryGetValue("freq_x", out MValue nfx) || named.TryGetValue("fx", out nfx))
            {
                cue.PatrolFreqX = (float)Math.Max(0.0, nfx.AsNumber);
            }

            if (named.TryGetValue("freq_y", out MValue nfy) || named.TryGetValue("fy", out nfy))
            {
                cue.PatrolFreqY = (float)Math.Max(0.0, nfy.AsNumber);
            }
        }

        ctx.Chart.BossCues.Add(cue);
    }

    /// <summary>Coverts a vector value to pixel offsets inside the playfield.</summary>
    private static (double X, double Y) ToPixels(MValue value)
    {
        if (value.IsPercentVector)
        {
            return (value.VecX / 100.0 * Constants.ViewportW, value.VecY / 100.0 * Constants.ViewportH);
        }

        return (value.VecX, value.VecY);
    }

    /// <summary>
    /// Vector arithmetic: `boss + &lt;5, 0&gt;`, `boss - &lt;5, 0&gt;`, `boss + p` (p a vector
    /// variable), pixel/percent vector addition. Returns false when the operands are
    /// not a vector combination, so normal numeric/text math runs instead.
    /// </summary>
    private static bool TryAddVectors(MValue l, MValue r, double sign, out MValue result)
    {
        result = default;

        if (l.IsText && l.AsText.Equals("boss", StringComparison.OrdinalIgnoreCase) && r.IsVector)
        {
            (double rx, double ry) = ToPixels(r);
            result = MValue.OfBossOffset(sign * rx, sign * ry);
            return true;
        }

        if (l.IsBossOffset && r.IsVector)
        {
            (double rx, double ry) = ToPixels(r);
            result = MValue.OfBossOffset(l.VecX + sign * rx, l.VecY + sign * ry);
            return true;
        }

        if (l.IsText && l.AsText.Equals("player", StringComparison.OrdinalIgnoreCase) && r.IsVector)
        {
            (double rx, double ry) = ToPixels(r);
            result = MValue.OfPlayerOffset(sign * rx, sign * ry);
            return true;
        }

        if (l.IsPlayerOffset && r.IsVector)
        {
            (double rx, double ry) = ToPixels(r);
            result = MValue.OfPlayerOffset(l.VecX + sign * rx, l.VecY + sign * ry);
            return true;
        }

        if (l.IsPixelVector && r.IsPixelVector)
        {
            result = MValue.OfPixels(l.VecX + sign * r.VecX, l.VecY + sign * r.VecY);
            return true;
        }

        if (l.IsPercentVector && r.IsPercentVector)
        {
            result = MValue.OfVector(l.VecX + sign * r.VecX, l.VecY + sign * r.VecY);
            return true;
        }

        return false;
    }

    private static MValue EvalModernCall(MCall call, ModernContext ctx)
    {
        string name = call.Name.ToLowerInvariant();

        if (name == "shot" || name == "shot_aimed")
        {
            var positional = new List<MValue>();
            var named = new Dictionary<string, MValue>(StringComparer.OrdinalIgnoreCase);
            MExpr? motionExpr = null;
            MExpr? speedExpr = null;

            foreach (MExpr arg in call.Positional)
            {
                positional.Add(EvalModern(arg, ctx));
            }

            foreach ((string argName, MExpr value) in call.Named)
            {
                if (argName.Equals("motion", StringComparison.OrdinalIgnoreCase))
                {
                    // Deferred so a multi-bullet shot can evaluate it once per bullet,
                    // giving each bullet its own random values.
                    motionExpr = value;
                    continue;
                }

                if (argName.Equals("speed", StringComparison.OrdinalIgnoreCase) && ContainsRandom(value))
                {
                    // Random speed is evaluated once per bullet on multi-bullet shots.
                    speedExpr = value;
                    continue;
                }

                named[argName] = EvalModern(value, ctx);
            }

            FireShot(ctx, name == "shot_aimed", positional, named, motionExpr, speedExpr);
            return MValue.Of(0.0);
        }

        if (name is "boss_patrol" or "boss_stay" or "boss_move" or "boss_to")
        {
            AddBossCommand(ctx, name, call, positional: null);
            return MValue.Of(0.0);
        }

        if (name == "release")
        {
            var releaseArgs = new List<MValue>();

            foreach (MExpr arg in call.Positional)
            {
                releaseArgs.Add(EvalModern(arg, ctx));
            }

            if (releaseArgs.Count > 0)
            {
                string group = releaseArgs[0].AsText.Trim();

                if (group.Length > 0)
                {
                    ctx.Chart.Releases.Add(new ChartRelease
                    {
                        Time = (float)ctx.Now,
                        Group = group,
                        Block = ctx.Block.Id,
                    });
                }
            }

            return MValue.Of(0.0);
        }

        if (name == "motion")
        {
            // Flatten nested motion(...) arguments too, so programs can be composed.
            var program = new BulletMotion();

            foreach (MExpr arg in call.Positional)
            {
                MValue value = EvalModern(arg, ctx);

                if (value.SegmentObj is BulletMotionSegment segment)
                {
                    program.Segments.Add(segment.Clone());
                }
                else if (value.MotionObj is BulletMotion nested)
                {
                    foreach (BulletMotionSegment inner in nested.Segments)
                    {
                        program.Segments.Add(inner.Clone());
                    }
                }
            }

            return MValue.OfObject(program);
        }

        if (name is "move" or "speed" or "stop" or "hold" or "turn" or "curve")
        {
            var motionArgs = new List<double>();

            foreach (MExpr arg in call.Positional)
            {
                motionArgs.Add(EvalModern(arg, ctx).AsNumber);
            }

            double first = motionArgs.Count > 0 ? motionArgs[0] : 1.0;
            double second = motionArgs.Count > 1 ? motionArgs[1] : double.NaN;
            double third = motionArgs.Count > 2 ? motionArgs[2] : 1.0;
            var seg = new BulletMotionSegment();

            switch (name)
            {
                case "move":
                    seg.Kind = BulletMotionKind.Move;
                    seg.Duration = motionArgs.Count > 0 ? first : -1.0;
                    seg.Value = 1.0;
                    seg.Factor = 1.0;
                    break;
                case "speed":
                    seg.Kind = BulletMotionKind.Speed;
                    seg.Value = motionArgs.Count > 0 ? first : 1.0;
                    seg.Duration = motionArgs.Count > 1 ? second : -1.0;
                    seg.Factor = seg.Value;
                    break;
                case "stop":
                    seg.Kind = BulletMotionKind.Stop;
                    seg.Duration = motionArgs.Count > 0 ? first : -1.0;
                    seg.Value = 0.0;
                    seg.Factor = 0.0;
                    break;
                case "hold":
                    seg.Kind = BulletMotionKind.Hold;
                    seg.Duration = -1.0;
                    seg.Value = 0.0;
                    seg.Factor = 0.0;
                    break;
                case "turn":
                case "curve":
                    seg.Kind = BulletMotionKind.Turn;
                    seg.Value = motionArgs.Count > 0 ? first : 0.0;
                    seg.Duration = motionArgs.Count > 1 ? second : 0.0;
                    seg.Factor = motionArgs.Count > 2 ? third : 1.0;
                    break;
            }

            return MValue.OfObject(seg);
        }

        var args = new List<double>();

        foreach (MExpr arg in call.Positional)
        {
            args.Add(EvalModern(arg, ctx).AsNumber);
        }

        double a = args.Count > 0 ? args[0] : 0.0;
        double b = args.Count > 1 ? args[1] : 0.0;
        double c = args.Count > 2 ? args[2] : 0.0;

        return name switch
        {
            "sin" => MValue.Of(Math.Sin(a)),
            "cos" => MValue.Of(Math.Cos(a)),
            "tan" => MValue.Of(Math.Tan(a)),
            "abs" => MValue.Of(Math.Abs(a)),
            "min" => MValue.Of(Math.Min(a, b)),
            "max" => MValue.Of(Math.Max(a, b)),
            "clamp" => MValue.Of(Math.Clamp(a, b, c)),
            "floor" => MValue.Of(Math.Floor(a)),
            "ceil" => MValue.Of(Math.Ceiling(a)),
            "round" => MValue.Of(Math.Round(a)),
            "sqrt" => MValue.Of(Math.Sqrt(Math.Max(0.0, a))),
            "rad" => MValue.Of(a * Math.PI / 180.0),
            "deg" => MValue.Of(a * 180.0 / Math.PI),
            "rand" or "random" => MValue.Of(a + NextRandom(ctx) * (b - a)),
            "randi" => MValue.Of(RandomInt(a, b, ctx)),
            "random_x" or "random_y" => MValue.Of(a + NextRandom(ctx) * (b - a)),
            "vec" => MValue.OfVector(a, b),
            _ => MValue.Of(0.0),
        };
    }

    /// <summary>Deterministic integer in [min, maxExclusive), using the same RNG as rand().</summary>
    private static double RandomInt(double min, double maxExclusive, ModernContext ctx)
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

        double value = low + Math.Floor(NextRandom(ctx) * (high - low));
        return Math.Min(value, high - 1.0);
    }

    /// <summary>Deterministic xorshift random so recompiles always give the same chart.</summary>
    private static double NextRandom(ModernContext ctx)
    {
        uint x = ctx.RandState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        ctx.RandState = x == 0 ? 0x9e3779b9u : x;
        return (ctx.RandState & 0xFFFFFF) / 16777216.0;
    }

    private static string Fmt(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static Color ParseNamedColor(string text, Color fallback)
    {
        string t = text.Trim();

        if (t.Length == 0)
        {
            return fallback;
        }

        if (t[0] == '#')
        {
            try
            {
                return new Color(t);
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        return t.ToLowerInvariant() switch
        {
            "red" => Palette.Red,
            "crimson" => Palette.Crimson,
            "orange" => Palette.Orange,
            "yellow" => Palette.Yellow,
            "green" => Palette.Green,
            "lime" => new Color("#9dff5a"),
            "teal" => Palette.Teal,
            "cyan" => new Color("#5ce1ff"),
            "blue" => Palette.Blue,
            "violet" or "purple" => Palette.Violet,
            "pink" or "magenta" => Palette.Pink,
            "amber" => Palette.Amber,
            "white" => Palette.White,
            "black" => new Color("#30304a"),
            "gray" or "grey" => new Color("#9aa0b4"),
            _ => fallback,
        };
    }

    private static string ResolveProto(string size, string sprite)
    {
        if (sprite.Length > 0)
        {
            return sprite.ToLowerInvariant();
        }

        return size.ToLowerInvariant() switch
        {
            "tiny" => "flea",
            "small" => "rice",
            "medium" or "normal" or "" => "ball",
            "big" or "large" => "bigball",
            "huge" or "giant" => "bigball",
            _ => size.ToLowerInvariant(),
        };
    }

    private static bool ContainsRandom(MExpr? expr)
    {
        switch (expr)
        {
            case MCall call:
                string name = call.Name.ToLowerInvariant();

                if (name is "rand" or "random" or "randi" or "random_x" or "random_y")
                {
                    return true;
                }

                foreach (MExpr arg in call.Positional)
                {
                    if (ContainsRandom(arg))
                    {
                        return true;
                    }
                }

                foreach ((string _, MExpr arg) in call.Named)
                {
                    if (ContainsRandom(arg))
                    {
                        return true;
                    }
                }

                return false;

            case MUnary unary:
                return ContainsRandom(unary.Operand);

            case MBinary binary:
                return ContainsRandom(binary.Left) || ContainsRandom(binary.Right);

            case MVector vector:
                return ContainsRandom(vector.X) || ContainsRandom(vector.Y);

            case MPixelVector pixel:
                return ContainsRandom(pixel.X) || ContainsRandom(pixel.Y);

            default:
                return false;
        }
    }

    private static void FireShot(ModernContext ctx, bool aimed, List<MValue> positional,
        Dictionary<string, MValue> named, MExpr? motionExpr = null, MExpr? speedExpr = null)
    {
        if (ctx.Chart.Notes.Count > 80000)
        {
            ctx.Aborted = true;
            ctx.Warnings.Add("note limit reached");
            return;
        }

        MValue Pick(string key, MValue fallback)
        {
            if (named.TryGetValue(key, out MValue n))
            {
                return n;
            }

            return ctx.Env.TryGetValue(key, out MValue e) ? e : fallback;
        }

        MValue source = positional.Count > 0 ? positional[0] : MValue.Of("boss");

        if (named.TryGetValue("from", out MValue fromNamed))
        {
            source = fromNamed;
        }

        string from = source.IsVector ? "boss" : source.AsText;
        bool vectorSource = source.IsVector;
        bool bossOffsetSource = source.IsBossOffset;
        bool playerOffsetSource = source.IsPlayerOffset;
        bool pixelSource = source.IsPixelVector;
        double sourceX = source.IsVector ? source.VecX : 0.0;
        double sourceY = source.IsVector ? source.VecY : 0.0;
        double angleDeg = positional.Count > 1 ? positional[1].AsNumber : 0.0;
        double offset = aimed && positional.Count > 2 ? positional[2].AsNumber : 0.0;


        double speed = Pick("speed", MValue.Of(2.0)).AsNumber;
        int count = (int)Math.Round(Pick("count", MValue.Of(1.0)).AsNumber);
        count = Math.Max(1, count);

        double gap = Pick("gap", MValue.Of(0.0)).AsNumber;

        string form = named.TryGetValue("form", out MValue formNamed)
            ? formNamed.AsText.ToLowerInvariant()
            : (ctx.Env.TryGetValue("form", out MValue formEnv)
                ? formEnv.AsText.ToLowerInvariant()
                : string.Empty);

        if (form.Length == 0)
        {
            form = gap > 0.0001 ? "stream" : (count > 1 ? "fan" : "stream");
        }

        List<float>? speedVariants = null;

        if (speedExpr != null)
        {
            int bulletCount;

            if (gap > 0.0001 || motionExpr != null)
            {
                bulletCount = count;
            }
            else
            {
                bulletCount = form switch
                {
                    "splitter" or "laser" or "sweep" or "curve" => 1,
                    "grower" => Math.Max(1, count / 4),
                    _ => count,
                };
            }

            if (bulletCount > 1)
            {
                speedVariants = new List<float>(bulletCount);

                for (int i = 0; i < bulletCount; i++)
                {
                    speedVariants.Add((float)EvalModern(speedExpr, ctx).AsNumber);
                }

                speed = speedVariants[0];
            }
            else
            {
                speed = EvalModern(speedExpr, ctx).AsNumber;
            }

            named["speed"] = MValue.Of(speed);
        }

        double spreadDeg = Math.Max(0.0, Pick("spread", MValue.Of(0.0)).AsNumber);

        string colorText = named.TryGetValue("color", out MValue colorNamed)
            ? colorNamed.AsText
            : (ctx.Env.TryGetValue("color", out MValue colorEnv) ? colorEnv.AsText : "pink");

        string sizeText = named.TryGetValue("size", out MValue sizeNamed)
            ? sizeNamed.AsText
            : (ctx.Env.TryGetValue("size", out MValue sizeEnv) ? sizeEnv.AsText : "medium");

        string spriteText = named.TryGetValue("sprite", out MValue spriteNamed)
            ? spriteNamed.AsText
            : (ctx.Env.TryGetValue("sprite", out MValue spriteEnv) ? spriteEnv.AsText : string.Empty);

        if (named.TryGetValue("offset", out MValue offsetNamed))
        {
            offset = offsetNamed.AsNumber;
        }

        Color color = ParseNamedColor(colorText, Palette.Pink);

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["form"] = form,
            ["count"] = count.ToString(CultureInfo.InvariantCulture),
            ["speed"] = Fmt(speed),
            ["spread"] = Fmt(spreadDeg) + "deg",
            ["sprite"] = ResolveProto(sizeText, spriteText),
            ["color"] = color.ToHtml(false),
        };

        if (gap > 0.0001)
        {
            fields["gap"] = Fmt(gap);
        }

        if (aimed)
        {
            fields["aim"] = "player";

            if (Math.Abs(offset) > 1e-6)
            {
                fields["offset"] = Fmt(offset) + "deg";
            }
        }
        else
        {
            // 0 degrees is straight down from the boss, positive turns left.
            double radians = MathF.PI * 0.5 + angleDeg * MathF.PI / 180.0;
            fields["aim"] = "fixed";
            fields["angle"] = Fmt(radians);
        }

        foreach (string numeric in new[] { "curve", "turn", "life", "width", "warn", "cull_margin", "growth", "max_scale", "scale", "split_scale", "bounces", "bounce_count" })
        {
            if (named.TryGetValue(numeric, out MValue value))
            {
                fields[numeric] = Fmt(value.AsNumber);
            }
        }

        if (named.TryGetValue("bounce", out MValue bounceValue))
        {
            fields["bounce"] = bounceValue.AsText.ToLowerInvariant();
        }

        if (named.TryGetValue("split_sprite", out MValue splitSpriteValue))
        {
            string splitSprite = splitSpriteValue.AsText.Trim().ToLowerInvariant();

            if (splitSprite.Length > 0)
            {
                fields["split_sprite"] = splitSprite;
            }
        }

        if (named.TryGetValue("split_color", out MValue splitColorValue))
        {
            fields["split_color"] = ParseNamedColor(splitColorValue.AsText, color).ToHtml(false);
        }

        bool hasX = named.ContainsKey("x");
        bool hasY = named.ContainsKey("y");

        if (bossOffsetSource && !hasX && !hasY)
        {
            // boss + <dx, dy>: still emitted by the boss, shifted by pixels.
            fields["from"] = "boss";
            fields["boss_offset"] = Fmt(sourceX) + "," + Fmt(sourceY);
        }
        else if (playerOffsetSource && !hasX && !hasY)
        {
            // player + <dx, dy>: emitted from the player's position at fire time.
            fields["from"] = "player";
            fields["player_offset"] = Fmt(sourceX) + "," + Fmt(sourceY);
        }
        else if (vectorSource)
        {
            // {x, y} is a percentage of the playfield ({0,0} top-left, {100,0} top-right);
            // <x, y> is an absolute position in pixels from the top-left.
            double w = pixelSource ? Constants.ViewportW : 100.0;
            double h = pixelSource ? Constants.ViewportH : 100.0;
            fields["x"] = Fmt(sourceX / w);
            fields["y"] = Fmt(sourceY / h);
        }
        else if (hasX || hasY)
        {
            if (named.TryGetValue("x", out MValue xValue))
            {
                fields["x"] = Fmt(xValue.AsNumber);
            }

            if (named.TryGetValue("y", out MValue yValue))
            {
                fields["y"] = Fmt(yValue.AsNumber);
            }
        }
        else
        {
            switch (from.ToLowerInvariant())
            {
                case "top":
                    fields["x"] = "0.5";
                    fields["y"] = "0.03";
                    break;
                case "bottom":
                    fields["x"] = "0.5";
                    fields["y"] = "0.95";
                    break;
                case "left":
                    fields["x"] = "0.05";
                    fields["y"] = "0.5";
                    break;
                case "right":
                    fields["x"] = "0.95";
                    fields["y"] = "0.5";
                    break;
                case "center":
                    fields["x"] = "0.5";
                    fields["y"] = "0.5";
                    break;
                case "player":
                    fields["from"] = "player";
                    break;
                default:
                    fields["from"] = "boss";
                    break;
            }
        }

        ChartNote note = ChartText.BuildNote(fields, out int streamCount, out float noteGap);
        note.Time = (float)ctx.Now;
        note.Block = ctx.Block.Id;

        if (speedVariants != null)
        {
            note.Speed = speedVariants[0];
            note.SpeedVariants = speedVariants;
        }

        if (named.TryGetValue("group", out MValue groupValue))
        {
            string group = groupValue.AsText.Trim();

            if (group.Length > 0)
            {
                note.Group = group;
            }
        }

        if (motionExpr != null)
        {
            int bulletCount = Math.Max(1, streamCount);
            var variants = new List<BulletMotion>(bulletCount);

            for (int i = 0; i < bulletCount; i++)
            {
                MValue evaluated = EvalModern(motionExpr, ctx);

                if (evaluated.MotionObj is BulletMotion program)
                {
                    // Each evaluation creates a fresh program; clone defensively in
                    // case the expression refers to a shared motion variable.
                    var copy = new BulletMotion();

                    foreach (BulletMotionSegment segment in program.Segments)
                    {
                        copy.Segments.Add(segment.Clone());
                    }

                    variants.Add(copy);
                }
                else
                {
                    variants.Add(new BulletMotion());
                }
            }

            note.Motion = variants[0];
            note.MotionVariants = variants;
        }

        Add(ctx.Chart, note, streamCount, noteGap, (float)ctx.Now);
    }

    // ---------------------------------------------------------------------
    // Execution (cooperative coroutines + drum triggers)
    // ---------------------------------------------------------------------

    private enum MFrameKind
    {
        Exec,
        While,
        For,
    }

    private sealed class MFrame
    {
        public MFrameKind Kind;
        public List<MStmt> Body = new();
        public int Pc;
        public MExpr? Cond;
        public List<MStmt>? Step;
        public int Phase;
    }

    private sealed class MRunner
    {
        public List<MStmt> Body = new();
        public readonly List<MFrame> Stack = new();
        public readonly Dictionary<string, MValue> Locals = new(StringComparer.OrdinalIgnoreCase);
        public bool GlobalScope;
        public bool Loop;
        public double NextTime;
        public long Order;
        public bool Finished;
        public bool HasYielded;
        public int ZeroTimeLoops;
    }

    private static MValue GetVariable(ModernContext ctx, string name)
    {
        if (ctx.Locals != null && ctx.Locals.TryGetValue(name, out MValue local))
        {
            return local;
        }

        if (ctx.Env.TryGetValue(name, out MValue global))
        {
            return global;
        }

        return MValue.Of(name);
    }

    private static void SetVariable(ModernContext ctx, string name, MValue value)
    {
        if (ctx.Locals == null)
        {
            ctx.Env[name] = value;
            return;
        }

        if (ctx.Locals.ContainsKey(name))
        {
            ctx.Locals[name] = value;
            return;
        }

        if (ctx.Env.ContainsKey(name))
        {
            ctx.Env[name] = value;
            return;
        }

        ctx.Locals[name] = value;
    }

    private static void AssignModern(ModernContext ctx, MAssign assign)
    {
        MValue value = EvalModern(assign.Value, ctx);

        switch (assign.Op)
        {
            case "=":
                SetVariable(ctx, assign.Name, value);
                break;

            case "+=":
            {
                MValue old = GetVariable(ctx, assign.Name);

                if (old.IsText && value.IsText)
                {
                    SetVariable(ctx, assign.Name, MValue.Of(old.AsText + value.AsText));
                }
                else
                {
                    SetVariable(ctx, assign.Name, MValue.Of(old.AsNumber + value.AsNumber));
                }

                break;
            }

            case "-=":
                SetVariable(ctx, assign.Name, MValue.Of(GetVariable(ctx, assign.Name).AsNumber - value.AsNumber));
                break;

            case "*=":
                SetVariable(ctx, assign.Name, MValue.Of(GetVariable(ctx, assign.Name).AsNumber * value.AsNumber));
                break;

            case "/=":
            {
                double divisor = value.AsNumber;
                SetVariable(ctx, assign.Name, MValue.Of(divisor == 0 ? 0 : GetVariable(ctx, assign.Name).AsNumber / divisor));
                break;
            }

            case "%=":
            {
                double divisor = value.AsNumber;
                SetVariable(ctx, assign.Name, MValue.Of(divisor == 0 ? 0 : GetVariable(ctx, assign.Name).AsNumber % divisor));
                break;
            }
        }
    }

    private static void RunSimple(List<MStmt> statements, ModernContext ctx)
    {
        foreach (MStmt stmt in statements)
        {
            if (stmt is MAssign assign)
            {
                AssignModern(ctx, assign);
            }
            else if (stmt is MExprStmt exprStmt)
            {
                EvalModern(exprStmt.Expr, ctx);
            }
        }
    }

    private static void UnwindLoop(List<MFrame> stack, bool breakLoop)
    {
        int index = stack.Count - 1;

        while (index >= 0 && stack[index].Kind == MFrameKind.Exec)
        {
            index--;
        }

        if (index < 0)
        {
            return;
        }

        if (breakLoop)
        {
            stack.RemoveRange(index, stack.Count - index);
            return;
        }

        stack.RemoveRange(index + 1, stack.Count - index - 1);
        MFrame loop = stack[index];
        loop.Pc = loop.Body.Count;
    }

    /// <summary>Runs until the coroutine sleeps, finishes, or hits the safety budget.</summary>
    private static double? RunModernSlice(MRunner runner, ModernContext ctx, double now)
    {
        List<MFrame> stack = runner.Stack;
        ctx.Now = now;
        ctx.Locals = runner.GlobalScope ? null : runner.Locals;
        ctx.Env["time"] = MValue.Of(now);
        ctx.Env["beat"] = MValue.Of((now - ctx.Block.Start) / Math.Max(0.001, ctx.Chart.BeatSeconds));

        int sliceSteps = 0;

        while (stack.Count > 0)
        {
            if (ctx.Aborted)
            {
                return null;
            }

            if (++ctx.Steps > 1500000)
            {
                ctx.Aborted = true;
                ctx.Warnings.Add("script step limit reached");
                return null;
            }

            if (++sliceSteps > 300000)
            {
                ctx.Warnings.Add("runaway loop without sleep");
                stack.Clear();
                return null;
            }

            MFrame top = stack[^1];

            if (top.Kind == MFrameKind.Exec)
            {
                if (top.Pc >= top.Body.Count)
                {
                    stack.RemoveAt(stack.Count - 1);
                    continue;
                }
            }
            else if (top.Kind == MFrameKind.While)
            {
                if (top.Pc >= top.Body.Count)
                {
                    top.Pc = 0;
                }

                if (top.Pc == 0)
                {
                    if (top.Body.Count == 0 || !EvalModern(top.Cond!, ctx).Truthy)
                    {
                        stack.RemoveAt(stack.Count - 1);
                        continue;
                    }
                }
            }
            else
            {
                if (top.Phase == 0)
                {
                    if (top.Body.Count == 0 || (top.Cond != null && !EvalModern(top.Cond, ctx).Truthy))
                    {
                        stack.RemoveAt(stack.Count - 1);
                        continue;
                    }

                    top.Phase = 1;
                    top.Pc = 0;
                }
                else if (top.Pc >= top.Body.Count)
                {
                    RunSimple(top.Step ?? new List<MStmt>(), ctx);
                    top.Phase = 0;
                    top.Pc = 0;
                    continue;
                }
            }

            MStmt stmt = top.Body[top.Pc++];

            switch (stmt)
            {
                case MAssign assign:
                    AssignModern(ctx, assign);
                    break;

                case MExprStmt exprStmt:
                    EvalModern(exprStmt.Expr, ctx);
                    break;

                case MSleep sleep:
                {
                    double seconds = EvalModern(sleep.Seconds, ctx).AsNumber;
                    return Math.Max(0.0, seconds);
                }

                case MIf branch:
                {
                    List<MStmt> chosen = EvalModern(branch.Cond, ctx).Truthy ? branch.Then : branch.Else;

                    if (chosen.Count > 0)
                    {
                        var frame = new MFrame { Kind = MFrameKind.Exec };
                        frame.Body.AddRange(chosen);
                        stack.Add(frame);
                    }

                    break;
                }

                case MBlock block:
                    if (block.Body.Count > 0)
                    {
                        var frame = new MFrame { Kind = MFrameKind.Exec };
                        frame.Body.AddRange(block.Body);
                        stack.Add(frame);
                    }

                    break;

                case MWhile whileStmt:
                {
                    var frame = new MFrame { Kind = MFrameKind.While, Cond = whileStmt.Cond };
                    frame.Body.AddRange(whileStmt.Body);
                    stack.Add(frame);
                    break;
                }

                case MFor forStmt:
                {
                    RunSimple(forStmt.Init, ctx);
                    var frame = new MFrame
                    {
                        Kind = MFrameKind.For,
                        Cond = forStmt.Cond,
                        Step = forStmt.Step,
                    };
                    frame.Body.AddRange(forStmt.Body);
                    stack.Add(frame);
                    break;
                }

                case MBreak:
                    UnwindLoop(stack, true);
                    break;

                case MContinue:
                    UnwindLoop(stack, false);
                    break;
            }
        }

        return null;
    }

    private static void CompileModern(Chart chart, ChartBlock block, Pattern pattern)
    {
        string source = string.Join("\n", pattern.Lines);
        var program = new ModernParser(TokenizeModern(source)).Parse();

        // No default and no start: the unlabelled statements are the default loop.
        if (program.Defaults.Count == 0 && !program.HasStart && program.Top.Count > 0)
        {
            program.Defaults.Add(new List<MStmt>(program.Top));
            program.Top.Clear();
        }

        var ctx = new ModernContext
        {
            Chart = chart,
            Block = block,
            Pattern = pattern,
        };

        uint seed = 2166136261u;

        foreach (char ch in pattern.Name)
        {
            seed = unchecked((seed ^ ch) * 16777619u);
        }

        seed = unchecked(seed ^ (uint)(int)(block.Start * 1000f) * 2654435761u);
        ctx.RandState = seed == 0 ? 0x9e3779b9u : seed;

        ctx.Env["len"] = MValue.Of(block.End - block.Start);
        ctx.Env["start"] = MValue.Of(block.Start);
        ctx.Env["end"] = MValue.Of(block.End);
        ctx.Env["time"] = MValue.Of(block.Start);
        ctx.Env["beat"] = MValue.Of(0.0);
        ctx.Env["color"] = MValue.Of(pattern.Fields.TryGetValue("color", out string? c0) ? c0 : "pink");
        ctx.Env["size"] = MValue.Of(pattern.Fields.TryGetValue("size", out string? s0) ? s0 : "medium");
        ctx.Env["sprite"] = MValue.Of(pattern.Fields.TryGetValue("sprite", out string? sp0) ? sp0 : string.Empty);
        ctx.Env["speed"] = MValue.Of(pattern.Fields.TryGetValue("speed", out string? v0) ? ParseDouble(v0, 2.0) : 2.0);

        if (pattern.Fields.TryGetValue("form", out string? formDefault))
        {
            ctx.Env["form"] = MValue.Of(formDefault);
        }

        if (pattern.Fields.TryGetValue("count", out string? countDefault))
        {
            ctx.Env["count"] = MValue.Of(ParseDouble(countDefault, 1.0));
        }

        var runners = new List<MRunner>();

        // Init + start: run once at the block start (in order, before everything else).
        if (program.Top.Count > 0 || program.Start.Count > 0)
        {
            var initBody = new List<MStmt>();
            initBody.AddRange(program.Top);
            initBody.AddRange(program.Start);
            var init = new MRunner
            {
                Loop = false,
                GlobalScope = true,
                NextTime = block.Start,
                Order = ctx.Order++,
            };
            init.Body.AddRange(initBody);
            init.Stack.Add(new MFrame { Kind = MFrameKind.Exec, Body = init.Body });
            runners.Add(init);
        }

        foreach (List<MStmt> body in program.Defaults)
        {
            var runner = new MRunner
            {
                Loop = true,
                NextTime = block.Start,
                Order = ctx.Order++,
            };
            runner.Body.AddRange(body);
            runner.Stack.Add(new MFrame { Kind = MFrameKind.Exec, Body = runner.Body });
            runners.Add(runner);
        }

        if (program.Drums.Count > 0 && chart.Drums.Count > 0)
        {
            var drums = new List<(float Time, string Kind)>(chart.Drums);
            drums.Sort((a, b) => a.Time.CompareTo(b.Time));

            foreach ((float drumTime, string kind) in drums)
            {
                if (drumTime < block.Start - 0.0001f || drumTime > block.End + 0.0001f)
                {
                    continue;
                }

                foreach ((string kinds, List<MStmt> body) in program.Drums)
                {
                    if (kinds.IndexOf(kind, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    var runner = new MRunner
                    {
                        Loop = false,
                        NextTime = drumTime,
                        Order = ctx.Order++,
                    };
                    runner.Body.AddRange(body);
                    runner.Stack.Add(new MFrame { Kind = MFrameKind.Exec, Body = runner.Body });
                    runners.Add(runner);
                }
            }
        }

        double blockEnd = block.End;

        while (!ctx.Aborted)
        {
            MRunner? next = null;

            foreach (MRunner runner in runners)
            {
                if (runner.Finished || runner.NextTime > blockEnd + 0.0001)
                {
                    continue;
                }

                if (next == null || runner.NextTime < next.NextTime - 1e-6
                    || (Math.Abs(runner.NextTime - next.NextTime) <= 1e-6 && runner.Order < next.Order))
                {
                    next = runner;
                }
            }

            if (next == null)
            {
                break;
            }

            double now = Math.Max(next.NextTime, block.Start);
            double? slept = RunModernSlice(next, ctx, now);

            if (slept.HasValue)
            {
                next.NextTime = now + Math.Max(0.0, slept.Value);
                next.HasYielded = true;
                next.Order = ctx.Order++;
            }
            else if (next.Stack.Count == 0)
            {
                if (next.Loop)
                {
                    if (!next.HasYielded)
                    {
                        next.ZeroTimeLoops++;
                    }

                    next.HasYielded = false;

                    if (next.ZeroTimeLoops > 500)
                    {
                        ctx.Warnings.Add("default loop has no sleep");
                        next.Finished = true;
                        continue;
                    }

                    next.Stack.Add(new MFrame { Kind = MFrameKind.Exec, Body = next.Body });
                    next.NextTime = now;
                    next.Order = ctx.Order++;
                }
                else
                {
                    next.Finished = true;
                }
            }
            else
            {
                // Runaway loop guard cleared the stack.
                next.Finished = true;
            }
        }

        if (OS.GetEnvironment("SOB_SCRIPTDEBUG") == "1")
        {
            GD.Print($"SCRIPT {pattern.Name} block {block.Start:0.00}-{block.End:0.00} " +
                     $"notes={chart.Notes.FindAll(n => n.Block == block.Id).Count} " +
                     $"steps={ctx.Steps} defaults={program.Defaults.Count} drums={program.Drums.Count} " +
                     $"warnings=[{string.Join("; ", ctx.Warnings)}]");
        }
    }

    private static double ParseDouble(string text, double fallback) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : fallback;
}
