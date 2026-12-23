using LogicControl.Core.Logic;

namespace LogicControl.Core.Simulation;

/// <summary>One thing structured text does: an assignment, as <c>:=(tag,expression)</c>, or a call.</summary>
/// <param name="Line">The line it starts on.</param>
/// <param name="Guard">What has to be true for it to run: the IFs and CASEs around it.</param>
/// <param name="Unclear">Why it cannot be told from the guard alone, or null.</param>
internal sealed record StructuredLine(int Line, Condition Guard, Instruction Does, string? Unclear);

/// <summary>
/// Structured text as what it writes and when, for tracing. It runs nothing. The IFs and CASEs become
/// the same conditions a rung has, so that one explanation serves both. A routine that cannot be read
/// to its end gives nothing: half of it could leave out the ELSE that matters.
/// </summary>
internal sealed class StructuredLines
{
    private readonly string _text;
    private readonly List<Token> _tokens;
    private readonly List<StructuredLine> _lines = [];
    private readonly List<int> _starts = [0];
    private int _at;
    private int _loops;
    private bool _returned;

    private readonly record struct Token(int Start, int End, string Word)
    {
        public bool Is(string word) => string.Equals(Word, word, StringComparison.OrdinalIgnoreCase);
    }

    private StructuredLines(IReadOnlyList<string> lines)
    {
        _text = WithoutComments(string.Join('\n', lines.Select(l => l.TrimStart().StartsWith('#') ? string.Empty : l)));
        for (int i = 0; i < _text.Length; i++)
        {
            if (_text[i] == '\n')
            {
                _starts.Add(i + 1);
            }
        }

        _tokens = Tokens(_text);
    }

    /// <summary>What a routine does, in order, or null when it could not be read.</summary>
    public static IReadOnlyList<StructuredLine>? Read(IReadOnlyList<string> lines)
    {
        try
        {
            var reader = new StructuredLines(lines);
            reader.Statements([]);
            return reader._at == reader._tokens.Count ? reader._lines : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>What is assigned in a routine that <see cref="Read"/> could not make out, by line: that much is plain anyway.</summary>
    public static IEnumerable<(int Line, string Written)> Assigned(IReadOnlyList<string> lines)
    {
        StructuredLines reader;
        try
        {
            reader = new StructuredLines(lines);
        }
        catch (FormatException)
        {
            yield break;
        }

        for (int i = 1; i < reader._tokens.Count; i++)
        {
            if (reader._tokens[i].Word is not (":=" or "[:=]"))
            {
                continue;
            }

            int first = reader.StartOfName(i - 1);
            if (first >= 0 && reader.Slice(first, i) is var name && SimPath.Of(name) is not null)
            {
                yield return (reader.LineOf(first), name);
            }
        }
    }

    /// <summary>Back over the members and indexes of a name that ends at a token.</summary>
    private int StartOfName(int last)
    {
        while (last >= 0)
        {
            if (_tokens[last].Word == "]")
            {
                for (int depth = 1; depth > 0 && --last >= 0;)
                {
                    depth += _tokens[last].Word switch { "]" => 1, "[" => -1, _ => 0 };
                }

                last--;
            }
            else if (last >= 1 && _tokens[last - 1].Word == ".")
            {
                last -= 2;
            }
            else
            {
                return last;
            }
        }

        return -1;
    }

    private int LineOf(int token)
    {
        int line = _starts.BinarySearch(_tokens[token].Start);
        return line >= 0 ? line : ~line - 1;
    }

    // ------------------------------------------------------------------ statements

    private void Statements(List<Condition> guards, params string[] until)
    {
        while (_at < _tokens.Count && !until.Any(Next) && !(until.Contains("END_CASE") && IsLabel()))
        {
            Statement(guards);
        }
    }

    private void Statement(List<Condition> guards)
    {
        if (Take(";"))
        {
            return;
        }

        if (Take("IF"))
        {
            If(guards);
        }
        else if (Take("CASE"))
        {
            Case(guards);
        }
        else if (Next("FOR") || Next("WHILE") || Next("REPEAT"))
        {
            Loop(guards);
        }
        else if (Take("RETURN"))
        {
            _returned = true;
        }
        else if (!Take("EXIT"))
        {
            Simple(guards);
        }

        Expect(";");
    }

    private void If(List<Condition> guards)
    {
        var earlier = new List<Condition>();
        string test = Until("THEN");
        while (true)
        {
            Statements([.. guards, .. earlier, Of(test, true)], "ELSIF", "ELSE", "END_IF");
            earlier.Add(Of(test, false));
            if (!Take("ELSIF"))
            {
                break;
            }

            test = Until("THEN");
        }

        if (Take("ELSE"))
        {
            Statements([.. guards, .. earlier], "END_IF");
        }

        Expect("END_IF");
    }

    private void Case(List<Condition> guards)
    {
        string selector = Until("OF");
        var others = new List<Condition>();
        while (_at < _tokens.Count && !Next("ELSE") && !Next("END_CASE"))
        {
            var any = new List<Condition>();
            foreach (string label in Until(":").Split(','))
            {
                string[] range = label.Split("..");
                if (range.Length == 2)
                {
                    any.Add(Leaf("LIM", range[0], selector, range[1]));
                    others.Add(Condition.AnyOf([Leaf("LES", selector, range[0]), Leaf("GRT", selector, range[1])]));
                }
                else
                {
                    any.Add(Leaf("EQU", selector, label));
                    others.Add(Leaf("NEQ", selector, label));
                }
            }

            Statements([.. guards, Condition.AnyOf(any)], "ELSE", "END_CASE");
        }

        if (Take("ELSE"))
        {
            Statements([.. guards, .. others], "END_CASE");
        }

        Expect("END_CASE");
    }

    /// <summary>What is in a loop is listed, and said not to be followed: it runs with other indexes each time round.</summary>
    private void Loop(List<Condition> guards)
    {
        string kind = _tokens[_at++].Word.ToUpperInvariant();
        if (kind != "REPEAT")
        {
            Until("DO");
        }

        _loops++;
        Statements(guards, kind == "REPEAT" ? "UNTIL" : "END_" + kind);
        _loops--;
        if (kind == "REPEAT")
        {
            Expect("UNTIL");
            Until("END_REPEAT");
        }
        else
        {
            Expect("END_" + kind);
        }
    }

    private void Simple(List<Condition> guards)
    {
        int first = _at;
        int depth = 0;
        int assign = -1;
        while (_at < _tokens.Count && !(depth == 0 && Next(";")))
        {
            depth += Next("(") ? 1 : Next(")") ? -1 : 0;
            if (depth == 0 && assign < 0 && (Next(":=") || Next("[:=]")))
            {
                assign = _at;
            }

            _at++;
        }

        // Without its semicolon a statement has run into the next one.
        string said = Slice(first, _at);
        Instruction does;
        if (assign > first && assign + 1 < _at && SimPath.Of(Slice(first, assign)) is not null)
        {
            does = new Instruction(":=", [Slice(first, assign), Slice(assign + 1, _at)], _tokens[first].Start);
        }
        else
        {
            int open = said.IndexOf('(', StringComparison.Ordinal);
            if (assign >= 0 || open <= 0 || !said.EndsWith(')') || !said[..open].Trim().All(RungParser.IsIdentPart))
            {
                throw new FormatException(said);
            }

            does = new Instruction(said[..open].Trim(), [.. RungParser.SplitOperands(said[(open + 1)..^1])], _tokens[first].Start);
        }

        _lines.Add(new StructuredLine(LineOf(first), Condition.AllOf(guards), does,
            _loops > 0 ? "it is in a loop" : _returned ? "a RETURN before it may end the routine first" : null));
    }

    private bool IsLabel() => _at < _tokens.Count && (char.IsAsciiDigit(_tokens[_at].Word[0]) || Next("-")
        || (_at + 1 < _tokens.Count && _tokens[_at + 1].Word is ":" or "," or ".."));

    private bool Next(string word) => _at < _tokens.Count && _tokens[_at].Is(word);

    private bool Take(string word)
    {
        bool next = Next(word);
        _at += next ? 1 : 0;
        return next;
    }

    private void Expect(string word)
    {
        if (!Take(word))
        {
            throw new FormatException(word);
        }
    }

    /// <summary>The text up to a word, which is passed over.</summary>
    private string Until(string word)
    {
        int first = _at;
        while (!Next(word))
        {
            if (_at >= _tokens.Count || Next(";"))
            {
                throw new FormatException(word);
            }

            _at++;
        }

        string text = Slice(first, _at++);
        return text.Length > 0 ? text : throw new FormatException(word);
    }

    private string Slice(int first, int end) => end <= first ? string.Empty
        : string.Join(' ', _text[_tokens[first].Start.._tokens[end - 1].End].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // ------------------------------------------------------------------ expressions

    /// <summary>An expression as a condition, or with <paramref name="wanted"/> false as what makes it false.</summary>
    public static Condition Of(string expression, bool wanted)
    {
        try
        {
            return Of(SimExpression.Parse(expression), wanted);
        }
        catch (SimCannotException)
        {
            // Something it does not know, a call say. It is kept as a condition nobody can work out.
            return Leaf("CMP", wanted ? expression : $"NOT ({expression})");
        }
    }

    private static Condition Of(SimExpression e, bool wanted)
    {
        switch (e)
        {
            case SimPath:
                return Leaf(wanted ? "XIC" : "XIO", e.Text);

            case SimOperation { Name: "NOT" } not:
                return Of(not.Operands[0], !wanted);

            case SimOperation { Name: "AND" or "OR" } both:
            {
                IEnumerable<Condition> terms = both.Operands.Select(o => Of(o, wanted));
                return both.Name == "AND" == wanted ? Condition.AllOf(terms) : Condition.AnyOf(terms);
            }

            case SimOperation { IsComparison: true } compare:
            {
                string name = (compare.Name, wanted) switch
                {
                    ("=", true) or ("<>", false) => "EQU",
                    ("=", false) or ("<>", true) => "NEQ",
                    (">", true) or ("<=", false) => "GRT",
                    (">", false) or ("<=", true) => "LEQ",
                    ("<", true) or (">=", false) => "LES",
                    _ => "GEQ",
                };
                return Leaf(name, compare.Operands[0].Text, compare.Operands[1].Text);
            }

            default:
                return wanted ? Leaf("CMP", e.Text) : Leaf("EQU", e.Text, "0");
        }
    }

    private static ConditionLeaf Leaf(string name, params string[] operands) => new(new Instruction(name, [.. operands.Select(o => o.Trim())], -1));

    // ------------------------------------------------------------------ text

    private static List<Token> Tokens(string t)
    {
        var tokens = new List<Token>();
        int i = 0;
        while (i < t.Length)
        {
            if (char.IsWhiteSpace(t[i]))
            {
                i++;
                continue;
            }

            int start = i;
            if (RungParser.IsIdentStart(t[i]))
            {
                // A module's point has colons in it; a colon before = or a space ends the name.
                while (i < t.Length && (RungParser.IsIdentPart(t[i]) || (t[i] == ':' && i + 1 < t.Length && RungParser.IsIdentPart(t[i + 1]))))
                {
                    i++;
                }
            }
            else if (char.IsAsciiDigit(t[i]))
            {
                while (i < t.Length && (char.IsAsciiLetterOrDigit(t[i]) || t[i] is '_' or '#' || (t[i] == '.' && i + 1 < t.Length && char.IsAsciiDigit(t[i + 1]))))
                {
                    i++;
                }
            }
            else if (t[i] == '\'')
            {
                int close = t.IndexOf('\'', i + 1);
                i = close < 0 ? throw new FormatException("'") : close + 1;
            }
            else
            {
                string? two = new[] { "[:=]", ":=", "..", "<>", "<=", ">=", "**" }.FirstOrDefault(s => string.CompareOrdinal(t, i, s, 0, s.Length) == 0);
                i += two?.Length ?? 1;
            }

            tokens.Add(new Token(start, i, t[start..i]));
        }

        return tokens;
    }

    /// <summary>Comments blanked out, so that everything else stays where it was.</summary>
    private static string WithoutComments(string text)
    {
        char[] t = text.ToCharArray();
        int i = 0;
        while (i < t.Length)
        {
            string? end = i + 1 >= t.Length ? null : (t[i], t[i + 1]) switch { ('/', '/') => "\n", ('/', '*') => "*/", ('(', '*') => "*)", _ => null };
            if (t[i] == '\'')
            {
                int close = text.IndexOf('\'', i + 1);
                i = close < 0 ? t.Length : close + 1;
            }
            else if (end is null)
            {
                i++;
            }
            else
            {
                int stop = text.IndexOf(end, i + 2, StringComparison.Ordinal);
                stop = stop < 0 ? t.Length : end == "\n" ? stop : stop + 2;
                for (; i < stop; i++)
                {
                    t[i] = t[i] == '\n' ? '\n' : ' ';
                }
            }
        }

        return new string(t);
    }
}
