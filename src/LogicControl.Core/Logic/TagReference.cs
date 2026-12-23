namespace LogicControl.Core.Logic;

/// <summary>
/// Finds the tags an operand refers to.
///
/// <para>An operand can be a plain tag (<c>Start</c>), a member (<c>Timer1.DN</c>), an element
/// (<c>Recipe[Idx].Speed</c> - which also reads <c>Idx</c>), a module tag
/// (<c>Local:3:I.Data.0</c>), a literal (<c>100</c>, <c>16#FF</c>, <c>1.5e3</c>) or an expression
/// (<c>(A + B) * ABS(C)</c>). What comes back is each tag's <i>base</i> name - the part before the
/// first dot or bracket - because that is what a tag is declared as.</para>
/// </summary>
public static class TagReference
{
    /// <summary>Expression functions and operators that look like identifiers but are not tags.</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "ABS", "ACS", "ASN", "ATN", "COS", "DEG", "FRD", "LN", "LOG", "RAD", "SIN", "SQR", "SQRT",
        "TAN", "TOD", "TRN", "AND", "OR", "XOR", "NOT", "MOD",

        // Structured text keywords, so the same scanner serves ST lines.
        "IF", "THEN", "ELSIF", "ELSE", "END_IF", "CASE", "OF", "END_CASE", "FOR", "TO", "BY", "DO",
        "END_FOR", "WHILE", "END_WHILE", "REPEAT", "UNTIL", "END_REPEAT", "EXIT", "RETURN",
        "TRUE", "FALSE",
    };

    /// <summary>
    /// The base names of every tag the text mentions, in order of appearance. Literals, function
    /// names, member names after a dot and the digits of radix numbers are left out.
    /// </summary>
    public static IReadOnlyList<string> BaseNames(string? text)
    {
        var names = new List<string>();
        if (string.IsNullOrWhiteSpace(text) || text.Trim() == "?")
        {
            return names;
        }

        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];

            if (c == '\'')
            {
                // A string literal - skip to its close.
                int end = text.IndexOf('\'', i + 1);
                i = end < 0 ? text.Length : end + 1;
                continue;
            }

            if (!RungParser.IsIdentStart(c))
            {
                i++;
                continue;
            }

            char before = i > 0 ? text[i - 1] : ' ';
            int start = i;

            // Module tags carry colons: Local:3:I, Rack1:O. They are one name.
            while (i < text.Length && (RungParser.IsIdentPart(text[i]) || text[i] == ':'))
            {
                i++;
            }

            string word = text[start..i].TrimEnd(':');

            // Member after a dot, the letters of 16#FF, the exponent of 1.5e3: not tags.
            if (before == '.' || before == '#' || char.IsAsciiDigit(before))
            {
                continue;
            }

            // Assignment in ST is ':=' - a word ending in ':' that is followed by '=' lost that colon above.
            int next = i;
            while (next < text.Length && char.IsWhiteSpace(text[next]))
            {
                next++;
            }

            bool isCall = next < text.Length && text[next] == '(';
            if (isCall || Reserved.Contains(word) || word.Length == 0)
            {
                continue;
            }

            names.Add(word);
        }

        return names;
    }

    /// <summary>
    /// Every tag the text mentions with its whole path - <c>Robot.Slot[1].Ready</c>, not just
    /// <c>Robot</c> - in order of appearance, an index's own tags after the tag they index. Spaces
    /// are dropped, so two spellings of one operand compare equal.
    /// </summary>
    public static IReadOnlyList<TagSpan> FullNames(string? text)
    {
        var spans = new List<TagSpan>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return spans;
        }

        // BaseNames decides what is a tag; this finds each one again and reads on past it.
        int from = 0;
        foreach (string name in BaseNames(text))
        {
            int at = IndexOfName(text, name, from);
            if (at < 0)
            {
                continue;
            }

            from = at + name.Length;
            int end = EndOfPath(text, from);
            spans.Add(new TagSpan(string.Concat(text[at..end].Where(c => !char.IsWhiteSpace(c))), name, at, end - at));
        }

        return spans;
    }

    /// <summary>The innermost tag whose text covers character <paramref name="index"/> - what a click in a line of structured text means.</summary>
    public static TagSpan? At(string? text, int index) =>
        FullNames(text).Where(s => index >= s.Start && index < s.Start + s.Length).MinBy(s => s.Length);

    /// <summary>
    /// Whether two paths of one tag can mean the same data: equal, or one inside the other
    /// (<c>Robot</c> and <c>Robot.Ready</c>). An index that is a tag can be any element, so
    /// <c>Alarm[Idx]</c> overlaps <c>Alarm[3]</c>.
    /// </summary>
    public static bool Overlaps(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        List<string> x = Steps(a);
        List<string> y = Steps(b);
        for (int i = 0; i < Math.Min(x.Count, y.Count); i++)
        {
            bool index = x[i][0] == '[' && y[i][0] == '[';
            if (!string.Equals(x[i], y[i], StringComparison.OrdinalIgnoreCase) && !(index && (IsVariable(x[i]) || IsVariable(y[i]))))
            {
                return false;
            }
        }

        return true;

        static bool IsVariable(string step) => step.Any(char.IsAsciiLetter);
    }

    /// <summary>"Rack[2,Idx].Data.3" as "Rack", "[2,Idx]", ".Data", ".3".</summary>
    internal static List<string> Steps(string path)
    {
        var steps = new List<string>();
        int start = 0, depth = 0;
        for (int i = 0; i < path.Length; i++)
        {
            char c = path[i];
            if (depth == 0 && i > start && (c == '.' || c == '['))
            {
                steps.Add(path[start..i]);
                start = i;
            }

            depth += c == '[' ? 1 : c == ']' ? -1 : 0;
        }

        if (start < path.Length)
        {
            steps.Add(path[start..]);
        }

        return steps;
    }

    private static int IndexOfName(string text, string name, int from)
    {
        for (int at = text.IndexOf(name, from, StringComparison.Ordinal); at >= 0; at = text.IndexOf(name, at + 1, StringComparison.Ordinal))
        {
            int end = at + name.Length;
            bool startsWord = at == 0 || !(RungParser.IsIdentPart(text[at - 1]) || text[at - 1] is '.' or '#' or ':');
            if (startsWord && (end == text.Length || !RungParser.IsIdentPart(text[end])))
            {
                return at;
            }
        }

        return -1;
    }

    private static int EndOfPath(string text, int i)
    {
        while (i < text.Length)
        {
            if (text[i] == '.' && i + 1 < text.Length && (RungParser.IsIdentPart(text[i + 1]) || text[i + 1] == '['))
            {
                i++;
                while (i < text.Length && RungParser.IsIdentPart(text[i]))
                {
                    i++;
                }
            }
            else if (text[i] == '[')
            {
                int depth = 0, at = i;
                for (; at < text.Length; at++)
                {
                    depth += text[at] == '[' ? 1 : text[at] == ']' ? -1 : 0;
                    if (depth == 0)
                    {
                        break;
                    }
                }

                if (at == text.Length)
                {
                    return i;
                }

                i = at + 1;
            }
            else
            {
                break;
            }
        }

        return i;
    }

    /// <summary>
    /// For a module tag, the prefix that identifies the module; otherwise null.
    ///
    /// <para>Remote modules are named: <c>VFD_101:I</c> is module VFD_101. Modules in the local
    /// chassis are not - <c>Local:3:I</c> is whatever sits in slot 3 - and modules in a remote rack
    /// that are not rack-optimized are <c>Rack1:3:I</c>, slot 3 under adapter Rack1. So the prefix
    /// is the name, plus the slot when the second segment is a number: "VFD_101", "Local:3",
    /// "Rack1:3". <c>Analysis.ModuleTags</c> maps a module to the same prefix.</para>
    /// </summary>
    public static string? ModuleOf(string baseName)
    {
        int colon = baseName.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            return null;
        }

        string name = baseName[..colon];
        int next = baseName.IndexOf(':', colon + 1);
        string second = next < 0 ? baseName[(colon + 1)..] : baseName[(colon + 1)..next];
        return second.Length > 0 && second.All(char.IsAsciiDigit) ? $"{name}:{second}" : name;
    }
}

/// <summary>A tag named in a piece of logic: its whole path, its base name, and where in the text it stands.</summary>
public sealed record TagSpan(string Path, string BaseName, int Start, int Length);
