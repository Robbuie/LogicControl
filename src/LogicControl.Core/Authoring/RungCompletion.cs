using System.Globalization;
using LogicControl.Core.Logic;

namespace LogicControl.Core.Authoring;

/// <summary>One thing that can go where the caret is.</summary>
/// <param name="Text">What is put in.</param>
/// <param name="Detail">Its type, or what an instruction takes.</param>
/// <param name="CaretBack">How far before the end of it the caret goes: between an instruction's parentheses.</param>
public sealed record CompletionItem(string Text, string Detail, string? Description = null, int CaretBack = 0)
{
    /// <summary>Nothing more is expected after it: not a structure that still needs its member.</summary>
    public bool IsWhole { get; init; }
}

/// <summary>What fits at a caret, and the stretch of text it takes the place of.</summary>
/// <param name="Hint">The operand being typed: "TON: Preset".</param>
public sealed record CompletionList(int Start, int Length, string Hint, IReadOnlyList<CompletionItem> Items)
{
    public static CompletionList None { get; } = new(0, 0, string.Empty, []);
}

/// <summary>
/// What can be typed next in a rung's neutral text: an instruction between instructions, a tag in an
/// operand, a member after a dot, a routine in a JSR. Only names that are declared are offered.
/// </summary>
public static class RungCompletion
{
    public const int Limit = 50;

    /// <param name="scope">What the rung can see.</param>
    /// <param name="points">I/O points by their full name, which no tag declares.</param>
    /// <param name="describe">What a tag or member is described as.</param>
    public static CompletionList At(string? text, int caret, RungScope scope, IEnumerable<string>? points = null, Func<string, string?>? describe = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        text ??= string.Empty;
        caret = Math.Clamp(caret, 0, text.Length);
        if (Where(text, caret) is not { } at)
        {
            return CompletionList.None;
        }

        if (at.Mnemonic is null)
        {
            return Instructions(text, caret, scope);
        }

        InstructionShape? shape = scope.ShapeOf(at.Mnemonic);
        string hint = shape is null ? at.Mnemonic : $"{at.Mnemonic}: {shape.NameOf(at.Operand)}";
        if (at.Operand == 0 && at.Mnemonic.Equals("JSR", StringComparison.OrdinalIgnoreCase))
        {
            (int start, int length, string typed) = Word(text, caret);
            return new(start, length, hint, Pick(scope.Routines.Select(r => new CompletionItem(r, "routine") { IsWhole = true }), typed, null));
        }

        if (InstructionCatalog.RoleOf(new Instruction(at.Mnemonic, at.Before, 0), at.Operand) == OperandRole.NotATag)
        {
            return CompletionList.None;
        }

        return Tags(text, caret, scope, points ?? [], describe, hint, Wanted(at.Mnemonic, at.Operand));
    }

    /// <summary>What fits where a tag alone is typed, as in a replace box.</summary>
    public static CompletionList ForTag(string? text, int caret, RungScope scope, IEnumerable<string>? points = null, Func<string, string?>? describe = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        text ??= string.Empty;
        return Tags(text, Math.Clamp(caret, 0, text.Length), scope, points ?? [], describe, string.Empty, null);
    }

    // ------------------------------------------------------------------ where the caret is

    private sealed record Place(string? Mnemonic, int Operand, IReadOnlyList<string> Before);

    /// <summary>The instruction and operand the caret is in; no mnemonic between instructions; null inside a string.</summary>
    private static Place? Where(string text, int caret)
    {
        int i = 0;
        while (i < caret)
        {
            if (!RungParser.IsIdentStart(text[i]))
            {
                i++;
                continue;
            }

            int name = i;
            while (i < caret && RungParser.IsIdentPart(text[i]))
            {
                i++;
            }

            string mnemonic = text[name..i];
            while (i < caret && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            if (i >= caret || text[i] != '(')
            {
                continue;
            }

            int depth = 0;
            int operand = 0;
            int from = i + 1;
            bool quoted = false;
            var before = new List<string>();
            for (; i < caret; i++)
            {
                char c = text[i];
                quoted ^= c == '\'';
                if (quoted)
                {
                    continue;
                }

                depth += c is '(' or '[' ? 1 : c is ')' or ']' ? -1 : 0;
                if (depth == 0)
                {
                    break;
                }

                if (c == ',' && depth == 1)
                {
                    before.Add(text[from..i].Trim());
                    from = i + 1;
                    operand++;
                }
            }

            if (i >= caret)
            {
                before.Add(string.Empty);
                return quoted ? null : new Place(mnemonic, operand, before);
            }

            i++;
        }

        return new Place(null, 0, []);
    }

    /// <summary>The name around the caret, with a '?' it takes the place of.</summary>
    private static (int Start, int Length, string Typed) Word(string text, int caret)
    {
        int start = caret;
        while (start > 0 && RungParser.IsIdentPart(text[start - 1]))
        {
            start--;
        }

        int end = caret;
        while (end < text.Length && RungParser.IsIdentPart(text[end]))
        {
            end++;
        }

        string typed = text[start..caret];
        if (end < text.Length && text[end] == '?')
        {
            end++;
        }
        else if (start > 0 && text[start - 1] == '?')
        {
            start--;
        }

        return (start, end - start, typed);
    }

    // ------------------------------------------------------------------ what fits

    private static CompletionList Instructions(string text, int caret, RungScope scope)
    {
        (int start, int length, string typed) = Word(text, caret);

        // One that already has its operands only changes its name.
        bool called = text[(start + length)..].TrimStart().StartsWith('(');
        IEnumerable<CompletionItem> all = InstructionSignatures.All.Concat(scope.AddOns)
            .DistinctBy(s => s.Mnemonic, StringComparer.OrdinalIgnoreCase)
            .Select(s => new CompletionItem(
                called ? s.Mnemonic : s.Mnemonic + "()",
                string.Join(", ", s.OperandNames),
                s.Summary,
                called || (s.OperandNames.Count == 0 && s.VariableTail is null) ? 0 : 1) { IsWhole = true });
        return new(start, length, "Instruction", Pick(all, typed, null));
    }

    private static CompletionList Tags(
        string text, int caret, RungScope scope, IEnumerable<string> points, Func<string, string?>? describe, string hint, string? wanted)
    {
        (int start, int length, string typed) = Word(text, caret);
        int path = PathStart(text, start);
        string before = string.Concat(text[path..start].Where(c => !char.IsWhiteSpace(c)));

        if (before.EndsWith('.') && !before.Contains(':', StringComparison.Ordinal))
        {
            string parent = before[..^1];
            string? type = TypeOf(parent, scope, 0);
            var members = new List<CompletionItem>();
            foreach (string m in scope.MembersOf(type) ?? [])
            {
                members.Add(new CompletionItem(m, scope.MemberType(type, m) ?? string.Empty) { IsWhole = Fits(scope.MemberType(type, m), wanted) });
            }

            if (LogixTypes.BitsOf(type) is int bits && describe is not null)
            {
                // Bits are offered when somebody has said what they are; 0 to 31 by themselves help nobody.
                string? whole = describe(parent);
                for (int b = 0; b < bits; b++)
                {
                    string bit = b.ToString(CultureInfo.InvariantCulture);
                    if (describe($"{parent}.{bit}") is { } about && about != whole)
                    {
                        members.Add(new CompletionItem(bit, "BOOL", about) { IsWhole = true });
                    }
                }
            }

            return new(start, length, hint, Describe(Pick(members, typed, wanted, inOrder: true), describe, parent + "."));
        }

        // An I/O point is one name with colons and dots in it, so it is matched and put in whole.
        string point = before + typed;
        if (before.Length > 0)
        {
            IEnumerable<CompletionItem> io = points
                .Where(p => p.StartsWith(point, StringComparison.OrdinalIgnoreCase) && p.Length > point.Length)
                .Order(StringComparer.OrdinalIgnoreCase).Take(Limit).Select(p => new CompletionItem(p, "I/O"));
            return before.Contains(':', StringComparison.Ordinal)
                ? new(path, start + length - path, hint, Describe([.. io], describe, string.Empty))
                : CompletionList.None;
        }

        if (typed.Length > 0 && !RungParser.IsIdentStart(typed[0]))
        {
            return CompletionList.None;
        }

        IEnumerable<CompletionItem> tags = scope.Tags.Select(t => new CompletionItem(t.Name, t.Type ?? "alias") { IsWhole = Fits(t.Type, wanted) });
        if (typed.Length > 0)
        {
            tags = tags.Concat(points.Select(p => new CompletionItem(p, "I/O")));
        }

        return new(start, length, hint, Describe(Pick(tags, typed, wanted), describe, string.Empty));
    }

    private static bool Fits(string? type, string? wanted) =>
        wanted is null ? LogixTypes.IsAtomic(type) : wanted.Equals(type, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<CompletionItem> Describe(IReadOnlyList<CompletionItem> items, Func<string, string?>? describe, string prefix) =>
        describe is null ? items : [.. items.Select(i => i with { Description = i.Description ?? OneLine(describe(prefix + i.Text)) })];

    private static string? OneLine(string? text) =>
        text is null ? null : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Those that start with what is typed, then those with it further in; of either, the type the operand takes first.</summary>
    private static IReadOnlyList<CompletionItem> Pick(IEnumerable<CompletionItem> items, string typed, string? wanted, bool inOrder = false)
    {
        IOrderedEnumerable<(CompletionItem Item, int At)> found = items
            .Select(i => (Item: i, At: i.Text.IndexOf(typed, StringComparison.OrdinalIgnoreCase)))
            .Where(i => i.At >= 0)
            .OrderBy(i => i.At > 0)
            .ThenBy(i => wanted is not null && !i.Item.Detail.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        return [.. (inOrder ? found : found.ThenBy(i => i.Item.Text, StringComparer.OrdinalIgnoreCase)).Take(Limit).Select(i => i.Item)];
    }

    /// <summary>The data type an operand is mostly given, or null when it takes many.</summary>
    private static string? Wanted(string mnemonic, int operand) => (mnemonic.ToUpperInvariant(), operand) switch
    {
        ("XIC" or "XIO" or "OTE" or "OTL" or "OTU" or "ONS", 0) or ("OSR" or "OSF", _) => "BOOL",
        ("TON" or "TOF" or "RTO", 0) => "TIMER",
        ("CTU" or "CTD", 0) => "COUNTER",
        ("BSL" or "BSR", 1) or ("FFL" or "FFU" or "LFL" or "LFU", 2) => "CONTROL",
        ("MSG", 0) => "MESSAGE",

        // An Add-On's first operand is its own instance.
        (_, 0) when InstructionSignatures.Find(mnemonic) is null && !InstructionCatalog.IsKnown(mnemonic) => mnemonic,
        _ => null,
    };

    // ------------------------------------------------------------------ paths

    /// <summary>Back from a name over the dots, colons and indexes it is a part of.</summary>
    private static int PathStart(string text, int at)
    {
        while (at > 0)
        {
            char c = text[at - 1];
            if (RungParser.IsIdentPart(c) || c is '.' or ':')
            {
                at--;
            }
            else if (c == ']')
            {
                int depth = 0;
                int i = at - 1;
                for (; i >= 0; i--)
                {
                    depth += text[i] == ']' ? 1 : text[i] == '[' ? -1 : 0;
                    if (depth == 0)
                    {
                        break;
                    }
                }

                if (i < 0)
                {
                    break;
                }

                at = i;
            }
            else
            {
                break;
            }
        }

        return at;
    }

    /// <summary>The type of <c>Cell.Drives[2]</c>, through aliases; null when it cannot be told.</summary>
    private static string? TypeOf(string path, RungScope scope, int depth)
    {
        List<string> steps = TagReference.Steps(path);
        if (depth > 8 || steps.Count == 0 || !scope.TryFindTag(steps[0], out string? type))
        {
            return null;
        }

        if (scope.AliasOf(steps[0]) is { } target)
        {
            type = TypeOf(string.Concat(target.Where(c => !char.IsWhiteSpace(c))), scope, depth + 1);
        }

        foreach (string step in steps.Skip(1).Where(s => s[0] == '.'))
        {
            type = scope.MemberType(type, step[1..]);
        }

        return type;
    }
}
