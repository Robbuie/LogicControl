using LogicControl.Core.Logic;

namespace LogicControl.Core.Simulation;

/// <summary>Something an operand can be that has a value: a literal, a tag, or a CPT's or CMP's expression.</summary>
internal abstract class SimExpression
{
    /// <summary>As it was written.</summary>
    public string Text { get; internal set; } = string.Empty;

    public virtual NumberKind KindIn(SimMemory memory, SimFrame frame) => NumberKind.Int32;

    /// <summary>The value, worked out in <paramref name="kind"/>.</summary>
    public abstract SimNumber In(NumberKind kind, SimMemory memory, SimFrame frame);

    public SimNumber Value(SimMemory memory, SimFrame frame) => In(KindIn(memory, frame), memory, frame);

    /// <summary>As the bits of an integer, a smaller type filled with zeros: how logical instructions read their sources.</summary>
    public virtual long Raw(SimMemory memory, SimFrame frame) => Value(memory, frame).AsInteger;

    public static SimExpression Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim() == "?")
        {
            throw new SimCannotException("an operand is missing.");
        }

        return SimNumber.TryParse(text, out SimNumber number) ? new SimLiteral(number) { Text = text.Trim() }
            : SimPath.Of(text) ?? new ExpressionReader(text).ReadAll();
    }
}

internal sealed class SimLiteral(SimNumber number) : SimExpression
{
    public SimNumber Number { get; } = number;

    public override NumberKind KindIn(SimMemory memory, SimFrame frame) => Number.Kind;

    public override SimNumber In(NumberKind kind, SimMemory memory, SimFrame frame) => Number.In(kind);
}

/// <summary>A tag, with the members, elements and bit after its name.</summary>
internal sealed class SimPath : SimExpression
{
    private readonly string _text;
    private readonly string _base;
    private readonly List<Step> _steps;
    private readonly bool _constant;
    private SimPlace? _found;

    private SimPath(string text, string name, List<Step> steps)
    {
        _text = text;
        _base = name;
        _steps = steps;
        _constant = steps.All(s => s.Index is null || s.Index.All(i => i is SimLiteral));
    }

    /// <summary>A member's name, an element's indexes, or a bit: a number, or worked out (<c>Word.[Bit]</c>).</summary>
    private sealed record Step(string? Member, SimExpression[]? Index, bool IsBit);

    /// <summary>It is a whole tag or an element of one - nothing of the tag's lies after its last element.</summary>
    public bool IsBaseTag => _steps.All(s => s.Index is not null && !s.IsBit);

    /// <summary>Reads <paramref name="text"/> as a tag, or null when it is not only a tag.</summary>
    public static SimPath? Of(string? text)
    {
        string t = (text ?? string.Empty).Trim();
        if (t.Length == 0 || !RungParser.IsIdentStart(t[0]))
        {
            return null;
        }

        int i = 0;
        SimPath? path = Read(t, ref i);
        return path is not null && i == t.Length ? path : null;
    }

    internal static SimPath? Read(string t, ref int i)
    {
        int start = i;
        while (i < t.Length && (RungParser.IsIdentPart(t[i]) || (t[i] == ':' && i + 1 < t.Length && t[i + 1] != '=')))
        {
            i++;
        }

        string name = t[start..i];
        var steps = new List<Step>();
        while (i < t.Length)
        {
            if (t[i] == '[')
            {
                if (Indexes(t, ref i) is not { } indexes)
                {
                    return null;
                }

                steps.Add(new Step(null, indexes, IsBit: false));
            }
            else if (t[i] == '.' && i + 1 < t.Length && t[i + 1] == '[')
            {
                i++;
                if (Indexes(t, ref i) is not { Length: 1 } bit)
                {
                    return null;
                }

                steps.Add(new Step(null, bit, IsBit: true));
            }
            else if (t[i] == '.')
            {
                int from = ++i;
                while (i < t.Length && RungParser.IsIdentPart(t[i]))
                {
                    i++;
                }

                string member = t[from..i];
                if (member.Length == 0)
                {
                    return null;
                }

                steps.Add(member.All(char.IsAsciiDigit) && SimNumber.TryParse(member, out SimNumber bit)
                    ? new Step(member, [new SimLiteral(bit)], IsBit: true)
                    : new Step(member, null, IsBit: false));
            }
            else
            {
                break;
            }
        }

        return new SimPath(t[start..i], name, steps) { Text = t[start..i] };
    }

    private static SimExpression[]? Indexes(string t, ref int i)
    {
        int depth = 0;
        int open = i;
        for (; i < t.Length; i++)
        {
            depth += t[i] == '[' ? 1 : t[i] == ']' ? -1 : 0;
            if (depth == 0)
            {
                i++;
                return [.. RungParser.SplitOperands(t[(open + 1)..(i - 1)]).Select(Parse)];
            }
        }

        return null;

        static SimExpression Parse(string s) => SimExpression.Parse(s);
    }

    public SimPlace Resolve(SimMemory memory, SimFrame frame, int depth = 0)
    {
        if (_found is { } known)
        {
            return known;
        }

        SimPlace at = memory.Find(frame, _base, depth);
        foreach (Step step in _steps)
        {
            at = Follow(at, step, memory, frame);
        }

        // An Add-On's names mean another instance's data on the next call. Everything else stays put.
        if (_constant && frame.Instance is null && !frame.Checking)
        {
            _found = at;
        }

        return at;
    }

    private SimPlace Follow(SimPlace at, Step step, SimMemory memory, SimFrame frame)
    {
        if (at.Bit >= 0)
        {
            throw new SimCannotException($"{_text}: a bit has no parts.");
        }

        if (step.IsBit)
        {
            long bit = step.Index![0].Value(memory, frame).AsInteger;
            int width = at.Node is SimLoose ? 32 : (at.Node as SimAtom)?.Width ?? 0;
            if (width == 0)
            {
                throw new SimCannotException($"{_text}: {at.Node.TypeName} has no bits.");
            }

            if (bit < 0 || bit >= width)
            {
                return frame.Checking ? at with { Bit = 0 } : throw new SimFaultException($"{_text}: bit {bit} of a {width}-bit value.");
            }

            return at with { Bit = (int)bit };
        }

        if (step.Index is { } indexes)
        {
            long[] n = [.. indexes.Select(x => x.Value(memory, frame).AsInteger)];
            if (at.Node is SimLoose loose)
            {
                return new SimPlace(loose.Part($"[{string.Join(',', n)}]"));
            }

            if (at.Node is not SimArray array || array.Dimensions.Count != n.Length)
            {
                throw new SimCannotException($"{_text}: {at.Node.TypeName} is not an array with {n.Length} dimension(s).");
            }

            long flat = 0;
            for (int d = 0; d < n.Length; d++)
            {
                if (n[d] < 0 || n[d] >= array.Dimensions[d])
                {
                    if (!frame.Checking)
                    {
                        throw new SimFaultException($"{_text}: index {n[d]} is outside the array ({array.TypeName}).");
                    }

                    n[d] = 0;
                }

                flat = flat * array.Dimensions[d] + n[d];
            }

            return new SimPlace(array.Items[(int)flat], -1, array, (int)flat);
        }

        return at.Node switch
        {
            SimLoose loose => new SimPlace(loose.Part("." + step.Member)),
            SimStruct s => memory.MemberOf(s, step.Member!, frame) ?? throw new SimCannotException($"{_text}: {s.TypeName} has no member {step.Member}."),
            _ => throw new SimCannotException($"{_text}: {at.Node.TypeName} has no member {step.Member}."),
        };
    }

    public override NumberKind KindIn(SimMemory memory, SimFrame frame) => Resolve(memory, frame).Read().Kind;

    public override SimNumber In(NumberKind kind, SimMemory memory, SimFrame frame) => Resolve(memory, frame).Read().In(kind);

    public override long Raw(SimMemory memory, SimFrame frame)
    {
        SimPlace at = Resolve(memory, frame);
        return at.Bit >= 0 || at.Atom.IsReal ? at.Read().AsInteger : at.Atom.Raw;
    }
}

/// <summary>An operator or function. Every operand is converted to one arithmetic before anything is worked out, as Logix does it.</summary>
internal sealed class SimOperation(string name, params SimExpression[] operands) : SimExpression
{
    public string Name => name;

    public IReadOnlyList<SimExpression> Operands => operands;

    private static readonly HashSet<string> AlwaysReal = new(StringComparer.OrdinalIgnoreCase)
    {
        "SIN", "COS", "TAN", "ASN", "ACS", "ATN", "LN", "LOG", "DEG", "RAD",
    };

    public override NumberKind KindIn(SimMemory memory, SimFrame frame)
    {
        NumberKind kind = AlwaysReal.Contains(name) ? NumberKind.Single : NumberKind.Int32;
        foreach (SimExpression operand in operands)
        {
            kind = SimNumber.Max(kind, operand.KindIn(memory, frame));
        }

        return kind;
    }

    public override SimNumber In(NumberKind kind, SimMemory memory, SimFrame frame)
    {
        if (name is "AND" or "OR" or "XOR" or "NOT" && kind <= NumberKind.Int64)
        {
            // Bits, or the truth of comparisons, which are 0 and 1 here.
            long x = operands[0].Raw(memory, frame);
            long y = operands.Length > 1 ? operands[1].Raw(memory, frame) : 0;
            return new SimNumber(NumberKind.Int64, name switch
            {
                "AND" => x & y,
                "OR" => x | y,
                "XOR" => x ^ y,
                _ => operands[0] is SimOperation { IsComparison: true } ? x ^ 1 : ~x,
            }, 0).In(kind);
        }

        if (IsComparison)
        {
            NumberKind own = KindIn(memory, frame);
            int c = SimNumber.Compare(operands[0].In(own, memory, frame), operands[1].In(own, memory, frame));
            return SimNumber.Of(name switch { "=" => c == 0, "<>" => c != 0, "<" => c < 0, "<=" => c <= 0, ">" => c > 0, _ => c >= 0 }).In(kind);
        }

        SimNumber a = operands[0].In(kind, memory, frame);
        return operands.Length > 1 ? SimMath.Two(name, a, operands[1].In(kind, memory, frame)) : SimMath.One(name, a);
    }

    public bool IsComparison => name is "=" or "<>" or "<" or "<=" or ">" or ">=";
}

/// <summary>Arithmetic on two numbers of the same kind.</summary>
internal static class SimMath
{
    public static SimNumber Two(string name, SimNumber a, SimNumber b)
    {
        NumberKind kind = a.Kind;
        if (a.IsReal)
        {
            // A division by zero is infinity (1.$) for a real and gives the dividend for an integer: Rockwell's DIV page.
            double r = name switch
            {
                "+" => a.Real + b.Real,
                "-" => a.Real - b.Real,
                "*" => a.Real * b.Real,
                "/" => a.Real / b.Real,
                "MOD" when b.Real != 0 => a.Real % b.Real,
                "**" => Math.Pow(a.Real, b.Real),
                _ => throw Cannot(name),
            };
            return SimNumber.Of(r, kind == NumberKind.Double);
        }

        long i = name switch
        {
            "+" => unchecked(a.Integer + b.Integer),
            "-" => unchecked(a.Integer - b.Integer),
            "*" => unchecked(a.Integer * b.Integer),
            "/" => b.Integer == 0 ? a.Integer : b.Integer == -1 ? unchecked(-a.Integer) : a.Integer / b.Integer,
            "MOD" when b.Integer != 0 => b.Integer == -1 ? 0 : a.Integer % b.Integer,
            "**" => (long)Math.Pow(a.Integer, b.Integer),
            _ => throw Cannot(name),
        };
        return new SimNumber(NumberKind.Int64, i, 0).In(kind);
    }

    public static SimNumber One(string name, SimNumber a)
    {
        double x = a.AsDouble;
        if (name is "-" or "NEG" or "ABS" or "TRN")
        {
            return a.IsReal
                ? SimNumber.Of(name switch { "ABS" => Math.Abs(x), "TRN" => Math.Truncate(x), _ => -x }, a.Kind == NumberKind.Double)
                : new SimNumber(NumberKind.Int64, name switch { "ABS" => a.Integer < 0 ? unchecked(-a.Integer) : a.Integer, "TRN" => a.Integer, _ => unchecked(-a.Integer) }, 0).In(a.Kind);
        }

        if (name is "SQR" or "SQRT" && x < 0)
        {
            throw new SimCannotException("a square root of a negative number.");
        }

        if (name is "LN" or "LOG" && x <= 0)
        {
            throw new SimCannotException("a logarithm of zero or less.");
        }

        double r = name switch
        {
            "SQR" or "SQRT" => Math.Sqrt(x),
            "SIN" => Math.Sin(x),
            "COS" => Math.Cos(x),
            "TAN" => Math.Tan(x),
            "ASN" when Math.Abs(x) <= 1 => Math.Asin(x),
            "ACS" when Math.Abs(x) <= 1 => Math.Acos(x),
            "ATN" => Math.Atan(x),
            "LN" => Math.Log(x),
            "LOG" => Math.Log10(x),
            "DEG" => x * 180 / Math.PI,
            "RAD" => x * Math.PI / 180,
            _ => throw Cannot(name),
        };

        // A square root of an integer into an integer loses its fraction.
        return a.IsReal ? SimNumber.Of(r, a.Kind == NumberKind.Double) : SimNumber.Of((long)r).In(a.Kind);
    }

    private static SimCannotException Cannot(string name) => new(name is "MOD" ? "a MOD by zero." : $"{name} with these values.");
}

/// <summary>Reads a CPT or CMP expression, by the order of operations Logix documents.</summary>
internal sealed class ExpressionReader(string text)
{
    private static readonly string[][] Levels = [["OR"], ["XOR"], ["AND", "&"], ["=", "<>", "<=", ">=", "<", ">"], ["+", "-"], ["*", "/", "MOD"]];

    private static readonly HashSet<string> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        "ABS", "SQR", "SQRT", "SIN", "COS", "TAN", "ASN", "ACS", "ATN", "LN", "LOG", "DEG", "RAD", "TRN",
    };

    private int _at;

    public SimExpression ReadAll()
    {
        SimExpression all = Read(0);
        Skip();
        return _at == text.Length ? all : throw Unreadable();
    }

    private SimExpression Read(int level)
    {
        if (level == Levels.Length)
        {
            return Unary();
        }

        Skip();
        int start = _at;
        SimExpression left = Read(level + 1);
        while (Take(Levels[level]) is { } op)
        {
            SimExpression right = Read(level + 1);
            left = new SimOperation(op == "&" ? "AND" : op, left, right) { Text = text[start.._at].Trim() };
        }

        return left;
    }

    private SimExpression Unary()
    {
        Skip();
        int start = _at;
        return Take(["-"]) is not null ? new SimOperation("-", Unary()) { Text = text[start.._at].Trim() }
            : Take(["NOT"]) is not null ? new SimOperation("NOT", Unary()) { Text = text[start.._at].Trim() }
            : Power();
    }

    private SimExpression Power()
    {
        Skip();
        int start = _at;
        SimExpression left = Primary();
        while (Take(["**"]) is not null)
        {
            left = new SimOperation("**", left, Take(["-"]) is null ? Primary() : new SimOperation("-", Primary()));
            left.Text = text[start.._at].Trim();
        }

        return left;
    }

    private SimExpression Primary()
    {
        Skip();
        if (_at >= text.Length)
        {
            throw Unreadable();
        }

        int start = _at;
        char c = text[_at];
        if (c == '(')
        {
            _at++;
            SimExpression inner = Read(0);
            Close();
            return inner;
        }

        if (char.IsAsciiDigit(c) || c == '.')
        {
            bool based = false;
            while (_at < text.Length && (char.IsAsciiLetterOrDigit(text[_at]) || text[_at] is '_' or '.' or '#'
                || (text[_at] is '+' or '-' && !based && text[_at - 1] is 'e' or 'E' && _at - 1 > start)))
            {
                based |= text[_at] == '#';
                _at++;
            }

            return SimNumber.TryParse(text[start.._at], out SimNumber number) ? new SimLiteral(number) { Text = text[start.._at] } : throw Unreadable();
        }

        if (!RungParser.IsIdentStart(c))
        {
            throw Unreadable();
        }

        int end = _at;
        while (end < text.Length && RungParser.IsIdentPart(text[end]))
        {
            end++;
        }

        string word = text[start..end];
        int open = end;
        while (open < text.Length && char.IsWhiteSpace(text[open]))
        {
            open++;
        }

        if (open < text.Length && text[open] == '(')
        {
            if (!Functions.Contains(word))
            {
                throw new SimCannotException($"{word} in an expression is not simulated.");
            }

            _at = open + 1;
            SimExpression inner = Read(0);
            Close();
            return new SimOperation(word.ToUpperInvariant(), inner) { Text = text[start.._at] };
        }

        return SimPath.Read(text, ref _at) ?? throw Unreadable();
    }

    private string? Take(string[] operators)
    {
        Skip();
        foreach (string op in operators)
        {
            if (string.Compare(text, _at, op, 0, op.Length, StringComparison.OrdinalIgnoreCase) != 0)
            {
                continue;
            }

            int end = _at + op.Length;
            bool word = char.IsAsciiLetter(op[0]);
            if ((word && end < text.Length && RungParser.IsIdentPart(text[end]))
                || (op == "*" && end < text.Length && text[end] == '*'))
            {
                continue;
            }

            _at = end;
            return op;
        }

        return null;
    }

    private void Close()
    {
        Skip();
        if (_at >= text.Length || text[_at] != ')')
        {
            throw Unreadable();
        }

        _at++;
    }

    private void Skip()
    {
        while (_at < text.Length && char.IsWhiteSpace(text[_at]))
        {
            _at++;
        }
    }

    private SimCannotException Unreadable() => new($"\"{text}\" could not be read as an expression.");
}
