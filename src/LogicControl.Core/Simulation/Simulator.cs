using System.Globalization;
using LogicControl.Core.Authoring;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;

namespace LogicControl.Core.Simulation;

/// <summary>How much of the project a test scans.</summary>
public enum SimScope
{
    /// <summary>Every scheduled program, task by task.</summary>
    Controller,

    /// <summary>One program: its main routine and what that calls.</summary>
    Program,

    /// <summary>One routine and what it calls.</summary>
    Routine,
}

/// <summary>Something a test does not do as a controller would: which rung, and why.</summary>
public sealed record SimIssue(string Routine, int Rung, string Text);

/// <summary>
/// Runs ladder logic on this PC, so a change can be tried before it goes near a controller. It
/// has its own copy of the tags, starting from the export's values, and its own clock: a scan moves
/// time on by <see cref="ScanMs"/>, whatever it took. No I/O, no messages, no controller.
///
/// <para>It never guesses. An instruction it does not simulate is left out and marked, and what would
/// follow from a condition it cannot work out is neither run nor drawn as on or off.</para>
///
/// <para>Not thread safe: scan it and change its tags from one thread.</para>
/// </summary>
public sealed class Simulator
{
    /// <summary>A pass over a program that has scanned this many rungs is a loop: a controller's watchdog would have stopped it.</summary>
    internal const int Watchdog = 1_000_000;

    private const int DeepestCall = 60;

    private readonly ExportValues? _values;
    private readonly PlcProject _original;
    private PlcProject _project;
    private SimMemory _memory;
    private SimInstructions _compiler;
    private Dictionary<string, AoiInfo> _aois;
    private Dictionary<string, RoutineInfo> _routines;
    private readonly Dictionary<RoutineInfo, SimRung[]> _rungs = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<RoutineInfo, Dictionary<string, int>> _labels = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, SimFrame> _programs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SimFrame> _checks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<SimFrame>> _instances = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _shown = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _taskDue = new(StringComparer.OrdinalIgnoreCase);
    private SimFrame? _bench;
    private PowerTrace? _trace;
    private long _pass;

    public Simulator(PlcProject project, DevelopmentSet? drafts = null, ExportValues? values = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        _original = project;
        _values = values;
        Load(drafts);
    }

    /// <summary>What one scan adds to the clock.</summary>
    public int ScanMs { get; set; } = 20;

    /// <summary>The test's own clock, in milliseconds since it started.</summary>
    public long Now { get; private set; }

    public long Scans { get; private set; }

    /// <summary>What stopped the test - a major fault in a controller - or null.</summary>
    public string? Fault { get; private set; }

    public SimScope Scope { get; private set; }

    /// <summary>The routine a narrower scope is about.</summary>
    public string? ScopeRoutine { get; private set; }

    public SimMemory Memory => _memory;

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_project), nameof(_memory), nameof(_compiler), nameof(_aois), nameof(_routines))]
    private void Load(DevelopmentSet? drafts)
    {
        _project = DraftedProject.Of(_original, drafts);
        _memory = new SimMemory(_project, _values);
        _compiler = new SimInstructions(_memory, this);
        _aois = _project.AddOnInstructions.GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        _routines = _project.AllRoutines.GroupBy(r => r.QualifiedName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        _rungs.Clear();
        _labels.Clear();
        _programs.Clear();
        _checks.Clear();
        _instances.Clear();
        _bench = null;
        _trace = null;
    }

    // ------------------------------------------------------------------ running

    /// <summary>What to scan. Takes effect on the next scan; a routine newly in it is prescanned by <see cref="Restart"/>.</summary>
    public void Choose(SimScope scope, RoutineInfo? routine)
    {
        Scope = routine is null ? SimScope.Controller : scope;
        ScopeRoutine = Scope == SimScope.Controller ? null : routine!.QualifiedName;
        _bench = null;
    }

    /// <summary>
    /// Back to the export's values and the first scan, prescanned like a controller going to Run:
    /// OTEs off, timers reset, one-shots armed so they do not fire on the first scan. Forces are dropped.
    /// </summary>
    public void Restart(DevelopmentSet? drafts)
    {
        Load(drafts);
        Now = 0;
        Scans = 0;
        Fault = null;
        _taskDue.Clear();
        SetPresets(_ => true);
        Prescan();
        _memory.FirstScan.Write(SimNumber.Of(true));
    }

    /// <summary>
    /// Goes on with changed logic, like an online edit: tags keep what they hold, new ones start at
    /// zero, and nothing is prescanned.
    /// </summary>
    public void Change(DevelopmentSet? drafts)
    {
        SimMemory held = _memory;
        var known = _routines.ToDictionary(r => r.Key, r => r.Value.Rungs.Select(x => x.Text).ToHashSet(StringComparer.Ordinal), StringComparer.OrdinalIgnoreCase);
        Load(drafts);
        _memory.Inherit(held);
        SetPresets(r => !(known.TryGetValue(r.Routine, out HashSet<string>? texts) && texts.Contains(r.Text)));
        Fault = null;
    }

    public void Scan()
    {
        if (Fault is not null)
        {
            return;
        }

        Now += ScanMs;
        Scans++;
        Guarded(() =>
        {
            foreach ((RoutineInfo routine, SimFrame frame) in Due())
            {
                new SimRun(this, ++_pass, Now).Call(routine, frame);
            }
        });
        _memory.FirstScan.Write(SimNumber.Zero);
    }

    private void Prescan() => Guarded(() =>
    {
        foreach ((RoutineInfo routine, SimFrame frame) in All())
        {
            new SimRun(this, ++_pass, Now) { Prescan = true }.Call(routine, frame);
        }
    });

    private void Guarded(Action scan)
    {
        try
        {
            scan();
        }
        catch (SimFaultException ex)
        {
            Fault = ex.Message;
        }
    }

    /// <summary>What this scan runs: periodic tasks whose time has come, then the continuous one.</summary>
    private IEnumerable<(RoutineInfo Routine, SimFrame Frame)> Due()
    {
        foreach ((TaskInfo? task, List<(RoutineInfo, SimFrame)> runs) in Scheduled())
        {
            if (task is { RateMs: { } rate and > 0 } && Is(task.Type, "PERIODIC"))
            {
                if (_taskDue.TryGetValue(task.Name, out long due) && Now < due)
                {
                    continue;
                }

                // Faster than the scan is once a scan: more would only repeat the same inputs.
                _taskDue[task.Name] = Now + (long)Math.Max(1, rate);
            }

            foreach ((RoutineInfo, SimFrame) run in runs)
            {
                yield return run;
            }
        }
    }

    private IEnumerable<(RoutineInfo Routine, SimFrame Frame)> All() => Scheduled().SelectMany(t => t.Runs);

    private IEnumerable<(TaskInfo? Task, List<(RoutineInfo, SimFrame)> Runs)> Scheduled()
    {
        if (Scope != SimScope.Controller && ScopeRoutine is { } name && _routines.TryGetValue(name, out RoutineInfo? chosen))
        {
            RoutineInfo routine = Scope == SimScope.Program && !chosen.OwnerIsAoi
                ? MainOf(_project.Programs.First(p => Is(p.Name, chosen.Owner))) ?? chosen
                : chosen;
            return [(null, [(routine, routine.OwnerIsAoi ? Bench(routine) : FrameOf(routine.Owner))])];
        }

        List<TaskInfo> tasks = [.. _project.Tasks.Where(t => !t.InhibitTask && t.ScheduledPrograms.Count > 0 && !Is(t.Type, "EVENT"))
            .OrderBy(t => Is(t.Type, "PERIODIC") ? 0 : 1).ThenBy(t => t.Priority ?? 10)];
        if (tasks.Count == 0)
        {
            // An export of a program or a routine has no tasks: what it has is run.
            return [(null, [.. _project.Programs.Where(p => !p.Disabled).Select(p => MainOf(p) ?? p.Routines.FirstOrDefault())
                .OfType<RoutineInfo>().Select(r => (r, FrameOf(r.Owner)))])];
        }

        return tasks.Select(t => ((TaskInfo?)t, t.ScheduledPrograms
            .Select(n => _project.Programs.FirstOrDefault(p => Is(p.Name, n)))
            .Where(p => p is { Disabled: false })
            .Select(p => MainOf(p!)).OfType<RoutineInfo>()
            .Select(r => (r, FrameOf(r.Owner))).ToList()));
    }

    private static RoutineInfo? MainOf(ProgramInfo p) => p.Routines.FirstOrDefault(r => Is(r.Name, p.MainRoutineName));

    /// <summary>An instance of its own for an Add-On tested by itself.</summary>
    private SimFrame Bench(RoutineInfo routine)
    {
        if (_bench is null)
        {
            _bench = InstanceFrame(_aois[routine.Owner], "(test instance)", checking: false);
            (_bench.Instance!.Member("EnableIn") as SimAtom)?.Write(SimNumber.Of(true));
            (_instances.TryGetValue(routine.Owner, out List<SimFrame>? list) ? list : _instances[routine.Owner] = []).Add(_bench);
        }

        return _bench;
    }

    private SimFrame InstanceFrame(AoiInfo aoi, string name, bool checking)
    {
        var frame = new SimFrame(null, _memory.Create(aoi.Name) as SimStruct ?? throw new SimCannotException($"{aoi.Name} has no data."), name) { Checking = checking };
        foreach (TagInfo p in aoi.Parameters.Where(SimMemory.IsInOut))
        {
            frame.InOut[p.Name] = new SimPlace(_memory.Create(p.DataType, p.Dimensions));
        }

        return frame;
    }

    /// <summary>A preset written on a new rung as a number goes into its timer, as Studio 5000 puts it there when the rung is accepted.</summary>
    private void SetPresets(Func<(string Routine, string Text), bool> isNew)
    {
        foreach (RoutineInfo r in _routines.Values.Where(r => !r.OwnerIsAoi))
        {
            foreach (RungInfo rung in r.Rungs)
            {
                if (!(rung.Text.Contains("TO", StringComparison.OrdinalIgnoreCase) || rung.Text.Contains("CT", StringComparison.OrdinalIgnoreCase)) || !isNew((r.QualifiedName, rung.Text)))
                {
                    continue;
                }

                foreach (Instruction i in RungParser.Parse(rung.Text))
                {
                    if (i.Mnemonic.ToUpperInvariant() is "TON" or "TOF" or "RTO" or "CTU" or "CTD" && i.Operands.Count > 1
                        && SimNumber.TryParse(i.Operands[1], out SimNumber preset)
                        && Find(FrameOf(r.Owner), i.Operands[0]) is { Node: SimStruct timer } && timer.Member("PRE") is SimAtom pre)
                    {
                        pre.Write(preset);
                    }
                }
            }
        }
    }

    // ------------------------------------------------------------------ what the instructions ask for

    internal SimFrame FrameOf(string program)
    {
        if (!_programs.TryGetValue(program, out SimFrame? frame))
        {
            _programs[program] = frame = new SimFrame(program, null, program);
        }

        return frame;
    }

    internal SimFrame FrameOf(AoiInfo aoi, SimStruct data, string name)
    {
        if (!_instances.TryGetValue(aoi.Name, out List<SimFrame>? frames))
        {
            _instances[aoi.Name] = frames = [];
        }

        SimFrame? frame = frames.Find(f => ReferenceEquals(f.Instance, data));
        if (frame is null)
        {
            frames.Add(frame = new SimFrame(null, data, name));
        }

        return frame;
    }

    internal AoiInfo? AddOn(string name) => _aois.GetValueOrDefault(name);

    internal RoutineInfo? RoutineIn(RoutineInfo from, string name) => _routines.GetValueOrDefault($"{from.Owner}/{name.Trim()}");

    internal void MustBeLadder(RoutineInfo routine)
    {
        if (routine.IsProtected)
        {
            throw new SimCannotException($"{routine.QualifiedName} is source-protected.");
        }

        if (routine.Language != RoutineLanguage.Ladder)
        {
            throw new SimCannotException($"{routine.QualifiedName} is not ladder; only ladder is simulated.");
        }
    }

    internal Dictionary<string, int> LabelsIn(RoutineInfo routine)
    {
        if (!_labels.TryGetValue(routine, out Dictionary<string, int>? labels))
        {
            _labels[routine] = labels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < routine.Rungs.Count; i++)
            {
                if (RungParser.Parse(routine.Rungs[i].Text).FirstOrDefault() is { Operands.Count: 1 } first && Is(first.Mnemonic, "LBL"))
                {
                    labels.TryAdd(first.Operands[0], i);
                }
            }
        }

        return labels;
    }

    internal SimRung[] RungsOf(RoutineInfo routine)
    {
        if (!_rungs.TryGetValue(routine, out SimRung[]? rungs))
        {
            SimFrame check = CheckFrame(routine);
            _rungs[routine] = rungs = [.. routine.Rungs.Select(r => new SimRung(r.Text, i => _compiler.Compile(i, routine, check)))];
        }

        return rungs;
    }

    private SimFrame CheckFrame(RoutineInfo routine)
    {
        if (!_checks.TryGetValue(routine.Owner, out SimFrame? frame))
        {
            _checks[routine.Owner] = frame = routine.OwnerIsAoi
                ? InstanceFrame(_aois[routine.Owner], string.Empty, checking: true)
                : new SimFrame(routine.Owner, null, routine.Owner) { Checking = true };
        }

        return frame;
    }

    internal static int DeepestCalls => DeepestCall;

    // ------------------------------------------------------------------ looking at it

    /// <summary>The Add-On calls that have run, by the name of their instance, for choosing which one its logic shows.</summary>
    public IReadOnlyList<string> InstancesOf(string aoi) => _instances.TryGetValue(aoi, out List<SimFrame>? f) ? [.. f.Select(x => x.Name)] : [];

    /// <summary>The instance an Add-On's logic shows: the one chosen, or the first that ran.</summary>
    public string? InstanceShown(string aoi) => Shown(aoi)?.Name;

    public void ShowInstance(string aoi, string? instance)
    {
        if (instance is null)
        {
            _shown.Remove(aoi);
        }
        else
        {
            _shown[aoi] = instance;
        }
    }

    private SimFrame? Shown(string aoi) =>
        !_instances.TryGetValue(aoi, out List<SimFrame>? frames) || frames.Count == 0 ? null
        : _shown.TryGetValue(aoi, out string? name) ? frames.Find(f => Is(f.Name, name)) ?? frames[0]
        : frames[0];

    internal bool IsShown(RoutineInfo routine, SimFrame frame) => !routine.OwnerIsAoi || ReferenceEquals(Shown(routine.Owner), frame);

    /// <summary>What a rung looks like after the last scan, or null when the test has no such rung.</summary>
    /// <param name="text">The rung as it is on screen: another version of it has no state here.</param>
    public SimRungState? StateOf(string routine, int index, string? text)
    {
        if (!_routines.TryGetValue(routine, out RoutineInfo? r) || r.Language != RoutineLanguage.Ladder || r.IsProtected || index < 0 || index >= r.Rungs.Count)
        {
            return null;
        }

        SimRung rung = RungsOf(r)[index];
        if (rung.Text != text)
        {
            return null;
        }

        SimFrame? frame = r.OwnerIsAoi ? Shown(r.Owner) : FrameOf(r.Owner);
        return new SimRungState(this, rung, frame, scanned: frame is not null && rung.Pass > 0 && rung.Pass == frame.LastPass);
    }

    /// <summary>What an operand is on in the test, as it is meant in <paramref name="routine"/>. Null when it is no tag or means nothing there.</summary>
    public SimPoint? Point(RoutineInfo? routine, string? operand)
    {
        SimFrame? frame = routine is null ? new SimFrame(null, null, string.Empty) : routine.OwnerIsAoi ? Shown(routine.Owner) : FrameOf(routine.Owner);
        return frame is not null && Find(frame, operand) is { } place ? new SimPoint(operand!.Trim(), place) : null;
    }

    /// <summary>
    /// Why a bit is what it is, from the values as they are now, or null when <paramref name="operand"/> is
    /// not a bit there. Runs nothing and changes nothing.
    /// </summary>
    public TraceResult? Why(RoutineInfo routine, string operand)
    {
        ArgumentNullException.ThrowIfNull(routine);
        return _routines.TryGetValue(routine.QualifiedName, out RoutineInfo? r) ? (_trace ??= new PowerTrace(this, _project)).Of(r, operand) : null;
    }

    internal SimFrame? ShownFrame(string aoi) => Shown(aoi);

    /// <summary>The routines a scan starts at.</summary>
    internal IEnumerable<RoutineInfo> Roots() => All().Select(r => r.Routine);

    /// <summary>Whether a condition would let power through now. Only for instructions that read.</summary>
    internal Power Passes(Instruction condition, RoutineInfo routine, SimFrame frame)
    {
        try
        {
            return _compiler.Compile(condition, routine, CheckFrame(routine)).Scan(new SimRun(this, 0, Now), frame, Power.On);
        }
        catch (SimFaultException)
        {
            return Power.Unknown;
        }
    }

    internal SimPlace? Find(SimFrame frame, string? operand)
    {
        try
        {
            return SimPath.Of(operand)?.Resolve(_memory, frame);
        }
        catch (Exception ex) when (ex is SimCannotException or SimFaultException)
        {
            return null;
        }
    }

    /// <summary>Everything in the logic scanned so far that is not simulated, in project order.</summary>
    public IReadOnlyList<SimIssue> Issues() =>
    [
        .. _project.AllRoutines.Where(_rungs.ContainsKey).SelectMany(r => _rungs[r].SelectMany((rung, i) =>
            (rung.Problem is { } whole ? [whole] : rung.Instructions.Select(x => x.Problem).OfType<string>().Distinct())
                .Select(p => new SimIssue(r.QualifiedName, i, p)))),
    ];

    private static bool Is(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>One pass over a program's logic: where it is, and what a call passes and returns.</summary>
internal sealed class SimRun(Simulator simulator, long pass, long now)
{
    private readonly List<RoutineInfo> _calls = [];
    private int _rungs;

    public long Pass { get; } = pass;

    public long Now { get; } = now;

    public bool Prescan { get; set; }

    /// <summary>Between two MCRs, the first of them false: every rung is scanned false.</summary>
    public bool InZone { get; set; }

    public bool EndRoutine { get; set; }

    public string? JumpTo { get; set; }

    public IReadOnlyList<object> Passed { get; set; } = [];

    public IReadOnlyList<object> Returned { get; set; } = [];

    public void Call(RoutineInfo routine, SimFrame frame)
    {
        if (Prescan && _calls.Contains(routine) && !routine.OwnerIsAoi)
        {
            return;
        }

        if (routine.Language != RoutineLanguage.Ladder || routine.IsProtected)
        {
            return;
        }

        if (_calls.Count >= Simulator.DeepestCalls)
        {
            throw new SimFaultException($"{routine.QualifiedName}: routines call each other without end.");
        }

        (bool zone, bool end, string? jump) = (InZone, EndRoutine, JumpTo);
        (InZone, EndRoutine, JumpTo) = (false, false, null);
        _calls.Add(routine);
        frame.LastPass = Pass;

        SimRung[] rungs = simulator.RungsOf(routine);
        bool record = simulator.IsShown(routine, frame);
        for (int i = 0; i < rungs.Length && !EndRoutine; i++)
        {
            if (++_rungs > Simulator.Watchdog)
            {
                throw new SimFaultException($"{routine.QualifiedName} rung {Text(i)}: the scan never ends (a controller's watchdog would fault).");
            }

            try
            {
                rungs[i].Scan(this, frame, record);
            }
            catch (SimFaultException ex) when (!ex.Data.Contains("placed"))
            {
                var placed = new SimFaultException($"{routine.QualifiedName} rung {Text(i)}: {ex.Message}");
                placed.Data["placed"] = true;
                throw placed;
            }

            if (JumpTo is { } label)
            {
                JumpTo = null;
                i = simulator.LabelsIn(routine)[label] - 1;
            }
        }

        _calls.RemoveAt(_calls.Count - 1);
        (InZone, EndRoutine, JumpTo) = (zone, end, jump);
    }

    private static string Text(int n) => n.ToString(CultureInfo.InvariantCulture);
}
