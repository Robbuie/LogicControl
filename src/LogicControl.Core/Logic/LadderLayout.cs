namespace LogicControl.Core.Logic;

/// <summary>
/// Turns a parsed rung into positioned shapes: rails, wires, contacts, coils and boxes, in device
/// independent pixels. The view only strokes what this returns.
///
/// <para>Here rather than in the app so the geometry is testable without a window: a branch whose
/// legs do not line up, or an output that is not pushed to the right rail, is a failing test rather
/// than something noticed on a screen. The one thing this cannot know is how wide a piece of text
/// is in the font the view uses, so the caller passes <c>measure</c>; tests pass a fixed width per
/// character.</para>
///
/// <para>Drawn the way Studio 5000 draws it: conditions from the left rail, actions pushed against
/// the right rail, each contact and coil with its tag above it, each box with a title row and one
/// row per operand. Branches stack their legs downwards and are joined by vertical wires at each
/// end; a short leg is wired through to the right.</para>
/// </summary>
public static class LadderLayout
{
    /// <param name="valueWidth">Room kept in every box row for the operand's value, when a test shows them. Fixed, so a rung does not move as values change.</param>
    /// <param name="descriptions">What a tag is described as, written above contacts and coils and under box rows; null leaves descriptions out.</param>
    public static LadderDiagram Arrange(
        LadderRung rung,
        Func<string, double> measure,
        Func<string, InstructionShape?>? shapes = null,
        LadderMetrics? metrics = null,
        double minWidth = 0,
        double valueWidth = 0,
        Func<string, string?>? descriptions = null)
    {
        ArgumentNullException.ThrowIfNull(rung);
        ArgumentNullException.ThrowIfNull(measure);

        var context = new Context(measure, shapes ?? InstructionSignatures.Find, metrics ?? LadderMetrics.Default, valueWidth, descriptions);
        LadderMetrics m = context.Metrics;

        Size root = context.Measure(rung.Root);
        double content = m.RailInset * 2 + root.Width;
        double width = Math.Max(content, minWidth);
        double extra = width - content;

        double wireY = m.VerticalPad + root.Above;
        double height = wireY + root.Below + m.VerticalPad;

        var wires = new List<LadderWire>();
        var elements = new List<LadderElement>();

        // The flexible gap: where the rung stretches to meet the right rail. Before the trailing
        // run of actions, so outputs sit against the right rail and conditions against the left.
        int split = context.FirstTrailingAction(rung.Root);

        // The net the pen is on - see LadderNets - so a wire knows whose power it carries.
        int net = 0;
        double x = m.RailInset;
        wires.Add(new LadderWire(0, wireY, x, wireY));

        IReadOnlyList<LadderNode> items = rung.Root.Items;
        for (int i = 0; i < items.Count; i++)
        {
            double gap = x;
            if (i == split && extra > 0)
            {
                wires.Add(new LadderWire(x, wireY, x + extra, wireY, net));
                x += extra;
            }

            context.Spots.Add(new LadderSpot(rung.Root.SpotAt(i), gap, wireY, i == 0 ? 0 : gap, x));
            x = context.Arrange(items[i], x, wireY, wires, elements, ref net);
        }

        double last = x;
        if (items.Count == 0)
        {
            // An empty rung is still a wire from rail to rail.
            wires.Add(new LadderWire(x, wireY, x + m.EmptyLeg, wireY));
            x += m.EmptyLeg;
        }

        if (split >= items.Count && extra > 0)
        {
            wires.Add(new LadderWire(x, wireY, x + extra, wireY, net));
            x += extra;
        }

        wires.Add(new LadderWire(x, wireY, x + m.RailInset, wireY, net));
        double right = x + m.RailInset;
        context.Spots.Add(items.Count == 0
            ? new LadderSpot(rung.Root.SpotAt(0), right / 2, wireY, 0, right)
            : new LadderSpot(rung.Root.SpotAt(items.Count), last, wireY, last, right));

        return new LadderDiagram(right, height, wireY, wires, elements) { Spots = context.Spots, Branches = context.Branches };
    }

    /// <summary>Breaks a description into lines no wider than <paramref name="width"/>; what does not fit in <paramref name="most"/> of them ends in "...".</summary>
    internal static IReadOnlyList<string> Wrap(string? text, double width, int most, Func<string, double> measure)
    {
        // The line breaks typed in Studio 5000 suit its own column; the words are wrapped to this one.
        string[] words = (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        string line = string.Empty;
        for (int i = 0; i < words.Length; i++)
        {
            string longer = line.Length == 0 ? words[i] : $"{line} {words[i]}";
            if (measure(longer) <= width)
            {
                line = longer;
                continue;
            }

            if (lines.Count == most - 1)
            {
                // The last line there is room for: as much of the rest as fits.
                string rest = longer;
                while (rest.Length > 0 && measure(rest + "...") > width)
                {
                    rest = rest[..^1];
                }

                lines.Add(rest.TrimEnd() + "...");
                return lines;
            }

            if (line.Length == 0)
            {
                // One word wider than a line is cut where it has to be.
                int fits = words[i].Length;
                while (fits > 1 && measure(words[i][..fits]) > width)
                {
                    fits--;
                }

                lines.Add(words[i][..fits]);
                words[i] = words[i][fits..];
            }
            else
            {
                lines.Add(line);
                line = string.Empty;
            }

            i--;
        }

        if (line.Length > 0)
        {
            lines.Add(line);
        }

        return lines;
    }

    private readonly record struct Size(double Width, double Above, double Below)
    {
        public double Height => Above + Below;
    }

    private sealed class Context(Func<string, double> measure, Func<string, InstructionShape?> shapes, LadderMetrics metrics, double valueWidth, Func<string, string?>? descriptions)
    {
        private readonly Dictionary<object, Size> _sizes = new(ReferenceEqualityComparer.Instance);

        private readonly Dictionary<Instruction, IReadOnlyList<string>[]> _described = new(ReferenceEqualityComparer.Instance);

        private int _nets;

        public List<LadderSpot> Spots { get; } = [];

        public List<LadderBranchArea> Branches { get; } = [];

        public LadderMetrics Metrics { get; } = metrics;

        public Size Measure(LadderSeries series)
        {
            if (_sizes.TryGetValue(series, out Size known))
            {
                return known;
            }

            double width = 0;
            double above = Metrics.MinAbove;
            double below = Metrics.MinBelow;

            foreach (LadderNode node in series.Items)
            {
                Size s = Measure(node);
                width += s.Width;
                above = Math.Max(above, s.Above);
                below = Math.Max(below, s.Below);
            }

            if (series.Items.Count == 0)
            {
                width = Metrics.EmptyLeg;
            }

            var size = new Size(width, above, below);
            _sizes[series] = size;
            return size;
        }

        private Size Measure(LadderNode node)
        {
            if (_sizes.TryGetValue(node, out Size known))
            {
                return known;
            }

            Size size = node switch
            {
                LadderInstruction i => MeasureInstruction(i.Instruction),
                LadderBranch b => MeasureBranch(b),
                _ => default,
            };

            _sizes[node] = size;
            return size;
        }

        private Size MeasureBranch(LadderBranch branch)
        {
            double width = 0;
            double total = 0;
            for (int i = 0; i < branch.Legs.Count; i++)
            {
                Size leg = Measure(branch.Legs[i]);
                width = Math.Max(width, leg.Width);
                total += leg.Height + (i > 0 ? Metrics.LegGap : 0);
            }

            double above = branch.Legs.Count > 0 ? Measure(branch.Legs[0]).Above : Metrics.MinAbove;
            return new Size(width + Metrics.BranchLead * 2, above, Math.Max(total - above, Metrics.MinBelow));
        }

        /// <summary>Each operand's description as the lines it is drawn in; none for an operand without one.</summary>
        private IReadOnlyList<string>[] Described(Instruction instruction, bool box)
        {
            if (_described.TryGetValue(instruction, out IReadOnlyList<string>[]? known))
            {
                return known;
            }

            var lines = new IReadOnlyList<string>[instruction.Operands.Count];
            for (int i = 0; i < lines.Length; i++)
            {
                // The first operand of these is the name of a place in the logic, which a tag may share.
                bool isName = i == 0 && instruction.Mnemonic.ToUpperInvariant() is "JSR" or "JMP" or "LBL";
                string? text = isName || (!box && i > 0) ? null : descriptions?.Invoke(instruction.Operands[i]);
                lines[i] = Wrap(text, box ? Metrics.BoxDescriptionWidth : Metrics.DescriptionWidth, box ? 1 : Metrics.DescriptionLines,
                    t => measure(t) * Metrics.DescriptionScale);
            }

            return _described[instruction] = lines;
        }

        private Size MeasureInstruction(Instruction instruction)
        {
            InstructionShape shape = ShapeOf(instruction);
            LadderMetrics m = Metrics;

            if (shape.Symbol is LadderSymbol.Contact or LadderSymbol.Coil)
            {
                string label = Label(instruction);
                double textWidth = Math.Max(measure(label), measure(instruction.Mnemonic));
                IReadOnlyList<string> lines = Described(instruction, box: false).FirstOrDefault() ?? [];
                foreach (string line in lines)
                {
                    textWidth = Math.Max(textWidth, measure(line) * m.DescriptionScale);
                }

                double w = Math.Max(m.SymbolWidth, textWidth) + m.ElementPad * 2;
                return new Size(w, lines.Count * m.DescriptionHeight + m.LabelHeight + m.SymbolHeight / 2, m.SymbolHeight / 2 + m.LabelHeight);
            }

            IReadOnlyList<string>[] described = Described(instruction, box: true);
            double rowsWidth = measure(instruction.Mnemonic) + m.BoxPad * 2;
            for (int i = 0; i < instruction.Operands.Count; i++)
            {
                double row = measure(shape.NameOf(i)) + m.BoxColumnGap + measure(instruction.Operands[i]) + valueWidth + m.BoxPad * 2;
                rowsWidth = Math.Max(rowsWidth, row);
                foreach (string line in described[i])
                {
                    rowsWidth = Math.Max(rowsWidth, measure(line) * m.DescriptionScale + m.BoxPad * 2);
                }
            }

            double boxWidth = Math.Max(m.MinBoxWidth, rowsWidth);
            double boxHeight = BoxHeight(instruction);
            double anchor = m.BoxTopGap + m.BoxTitleHeight / 2;
            return new Size(boxWidth + m.ElementPad * 2, anchor, m.BoxTopGap + boxHeight - anchor + m.BoxBottomGap);
        }

        private double BoxHeight(Instruction instruction) =>
            Metrics.BoxTitleHeight + instruction.Operands.Count * Metrics.BoxRowHeight + Metrics.BoxPad
            + Described(instruction, box: true).Sum(l => l.Count) * Metrics.DescriptionHeight;

        public double Arrange(LadderNode node, double x, double wireY, List<LadderWire> wires, List<LadderElement> elements, ref int net)
        {
            Size size = Measure(node);
            int before = net;

            if (node is LadderInstruction li)
            {
                net = ++_nets;
                elements.Add(Element(li.Instruction, x, wireY, size) with { NetIn = before, NetOut = net, End = li.End });
                return x + size.Width;
            }

            var branch = (LadderBranch)node;
            double left = x + Metrics.BranchLead;
            double right = x + size.Width - Metrics.BranchLead;

            wires.Add(new LadderWire(x, wireY, left, wireY, before));

            double legWire = wireY;
            double lastWire = wireY;
            for (int i = 0; i < branch.Legs.Count; i++)
            {
                LadderSeries leg = branch.Legs[i];
                Size legSize = Measure(leg);

                if (i > 0)
                {
                    Size previous = Measure(branch.Legs[i - 1]);
                    legWire += previous.Below + Metrics.LegGap + legSize.Above;
                }

                int legNet = before;
                double end = ArrangeSeries(leg, left, legWire, wires, elements, ref legNet);
                if (end < right)
                {
                    wires.Add(new LadderWire(end, legWire, right, legWire, legNet));
                }

                Spots.Add(leg.Items.Count == 0
                    ? new LadderSpot(leg.SpotAt(0), (left + right) / 2, legWire, left, right)
                    : new LadderSpot(leg.SpotAt(leg.Items.Count), end, legWire, end, right));

                lastWire = legWire;
            }

            Branches.Add(new LadderBranchArea(branch.Start, branch.End, new LadderRect(left, wireY, right - left, lastWire - wireY)));
            net = ++_nets;
            wires.Add(new LadderWire(right, wireY, x + size.Width, wireY, net));
            if (lastWire > wireY)
            {
                wires.Add(new LadderWire(left, wireY, left, lastWire, before));
                wires.Add(new LadderWire(right, wireY, right, lastWire, net));
            }

            return x + size.Width;
        }

        private double ArrangeSeries(LadderSeries series, double x, double wireY, List<LadderWire> wires, List<LadderElement> elements, ref int net)
        {
            if (series.Items.Count == 0)
            {
                return x;
            }

            foreach (LadderNode node in series.Items)
            {
                Spots.Add(new LadderSpot(node.Start, x, wireY, x, x));
                x = Arrange(node, x, wireY, wires, elements, ref net);
            }

            return x;
        }

        private LadderElement Element(Instruction instruction, double x, double wireY, Size size)
        {
            InstructionShape shape = ShapeOf(instruction);
            LadderMetrics m = Metrics;
            double top = wireY - size.Above;

            if (shape.Symbol is LadderSymbol.Contact or LadderSymbol.Coil)
            {
                var symbol = new LadderRect(
                    x + (size.Width - m.SymbolWidth) / 2,
                    wireY - m.SymbolHeight / 2,
                    m.SymbolWidth,
                    m.SymbolHeight);

                return new LadderElement(
                    instruction, shape, new LadderRect(x, top, size.Width, size.Height), symbol, wireY,
                    Label(instruction), Glyph(instruction.Mnemonic), [])
                {
                    Description = Described(instruction, box: false).FirstOrDefault() ?? [],
                };
            }

            var box = new LadderRect(
                x + m.ElementPad,
                top + m.BoxTopGap,
                size.Width - m.ElementPad * 2,
                BoxHeight(instruction));

            IReadOnlyList<string>[] described = Described(instruction, box: true);
            var rows = new List<LadderBoxRow>();
            double at = m.BoxTitleHeight;
            for (int i = 0; i < instruction.Operands.Count; i++)
            {
                double height = m.BoxRowHeight + described[i].Count * m.DescriptionHeight;
                rows.Add(new LadderBoxRow(shape.NameOf(i), instruction.Operands[i], i) { Top = at, Height = height, Description = described[i].FirstOrDefault() });
                at += height;
            }

            return new LadderElement(
                instruction, shape, new LadderRect(x, top, size.Width, size.Height), box, wireY,
                instruction.Mnemonic, null, rows);
        }

        public int FirstTrailingAction(LadderSeries series)
        {
            int split = series.Items.Count;
            for (int i = series.Items.Count - 1; i >= 0; i--)
            {
                if (!IsAction(series.Items[i]))
                {
                    break;
                }

                split = i;
            }

            return split;
        }

        private bool IsAction(LadderNode node) => node switch
        {
            LadderInstruction i => !ShapeOf(i.Instruction).IsCondition,
            LadderBranch b => b.Legs.All(l => l.Items.Count > 0 && l.Items.All(IsAction)),
            _ => false,
        };

        private InstructionShape ShapeOf(Instruction instruction) =>
            shapes(instruction.Mnemonic)
            ?? new InstructionShape(instruction.Mnemonic, LadderSymbol.OutputBox, "Unknown", instruction.Mnemonic, []);

        private static string Label(Instruction instruction) =>
            instruction.Operands.Count > 0 ? instruction.Operands[0] : string.Empty;

        /// <summary>The letter inside a symbol: L and U on latch coils, a slash on XIO.</summary>
        private static string? Glyph(string mnemonic) => mnemonic.ToUpperInvariant() switch
        {
            "XIO" => "/",
            "OTL" => "L",
            "OTU" => "U",
            "ONS" => "ONS",
            "RES" => "RES",
            "LBL" => "LBL",
            "AFI" => "AFI",
            _ => null,
        };
    }
}

/// <summary>Sizes, in device independent pixels. Defaults read well at the app's 13px mono font.</summary>
public sealed record LadderMetrics
{
    public static LadderMetrics Default { get; } = new();

    /// <summary>Space between a rail and the first or last element.</summary>
    public double RailInset { get; init; } = 14;

    public double VerticalPad { get; init; } = 6;

    /// <summary>Height of the tag name above a contact or coil.</summary>
    public double LabelHeight { get; init; } = 18;

    /// <summary>One line of a description, in type <see cref="DescriptionScale"/> times the label's.</summary>
    public double DescriptionHeight { get; init; } = 14;

    public double DescriptionScale { get; init; } = 0.85;

    /// <summary>Where a contact's or coil's description wraps, and how many lines of it are drawn.</summary>
    public double DescriptionWidth { get; init; } = 140;

    public int DescriptionLines { get; init; } = 3;

    /// <summary>The most a one-line description in a box may widen it to.</summary>
    public double BoxDescriptionWidth { get; init; } = 240;

    public double SymbolWidth { get; init; } = 30;

    public double SymbolHeight { get; init; } = 22;

    /// <summary>Wire either side of every element, so neighbours never touch.</summary>
    public double ElementPad { get; init; } = 10;

    public double MinBoxWidth { get; init; } = 150;

    public double BoxTitleHeight { get; init; } = 22;

    public double BoxRowHeight { get; init; } = 18;

    public double BoxPad { get; init; } = 8;

    public double BoxColumnGap { get; init; } = 14;

    public double BoxTopGap { get; init; } = 4;

    public double BoxBottomGap { get; init; } = 4;

    /// <summary>Wire between a branch's outer connection and its vertical joins.</summary>
    public double BranchLead { get; init; } = 8;

    public double LegGap { get; init; } = 6;

    /// <summary>The length of an empty leg - a bypass wire.</summary>
    public double EmptyLeg { get; init; } = 30;

    public double MinAbove { get; init; } = 20;

    public double MinBelow { get; init; } = 14;
}

/// <summary>A drawn rung: its size, where the main wire runs, and what to stroke.</summary>
public sealed record LadderDiagram(
    double Width,
    double Height,
    double WireY,
    IReadOnlyList<LadderWire> Wires,
    IReadOnlyList<LadderElement> Elements)
{
    /// <summary>Every gap something can be put in.</summary>
    public IReadOnlyList<LadderSpot> Spots { get; init; } = [];

    public IReadOnlyList<LadderBranchArea> Branches { get; init; } = [];

    /// <summary>The element under a point, for clicks and tooltips.</summary>
    public LadderElement? HitTest(double x, double y) =>
        Elements.FirstOrDefault(e => e.Bounds.Contains(x, y));
}

public readonly record struct LadderRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;

    public double Bottom => Y + Height;

    public double CenterY => Y + Height / 2;

    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;
}

/// <summary>
/// A gap on the diagram: between two elements, beside a rail, or all of an empty leg.
/// <see cref="Position"/> is its place in the rung's text (<see cref="LadderSeries.SpotAt"/>);
/// <see cref="From"/> to <see cref="To"/> is the bare wire it owns, and <see cref="X"/> where it is marked.
/// </summary>
public readonly record struct LadderSpot(int Position, double X, double WireY, double From, double To);

/// <summary>A branch on the diagram, and its stretch of the text. The sides of <see cref="Bounds"/> are its two vertical wires.</summary>
public readonly record struct LadderBranchArea(int Start, int End, LadderRect Bounds);

/// <summary>A straight wire, horizontal or vertical, and the net it is part of (<see cref="LadderNets"/>).</summary>
public readonly record struct LadderWire(double X1, double Y1, double X2, double Y2, int Net = 0);

/// <summary>
/// One instruction placed on the diagram. <see cref="Bounds"/> is its whole slot including the
/// wire either side; <see cref="Symbol"/> is the contact, coil or box itself. Contacts and coils
/// carry their tag in <see cref="Label"/>; boxes carry their mnemonic there and one
/// <see cref="Rows"/> entry per operand.
/// </summary>
public sealed record LadderElement(
    Instruction Instruction,
    InstructionShape Shape,
    LadderRect Bounds,
    LadderRect Symbol,
    double WireY,
    string Label,
    string? Glyph,
    IReadOnlyList<LadderBoxRow> Rows)
{
    /// <summary>Where the instruction ends in the rung's text.</summary>
    public int End { get; init; }

    /// <summary>The nets either side of it (<see cref="LadderNets"/>).</summary>
    public int NetIn { get; init; }

    public int NetOut { get; init; }

    /// <summary>The lines of a contact's or coil's description, drawn above its label.</summary>
    public IReadOnlyList<string> Description { get; init; } = [];

    public bool IsBox => Shape.Symbol is LadderSymbol.InputBox or LadderSymbol.OutputBox;
}

/// <summary>A box row: the operand's name, what is passed, and its index in the call.</summary>
public sealed record LadderBoxRow(string Name, string Value, int Index)
{
    /// <summary>Where it starts, from the top of the box.</summary>
    public double Top { get; init; }

    public double Height { get; init; }

    /// <summary>One line under the operand, or null.</summary>
    public string? Description { get; init; }
}
