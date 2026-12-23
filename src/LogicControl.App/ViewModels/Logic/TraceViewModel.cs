using System.Globalization;
using System.IO;
using System.Xml;
using LogicControl.App.Composition;
using LogicControl.Core.Authoring;
using LogicControl.Core.Model;
using LogicControl.Core.Simulation;

namespace LogicControl.App.ViewModels;

/// <summary>
/// "Why is this off?" under the logic: the rungs that decide a bit, what is in the way on each, and
/// where the trail ends. In a test it goes by the test's values and follows it while it is paused;
/// otherwise by the values the export was saved with, which it says.
/// </summary>
public sealed class TraceViewModel : ObservableObject
{
    private readonly Func<PlcProject?> _project;
    private readonly Func<DevelopmentSet> _drafts;
    private readonly TestViewModel _test;
    private readonly Func<RoutineInfo, string, string?> _describe;

    /// <summary>One question at a time looks at the saved values: a simulator is for one thread.</summary>
    private readonly Lock _gate = new();
    private PlcProject? _savedOf;
    private string? _savedDrafts;
    private ExportValues? _values;
    private Simulator? _saved;

    private (RoutineInfo Routine, string Operand)? _asked;
    private int _question;
    private bool _isOpen;
    private bool _fromTest;
    private bool _isBusy;
    private string _summary = string.Empty;
    private string _basis = string.Empty;
    private IReadOnlyList<TraceRowViewModel> _rows = [];

    /// <param name="project">The open project.</param>
    /// <param name="drafts">The drafts that go with it.</param>
    /// <param name="test">The test, whose values are used while there is one.</param>
    /// <param name="describe">A tag's description, as an operand of a routine.</param>
    public TraceViewModel(Func<PlcProject?> project, Func<DevelopmentSet> drafts, TestViewModel test, Func<RoutineInfo, string, string?> describe)
    {
        _project = project;
        _drafts = drafts;
        _test = test;
        _describe = describe;
        CloseCommand = new RelayCommand(() => IsOpen = false);
        AgainCommand = new RelayCommand(() => _ = AgainAsync(), () => _asked is not null);
        test.PropertyChanged += (_, e) =>
        {
            // While it runs the tree would be rebuilt under the pointer; a pause, a scan or a click brings it up to date.
            if (e.PropertyName == nameof(TestViewModel.Tick) && _isOpen && !test.IsRunning && (test.IsOn || _fromTest))
            {
                _ = AgainAsync();
            }
        };
    }

    public RelayCommand CloseCommand { get; }

    /// <summary>Asks the same again, of the values as they are now.</summary>
    public RelayCommand AgainCommand { get; }

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (SetProperty(ref _isOpen, value) && value && _asked is not null)
            {
                _ = AgainAsync();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    /// <summary>The answer in one line, or why there is none.</summary>
    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    /// <summary>Whose values these are.</summary>
    public string Basis
    {
        get => _basis;
        private set => SetProperty(ref _basis, value);
    }

    /// <summary>The bit asked about, as the only root of the tree.</summary>
    public IReadOnlyList<TraceRowViewModel> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    /// <summary>Opens the pane on a bit. Never throws; <see cref="Summary"/> says what went wrong.</summary>
    public async Task AskAsync(RoutineInfo routine, string operand)
    {
        ArgumentNullException.ThrowIfNull(routine);
        ArgumentNullException.ThrowIfNull(operand);
        _asked = (routine, operand.Trim());
        AgainCommand.NotifyCanExecuteChanged();
        SetProperty(ref _isOpen, true, nameof(IsOpen));
        await AgainAsync().ConfigureAwait(true);
    }

    private async Task AgainAsync()
    {
        if (_asked is not { } asked || _project() is not { } project)
        {
            return;
        }

        int question = ++_question;
        if (_test.IsOn)
        {
            IsBusy = false;
            _fromTest = true;
            Show(asked, _test.Why(asked.Routine, asked.Operand), $"In the test, at {_test.Clock}");
            return;
        }

        IsBusy = true;
        if (_rows.Count == 0)
        {
            Summary = $"Working out {asked.Operand}...";
        }

        DevelopmentSet drafts = _drafts().Clone();
        (TraceResult? result, string? unread) = await Task.Run(() => FromSaved(project, drafts, asked.Routine, asked.Operand)).ConfigureAwait(true);
        if (question != _question)
        {
            return;
        }

        IsBusy = false;
        _fromTest = false;
        Show(asked, result, unread is null
            ? "By the values saved in the export, not live ones"
            : $"With every tag at zero: the export's values could not be read ({unread})");
    }

    private (TraceResult? Result, string? Unread) FromSaved(PlcProject project, DevelopmentSet drafts, RoutineInfo routine, string operand)
    {
        lock (_gate)
        {
            string? unread = null;
            if (!ReferenceEquals(_savedOf, project))
            {
                (_savedOf, _saved, _values) = (project, null, null);
            }

            if (_values is null)
            {
                try
                {
                    _values = ExportValues.Read(project.SourcePath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
                {
                    // Not kept: the file may be there the next time.
                    unread = ex.Message;
                }
            }

            string now = drafts.ToSnapshot();
            if (_saved is null || _savedDrafts != now || unread is not null)
            {
                _saved = new Simulator(project, drafts, _values);
                _savedDrafts = now;
            }

            return (_saved.Why(routine, operand), unread);
        }
    }

    private void Show((RoutineInfo Routine, string Operand) asked, TraceResult? result, string basis)
    {
        if (result is null)
        {
            Rows = [];
            Basis = string.Empty;
            Summary = asked.Routine.OwnerIsAoi
                ? $"{asked.Operand} is not a bit, or nothing calls {asked.Routine.Owner}, so it has no value to explain."
                : $"{asked.Operand} is not a bit in {asked.Routine.QualifiedName}. Ask about one bit of it.";
            return;
        }

        int size = result.Root.All.Count();
        Rows = [new TraceRowViewModel(result.Root, 0, size, _describe)];
        Summary = result.IsWhole ? result.Summary : result.Summary + " There is more than is listed.";
        Basis = basis;
    }

    /// <summary>The logic changed: what is on screen may be about rungs that have moved.</summary>
    internal void DraftsChanged()
    {
        if (_isOpen && !_test.IsOn)
        {
            _ = AgainAsync();
        }
    }

    /// <summary>Another project.</summary>
    internal void Clear()
    {
        _question++;
        _asked = null;
        _fromTest = false;
        IsBusy = false;
        IsOpen = false;
        Rows = [];
        Summary = Basis = string.Empty;
        AgainCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>A line of the tree.</summary>
public sealed class TraceRowViewModel : ObservableObject
{
    /// <summary>A tree this small is shown open; in a bigger one the deeper lines wait to be opened.</summary>
    private const int Small = 40;

    private bool _isExpanded;
    private bool _isSelected;

    internal TraceRowViewModel(TraceStep step, int depth, int size, Func<RoutineInfo, string, string?> describe)
    {
        Step = step;
        _isExpanded = size <= Small || depth < 4;
        Description = step is { Kind: TraceKind.Bit, Operand: { } operand, Routine: { } routine } ? describe(routine, operand)?.ReplaceLineEndings(" ") : null;
        Children = [.. step.Children.Select(c => new TraceRowViewModel(c, depth + 1, size, describe))];
    }

    public TraceStep Step { get; }

    public IReadOnlyList<TraceRowViewModel> Children { get; }

    public string Text => Step.Text;

    public string Detail => Step.Detail;

    public string? Description { get; }

    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

    public bool IsCause => Step.IsCause;

    /// <summary>"On", "Off", or nothing when it is neither.</summary>
    public string State => Step.IsOn switch { true => "On", false => "Off", _ => string.Empty };

    /// <summary>Where it is, for a line whose own words do not say so.</summary>
    public string Where => Step.Routine is not { } r || Step.Location < 0 ? Instance
        : Step.Kind == TraceKind.Rung ? Instance
        : $"{r.QualifiedName}, {(r.Language == RoutineLanguage.StructuredText ? "line" : "rung")} {(Step.Location < r.Rungs.Count ? r.Rungs[Step.Location].Number : Step.Location).ToString(CultureInfo.InvariantCulture)}{(Instance.Length > 0 ? "   " + Instance : string.Empty)}";

    private string Instance => Step.Instance is { } i ? $"in {i}" : string.Empty;

    /// <summary>The rung itself, to read without going there.</summary>
    public string? RungText => Step.Routine is { } r && Step.Location >= 0
        ? r.Language == RoutineLanguage.StructuredText ? r.StructuredText.ElementAtOrDefault(Step.Location)?.Trim() : r.Rungs.ElementAtOrDefault(Step.Location)?.Text
        : null;

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
