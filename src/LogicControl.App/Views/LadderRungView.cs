using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LogicControl.App.ViewModels;
using LogicControl.Core.Logic;
using LogicControl.Core.Simulation;

namespace LogicControl.App.Views;

/// <summary>
/// Draws one rung as ladder: rails, wires, contacts, coils and instruction boxes.
///
/// <para>The geometry comes from <see cref="LadderLayout"/> in the engine; this class only measures
/// text in the current font and strokes what the layout returns. Every colour arrives through a
/// dependency property that the <c>LadderRung</c> style in Controls.xaml binds to a theme token with
/// <c>{DynamicResource}</c>, so a theme or accent change repaints every rung - OnRender itself never
/// looks a colour up.</para>
///
/// <para>Clicking an operand, or the title of a box, runs <see cref="FollowCommand"/> with a
/// <see cref="LadderTarget"/>; with Ctrl held it runs <see cref="WriterCommand"/>. Hovering shows
/// what the instruction and the operand are, and <see cref="MarkedOperand"/> is drawn marked
/// wherever it appears, so a signal can be followed down a routine by eye.</para>
///
/// <para>With a <see cref="Selection"/> the rung is being edited: what is picked and the gaps things
/// can go in are drawn, and <see cref="Pick"/> says what a click means. The window makes the change.</para>
/// </summary>
public sealed class LadderRungView : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = Register(nameof(Text), typeof(string), null, measure: true);

    public static readonly DependencyProperty ShapesProperty = Register(nameof(Shapes), typeof(Func<string, InstructionShape?>), null, measure: true);

    public static readonly DependencyProperty FollowCommandProperty = DependencyProperty.Register(
        nameof(FollowCommand), typeof(ICommand), typeof(LadderRungView));

    public static readonly DependencyProperty WriterCommandProperty = DependencyProperty.Register(
        nameof(WriterCommand), typeof(ICommand), typeof(LadderRungView));

    public static readonly DependencyProperty DescribeProperty = DependencyProperty.Register(
        nameof(Describe), typeof(Func<string, string?>), typeof(LadderRungView));

    public static readonly DependencyProperty DescriptionsProperty = Register(nameof(Descriptions), typeof(Func<string, string?>), null, measure: true);

    public static readonly DependencyProperty DescriptionBrushProperty = Register(nameof(DescriptionBrush), typeof(Brush), Brushes.Gray);

    public static readonly DependencyProperty MarkedOperandProperty = Register(nameof(MarkedOperand), typeof(string), null);

    public static readonly DependencyProperty MarkFillProperty = Register(nameof(MarkFill), typeof(Brush), Brushes.Transparent);

    public static readonly DependencyProperty WireBrushProperty = Register(nameof(WireBrush), typeof(Brush), Brushes.Gray);

    public static readonly DependencyProperty RailBrushProperty = Register(nameof(RailBrush), typeof(Brush), Brushes.Gray);

    public static readonly DependencyProperty InkBrushProperty = Register(nameof(InkBrush), typeof(Brush), Brushes.Black);

    public static readonly DependencyProperty MutedBrushProperty = Register(nameof(MutedBrush), typeof(Brush), Brushes.Gray);

    public static readonly DependencyProperty AccentBrushProperty = Register(nameof(AccentBrush), typeof(Brush), Brushes.SlateBlue);

    public static readonly DependencyProperty BoxFillProperty = Register(nameof(BoxFill), typeof(Brush), Brushes.Transparent);

    public static readonly DependencyProperty HoverFillProperty = Register(nameof(HoverFill), typeof(Brush), Brushes.Transparent);

    public static readonly DependencyProperty ProblemBrushProperty = Register(nameof(ProblemBrush), typeof(Brush), Brushes.Red);

    /// <summary>Where a test's state comes from, asked again at each <see cref="Tick"/>; null draws the rung plain.</summary>
    public static readonly DependencyProperty LiveProperty = Register(nameof(Live), typeof(LiveLogic), null, measure: true);

    public static readonly DependencyProperty LineProperty = Register(nameof(Line), typeof(LogicLineViewModel), null);

    public static readonly DependencyProperty TickProperty = Register(nameof(Tick), typeof(int), 0);

    public static readonly DependencyProperty OnBrushProperty = Register(nameof(OnBrush), typeof(Brush), Brushes.Green);

    public static readonly DependencyProperty OnFillProperty = Register(nameof(OnFill), typeof(Brush), Brushes.Transparent);

    public static readonly DependencyProperty WarnBrushProperty = Register(nameof(WarnBrush), typeof(Brush), Brushes.Orange);

    public static readonly DependencyProperty FontFamilyProperty = Register(nameof(FontFamily), typeof(FontFamily), new FontFamily("Consolas"), measure: true);

    public static readonly DependencyProperty FontSizeProperty = Register(nameof(FontSize), typeof(double), 12.0, measure: true);

    public static readonly DependencyProperty SelectionProperty = Register(nameof(Selection), typeof(LadderSelection?), null);

    private LadderDiagram? _diagram;
    private LadderSelection? _hoverPick;
    private LadderRung? _rung;
    private double _laidOutWidth = -1;
    private LadderElement? _hover;
    private LadderBoxRow? _hoverRow;

    public LadderRungView()
    {
        // Hit testing needs a background; a transparent fill in OnRender gives one.
        Focusable = false;
        ToolTipService.SetInitialShowDelay(this, 400);

        // In a test the values in it change while the pointer rests.
        ToolTipOpening += (_, _) => ToolTip = _hover is null ? null : TipOf(_hover, TargetOf(_hover, _hoverRow), _hoverRow);
    }

    /// <summary>The rung's neutral text, e.g. XIC(Start)OTE(Motor);</summary>
    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>Looks up an instruction's shape - the built-in table plus the project's AOIs.</summary>
    public Func<string, InstructionShape?>? Shapes
    {
        get => (Func<string, InstructionShape?>?)GetValue(ShapesProperty);
        set => SetValue(ShapesProperty, value);
    }

    /// <summary>What a click on an operand or a box's title runs, with a <see cref="LadderTarget"/>.</summary>
    public ICommand? FollowCommand
    {
        get => (ICommand?)GetValue(FollowCommandProperty);
        set => SetValue(FollowCommandProperty, value);
    }

    /// <summary>What Ctrl+click on an operand runs.</summary>
    public ICommand? WriterCommand
    {
        get => (ICommand?)GetValue(WriterCommandProperty);
        set => SetValue(WriterCommandProperty, value);
    }

    /// <summary>What an operand is, for the tooltip.</summary>
    public Func<string, string?>? Describe
    {
        get => (Func<string, string?>?)GetValue(DescribeProperty);
        set => SetValue(DescribeProperty, value);
    }

    /// <summary>What a tag is described as, written on the rung; null draws no descriptions.</summary>
    public Func<string, string?>? Descriptions
    {
        get => (Func<string, string?>?)GetValue(DescriptionsProperty);
        set => SetValue(DescriptionsProperty, value);
    }

    public Brush DescriptionBrush { get => (Brush)GetValue(DescriptionBrushProperty); set => SetValue(DescriptionBrushProperty, value); }

    /// <summary>The operand being followed, marked on every rung that has it.</summary>
    public string? MarkedOperand
    {
        get => (string?)GetValue(MarkedOperandProperty);
        set => SetValue(MarkedOperandProperty, value);
    }

    public LiveLogic? Live { get => (LiveLogic?)GetValue(LiveProperty); set => SetValue(LiveProperty, value); }

    /// <summary>The line this rung is, for <see cref="Live"/>.</summary>
    public LogicLineViewModel? Line { get => (LogicLineViewModel?)GetValue(LineProperty); set => SetValue(LineProperty, value); }

    public int Tick { get => (int)GetValue(TickProperty); set => SetValue(TickProperty, value); }

    /// <summary>Power, and bits that are on.</summary>
    public Brush OnBrush { get => (Brush)GetValue(OnBrushProperty); set => SetValue(OnBrushProperty, value); }

    public Brush OnFill { get => (Brush)GetValue(OnFillProperty); set => SetValue(OnFillProperty, value); }

    /// <summary>Forces, and what a test cannot run.</summary>
    public Brush WarnBrush { get => (Brush)GetValue(WarnBrushProperty); set => SetValue(WarnBrushProperty, value); }

    /// <summary>What is picked while the rung is edited; null everywhere else.</summary>
    public LadderSelection? Selection { get => (LadderSelection?)GetValue(SelectionProperty); set => SetValue(SelectionProperty, value); }

    public Brush MarkFill { get => (Brush)GetValue(MarkFillProperty); set => SetValue(MarkFillProperty, value); }

    public Brush WireBrush { get => (Brush)GetValue(WireBrushProperty); set => SetValue(WireBrushProperty, value); }

    public Brush RailBrush { get => (Brush)GetValue(RailBrushProperty); set => SetValue(RailBrushProperty, value); }

    public Brush InkBrush { get => (Brush)GetValue(InkBrushProperty); set => SetValue(InkBrushProperty, value); }

    public Brush MutedBrush { get => (Brush)GetValue(MutedBrushProperty); set => SetValue(MutedBrushProperty, value); }

    public Brush AccentBrush { get => (Brush)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }

    public Brush BoxFill { get => (Brush)GetValue(BoxFillProperty); set => SetValue(BoxFillProperty, value); }

    public Brush HoverFill { get => (Brush)GetValue(HoverFillProperty); set => SetValue(HoverFillProperty, value); }

    public Brush ProblemBrush { get => (Brush)GetValue(ProblemBrushProperty); set => SetValue(ProblemBrushProperty, value); }

    public FontFamily FontFamily { get => (FontFamily)GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }

    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }

    // ------------------------------------------------------------------ layout

    /// <summary>
    /// With a finite width the rung fills it. With an infinite one - the rung is a sideways
    /// ScrollViewer's content, as it is in the Logic tab, the chat and the comparison panes - it asks
    /// only for its natural width: the ScrollViewer arranges it at least as wide as what is on
    /// screen, and the arrange pushes the outputs to the right rail. The width that decides where
    /// the outputs go is always this rung's own visible width, never a neighbour's or a remembered
    /// one, so scrolling a list can never move them.
    /// </summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        LadderDiagram diagram = Layout(width);
        return new Size(Math.Max(diagram.Width, width), diagram.Height + ProblemHeight());
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Layout(finalSize.Width);
        return finalSize;
    }

    private LadderDiagram Layout(double width)
    {
        _rung ??= LadderParser.Parse(Text);

        if (_diagram is null || Math.Abs(_laidOutWidth - width) > 0.5)
        {
            _diagram = LadderLayout.Arrange(_rung, MeasureText, Shapes, minWidth: Math.Max(0, width - 1), valueWidth: ValueWidth(), descriptions: Descriptions);
            _laidOutWidth = width;
        }

        return _diagram;
    }

    /// <summary>The room a test's values get in a box: a fixed one, so nothing moves as they change.</summary>
    private double ValueWidth() => Live is null ? 0 : MeasureText("-0000000.00");

    private double ProblemHeight() => _rung is { IsValid: false } rung ? rung.Problems.Count * (FontSize + 6) + 4 : 0;

    // ------------------------------------------------------------------ drawing

    protected override void OnRender(DrawingContext dc)
    {
        LadderDiagram d = Layout(ActualWidth);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // A background so the whole rung takes the pointer, not just the strokes.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));

        var rail = new Pen(RailBrush, 3);
        var wire = new Pen(WireBrush, 1.4);
        var ink = new Pen(InkBrush, 1.8);
        var accent = new Pen(AccentBrush, 1.2);
        var on = new Pen(OnBrush, 2.6);
        var unknown = new Pen(WarnBrush, 1.8) { DashStyle = DashStyles.Dash };
        var warn = new Pen(WarnBrush, 1.4);
        SimRungState? state = Live?.StateOf(Line);
        Pen WireOf(int net) => state?.At(net) switch { Power.On => on, Power.Unknown => unknown, _ => wire };

        on.Freeze();
        unknown.Freeze();
        warn.Freeze();
        rail.Freeze();
        wire.Freeze();
        ink.Freeze();
        accent.Freeze();

        double right = Math.Max(d.Width, ActualWidth - 1);
        dc.DrawLine(rail, new Point(1.5, 0), new Point(1.5, d.Height));
        dc.DrawLine(rail, new Point(right - 1.5, 0), new Point(right - 1.5, d.Height));

        foreach (LadderWire w in d.Wires)
        {
            dc.DrawLine(WireOf(w.Net), new Point(w.X1, w.Y1), new Point(Math.Min(w.X2, right), w.Y2));
        }

        DrawGaps(dc, d);
        foreach (LadderElement e in d.Elements)
        {
            if (!e.IsBox && IsMarked(e.Label))
            {
                dc.DrawRoundedRectangle(MarkFill, null, Rect(e.Bounds), 4, 4);
            }

            if (ReferenceEquals(e, _hover))
            {
                dc.DrawRoundedRectangle(HoverFill, null, Rect(e.Bounds), 4, 4);
            }

            // Lead wires either side of the symbol.
            Pen before = WireOf(e.NetIn);
            Pen after = WireOf(e.NetOut);
            dc.DrawLine(before, new Point(e.Bounds.X, e.WireY), new Point(e.Symbol.X, e.WireY));
            dc.DrawLine(after, new Point(e.Symbol.Right, e.WireY), new Point(e.Bounds.Right, e.WireY));

            switch (e.Shape.Symbol)
            {
                case LadderSymbol.Contact:
                    DrawContact(dc, e, state?.IsOn(e.Instruction) == true ? on : ink, before, after, dpi);
                    break;

                case LadderSymbol.Coil:
                    DrawCoil(dc, e, state?.IsOn(e.Instruction) == true ? on : ink, dpi);
                    break;

                default:
                    DrawBox(dc, e, accent, state, warn, dpi);
                    break;
            }

            if (state is not null && (state.ProblemOf(e.Instruction) ?? state.Problem) is not null)
            {
                dc.DrawRoundedRectangle(null, unknown, Outline(e), 4, 4);
            }
            else if (!e.IsBox && state?.IsForced(e.Instruction, 0) == true)
            {
                Rect around = Outline(e);
                dc.DrawRoundedRectangle(null, warn, around, 4, 4);
                DrawCentred(dc, "F", WarnBrush, around.Right - 5, around.Y, dpi, small: true);
            }
        }

        DrawSelection(dc, d);
        if (_rung is { IsValid: false } rung)
        {
            double y = d.Height + 2;
            foreach (string problem in rung.Problems)
            {
                FormattedText text = Format(problem, ProblemBrush, dpi);
                dc.DrawText(text, new Point(14, y));
                y += FontSize + 6;
            }
        }
    }

    // ------------------------------------------------------------------ editing

    /// <summary>The diagram as it is on screen now.</summary>
    public LadderDiagram Diagram => Layout(ActualWidth);

    /// <summary>What a click here would pick.</summary>
    public LadderSelection? Pick(Point at) => LadderPlaces.Pick(Diagram, at.X, at.Y);

    /// <summary>Where a box to type in goes: over the operand, or on the gap.</summary>
    public Rect TypingRect(LadderSelection at)
    {
        LadderMetrics m = LadderMetrics.Default;
        if (at.IsSpot)
        {
            LadderSpot spot = Diagram.Spots.FirstOrDefault(s => s.Position == at.Start);
            return new Rect(spot.X, spot.WireY - m.BoxRowHeight / 2, 0, m.BoxRowHeight);
        }

        if (Diagram.Elements.FirstOrDefault(e => e.Instruction.Position == at.Start) is not { } element)
        {
            return new Rect(0, 0, 0, m.BoxRowHeight);
        }

        LadderRect s = element.Symbol;
        if (element.IsBox && element.Rows.FirstOrDefault(r => r.Index == at.Operand) is { } row)
        {
            double name = m.BoxPad + MeasureText(row.Name) + m.BoxColumnGap / 2;
            return new Rect(s.X + name, s.Y + row.Top, Math.Max(0, s.Width - name), m.BoxRowHeight);
        }

        double label = MeasureText(element.Label);
        return new Rect((s.X + s.Right - label) / 2, s.Y - m.LabelHeight, label, m.LabelHeight);
    }

    /// <summary>A dot on every gap, so that it can be seen where things go.</summary>
    private void DrawGaps(DrawingContext dc, LadderDiagram d)
    {
        if (Selection is null)
        {
            return;
        }

        foreach (LadderSpot s in d.Spots)
        {
            dc.DrawEllipse(MutedBrush, null, new Point(s.X, s.WireY), 2.4, 2.4);
        }

        if (_hoverPick is { IsSpot: true } over && d.Spots.FirstOrDefault(s => s.Position == over.Start) is { To: > 0 } spot)
        {
            dc.DrawEllipse(null, new Pen(AccentBrush, 1.4), new Point(spot.X, spot.WireY), 5, 5);
        }
    }

    private void DrawSelection(DrawingContext dc, LadderDiagram d)
    {
        if (Selection is not { } picked || _rung is not { IsValid: true })
        {
            return;
        }

        var pen = new Pen(AccentBrush, 1.8);
        if (picked.IsSpot)
        {
            LadderSpot? found = d.Spots.Where(s => s.Position == picked.Start).Select(s => (LadderSpot?)s).FirstOrDefault();
            if (found is { } spot)
            {
                dc.DrawRoundedRectangle(AccentBrush, null, new Rect(spot.X - 2, spot.WireY - 12, 4, 24), 2, 2);
            }

            return;
        }

        Rect around = System.Windows.Rect.Empty;
        foreach (LadderElement e in d.Elements.Where(e => e.Instruction.Position >= picked.Start && e.End <= picked.End))
        {
            around.Union(Outline(e));
        }

        foreach (LadderBranchArea b in d.Branches.Where(b => b.Start >= picked.Start && b.End <= picked.End))
        {
            around.Union(Rect(b.Bounds));
        }

        if (around.IsEmpty)
        {
            return;
        }

        dc.DrawRoundedRectangle(null, pen, around, 4, 4);
        if (picked.Operand >= 0 && d.Elements.FirstOrDefault(e => e.IsBox && e.Instruction.Position == picked.Start) is { } box
            && box.Rows.FirstOrDefault(r => r.Index == picked.Operand) is { } row)
        {
            dc.DrawRectangle(null, new Pen(AccentBrush, 1), new Rect(box.Symbol.X + 3, box.Symbol.Y + row.Top, Math.Max(0, box.Symbol.Width - 6), LadderMetrics.Default.BoxRowHeight));
        }
    }

    private static Rect Outline(LadderElement e)
    {
        Rect r = Rect(e.IsBox ? e.Symbol : e.Bounds);
        r.Inflate(e.IsBox ? 2 : -2, e.IsBox ? 2 : 0);
        return r;
    }

    private void DrawContact(DrawingContext dc, LadderElement e, Pen ink, Pen before, Pen after, double dpi)
    {
        LadderRect s = e.Symbol;
        const double inset = 9;

        if (ReferenceEquals(ink.Brush, OnBrush))
        {
            dc.DrawRectangle(OnFill, null, new Rect(s.X + inset, s.Y, Math.Max(0, s.Width - inset * 2), s.Height));
        }

        dc.DrawLine(before, new Point(s.X, e.WireY), new Point(s.X + inset, e.WireY));
        dc.DrawLine(after, new Point(s.Right - inset, e.WireY), new Point(s.Right, e.WireY));
        dc.DrawLine(ink, new Point(s.X + inset, s.Y), new Point(s.X + inset, s.Bottom));
        dc.DrawLine(ink, new Point(s.Right - inset, s.Y), new Point(s.Right - inset, s.Bottom));

        if (e.Glyph == "/")
        {
            dc.DrawLine(ink, new Point(s.X + inset + 3, s.Bottom - 3), new Point(s.Right - inset - 3, s.Y + 3));
        }
        else if (e.Glyph is { } glyph)
        {
            DrawCentred(dc, glyph, MutedBrush, (s.X + s.Right) / 2, s.Bottom + 1, dpi, small: true);
        }

        DrawLabel(dc, e, dpi);
    }

    private void DrawCoil(DrawingContext dc, LadderElement e, Pen ink, double dpi)
    {
        LadderRect s = e.Symbol;
        double r = s.Height / 2;
        double cx = (s.X + s.Right) / 2;

        // Two arcs: ( and ).
        var geometry = new StreamGeometry();
        using (StreamGeometryContext g = geometry.Open())
        {
            g.BeginFigure(new Point(cx - 4, s.Y), false, false);
            g.ArcTo(new Point(cx - 4, s.Bottom), new Size(r * 0.8, r), 0, false, SweepDirection.Counterclockwise, true, true);
            g.BeginFigure(new Point(cx + 4, s.Y), false, false);
            g.ArcTo(new Point(cx + 4, s.Bottom), new Size(r * 0.8, r), 0, false, SweepDirection.Clockwise, true, true);
        }

        geometry.Freeze();
        if (ReferenceEquals(ink.Brush, OnBrush))
        {
            dc.DrawEllipse(OnFill, null, new Point(cx, e.WireY), r * 0.8, r - 1);
        }

        dc.DrawGeometry(null, ink, geometry);

        if (e.Glyph is { Length: 1 } glyph)
        {
            DrawCentred(dc, glyph, InkBrush, cx, e.WireY - FontSize * 0.68, dpi, small: true);
        }
        else if (e.Glyph is { } word)
        {
            DrawCentred(dc, word, MutedBrush, cx, s.Bottom + 1, dpi, small: true);
        }

        DrawLabel(dc, e, dpi);
    }

    private void DrawLabel(DrawingContext dc, LadderElement e, double dpi)
    {
        double cx = (e.Symbol.X + e.Symbol.Right) / 2;
        Brush brush = ReferenceEquals(e, _hover) ? AccentBrush : InkBrush;
        DrawCentred(dc, e.Label, brush, cx, e.Symbol.Y - FontSize - 5, dpi, small: false);

        LadderMetrics m = LadderMetrics.Default;
        double y = e.Symbol.Y - m.LabelHeight - e.Description.Count * m.DescriptionHeight;
        foreach (string line in e.Description)
        {
            DrawCentred(dc, line, DescriptionBrush, cx, y, dpi, small: true);
            y += m.DescriptionHeight;
        }
    }

    private void DrawBox(DrawingContext dc, LadderElement e, Pen accent, SimRungState? state, Pen warn, double dpi)
    {
        var box = Rect(e.Symbol);
        dc.DrawRoundedRectangle(BoxFill, accent, box, 3, 3);

        LadderMetrics m = LadderMetrics.Default;
        double values = ValueWidth();
        FormattedText title = Format(e.Label, AccentBrush, dpi);
        title.SetFontWeight(FontWeights.SemiBold);
        dc.DrawText(title, new Point(box.X + m.BoxPad, box.Y + (m.BoxTitleHeight - title.Height) / 2));

        foreach (LadderBoxRow row in e.Rows)
        {
            double y = box.Y + row.Top;
            if (IsMarked(row.Value))
            {
                dc.DrawRectangle(MarkFill, null, new Rect(box.X + 1, y, Math.Max(0, box.Width - 2), m.BoxRowHeight));
            }

            FormattedText name = Format(row.Name, MutedBrush, dpi);
            bool hot = ReferenceEquals(row, _hoverRow);
            FormattedText value = Format(row.Value, hot ? AccentBrush : InkBrush, dpi);
            if (hot)
            {
                value.SetTextDecorations(TextDecorations.Underline);
            }

            if (row.Description is { } about)
            {
                dc.DrawText(Format(about, DescriptionBrush, dpi, FontSize * m.DescriptionScale), new Point(box.X + m.BoxPad, y + m.BoxRowHeight - 1));
            }

            dc.DrawText(name, new Point(box.X + m.BoxPad, y));
            dc.DrawText(value, new Point(box.Right - m.BoxPad - values - value.WidthIncludingTrailingWhitespace, y));

            if (state?.ValueOf(e.Instruction, row.Index) is { } now)
            {
                bool forced = state.IsForced(e.Instruction, row.Index);
                FormattedText live = Format(now, forced ? WarnBrush : OnBrush, dpi);
                live.MaxTextWidth = Math.Max(1, values - 6);
                live.MaxLineCount = 1;
                live.Trimming = TextTrimming.CharacterEllipsis;
                double x = box.Right - m.BoxPad - live.WidthIncludingTrailingWhitespace;
                dc.DrawText(live, new Point(x, y));
                if (forced)
                {
                    dc.DrawRectangle(null, warn, new Rect(x - 3, y, live.WidthIncludingTrailingWhitespace + 6, m.BoxRowHeight - 1));
                }
            }
        }
    }

    private bool IsMarked(string operand) =>
        MarkedOperand is { Length: > 0 } marked
        && TagReference.FullNames(operand).Any(t => string.Equals(t.Path, marked, StringComparison.OrdinalIgnoreCase));

    private void DrawCentred(DrawingContext dc, string text, Brush brush, double cx, double y, double dpi, bool small)
    {
        if (text.Length == 0)
        {
            return;
        }

        FormattedText f = Format(text, brush, dpi, small ? FontSize * LadderMetrics.Default.DescriptionScale : FontSize);
        dc.DrawText(f, new Point(cx - f.WidthIncludingTrailingWhitespace / 2, y));
    }

    private FormattedText Format(string text, Brush brush, double dpi, double? size = null) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            size ?? FontSize, brush, dpi);

    private double MeasureText(string text) =>
        text.Length == 0 ? 0 : Format(text, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace;

    private static Rect Rect(LadderRect r) => new(r.X, r.Y, r.Width, r.Height);

    // ------------------------------------------------------------------ pointer

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point p = e.GetPosition(this);
        LadderElement? hit = _diagram?.HitTest(p.X, p.Y);
        LadderBoxRow? row = hit is { IsBox: true } ? RowAt(hit, p.Y) : null;
        LadderSelection? pick = Selection is null ? null : Pick(p);
        if (pick != _hoverPick)
        {
            _hoverPick = pick;
            InvalidateVisual();
        }

        if (!ReferenceEquals(hit, _hover) || !ReferenceEquals(row, _hoverRow))
        {
            _hover = hit;
            _hoverRow = row;
            LadderTarget? target = TargetOf(hit, row);
            Cursor = target is not null && FollowCommand is not null && (target.Operand is not null || CanOpen(target)) ? Cursors.Hand : null;
            ToolTip = hit is null ? null : TipOf(hit, target, row);
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverPick is not null)
        {
            _hoverPick = null;
            InvalidateVisual();
        }

        if (_hover is not null)
        {
            _hover = null;
            _hoverRow = null;
            Cursor = null;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (TargetOf(_hover, _hoverRow) is not { } target)
        {
            return;
        }

        bool writer = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && target.Operand is not null;
        ICommand? command = writer ? WriterCommand : FollowCommand;
        if (command?.CanExecute(target) == true)
        {
            command.Execute(target);
            e.Handled = true;
        }
    }

    /// <summary>What is under the pointer now - for the rung's right-click menu.</summary>
    public LadderTarget? PointerTarget => TargetOf(_hover, _hoverRow);

    /// <summary>An instruction LogicControl has no built-in shape for is an AOI call: its title opens it.</summary>
    private static bool CanOpen(LadderTarget target) =>
        target.Instruction is { } i && (i.Mnemonic.Equals("JSR", StringComparison.OrdinalIgnoreCase) || InstructionSignatures.Find(i.Mnemonic) is null);

    private string TipOf(LadderElement element, LadderTarget? target, LadderBoxRow? row)
    {
        string about = $"{element.Shape.Mnemonic} - {element.Shape.Summary}";
        if (Live?.StateOf(Line) is { } state)
        {
            int index = element.IsBox ? row?.Index ?? -1 : 0;
            if (state.ValueOf(element.Instruction, index) is { } now)
            {
                about = $"In the test: {now}{(state.IsForced(element.Instruction, index) ? ", forced" : string.Empty)}\n\n{about}";
            }

            if ((state.ProblemOf(element.Instruction) ?? state.Problem) is { } problem)
            {
                about = $"Not simulated: {problem}\n\n{about}";
            }
        }

        string? operand = target?.Operand is { } o ? Describe?.Invoke(o) : null;
        return operand is null ? about : $"{operand}\n\n{about}";
    }

    private static LadderBoxRow? RowAt(LadderElement box, double y) =>
        box.Rows.FirstOrDefault(r => y >= box.Symbol.Y + r.Top && y < box.Symbol.Y + r.Top + r.Height);

    private LadderTarget? TargetOf(LadderElement? element, LadderBoxRow? row)
    {
        if (element is null)
        {
            return null;
        }

        // In a test a timer's '?' is its preset and accumulator, which can be typed over.
        string? shown = Live is not null && element.IsBox && row is { Value: "?" } ? SimRungState.OperandAt(element.Instruction, row.Index) : null;
        return new LadderTarget(element.Instruction, shown is null or "?" ? OperandOf(element, row) : shown);
    }

    /// <summary>The operand a click means: the contact's or coil's tag, or the box row under the pointer.</summary>
    private static string? OperandOf(LadderElement? element, LadderBoxRow? row)
    {
        if (element is null)
        {
            return null;
        }

        string? text = element.IsBox ? row?.Value : element.Label;
        return string.IsNullOrWhiteSpace(text) || text == "?" ? null : text;
    }

    private static DependencyProperty Register(string name, Type type, object? fallback, bool measure = false)
    {
        FrameworkPropertyMetadataOptions options = measure
            ? FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender
            : FrameworkPropertyMetadataOptions.AffectsRender;

        return DependencyProperty.Register(name, type, typeof(LadderRungView), new FrameworkPropertyMetadata(fallback, options, OnChanged));
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (LadderRungView)d;
        if (e.Property == TextProperty)
        {
            view._rung = null;

            // A virtualised list recycles a row for another rung; that rung starts at its left
            // rail, not wherever the last one was scrolled sideways to.
            if (view.Selection is null && VisualTreeHelper.GetParent(view) is FrameworkElement { TemplatedParent: ScrollViewer scroller })
            {
                scroller.ScrollToHorizontalOffset(0);
            }
        }

        if (e.Property == TextProperty || e.Property == ShapesProperty || e.Property == LiveProperty || e.Property == DescriptionsProperty || e.Property == FontFamilyProperty
            || e.Property == FontSizeProperty)
        {
            view._diagram = null;
            view._hoverPick = null;
            view._hover = null;
            view._hoverRow = null;
        }
    }
}
