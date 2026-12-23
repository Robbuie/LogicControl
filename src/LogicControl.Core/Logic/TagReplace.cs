namespace LogicControl.Core.Logic;

/// <summary>
/// Puts one tag in the place of another in a rung's neutral text: <c>M101</c> by <c>M102</c>, with
/// every member after it, or one member by another. Whole names only, and only where an operand is a
/// tag: a routine or instruction that shares the name is left alone, and so is the rest of the text.
/// </summary>
public static class TagReplace
{
    /// <summary>The text is one tag, or a part of one, and nothing else.</summary>
    public static bool IsTag(string? text)
    {
        // As written: "bad name" is two names, not one with a space in it.
        string bare = (text ?? string.Empty).Trim();
        return TagReference.FullNames(bare).FirstOrDefault() is { Start: 0 } span && span.Length == bare.Length;
    }

    /// <summary>The rung with <paramref name="from"/> replaced, and how many times it was.</summary>
    public static (string Text, int Count) In(string text, string from, string to)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!IsTag(from) || !IsTag(to))
        {
            return (text, 0);
        }

        string path = Bare(from);
        string put = Bare(to);
        var found = new SortedDictionary<int, int>();
        foreach (Instruction instruction in RungParser.Parse(text))
        {
            int operand = 0;
            foreach ((int start, int end) in RungParser.OperandRanges(text, instruction))
            {
                if (InstructionCatalog.RoleOf(instruction, operand++) == OperandRole.NotATag)
                {
                    continue;
                }

                foreach (TagSpan span in TagReference.FullNames(text[start..end]))
                {
                    if (span.Path.StartsWith(path, StringComparison.OrdinalIgnoreCase)
                        && (span.Path.Length == path.Length || span.Path[path.Length] is '.' or '['))
                    {
                        int at = start + span.Start;
                        found[at] = LengthOf(text, at, path.Length);
                    }
                }
            }
        }

        // From the right, so that the places still to do stay where they are.
        string changed = text;
        foreach ((int at, int length) in found.Reverse())
        {
            changed = changed[..at] + put + changed[(at + length)..];
        }

        return (changed, found.Count);
    }

    /// <summary>How much text <paramref name="characters"/> of a path take up, spaces between them included.</summary>
    private static int LengthOf(string text, int at, int characters)
    {
        int i = at;
        while (characters > 0)
        {
            characters -= char.IsWhiteSpace(text[i++]) ? 0 : 1;
        }

        return i - at;
    }

    private static string Bare(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
}
