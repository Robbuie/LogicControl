using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Xml;
using LogicControl.App.Composition;
using LogicControl.Core.Authoring;
using LogicControl.Core.Model;
using LogicControl.Core.Simulation;

namespace LogicControl.App.ViewModels;

/// <summary>
/// The Logic tab's test mode: the open project, with the drafts in it, run on this PC against its
/// own copy of the tags. Nothing it does reaches the export, the drafts or a controller.
///
/// <para>The window calls <see cref="Advance"/> on a timer while it runs; everything happens on the UI
/// thread, a slice at a time, so a tag can be changed between two scans without a lock. A project too
/// big to keep up runs slower than real time and says so.</para>
/// </summary>
public sealed class TestViewModel : ObservableObject
{
    /// <summary>The longest one <see cref="Advance"/> scans for, so the window stays usable.</summary>
    private const int SliceMs = 40;

    private readonly Func<PlcProject?> _project;
    private readonly Func<DevelopmentSet> _drafts;
    private readonly Func<RoutineViewModel?> _routine;
    private readonly Func<bool> _showsOther;
    private Simulator? _sim;
    private string? _draftsRun;
    private int _starting;
    private bool _isStarting;
    private bool _isRunning;
    private double _owed;
    private double _speed = 1;
    private int _tick;
    private int _scanMs = 20;
    private int _scope;
    private string? _message;
    private string _newWatch = string.Empty;
    private WatchRowViewModel? _selectedWatch;

    /// <param name="project">The open project.</param>
    /// <param name="drafts">The drafts to run with it.</param>
    /// <param name="routine">The routine on screen.</param>
    /// <param name="showsOther">The routine on screen is the project's own, and the test runs an edited one.</param>
    public TestViewModel(Func<PlcProject?> project, Func<DevelopmentSet> drafts, Func<RoutineViewModel?> routine, Func<bool> showsOther)
    {
        _project = project;
        _drafts = drafts;
        _routine = routine;
        _showsOther = showsOther;
        ToggleCommand = new RelayCommand(() => IsOn = !(IsOn || _isStarting), () => _project() is not null);
        RunCommand = new RelayCommand(() => IsRunning = !IsRunning, () => IsOn && Fault is null);
        ScanCommand = new RelayCommand(ScanOnce, () => IsOn && !IsRunning && Fault is null);
        RestartCommand = new RelayCommand(Restart, () => IsOn);
        ReleaseForcesCommand = new RelayCommand(ReleaseForces, () => ForceCount > 0);
        AddWatchCommand = new RelayCommand(() =>
        {
            if (Watch(_newWatch))
            {
                NewWatch = string.Empty;
            }
        });
        RemoveWatchCommand = new RelayParameterCommand(o => Watched.Remove((o as WatchRowViewModel)!), o => o is WatchRowViewModel);
    }

    public RelayCommand ToggleCommand { get; }

    /// <summary>Runs, or pauses.</summary>
    public RelayCommand RunCommand { get; }

    public RelayCommand ScanCommand { get; }

    /// <summary>Back to the export's values and the first scan, with no forces.</summary>
    public RelayCommand RestartCommand { get; }

    public RelayCommand ReleaseForcesCommand { get; }

    public RelayCommand AddWatchCommand { get; }

    public RelayParameterCommand RemoveWatchCommand { get; }

    // ------------------------------------------------------------------ on and off

    /// <summary>Test mode. Turning it on reads the export's values first, off the UI thread.</summary>
    public bool IsOn
    {
        get => _sim is not null;
        set
        {
            if (value && _sim is null && !_isStarting)
            {
                _ = StartAsync();
            }
            else if (!value)
            {
                Stop();
            }
        }
    }

    public bool IsStarting
    {
        get => _isStarting;
        private set => SetProperty(ref _isStarting, value);
    }

    /// <summary>Starts a test. Never throws; <see cref="Message"/> says what went wrong.</summary>
    public async Task StartAsync()
    {
        if (_project() is not { } project)
        {
            return;
        }

        int start = ++_starting;
        IsStarting = true;
        Message = null;
        DevelopmentSet drafts = _drafts().Clone();
        (Simulator? sim, string? problem) = await Task.Run(() =>
        {
            string? unread = null;
            ExportValues? values = null;
            try
            {
                values = ExportValues.Read(project.SourcePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
            {
                unread = $"Every tag starts at zero: the export's values could not be read ({ex.Message})";
            }

            return ((Simulator?)new Simulator(project, drafts, values), unread);
        }).ConfigureAwait(true);

        // Turned off, or another project opened, while the values were read.
        if (start != _starting || !ReferenceEquals(project, _project()))
        {
            return;
        }

        IsStarting = false;
        _sim = sim;
        Message = problem;
        Live = new LiveLogic(this);
        ApplyScope();
        Restart();
        RaiseOn();
    }

    public void Stop()
    {
        _starting++;
        IsStarting = false;
        IsRunning = false;
        if (_sim is null)
        {
            return;
        }

        _sim = null;
        Live = null;
        Issues = [];
        Message = null;
        RaiseOn();
        ForcesChanged();
    }

    /// <summary>Another project: its test and its watch list go.</summary>
    internal void Reset(bool keepWatches)
    {
        Stop();
        if (!keepWatches)
        {
            Watched.Clear();
        }

        ToggleCommand.NotifyCanExecuteChanged();
    }

    private void RaiseOn()
    {
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(Live));
        Notify();
    }

    private void Notify()
    {
        RunCommand.NotifyCanExecuteChanged();
        ScanCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();
        ReleaseForcesCommand.NotifyCanExecuteChanged();
    }

    // ------------------------------------------------------------------ scanning

    /// <summary>Scanning continuously. The window's timer follows this.</summary>
    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (SetProperty(ref _isRunning, value && IsOn && Fault is null))
            {
                _owed = 0;
                _speed = 1;
                OnPropertyChanged(nameof(RunText));
                Notify();
                RefreshIssues();
                Refresh();
            }
        }
    }

    public string RunText => _isRunning ? "Pause" : "Run";

    /// <summary>Scans as much as <paramref name="elapsedMs"/> of real time is worth, or as much as fits.</summary>
    public void Advance(double elapsedMs)
    {
        if (_sim is not { } sim || !_isRunning)
        {
            return;
        }

        _owed += Math.Min(elapsedMs, 1000);
        double due = _owed;
        var clock = Stopwatch.StartNew();
        while (_owed >= sim.ScanMs && sim.Fault is null)
        {
            sim.Scan();
            _owed -= sim.ScanMs;
            if (clock.ElapsedMilliseconds >= SliceMs)
            {
                break;
            }
        }

        // What did not fit is let go rather than owed for ever, and the pace is said.
        bool behind = _owed >= sim.ScanMs;
        double pace = behind ? (due - _owed) / due : 1;
        _speed = _speed * 0.8 + pace * 0.2;
        _owed = behind ? 0 : _owed;
        AfterScan();
    }

    private void ScanOnce()
    {
        _sim?.Scan();
        RefreshIssues();
        AfterScan();
    }

    private void Restart()
    {
        if (_sim is { } sim)
        {
            DevelopmentSet drafts = _drafts();
            _draftsRun = drafts.ToSnapshot();
            sim.Restart(drafts);
            RefreshIssues();
            ForcesChanged();
            AfterScan();
            Notify();
        }
    }

    private void AfterScan()
    {
        if (Fault is not null)
        {
            IsRunning = false;
            Notify();
        }

        Refresh();
    }

    /// <summary>The drafts changed: the test goes on with them, its tags as they are.</summary>
    internal void DraftsChanged()
    {
        if (_sim is not { } sim)
        {
            return;
        }

        DevelopmentSet drafts = _drafts();
        string now = drafts.ToSnapshot();
        if (now != _draftsRun)
        {
            _draftsRun = now;
            sim.Change(drafts);
            Message = "Running your edit now. Tags kept their values.";
            RefreshIssues();
            Refresh();
            Notify();
        }
    }

    /// <summary>What one scan adds to the test's clock, in milliseconds.</summary>
    public int ScanMs
    {
        get => _scanMs;
        set
        {
            if (value > 0 && SetProperty(ref _scanMs, value) && _sim is { } sim)
            {
                sim.ScanMs = value;
            }
        }
    }

    public IReadOnlyList<int> ScanChoices { get; } = [5, 10, 20, 50, 100, 500, 1000];

    public IReadOnlyList<string> ScopeChoices { get; } = ["Everything scheduled", "This program only", "This routine only"];

    /// <summary>
    /// Index into <see cref="ScopeChoices"/>. The narrower ones mean the routine on screen when they
    /// are chosen, and keep meaning it while other logic is looked at.
    /// </summary>
    public int Scope
    {
        get => _scope;
        set
        {
            if (value >= 0 && SetProperty(ref _scope, value))
            {
                ApplyScope();
                Restart();
            }
        }
    }

    private void ApplyScope()
    {
        if (_sim is { } sim)
        {
            sim.ScanMs = _scanMs;
            sim.Choose((SimScope)_scope, _routine()?.Routine);
        }
    }

    // ------------------------------------------------------------------ what it shows

    /// <summary>What the drawn rungs ask for their state, or null when there is no test.</summary>
    public LiveLogic? Live { get; private set; }

    /// <summary>Goes up with every change, which is what makes the rungs on screen draw again.</summary>
    public int Tick
    {
        get => _tick;
        private set => SetProperty(ref _tick, value);
    }

    public string? Fault => _sim?.Fault is { } f ? $"Stopped: {f} Restart, or change the logic, to go on." : null;

    public bool HasFault => Fault is not null;

    /// <summary>One line: what the last thing done did, or why it did nothing.</summary>
    public string? Message
    {
        get => _message;
        internal set
        {
            if (SetProperty(ref _message, value))
            {
                OnPropertyChanged(nameof(HasMessage));
            }
        }
    }

    public bool HasMessage => !string.IsNullOrEmpty(_message);

    public string Status
    {
        get
        {
            if (_sim is not { } sim)
            {
                return string.Empty;
            }

            string state = HasFault ? "Faulted" : !_isRunning ? "Paused"
                : _speed < 0.9 ? $"Running at {Math.Max(1, _speed * 100).ToString("0", CultureInfo.InvariantCulture)}% of real time" : "Running";
            string scope = sim.Scope switch { SimScope.Program => $"   ·   only {sim.ScopeRoutine!.Split('/')[0]}", SimScope.Routine => $"   ·   only {sim.ScopeRoutine}", _ => string.Empty };
            return $"{state}   ·   {Clock}   ·   {sim.Scans.ToString("N0", CultureInfo.InvariantCulture)} scans{scope}";
        }
    }

    /// <summary>The test's own time.</summary>
    public string Clock => _sim is { Now: var now }
        ? TimeSpan.FromMilliseconds(now).ToString(now >= 3_600_000 ? @"h\:mm\:ss" : @"m\:ss\.f", CultureInfo.InvariantCulture) : string.Empty;

    /// <summary>Said when the routine on screen shows no power, so that it is not taken for logic that is off.</summary>
    public string? NotScanned
    {
        get
        {
            if (_sim is not { Scans: > 0 } sim || _routine() is not { IsLadder: true } shown || shown.Lines.Count == 0)
            {
                return null;
            }

            if (_showsOther())
            {
                return "This is the project's own version. The test runs your edited one: untick Show original to see it.";
            }

            for (int i = 0; i < shown.Lines.Count; i++)
            {
                if (StateOf(shown, i) is { Scanned: true })
                {
                    return null;
                }
            }

            return "The last scan did not run this routine: nothing scheduled calls it, or its call is off.";
        }
    }

    public bool IsNotScanned => NotScanned is not null;

    public int ForceCount => _sim?.Memory.ForceCount ?? 0;

    public string ForceText => $"Release forces ({ForceCount.ToString(CultureInfo.InvariantCulture)})";

    public bool HasForces => ForceCount > 0;

    /// <summary>What the logic that ran has in it that is not simulated.</summary>
    public IReadOnlyList<SimIssue> Issues { get; private set; } = [];

    public bool HasIssues => Issues.Count > 0;

    public string IssuesText => $"Not simulated ({Issues.Count.ToString(CultureInfo.InvariantCulture)})";

    /// <summary>For an Add-On's logic: the calls that have run, and which one's data is shown.</summary>
    public IReadOnlyList<string> Instances { get; private set; } = [];

    public bool HasInstances => Instances.Count > 0;

    public string? Instance
    {
        get => _routine() is { Routine: { OwnerIsAoi: true, Owner: var aoi } } ? _sim?.InstanceShown(aoi) : null;
        set
        {
            // A list that is being refilled hands back null; that is not a choice.
            if (value is not null && _sim is { } sim && _routine() is { Routine: { OwnerIsAoi: true, Owner: var aoi } } && sim.InstanceShown(aoi) != value)
            {
                sim.ShowInstance(aoi, value);
                Refresh();
            }
        }
    }

    /// <summary>Another routine, or another version of it, is on screen.</summary>
    internal void RoutineChanged()
    {
        if (_sim is not null)
        {
            Refresh();
        }
    }

    internal SimRungState? StateOf(LogicLineViewModel line) =>
        _routine() is { } shown && line.RungText is not null && IndexOf(shown, line) is >= 0 and var i ? StateOf(shown, i) : null;

    private SimRungState? StateOf(RoutineViewModel shown, int line)
    {
        LogicLineViewModel l = shown.Lines[line];
        return l.IsRemoved || _showsOther() ? null : _sim?.StateOf(shown.Title, shown.IsEdited ? l.Location : line, l.RungText);
    }

    private static int IndexOf(RoutineViewModel shown, LogicLineViewModel line)
    {
        // Its number is its row in all but a partial export or an edited routine.
        if (line.Location >= 0 && line.Location < shown.Lines.Count && ReferenceEquals(shown.Lines[line.Location], line))
        {
            return line.Location;
        }

        for (int i = 0; i < shown.Lines.Count; i++)
        {
            if (ReferenceEquals(shown.Lines[i], line))
            {
                return i;
            }
        }

        return -1;
    }

    private void RefreshIssues()
    {
        Issues = _sim?.Issues() ?? [];
        OnPropertyChanged(nameof(Issues));
        OnPropertyChanged(nameof(HasIssues));
        OnPropertyChanged(nameof(IssuesText));
    }

    private void Refresh()
    {
        Tick++;
        if (_isRunning && _tick % 20 == 0)
        {
            RefreshIssues();
        }

        IReadOnlyList<string> instances = _sim is { } sim && _routine() is { Routine: { OwnerIsAoi: true, Owner: var aoi } } ? sim.InstancesOf(aoi) : [];
        if (!instances.SequenceEqual(Instances))
        {
            Instances = instances;
            OnPropertyChanged(nameof(Instances));
            OnPropertyChanged(nameof(HasInstances));
        }

        foreach (string name in new[] { nameof(Status), nameof(Fault), nameof(HasFault), nameof(NotScanned), nameof(IsNotScanned), nameof(Instance) })
        {
            OnPropertyChanged(name);
        }

        foreach (WatchRowViewModel row in Watched)
        {
            row.Refresh();
        }
    }

    private void ForcesChanged()
    {
        OnPropertyChanged(nameof(ForceCount));
        OnPropertyChanged(nameof(ForceText));
        OnPropertyChanged(nameof(HasForces));
        ReleaseForcesCommand.NotifyCanExecuteChanged();
        Refresh();
    }

    // ------------------------------------------------------------------ driving it

    /// <summary>What an operand on the routine on screen is on, or null.</summary>
    public SimPoint? PointOf(string? operand) => PointOf(_routine()?.Routine, operand);

    internal SimPoint? PointOf(RoutineInfo? routine, string? operand) => _sim?.Point(routine, operand);

    /// <summary>Why a bit is what it is in the test now, or null when it is not a bit there.</summary>
    internal TraceResult? Why(RoutineInfo routine, string operand) => _sim?.Why(routine, operand);

    /// <summary>A number was clicked: the window puts the caret in <see cref="SelectedWatch"/>'s box.</summary>
    public event EventHandler? ValueWanted;

    /// <summary>
    /// A click on an operand: a bit is turned over, a number goes to the watch list to be typed over.
    /// False when it is neither, and the click means what it does without a test.
    /// </summary>
    public bool Click(string? operand)
    {
        if (PointOf(operand) is not { IsValue: true } point)
        {
            return false;
        }

        if (point.IsBool)
        {
            Message = $"{point.Operand} is now {(point.Toggle() ? "on" : "off")}{(point.IsForced ? " (forced)" : string.Empty)}.";
            Refresh();
        }
        else
        {
            Watch(point.Operand);
            Message = $"Type a value for {point.Operand} in the watch list and press Enter.";
            ValueWanted?.Invoke(this, EventArgs.Empty);
        }

        return true;
    }

    public void Force(string operand, string? value)
    {
        if (PointOf(operand) is { } point && point.Force(value))
        {
            Message = $"{point.Operand} is held at {point.Text} whatever the logic writes, until you release it.";
            ForcesChanged();
        }
    }

    public void Release(string operand)
    {
        PointOf(operand)?.Release();
        Message = $"{operand} is released.";
        ForcesChanged();
    }

    private void ReleaseForces()
    {
        _sim?.Memory.ReleaseAll();
        Message = "Every force is released.";
        ForcesChanged();
    }

    // ------------------------------------------------------------------ the watch list

    public ObservableCollection<WatchRowViewModel> Watched { get; } = [];

    public WatchRowViewModel? SelectedWatch
    {
        get => _selectedWatch;
        set => SetProperty(ref _selectedWatch, value);
    }

    /// <summary>The box that adds a tag by name.</summary>
    public string NewWatch
    {
        get => _newWatch;
        set => SetProperty(ref _newWatch, value ?? string.Empty);
    }

    /// <summary>Puts an operand of the routine on screen on the watch list, or selects it when it is there.</summary>
    public bool Watch(string? operand)
    {
        string name = (operand ?? string.Empty).Trim();
        if (_routine()?.Routine is not { } routine || PointOf(routine, name) is not { Text: not null })
        {
            Message = name.Length == 0 ? null : $"{name} is not a single value here. Give a member, an element or a bit of it.";
            return false;
        }

        WatchRowViewModel? row = Watched.FirstOrDefault(w => w.Is(routine, name));
        if (row is null)
        {
            Watched.Add(row = new WatchRowViewModel(this, routine, name));
        }

        SelectedWatch = row;
        return true;
    }

    internal bool Set(WatchRowViewModel row, string text)
    {
        if (PointOf(row.Routine, row.Operand) is not { } point)
        {
            return false;
        }

        bool done = point.TrySet(text);
        Message = done ? null : $"\"{text}\" is not a value {row.Operand} ({point.TypeName}) can have.";
        Refresh();
        return done;
    }

    internal void SetForced(WatchRowViewModel row, bool forced)
    {
        if (PointOf(row.Routine, row.Operand) is { } point)
        {
            if (forced)
            {
                point.Force();
            }
            else
            {
                point.Release();
            }

            ForcesChanged();
        }
    }
}

/// <summary>Hands the drawn rungs their state after the last scan.</summary>
public sealed class LiveLogic(TestViewModel test)
{
    public SimRungState? StateOf(LogicLineViewModel? line) => line is null ? null : test.StateOf(line);
}

/// <summary>A tag kept in view while other logic is looked at.</summary>
public sealed class WatchRowViewModel : ObservableObject
{
    private readonly TestViewModel _test;

    internal WatchRowViewModel(TestViewModel test, RoutineInfo routine, string operand)
    {
        _test = test;
        Routine = routine;
        Operand = operand;
        ToggleCommand = new RelayCommand(() => _test.Set(this, IsTrue ? "0" : "1"));
    }

    public string Operand { get; }

    internal RoutineInfo Routine { get; }

    /// <summary>Where its name is meant: a program, or the Add-On whose shown instance it follows.</summary>
    public string Where => Routine.Owner;

    public RelayCommand ToggleCommand { get; }

    private SimPoint? Point => _test.PointOf(Routine, Operand);

    /// <summary>The value now. Setting it writes it into the test.</summary>
    public string Value
    {
        get => Point?.Text ?? "-";
        set
        {
            if (!_test.Set(this, value))
            {
                OnPropertyChanged();
            }
        }
    }

    public bool IsBool => Point?.IsBool == true;

    public bool IsTrue => Point is { IsBool: true, IsOn: true };

    public bool IsForced
    {
        get => Point?.IsForced == true;
        set => _test.SetForced(this, value);
    }

    /// <summary>A value is being typed: the test's own changes stay out of the box until it is done.</summary>
    public bool IsEditing { get; set; }

    internal bool Is(RoutineInfo routine, string operand) =>
        string.Equals(operand, Operand, StringComparison.OrdinalIgnoreCase) && string.Equals(routine.Owner, Routine.Owner, StringComparison.OrdinalIgnoreCase);

    internal void Refresh()
    {
        if (!IsEditing)
        {
            OnPropertyChanged(nameof(Value));
        }

        OnPropertyChanged(nameof(IsBool));
        OnPropertyChanged(nameof(IsTrue));
        OnPropertyChanged(nameof(IsForced));
    }
}
