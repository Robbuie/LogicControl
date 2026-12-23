namespace LogicControl.Core.Logic;

/// <summary>
/// What is picked on a drawn rung, as a stretch of its text: whole instructions and branches side by
/// side in one series, or - when it has no length - the gap between two of them.
/// </summary>
/// <param name="Operand">The operand picked within a single instruction, or -1.</param>
public readonly record struct LadderSelection(int Start, int End, int Operand = -1)
{
    public bool IsSpot => Start == End;

    public static LadderSelection Spot(int position) => new(position, position);

    public static LadderSelection Of(LadderNode node, int operand = -1)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new(node.Start, node.End, operand);
    }
}

public enum LadderStep
{
    Left,
    Right,
    Up,
    Down,
}

/// <summary>Finds what a <see cref="LadderSelection"/> covers, and what is beside it.</summary>
public static class LadderPlaces
{
    /// <summary>A series and the items of it that are covered; for a gap, <c>Last</c> is one less than <c>First</c>.</summary>
    internal readonly record struct Place(LadderSeries Series, int First, int Last)
    {
        public bool IsSpot => Last < First;
    }

    /// <summary>The series the selection is in, after those it is nested in, outermost first; empty when it is not on the rung.</summary>
    internal static IReadOnlyList<Place> Locate(LadderRung rung, LadderSelection selection)
    {
        ArgumentNullException.ThrowIfNull(rung);
        var path = new List<Place>();
        return Locate(rung.Root, selection, path) ? path : [];
    }

    private static bool Locate(LadderSeries series, LadderSelection selection, List<Place> path)
    {
        IReadOnlyList<LadderNode> items = series.Items;
        int at = path.Count;
        if (selection.IsSpot)
        {
            for (int i = 0; i <= items.Count; i++)
            {
                if (series.SpotAt(i) == selection.Start)
                {
                    path.Add(new Place(series, i, i - 1));
                    return true;
                }
            }
        }
        else
        {
            int first = Index(items, n => n.Start == selection.Start);
            int last = Index(items, n => n.End == selection.End);
            if (first >= 0 && last >= first)
            {
                path.Add(new Place(series, first, last));
                return true;
            }
        }

        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is LadderBranch branch)
            {
                path.Add(new Place(series, i, i));
                if (branch.Legs.Any(l => Locate(l, selection, path)))
                {
                    return true;
                }

                path.RemoveRange(at, path.Count - at);
            }
        }

        return false;
    }

    private static int Index(IReadOnlyList<LadderNode> items, Func<LadderNode, bool> wanted)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (wanted(items[i]))
            {
                return i;
            }
        }

        return -1;
    }

    public static bool IsOn(LadderRung rung, LadderSelection selection) => Locate(rung, selection).Count > 0;

    /// <summary>The instructions and branches picked; none for a gap.</summary>
    public static IReadOnlyList<LadderNode> Nodes(LadderRung rung, LadderSelection selection) =>
        Locate(rung, selection) is { Count: > 0 } path ? [.. path[^1].Series.Items.Skip(path[^1].First).Take(path[^1].Last - path[^1].First + 1)] : [];

    /// <summary>The gap just after what is picked.</summary>
    public static LadderSelection After(LadderRung rung, LadderSelection selection) =>
        Locate(rung, selection) is { Count: > 0 } path ? LadderSelection.Spot(path[^1].Series.SpotAt(path[^1].Last + 1)) : selection;

    /// <summary>The one instruction picked, or null.</summary>
    public static LadderInstruction? Instruction(LadderRung rung, LadderSelection selection) =>
        Nodes(rung, selection) is [LadderInstruction one] ? one : null;

    /// <summary>What is directly before or after a gap, or null at the end of the wire.</summary>
    public static LadderNode? Beside(LadderRung rung, LadderSelection spot, bool after)
    {
        if (Locate(rung, spot) is not { Count: > 0 } path || !path[^1].IsSpot)
        {
            return null;
        }

        int index = after ? path[^1].First : path[^1].Last;
        IReadOnlyList<LadderNode> items = path[^1].Series.Items;
        return index >= 0 && index < items.Count ? items[index] : null;
    }

    /// <summary>The first operand still to be filled in, or null.</summary>
    public static LadderSelection? FirstUnknown(LadderRung rung)
    {
        ArgumentNullException.ThrowIfNull(rung);
        return All(rung.Root).SelectMany(s => s.Items).OfType<LadderInstruction>().Where(i => i.Instruction.Operands.Contains("?"))
            .OrderBy(i => i.Start).Select(i => (LadderSelection?)LadderSelection.Of(i, i.Instruction.Operands.ToList().IndexOf("?"))).FirstOrDefault();
    }

    /// <summary>The gap in front of the outputs a rung ends in: where another condition goes.</summary>
    public static LadderSelection BeforeOutputs(LadderRung rung, Func<string, InstructionShape?> shapes)
    {
        ArgumentNullException.ThrowIfNull(rung);
        int at = rung.Root.Items.Count;
        while (at > 0 && IsOutput(rung.Root.Items[at - 1], shapes))
        {
            at--;
        }

        return LadderSelection.Spot(rung.Root.SpotAt(at));
    }

    /// <summary>An output, or a branch of nothing else.</summary>
    public static bool IsOutput(LadderNode node, Func<string, InstructionShape?> shapes)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        return node switch
        {
            LadderInstruction i => shapes(i.Instruction.Mnemonic) is not { IsCondition: true },
            LadderBranch b => b.Legs.All(l => l.Items.Count > 0 && l.Items.All(n => IsOutput(n, shapes))),
            _ => false,
        };
    }

    /// <summary>What a caret in the text is on: the instruction and operand around it, or the nearest gap.</summary>
    public static LadderSelection AtCaret(LadderRung rung, string text, int caret)
    {
        ArgumentNullException.ThrowIfNull(rung);
        ArgumentNullException.ThrowIfNull(text);
        foreach (LadderInstruction node in All(rung.Root).SelectMany(s => s.Items).OfType<LadderInstruction>())
        {
            if (caret > node.Start && caret < node.End)
            {
                int operand = 0;
                foreach ((_, int end) in RungParser.OperandRanges(text, node.Instruction))
                {
                    if (caret <= end)
                    {
                        break;
                    }

                    operand++;
                }

                return LadderSelection.Of(node, node.Instruction.Operands.Count == 0 ? -1 : Math.Min(operand, node.Instruction.Operands.Count - 1));
            }
        }

        return LadderSelection.Spot(All(rung.Root)
            .SelectMany(s => Enumerable.Range(0, s.Items.Count + 1).Select(s.SpotAt))
            .MinBy(p => Math.Abs(p - caret)));
    }

    private static IEnumerable<LadderSeries> All(LadderSeries series) =>
        series.Items.OfType<LadderBranch>().SelectMany(b => b.Legs).SelectMany(All).Prepend(series);

    /// <summary>
    /// Everything from one selection to another. Between two legs of a branch that is the whole
    /// branch, as only things side by side can be picked together.
    /// </summary>
    public static LadderSelection Between(LadderRung rung, LadderSelection from, LadderSelection to)
    {
        IReadOnlyList<Place> a = Locate(rung, from);
        IReadOnlyList<Place> b = Locate(rung, to);
        if (a.Count == 0 || b.Count == 0)
        {
            return to;
        }

        int depth = 0;
        while (depth + 1 < Math.Min(a.Count, b.Count) && ReferenceEquals(a[depth + 1].Series, b[depth + 1].Series))
        {
            depth++;
        }

        int first = Math.Min(a[depth].First, b[depth].First);
        int last = Math.Max(a[depth].Last, b[depth].Last);
        LadderSeries series = a[depth].Series;
        return last < first ? LadderSelection.Spot(series.SpotAt(first)) : new(series.Items[first].Start, series.Items[last].End);
    }

    /// <summary>One more, or one fewer, instruction or branch along the wire: Shift with an arrow. <paramref name="anchor"/> stays picked.</summary>
    public static LadderSelection Extend(LadderRung rung, LadderSelection anchor, LadderSelection selection, bool right)
    {
        if (Locate(rung, selection) is not { Count: > 0 } path)
        {
            return selection;
        }

        (LadderSeries series, int first, int last) = path[^1];
        Place from = Locate(rung, anchor).FirstOrDefault(p => ReferenceEquals(p.Series, series), path[^1]);
        if (right)
        {
            first += first < from.First ? 1 : 0;
            last = first == path[^1].First ? Math.Min(last + 1, series.Items.Count - 1) : last;
        }
        else
        {
            last -= last > from.Last ? 1 : 0;
            first = last == path[^1].Last ? Math.Max(first - 1, 0) : first;
        }

        return last < first ? LadderSelection.Spot(series.SpotAt(first)) : new(series.Items[first].Start, series.Items[last].End);
    }

    // ------------------------------------------------------------------ on the diagram

    /// <summary>
    /// What a click means: the symbol, tag or box row under it; a branch, on one of its vertical
    /// wires; otherwise the nearest gap.
    /// </summary>
    public static LadderSelection? Pick(LadderDiagram diagram, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        const double near = 5;
        foreach (LadderElement e in diagram.Elements)
        {
            bool onSymbol = x >= e.Symbol.X - 2 && x <= e.Symbol.Right + 2 && y >= e.Symbol.Y - 2 && y <= e.Symbol.Bottom + 2;
            bool onLabel = !e.IsBox && y < e.Symbol.Y && e.Bounds.Contains(x, y);
            if (onSymbol || onLabel)
            {
                int operand = e.IsBox
                    ? e.Rows.FirstOrDefault(r => y >= e.Symbol.Y + r.Top && y < e.Symbol.Y + r.Top + r.Height)?.Index ?? -1
                    : e.Instruction.Operands.Count > 0 ? 0 : -1;
                return new(e.Instruction.Position, e.End, operand);
            }
        }

        foreach (LadderBranchArea b in diagram.Branches)
        {
            // Not at its corners, where the gaps either side of it are.
            if (y > b.Bounds.Y + near && y < b.Bounds.Bottom - near && (Math.Abs(x - b.Bounds.X) <= near || Math.Abs(x - b.Bounds.Right) <= near))
            {
                return new(b.Start, b.End);
            }
        }

        return diagram.Spots.Count == 0 ? null : LadderSelection.Spot(diagram.Spots.MinBy(s =>
            Math.Max(0, Math.Max(s.From - x, x - s.To)) + 3 * Math.Abs(s.WireY - y)).Position);
    }

    /// <summary>
    /// The next thing in a direction. Sideways goes from gap to instruction to gap, through a
    /// branch along its top leg; up and down go to what is nearest on another wire. Null at the end.
    /// </summary>
    public static LadderSelection? Step(LadderRung rung, LadderDiagram diagram, LadderSelection from, LadderStep step)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        if (Locate(rung, from) is not { Count: > 0 } path)
        {
            return null;
        }

        if (step is LadderStep.Up or LadderStep.Down)
        {
            return Vertical(diagram, from, down: step == LadderStep.Down);
        }

        bool right = step == LadderStep.Right;
        if (!path[^1].IsSpot)
        {
            return LadderSelection.Spot(path[^1].Series.SpotAt(right ? path[^1].Last + 1 : path[^1].First));
        }

        switch (Beside(rung, from, after: right))
        {
            case LadderBranch branch:
                LadderSeries top = branch.Legs[0];
                return LadderSelection.Spot(top.SpotAt(right ? 0 : top.Items.Count));
            case LadderInstruction one:
                return LadderSelection.Of(one, one.Instruction.Operands.Count > 0 ? 0 : -1);
            default:
                // Off the end of a leg, to the gap beside its branch.
                return path.Count < 2 ? null : LadderSelection.Spot(path[^2].Series.SpotAt(right ? path[^2].Last + 1 : path[^2].First));
        }
    }

    private static LadderSelection? Vertical(LadderDiagram diagram, LadderSelection from, bool down)
    {
        var stops = diagram.Elements
            .Select(e => (To: new LadderSelection(e.Instruction.Position, e.End, e.Instruction.Operands.Count > 0 ? 0 : -1), X: (e.Symbol.X + e.Symbol.Right) / 2, Y: e.WireY))
            .Concat(diagram.Spots.Select(s => (To: LadderSelection.Spot(s.Position), s.X, Y: s.WireY)))
            .ToList();
        int at = stops.FindIndex(s => s.To.Start == from.Start && s.To.IsSpot == from.IsSpot);
        (double x, double y) = at >= 0 ? (stops[at].X, stops[at].Y)
            : diagram.Branches.Where(b => b.Start == from.Start).Select(b => ((b.Bounds.X + b.Bounds.Right) / 2, b.Bounds.Y)).FirstOrDefault();

        var beyond = stops.Where(s => down ? s.Y > y + 1 : s.Y < y - 1).ToList();
        if (beyond.Count == 0)
        {
            return null;
        }

        // The nearest wire that has something roughly above or below, before one that is only nearer in height.
        return beyond.MinBy(s => Math.Abs(s.Y - y) + 2 * Math.Abs(s.X - x)).To;
    }
}
