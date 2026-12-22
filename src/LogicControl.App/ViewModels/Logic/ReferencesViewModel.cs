using System.Globalization;
using LogicControl.App.Composition;
using LogicControl.Core.Analysis;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;

namespace LogicControl.App.ViewModels;

/// <summary>
/// The cross-reference under the logic: every place the operand last clicked is used, with the
/// rung it is on, so following a signal never leaves the Logic tab.
/// </summary>
public sealed class ReferencesViewModel : ObservableObject
{
    private readonly Func<LogicReferences?> _logic;
    private IReadOnlyList<ReferenceRowViewModel> _all = [];
    private IReadOnlyList<ReferenceRowViewModel> _rows = [];
    private ReferenceRowViewModel? _selected;
    private bool _isOpen;
    private bool _writesOnly;
    private bool _wholeTag;
    private string _title = string.Empty;
    private string _detail = string.Empty;
    private string _summary = string.Empty;
    private string? _operand;

    public ReferencesViewModel(Func<LogicReferences?> logic)
    {
        _logic = logic ?? throw new ArgumentNullException(nameof(logic));
        CloseCommand = new RelayCommand(() => IsOpen = false);
    }

    public bool IsOpen
    {
        get => _isOpen;
        set => SetProperty(ref _isOpen, value);
    }

    public RelayCommand CloseCommand { get; }

    /// <summary>What was asked about, as written on the rung. The ladder marks it wherever it is drawn.</summary>
    public string? Operand
    {
        get => _operand;
        private set => SetProperty(ref _operand, value);
    }

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    /// <summary>The description, and what it is an alias of.</summary>
    public string Detail
    {
        get => _detail;
        private set => SetProperty(ref _detail, value);
    }

    /// <summary>"3 of 12 places" - so a narrowed list never looks like the whole of it.</summary>
    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    /// <summary>Only the places that write it.</summary>
    public bool WritesOnly
    {
        get => _writesOnly;
        set
        {
            if (SetProperty(ref _writesOnly, value))
            {
                Narrow();
            }
        }
    }

    /// <summary>Every member of the tag, not just the one clicked.</summary>
    public bool WholeTag
    {
        get => _wholeTag;
        set
        {
            if (SetProperty(ref _wholeTag, value))
            {
                Narrow();
            }
        }
    }

    public IReadOnlyList<ReferenceRowViewModel> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    /// <summary>The place on screen, or the last one gone to.</summary>
    public ReferenceRowViewModel? Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }

    /// <summary>The places that write what was asked about, whatever the list is narrowed to.</summary>
    public IReadOnlyList<ReferenceRowViewModel> Writers => [.. _all.Where(r => r.Overlaps && r.IsWrite)];

    public void Show(OperandReferences found)
    {
        ArgumentNullException.ThrowIfNull(found);
        LogicReferences? logic = _logic();
        Operand = found.Operand;
        Title = found.Heading;
        Detail = string.Join("   ·   ", new[] { found.AliasOf is { } a ? $"alias of {a}" : null, found.Description?.ReplaceLineEndings(" ") }.Where(t => !string.IsNullOrWhiteSpace(t)));
        Fill([.. found.Hits.Select(h => new ReferenceRowViewModel(h.Use, h.Overlaps, h.Via, logic?.TextAt(h.Use.Routine, h.Use.Location) ?? string.Empty))]);
    }

    /// <summary>The calls of a routine, in the same list.</summary>
    public void ShowCallers(RoutineInfo routine, IReadOnlyList<TagUse> callers)
    {
        ArgumentNullException.ThrowIfNull(routine);
        ArgumentNullException.ThrowIfNull(callers);
        LogicReferences? logic = _logic();
        Operand = null;
        Title = routine.OwnerIsAoi ? $"Where {routine.Owner} is used" : $"What calls {routine.QualifiedName}";
        Detail = callers.Count > 0 ? string.Empty
            : routine.OwnerIsAoi ? "Nothing in this export uses it."
            : "No JSR calls it. A main or fault routine is run by its program.";
        _writesOnly = false;
        OnPropertyChanged(nameof(WritesOnly));
        Fill([.. callers.Select(c => new ReferenceRowViewModel(c, true, null, logic?.TextAt(c.Routine, c.Location) ?? string.Empty) { IsCall = true })]);
    }

    /// <summary>Selects the row for a place, if it is listed.</summary>
    public void Mark(string routine, int? location) =>
        Selected = _selected is { } s && s.IsAt(routine, location) ? s : _rows.FirstOrDefault(r => r.IsAt(routine, location));

    public void Clear()
    {
        Operand = null;
        Title = Detail = string.Empty;
        Fill([]);
        IsOpen = false;
    }

    private void Fill(IReadOnlyList<ReferenceRowViewModel> rows)
    {
        _all = rows;
        Selected = null;
        Narrow();
    }

    private void Narrow()
    {
        Rows = [.. _all.Where(r => (_wholeTag || r.Overlaps) && (!_writesOnly || r.IsWrite))];
        Summary = _all.Count == 0 ? "Not used in logic"
            : _rows.Count == _all.Count ? Places(_all.Count)
            : $"{_rows.Count.ToString(CultureInfo.InvariantCulture)} of {Places(_all.Count)} the tag is used";
    }

    private static string Places(int n) => $"{n.ToString(CultureInfo.InvariantCulture)} place{(n == 1 ? string.Empty : "s")}";
}

/// <summary>One place in the cross-reference: where, how, and the rung itself.</summary>
public sealed class ReferenceRowViewModel(TagUse use, bool overlaps, string? via, string text)
{
    public TagUse Use { get; } = use ?? throw new ArgumentNullException(nameof(use));

    /// <summary>It touches the member asked about, not only another member of the same tag.</summary>
    public bool Overlaps { get; } = overlaps;

    public bool IsCall { get; init; }

    public bool IsWrite => Use.Access == TagAccess.Write;

    public string Access => IsCall ? "Call" : IsWrite ? "Write" : "Read";

    public string Routine => Use.Routine;

    public string Location => Use.LocationText;

    public string Instruction => Use.Instruction;

    public string Operand => Use.IsStructuredText && !IsWrite ? string.Empty : via is null ? Use.Operand : $"{Use.Operand}  (alias)";

    /// <summary>The rung or line, to read without going there.</summary>
    public string Text { get; } = text;

    public bool IsAt(string routine, int? location) =>
        location == Use.Location && string.Equals(routine, Use.Routine, StringComparison.OrdinalIgnoreCase);
}
