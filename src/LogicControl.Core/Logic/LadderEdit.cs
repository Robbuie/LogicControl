namespace LogicControl.Core.Logic;

/// <summary>A rung's text after a change, and what is picked on it then.</summary>
public sealed record LadderChange(string Text, LadderSelection Selection);

/// <summary>
/// Changes to a rung made on its drawing. Each takes the neutral text and what is picked, and gives
/// the new text with everything else on the rung exactly as it was written; null when it does not apply.
/// </summary>
public static class LadderEdit
{
    /// <summary>
    /// Puts <paramref name="logic"/> - one or more instructions or branches - in the picked gap, or
    /// beside what is picked. The selection is then what was put in.
    /// </summary>
    public static LadderChange? Insert(string text, LadderSelection selection, string logic, bool before = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(logic);
        logic = logic.Trim().TrimEnd(';').TrimEnd();
        LadderRung added = LadderParser.Parse(logic);
        if (!added.IsValid || added.Root.Items.Count == 0 || logic.Contains(';', StringComparison.Ordinal) || !LadderPlaces.IsOn(LadderParser.Parse(text), selection))
        {
            return null;
        }

        int at = before ? selection.Start : selection.End;
        return new(text[..at] + logic + text[at..], new(at, at + logic.Length, added.Root.Items is [LadderInstruction { Instruction.Operands.Count: > 0 }] ? 0 : -1));
    }

    /// <summary>
    /// Takes out what is picked; for the gap in an empty leg, that leg. A leg whose last instruction
    /// goes stays as a bare wire, as in Studio 5000, until it is taken out itself.
    /// </summary>
    public static LadderChange? Delete(string text, LadderSelection selection)
    {
        ArgumentNullException.ThrowIfNull(text);
        LadderRung rung = LadderParser.Parse(text);
        IReadOnlyList<LadderPlaces.Place> path = LadderPlaces.Locate(rung, selection);
        if (path.Count == 0)
        {
            return null;
        }

        if (selection.IsSpot)
        {
            return path.Count > 1 && path[^1].Series.Items.Count == 0 ? DeleteLeg(text, path) : null;
        }

        int start = selection.Start;
        int end = selection.End;
        while (start > 0 && char.IsWhiteSpace(text[start - 1]))
        {
            start--;
        }

        while (end < text.Length && char.IsWhiteSpace(text[end]))
        {
            end++;
        }

        return new(text[..start] + text[end..], LadderSelection.Spot(start));
    }

    private static LadderChange DeleteLeg(string text, IReadOnlyList<LadderPlaces.Place> path)
    {
        LadderSeries leg = path[^1].Series;
        var branch = (LadderBranch)path[^2].Series.Items[path[^2].First];
        if (branch.Legs.Count <= 2)
        {
            // One leg is no branch: what is on it goes on the wire.
            string kept = string.Concat(branch.Legs.Where(l => !ReferenceEquals(l, leg)).Select(l => text[l.Start..l.End].Trim()));
            string joined = text[..branch.Start] + kept + text[branch.End..];
            return kept.Length > 0
                ? new(joined, new(branch.Start, branch.Start + kept.Length))
                : new(joined, LadderPlaces.AtCaret(LadderParser.Parse(joined), joined, branch.Start));
        }

        bool first = ReferenceEquals(leg, branch.Legs[0]);
        string shorter = first ? text[..leg.Start] + text[(leg.End + 1)..] : text[..(leg.Start - 1)] + text[leg.End..];
        return new(shorter, new(branch.Start, branch.End - (text.Length - shorter.Length)));
    }

    /// <summary>Puts a branch around what is picked, with the new empty leg under it picked; in a gap, a branch of two empty legs.</summary>
    public static LadderChange? Branch(string text, LadderSelection selection)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!LadderPlaces.IsOn(LadderParser.Parse(text), selection))
        {
            return null;
        }

        string inside = text[selection.Start..selection.End];
        int leg = selection.Start + 1 + (selection.IsSpot ? 0 : inside.Length + 1);
        return new(text[..selection.Start] + "[" + inside + ",]" + text[selection.End..], LadderSelection.Spot(leg));
    }

    /// <summary>Adds an empty leg under the one the selection is in, or at the bottom of the branch that is picked.</summary>
    public static LadderChange? AddLeg(string text, LadderSelection selection)
    {
        ArgumentNullException.ThrowIfNull(text);
        LadderRung rung = LadderParser.Parse(text);
        LadderSeries? above = LadderPlaces.Nodes(rung, selection) is [LadderBranch picked]
            ? picked.Legs[^1]
            : LadderPlaces.Locate(rung, selection) is { Count: > 1 } path ? path[^1].Series : null;
        return above is null ? null : new(text[..above.End] + "," + text[above.End..], LadderSelection.Spot(above.End + 1));
    }

    /// <summary>Where the picked operand stands in the text, without the spaces around it; null when none is picked.</summary>
    public static (int Start, int End)? OperandAt(string text, LadderSelection selection)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (LadderPlaces.Instruction(LadderParser.Parse(text), selection) is not { } node
            || selection.Operand < 0 || selection.Operand >= node.Instruction.Operands.Count)
        {
            return null;
        }

        (int start, int end) = RungParser.OperandRanges(text, node.Instruction).ElementAt(selection.Operand);
        while (start < end && char.IsWhiteSpace(text[start]))
        {
            start++;
        }

        while (end > start && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        return (start, end);
    }

    /// <summary>Writes the picked operand. Null when <paramref name="value"/> would not be read back as one operand.</summary>
    public static LadderChange? SetOperand(string text, LadderSelection selection, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        value = value.Trim();
        if (value.Length == 0)
        {
            value = "?";
        }

        if (OperandAt(text, selection) is not { } at)
        {
            return null;
        }

        int before = LadderPlaces.Instruction(LadderParser.Parse(text), selection)!.Instruction.Operands.Count;
        string changed = text[..at.Start] + value + text[at.End..];
        var now = selection with { End = selection.End + value.Length - (at.End - at.Start) };
        return LadderPlaces.Instruction(LadderParser.Parse(changed), now) is { Instruction.Operands: var operands }
            && operands.Count == before && operands[selection.Operand] == value
            ? new(changed, now)
            : null;
    }
}
