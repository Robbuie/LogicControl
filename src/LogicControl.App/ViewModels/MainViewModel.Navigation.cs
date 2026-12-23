using System.ComponentModel;
using LogicControl.App.Composition;
using LogicControl.App.ViewModels.Develop;
using LogicControl.Core.Analysis;
using LogicControl.Core.Authoring;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;
using LogicControl.Core.Simulation;

namespace LogicControl.App.ViewModels;

// Getting around the logic: following an operand, a call or a use, and back again. Every jump
// goes through Visit, which is what makes Back work from anywhere.
public sealed partial class MainViewModel
{
    private const int HistoryLimit = 200;

    /// <summary>Somewhere a person was: a tab, and the routine and rung the Logic tab had.</summary>
    private sealed record Place(int Tab, string? Routine, int? Location);

    private readonly List<Place> _back = [];
    private readonly List<Place> _forward = [];
    private LogicReferences? _logic;
    private string? _logicMessage;

    /// <summary>The cross-reference docked under the logic.</summary>
    public ReferencesViewModel References { get; private set; } = null!;

    /// <summary>Test mode: the logic run on this PC, with its state drawn on the rungs.</summary>
    public TestViewModel Test { get; private set; } = null!;

    /// <summary>"Why is this off?", in the same place as the cross-reference: one or the other is open.</summary>
    public TraceViewModel Trace { get; private set; } = null!;

    /// <summary>One of the two panes under the logic is open.</summary>
    public bool IsLogicPaneOpen => References.IsOpen || Trace.IsOpen;

    /// <summary>The operand last clicked on a rung.</summary>
    private string? _lastOperand;

    /// <summary>The Ctrl+G box.</summary>
    public GoToViewModel GoTo { get; private set; } = null!;

    public RelayCommand BackCommand { get; private set; } = null!;

    public RelayCommand ForwardCommand { get; private set; } = null!;

    /// <summary>What clicking a drawn rung does: a JSR or AOI opens what it calls, an operand is cross-referenced.</summary>
    public RelayParameterCommand FollowCommand { get; private set; } = null!;

    /// <summary>Goes to a rung that writes the operand, and to the next one when run again.</summary>
    public RelayParameterCommand GoToWriterCommand { get; private set; } = null!;

    public RelayParameterCommand CrossReferenceCommand { get; private set; } = null!;

    /// <summary>Traces why a bit is off, or on: the operand given, or the one last clicked.</summary>
    public RelayParameterCommand WhyCommand { get; private set; } = null!;

    /// <summary>Opens the rung a line of the trace is about.</summary>
    public RelayParameterCommand GoToTraceCommand { get; private set; } = null!;

    public RelayCommand NextUseCommand { get; private set; } = null!;

    public RelayCommand PreviousUseCommand { get; private set; } = null!;

    /// <summary>Opens the rung a "not simulated" row is about.</summary>
    public RelayParameterCommand GoToIssueCommand { get; private set; } = null!;

    /// <summary>Lists what calls the routine on screen.</summary>
    public RelayCommand ShowCallersCommand { get; private set; } = null!;

    /// <summary>What an operand is, for its tooltip.</summary>
    public Func<string, string?> DescribeOperand => operand => _logic?.Describe(_routine?.Routine, operand);

    /// <summary>Tag descriptions written on the ladder.</summary>
    public bool ShowDescriptions
    {
        get => _showDescriptions;
        set
        {
            if (SetProperty(ref _showDescriptions, value))
            {
                OnPropertyChanged(nameof(Descriptions));
            }
        }
    }

    /// <summary>What a rung writes beside an operand, or null when descriptions are off. A new one each time makes the rungs ask again.</summary>
    public Func<string, string?>? Descriptions => _showDescriptions ? operand => DescriptionOf(operand) : null;

    private bool _showDescriptions = true;

    private string _describedDrafts = string.Empty;

    /// <summary>The project's, or for a tag that is only drafted so far, the draft's.</summary>
    private string? DescriptionOf(string operand) => _routine is { } shown ? DescriptionIn(shown.Routine, operand) : null;

    private string? DescriptionIn(RoutineInfo routine, string operand)
    {
        if (_logic?.DescriptionOf(routine, operand) is { } text)
        {
            return text;
        }

        TagDraft? tag = routine.OwnerIsAoi ? null
            : Develop.Set.Tags.Where(t => Same(t.Name, operand) && (t.Program is null || Same(t.Program, routine.Owner)))
                .OrderBy(t => t.Program is null).FirstOrDefault();
        return tag?.Description is { Length: > 0 } drafted ? drafted : null;
    }

    /// <summary>A drafted tag was described or added: the rungs on screen say so.</summary>
    private void RefreshDescriptions()
    {
        string now = string.Join('\n', Develop.Set.Tags.Select(t => $"{t.Program}.{t.Name} {t.Description}"));
        if (now != _describedDrafts)
        {
            _describedDrafts = now;
            OnPropertyChanged(nameof(Descriptions));
        }
    }

    /// <summary>One line on the Logic tab: why a jump went nowhere, or what an edit did.</summary>
    public string? LogicMessage
    {
        get => _logicMessage;
        private set
        {
            if (SetProperty(ref _logicMessage, value))
            {
                OnPropertyChanged(nameof(HasLogicMessage));
            }
        }
    }

    public bool HasLogicMessage => !string.IsNullOrEmpty(_logicMessage);

    /// <summary>The rung or line last clicked or gone to.</summary>
    public LogicLineViewModel? SelectedLine => _routine?.Lines.FirstOrDefault(l => l.IsHighlighted);

    private void BuildLogicCommands()
    {
        References = new ReferencesViewModel(() => _logic);
        Test = new TestViewModel(() => _analysis?.Project, () => Develop.Set, () => _routine, () => _showOriginal && RoutineHasEdits);
        Test.PropertyChanged += (_, e) =>
        {
            // The state is drawn on the ladder; the neutral text has nowhere to show it.
            if (e.PropertyName == nameof(TestViewModel.IsOn) && Test.IsOn)
            {
                ShowLadder = true;
            }
        };
        Trace = new TraceViewModel(() => _analysis?.Project, () => Develop.Set, Test, DescriptionIn);
        References.PropertyChanged += OnLogicPaneChanged;
        Trace.PropertyChanged += OnLogicPaneChanged;
        WhyCommand = new RelayParameterCommand(o => _ = WhyAsync(OperandIn(o)));
        GoToTraceCommand = new RelayParameterCommand(o => GoToTrace(o as TraceRowViewModel));
        GoToIssueCommand = new RelayParameterCommand(o => GoToIssue(o as SimIssue), o => o is SimIssue);
        GoTo = new GoToViewModel(() => _analysis, () => _routine?.Routine, GoToItem);
        BackCommand = new RelayCommand(() => Travel(_back, _forward), () => _back.Count > 0);
        ForwardCommand = new RelayCommand(() => Travel(_forward, _back), () => _forward.Count > 0);
        FollowCommand = new RelayParameterCommand(o => Follow(o as LadderTarget), o => o is LadderTarget);
        CrossReferenceCommand = new RelayParameterCommand(o => CrossReferenceOf(OperandIn(o)));
        GoToWriterCommand = new RelayParameterCommand(o => GoToWriter(OperandIn(o)));
        NextUseCommand = new RelayCommand(() => StepUse(1));
        PreviousUseCommand = new RelayCommand(() => StepUse(-1));
        ShowCallersCommand = new RelayCommand(ShowCallers, () => _routine is not null);
        BuildRungEditCommands();
        BuildOpenRoutineCommands();
        Develop.Names = new LogicNames(() => _logic?.Points, DescriptionIn, (routine, operand) => _logic?.Describe(routine, operand));
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Descriptions) && _rungEdit is { } edit)
            {
                edit.Descriptions = Descriptions;
            }
        };
    }

    private static string? OperandIn(object? o) => o as string ?? (o as LadderTarget)?.Operand;

    /// <summary>A click on a rung marks it: what F2 edits, and where Back comes back to.</summary>
    public void SelectLine(LogicLineViewModel line)
    {
        if (_routine is { } routine && routine.Lines.Contains(line))
        {
            foreach (LogicLineViewModel l in routine.Lines)
            {
                l.IsHighlighted = ReferenceEquals(l, line);
            }

            References.Mark(routine.Title, line.ProjectLocation);
        }
    }

    /// <summary>Where the call goes, if the target is one.</summary>
    public RoutineInfo? CallTarget(LadderTarget? target)
    {
        RoutineInfo? called = _logic?.TargetOf(_routine?.Routine, target?.Instruction);

        // On an AOI's box only its title is the call; its rows are tags.
        return called is null || target?.Operand is null || Same(target.Operand, called.Name) && !called.OwnerIsAoi ? called : null;
    }

    public void Follow(LadderTarget? target)
    {
        _lastOperand = target?.Operand ?? _lastOperand;
        if (CallTarget(target) is { } called)
        {
            Visit(called, null);
        }
        else if (target?.Operand is { } operand && !(Test.IsOn && Drive(operand)))
        {
            CrossReferenceOf(operand);
        }
    }

    private void OnLogicPaneChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TraceViewModel.IsOpen))
        {
            return;
        }

        if (ReferenceEquals(sender, Trace) && Trace.IsOpen)
        {
            References.IsOpen = false;
        }
        else if (ReferenceEquals(sender, References) && References.IsOpen)
        {
            Trace.IsOpen = false;
        }

        OnPropertyChanged(nameof(IsLogicPaneOpen));
    }

    /// <summary>Opens the trace on a bit of the routine on screen.</summary>
    public async Task WhyAsync(string? operand)
    {
        string? asked = operand ?? _lastOperand ?? References.Operand;
        if (_routine?.Routine is not { } routine || string.IsNullOrWhiteSpace(asked))
        {
            LogicMessage = "Click a contact or a coil on a rung first.";
            return;
        }

        LogicMessage = null;
        SelectedTab = LogicTab;
        await Trace.AskAsync(routine, asked).ConfigureAwait(true);
    }

    /// <summary>Goes to the rung a line of the trace is about. The trace stays.</summary>
    public void GoToTrace(TraceRowViewModel? row)
    {
        if (row?.Step is not { Routine: { } at } step || (step.Location < 0 && Same(at.QualifiedName, _routine?.Title)))
        {
            return;
        }

        if (_logic?.Routine(at.QualifiedName) is not { } routine)
        {
            LogicMessage = $"{at.QualifiedName} is only in your drafts so far; see it on the Develop tab.";
            return;
        }

        if (at.Language != RoutineLanguage.Ladder)
        {
            Visit(routine, step.Location);
            return;
        }

        // The trace is of the logic with the edits in it, and its rungs are counted there.
        Visit(routine, null);
        if (_showOriginal && RoutineHasEdits)
        {
            ShowOriginal = false;
        }

        if (step.Location >= 0)
        {
            ShowDraftRung(step.Location);
        }

        if (step.Instance is { } instance && Test.Instances.Contains(instance))
        {
            Test.Instance = instance;
        }
    }

    /// <summary>A click in a test: turns the bit over, and says so when the logic will write it again.</summary>
    private bool Drive(string operand)
    {
        if (!Test.Click(operand))
        {
            return false;
        }

        if (Test.PointOf(operand) is { IsBool: true, IsForced: false }
            && _logic?.Find(_routine?.Routine, operand) is { } found && found.Hits.Any(h => h.Overlaps && h.Use.Access == TagAccess.Write))
        {
            Test.Message += " Logic writes it, so a scan can change it back; right-click to force it.";
        }

        return true;
    }

    private void GoToIssue(SimIssue? issue)
    {
        if (issue is null)
        {
            return;
        }

        if (_logic?.Routine(issue.Routine) is not { } routine)
        {
            LogicMessage = $"{issue.Routine} is only in your drafts so far; see it on the Develop tab.";
            return;
        }

        Visit(routine, null);
        ShowDraftRung(issue.Rung);
    }

    /// <summary>Follows a name in a line of structured text: a routine after JSR, otherwise a tag.</summary>
    public void FollowName(string name)
    {
        if (_logic?.Find(_routine?.Routine, name) is null && _logic?.RoutineBeside(_routine?.Routine, name) is { } routine)
        {
            Visit(routine, null);
        }
        else
        {
            CrossReferenceOf(name);
        }
    }

    /// <summary>Lists every use of an operand under the logic. False when it names no tag.</summary>
    public bool CrossReferenceOf(string? operand)
    {
        if (string.IsNullOrWhiteSpace(operand))
        {
            return false;
        }

        if (_logic?.Find(_routine?.Routine, operand) is not { } found)
        {
            LogicMessage = TagReference.BaseNames(operand).Count > 0 ? $"{operand} is not declared in this export." : null;
            return false;
        }

        Show(found);
        return true;
    }

    private void Show(OperandReferences found)
    {
        LogicMessage = null;
        References.Show(found);
        References.IsOpen = true;
        if (_routine is { } r)
        {
            References.Mark(r.Title, SelectedLine?.ProjectLocation);
        }
    }

    public void GoToWriter(string? operand)
    {
        if ((operand ?? References.Operand) is not { } asked)
        {
            LogicMessage = "Click an operand on a rung first.";
            return;
        }

        if (!CrossReferenceOf(asked))
        {
            return;
        }

        IReadOnlyList<ReferenceRowViewModel> writers = References.Writers;
        if (writers.Count == 0)
        {
            LogicMessage = $"Nothing in this export's logic writes {References.Operand}. It may be an input, or written by an HMI, a message or another controller.";
            return;
        }

        // On one of them already: the next, round to the first. That is how two coils show themselves.
        int at = _routine is { } r ? writers.ToList().FindIndex(w => w.IsAt(r.Title, SelectedLine?.ProjectLocation)) : -1;
        ReferenceRowViewModel next = writers[(at + 1) % writers.Count];
        GoToUse(next);
        LogicMessage = writers.Count == 1
            ? at == 0 ? $"This is the only rung that writes {References.Operand}." : null
            : $"{writers.Count} places write {References.Operand}; go again for the next one.";
    }

    /// <summary>Opens the rung a cross-reference row is about.</summary>
    public void GoToUse(ReferenceRowViewModel? row)
    {
        if (row is not null && _logic?.Routine(row.Use.Routine) is { } routine)
        {
            References.Selected = row;
            Visit(routine, row.Use.Location);
        }
    }

    private void StepUse(int by)
    {
        IReadOnlyList<ReferenceRowViewModel> rows = References.Rows;
        if (rows.Count == 0)
        {
            return;
        }

        int at = References.Selected is { } s ? rows.ToList().IndexOf(s) : by > 0 ? -1 : 0;
        GoToUse(rows[(at + by + rows.Count) % rows.Count]);
    }

    private void ShowCallers()
    {
        if (_routine is { } shown && _logic is not null)
        {
            LogicMessage = null;
            References.ShowCallers(shown.Routine, _logic.CallersOf(shown.Routine));
            References.IsOpen = true;
            SelectedTab = LogicTab;
        }
    }

    private void GoToItem(GoToItem item)
    {
        if (item.Routine is { } routine)
        {
            Visit(routine, item.Location);
        }
        else if (item.Tag is { } tag && _logic is not null)
        {
            if (_selectedTab != LogicTab)
            {
                Remember();
                SelectedTab = LogicTab;
            }

            Show(_logic.Find(tag, item.Rest));
        }
    }

    /// <summary>Puts a routine on the Logic tab at a rung, remembering where that was left from.</summary>
    private void Visit(RoutineInfo routine, int? location)
    {
        Remember();
        Arrive(routine, location);
    }

    private void Arrive(RoutineInfo routine, int? location)
    {
        LogicMessage = null;
        bool other = _routine is null || !ReferenceEquals(_routine.Routine, routine);
        if (other)
        {
            LeaveRoutine();
            KeepRungEdit();
            Routine = ViewOf(routine);
        }

        // Structured text cannot be drawn, and a highlighted ST line needs the text view; a rung
        // keeps whichever view the person chose.
        int index = _routine!.Highlight(location);
        SelectedTab = LogicTab;
        References.Mark(routine.QualifiedName, location);
        if (index >= 0 || (other && _routine.Lines.Count > 0))
        {
            // Another routine with no rung named starts at its top, not where the last was scrolled to.
            LineFocusRequested?.Invoke(this, Math.Max(index, 0));
        }
        else if (location is not null && _routine.Lines.Count > 0)
        {
            LogicMessage = "That rung is not in the version shown - it may have been removed by your edits. Show original has it.";
        }
    }

    private Place Here() => new(_selectedTab, _routine?.Routine.QualifiedName, SelectedLine is { ProjectLocation: >= 0 and var at } ? at : null);

    private void Remember()
    {
        Place here = Here();
        if (_back.LastOrDefault() != here)
        {
            _back.Add(here);
            if (_back.Count > HistoryLimit)
            {
                _back.RemoveAt(0);
            }
        }

        _forward.Clear();
        NotifyTravel();
    }

    private void Travel(List<Place> from, List<Place> to)
    {
        // Somewhere already on screen is not a step: clicking a rung and jumping to it, say.
        Place here = Here();
        while (from.Count > 0 && from[^1] == here)
        {
            from.RemoveAt(from.Count - 1);
        }

        if (from.Count > 0)
        {
            Place place = from[^1];
            from.RemoveAt(from.Count - 1);
            to.Add(here);
            if (place.Routine is { } name && _logic?.Routine(name) is { } routine)
            {
                Arrive(routine, place.Location);
            }

            SelectedTab = place.Tab;
        }

        NotifyTravel();
    }

    private void NotifyTravel()
    {
        BackCommand.NotifyCanExecuteChanged();
        ForwardCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// A project was read: a new index. The way back survives a reload of the same controller -
    /// writing the drafts into the export reads it again - and is dropped for another one.
    /// </summary>
    private void ResetNavigation(ProjectAnalysis? analysis)
    {
        bool same = analysis is not null && Same(_controller, analysis.Project.Controller.Name);
        _controller = analysis?.Project.Controller.Name;
        _logic = analysis is null ? null : new LogicReferences(analysis);
        ResetOpenRoutines(same, _logic);
        LogicMessage = null;
        GoTo.IsOpen = false;
        ReplaceTag.Close();
        References.Clear();
        Trace.Clear();
        _lastOperand = null;
        Test.Reset(keepWatches: same);
        if (!same)
        {
            _back.Clear();
            _forward.Clear();
        }

        NotifyTravel();
        OnPropertyChanged(nameof(Descriptions));
    }

    private string? _controller;

    private void OnRoutineChanged()
    {
        MarkOpenRoutine();
        SelectInOrganizer();
        Test.RoutineChanged();
        ReplaceTag.Refresh();
        ShowCallersCommand.NotifyCanExecuteChanged();
        NotifyRungEditCommands();
    }

    /// <summary>
    /// The organizer follows the routine on screen, however it was reached. The field is set before
    /// the node is selected, so the tree telling the view model about it is not a second visit.
    /// </summary>
    private void SelectInOrganizer()
    {
        if (_routine?.Routine is not { } routine
            || Navigator.Select(root => PathTo(root, routine)).FirstOrDefault(p => p.Count > 0) is not { } path)
        {
            return;
        }

        NavNodeViewModel node = path[^1];
        if (ReferenceEquals(node, _selectedNode))
        {
            return;
        }

        foreach (NavNodeViewModel parent in path.Take(path.Count - 1))
        {
            parent.IsExpanded = true;
        }

        _selectedNode = node;
        OnPropertyChanged(nameof(SelectedNode));
        node.IsSelected = true;
    }

    private static List<NavNodeViewModel> PathTo(NavNodeViewModel from, RoutineInfo routine)
    {
        if (ReferenceEquals(from.Target, routine) || from.Target is AoiInfo aoi && routine.OwnerIsAoi && Same(aoi.Name, routine.Owner))
        {
            return [from];
        }

        foreach (NavNodeViewModel child in from.Children)
        {
            if (PathTo(child, routine) is { Count: > 0 } rest)
            {
                return [from, .. rest];
            }
        }

        return [];
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
