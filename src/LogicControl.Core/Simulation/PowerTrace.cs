using System.Globalization;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;

namespace LogicControl.Core.Simulation;

/// <summary>
/// Works out why a bit is off, or on: the rungs that write it, what stands in the way on each, and
/// the same again for each of those, until it comes to something logic does not decide.
///
/// <para>It reads the values as they are and runs nothing. Where they do not settle it - a latch
/// that some earlier scan set, structured text, an instruction test mode does not do - it says so and
/// stops there.</para>
/// </summary>
internal sealed class PowerTrace(Simulator simulator, PlcProject project)
{
    /// <summary>More than anybody reads. What is left out is said.</summary>
    private const int MostSteps = 600;

    private readonly TraceWriters _writers = new(simulator, project);

    /// <summary>A bit still to be explained: its line, its data, and where the name is meant.</summary>
    private sealed record Open(TraceStep Step, SimPlace Value, TracePlace At);

    private sealed class Walk
    {
        public Queue<Open> Waiting { get; } = new();

        /// <summary>The bits explained or about to be. A second line for one points back instead.</summary>
        public HashSet<(SimAtom, int)> Known { get; } = [];

        /// <summary>Whether each routine runs, by the call it is reached through.</summary>
        public Dictionary<(RoutineInfo, SimStruct?), bool?> Runs { get; } = [];

        public required HashSet<string> Roots { get; init; }

        /// <summary>Bits no rung accounts for now. The trail ends there unless something under them says more.</summary>
        public Stack<TraceStep> Undecided { get; } = new();

        public int Steps { get; set; }

        public bool IsWhole { get; set; } = true;
    }

    public TraceResult? Of(RoutineInfo routine, string operand)
    {
        string name = operand.Trim();
        if (_writers.PlaceOf(routine) is not { } at || simulator.Find(at.Frame, name) is not { } value || !IsBit(value))
        {
            return null;
        }

        var walk = new Walk { Roots = [.. simulator.Roots().Select(r => r.QualifiedName).Concat(EventRoots())] };
        TraceStep root = Bit(walk, name, value, at, -1, string.Empty);
        while (walk.Waiting.TryDequeue(out Open? next))
        {
            if (walk.Steps > MostSteps)
            {
                walk.IsWhole = false;
                next.Step.Detail = Joined(next.Step.Detail, "not followed further here; ask about it by itself");
                continue;
            }

            Explain(walk, next);
        }

        // The deepest first, so that one that turns out to be an end is seen by those above it.
        foreach (TraceStep step in walk.Undecided)
        {
            step.IsCause = !step.All.Any(s => s.IsCause);
        }

        return new TraceResult(root, Causes(root), walk.IsWhole);
    }

    /// <summary>An event task is not simulated, but its program does run.</summary>
    private IEnumerable<string> EventRoots() =>
        from t in project.Tasks
        where Same(t.Type, "EVENT") && !t.InhibitTask
        from name in t.ScheduledPrograms
        join p in project.Programs on name.ToUpperInvariant() equals p.Name.ToUpperInvariant()
        select $"{p.Name}/{p.MainRoutineName}";

    private static List<TraceStep> Causes(TraceStep root)
    {
        var said = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var causes = new List<TraceStep>();
        var level = new List<TraceStep> { root };
        while (level.Count > 0)
        {
            causes.AddRange(level.Where(s => s.IsCause && said.Add($"{s.Instance}|{s.Text}")));
            level = [.. level.SelectMany(s => s.Children)];
        }

        return causes;
    }

    // ------------------------------------------------------------------ one bit

    private TraceStep Bit(Walk walk, string name, SimPlace value, TracePlace at, int rung, string detail)
    {
        bool on = value.IsOn;
        var step = new TraceStep
        {
            Kind = TraceKind.Bit, Text = $"{name} is {(on ? "on" : "off")}", Detail = detail, Operand = name, IsOn = on,
            Routine = at.Routine, Location = rung, Instance = InstanceOf(at),
        };
        walk.Steps++;
        if (walk.Known.Add((value.Atom, value.Bit)))
        {
            walk.Waiting.Enqueue(new Open(step, value, at));
        }
        else
        {
            step.Detail = Joined(detail, "see its other line here");
        }

        return step;
    }

    private void Explain(Walk walk, Open open)
    {
        (TraceStep step, SimPlace value, TracePlace at) = open;
        bool on = value.IsOn;
        if (value.Atom.IsForced(value.Bit))
        {
            step.Detail = Joined(step.Detail, $"held {(on ? "on" : "off")} by a force in the test");
            step.IsCause = true;
            return;
        }

        List<TraceWriter> writers = _writers.Of(value, at);
        if (writers.Count == 0)
        {
            step.Detail = Joined(step.Detail, NoWriter(step.Operand!, value, at));
            step.IsCause = true;
            return;
        }

        int coils = writers.Count(w => InstructionCatalog.IsCoil(w.Source.Mnemonic));
        if (coils > 1)
        {
            step.Detail = Joined(step.Detail, $"{Text(coils)} coils write it, and the last one scanned wins");
        }

        var decided = false;
        foreach (TraceWriter w in writers)
        {
            (TraceStep rung, bool decides) = Writer(walk, w, value, on);
            step.Add(rung);
            decided |= decides;
        }

        if (!decided)
        {
            // Every rung that could have done this is false now, so an earlier scan did, or something outside.
            step.Detail = Joined(step.Detail, on ? "turned on earlier; nothing turns it off now" : "nothing turns it on now");
            walk.Undecided.Push(step);
        }
    }

    private string NoWriter(string name, SimPlace value, TracePlace at)
    {
        string bare = TagReference.BaseNames(name).FirstOrDefault() ?? name;
        if (Same(bare, "S:FS"))
        {
            return "on for the first scan only";
        }

        TagInfo? tag = at.Frame.Instance is not null ? null
            : project.AllTags.Where(t => Same(t.Name, bare) && (t.Scope is null || Same(t.Scope, at.Frame.Program))).OrderBy(t => t.Scope is null).FirstOrDefault();
        if (_writers.UnreadNaming(bare) is { } unread)
        {
            return $"{unread.QualifiedName} names it, and that text could not be read well enough to say whether it writes it";
        }

        if (tag is null && (value.Node is SimLoose || bare.Contains(':', StringComparison.Ordinal)))
        {
            return "from a module: no logic writes it";
        }

        return tag switch
        {
            { Consume: { } from } => $"consumed from {from.Producer ?? "another controller"}",
            { Kind: TagKind.Alias, AliasFor: { } target } when target.Contains(':', StringComparison.Ordinal) => $"it is {target}, and no logic writes that",
            _ => "no logic here writes it: an HMI, a message, another controller or a person does",
        };
    }

    // ------------------------------------------------------------------ one writer

    /// <summary>The line for a rung that writes the bit, and whether that rung accounts for what the bit is.</summary>
    private (TraceStep Step, bool Decides) Writer(Walk walk, TraceWriter w, SimPlace value, bool on)
    {
        string name = w.Source.Mnemonic.ToUpperInvariant();
        if (w.IsOpaque)
        {
            TraceStep line = Rung(walk, w, null, name == "MSG" ? $"a message fills {w.Written} when it completes" : "structured text writes it, and it could not be read well enough to trace");
            line.IsCause = true;
            return (line, true);
        }

        if (Runs(walk, w.At) == false)
        {
            TraceStep idle = Rung(walk, w, false, $"{name}, but its routine is not running, so it leaves the bit as it was");
            AddNotRunning(walk, idle, w.At);
            return (idle, false);
        }

        if (name == ":=")
        {
            return Assignment(walk, w, value, on);
        }

        bool? power = PowerAt(w);

        TraceStep step;
        switch (name)
        {
            case "OTE":
                step = Rung(walk, w, power, power is { } p && p != on
                    ? $"OTE; its rung is {OnOff(p)} now, so the next scan turns it {OnOff(p)} unless something else holds it"
                    : "OTE, so it follows its rung");
                AddConditions(walk, step, w, power);
                return (step, true);

            case "OTL" or "OTU":
            {
                bool sets = name == "OTL";
                string does = sets ? "latches it on (OTL)" : "unlatches it (OTU)";
                bool acts = power == true;
                step = Rung(walk, w, power, acts ? $"{does} now" : on == sets ? $"{does}; not now, but it may have before" : $"{does} when its rung is on");

                // What did it is worth following, and so is what is missing for it to change. An old latch is neither.
                if (acts || on != sets)
                {
                    AddConditions(walk, step, w, power);
                }

                return (step, acts && on == sets);
            }

            case "TON" or "TOF" or "RTO" or "CTU" or "CTD":
                step = Rung(walk, w, power, Counting(w, name, power));
                if (MemberOf(w, value) is "DN" or "TT" && name is "TON" or "TOF" or "RTO" && power == (name != "TOF") && on != (name != "TOF"))
                {
                    // The rung has done its part: time is what is missing.
                    step.IsCause = true;
                }

                if (name is "CTU" or "CTD")
                {
                    step.IsCause = true;
                }
                else
                {
                    AddConditions(walk, step, w, power);
                }

                return (step, true);

            case "RES":
                step = Rung(walk, w, power, power == true ? "RES: held reset now" : "RES: resets it when its rung is on");
                if (power == true)
                {
                    AddConditions(walk, step, w, power);
                }

                return (step, power == true && !on);

            case "ONS" or "OSR" or "OSF":
                step = Rung(walk, w, power, name == "ONS" ? "ONS keeps the rung's last state in it"
                    : w.Operand == 0 ? $"{name} keeps the rung's last state in it"
                    : $"{name}: on for one scan, when its rung turns {(name == "OSR" ? "on" : "off")}");
                AddConditions(walk, step, w, power);
                return (step, true);

            case "TONR" or "TOFR" or "RTOR":
                step = Rung(walk, w, power, $"{name}: at {Value(w.At, w.Written + ".ACC") ?? "?"} of {Value(w.At, w.Written + ".PRE") ?? "?"} ms, by its TimerEnable");
                if (power == false)
                {
                    AddConditions(walk, step, w, power);
                }
                else if (simulator.Find(w.At.Frame, w.Written + ".TimerEnable") is { } enable && IsBit(enable))
                {
                    step.Add(Bit(walk, w.Written + ".TimerEnable", enable, w.At, w.Rung, string.Empty));
                    step.IsCause = enable.IsOn == (name != "TOFR") && on != (name != "TOFR");
                }
                else
                {
                    step.IsCause = true;
                }

                return (step, power != false);

            case "COP" or "CPS" or "FLL":
                return Copy(walk, w, value, power);

            default:
                break;
        }

        if (_writers.AoiOf(w) is { } aoi)
        {
            return (Call(walk, w, aoi, value, power), true);
        }

        step = Rung(walk, w, power, power == false ? $"{name} writes it, but {NotNow(w)}" : $"{name} writes it");
        if (power == false)
        {
            return (step, false);
        }

        if (name == "MOV" && value.Bit >= 0 && simulator.Find(w.At.Frame, w.Source.Operands[0]) is { Bit: < 0, Node: SimAtom or SimLoose } source
            && !source.Atom.IsReal && value.Bit < Math.Max(source.Atom.Width, source.Node is SimLoose ? 32 : 0))
        {
            step.Add(Bit(walk, $"{w.Source.Operands[0]}.{Text(value.Bit)}", source with { Bit = value.Bit }, w.At, w.Rung, "copied from here"));
        }
        else
        {
            step.Detail += "; what it writes is not traced";
            step.IsCause = true;
        }

        return (step, true);
    }

    private (TraceStep Step, bool Decides) Copy(Walk walk, TraceWriter w, SimPlace value, bool? power)
    {
        string name = w.Source.Mnemonic.ToUpperInvariant();
        string does = name == "FLL" ? $"FLL fills it with {w.Source.Operands[0]}" : $"{name} copies {w.Source.Operands[0]} here";
        (bool reached, string source, SimPlace? from) = _writers.CopiedFrom(w, value);
        if (power == false || !reached)
        {
            return (Rung(walk, w, power, $"{does}, but {(reached ? NotNow(w) : $"its length, {w.Source.Operands[2]}, stops short of this now")}"), false);
        }

        TraceStep step = Rung(walk, w, power, does);
        if (from is { } place && IsBit(place))
        {
            step.Add(Bit(walk, source, place, w.At, w.Rung, "copied from here"));
        }
        else
        {
            step.Detail += name == "FLL" ? string.Empty : "; the two are laid out differently, so which bit it comes from is not traced";
            step.IsCause = true;
        }

        return (step, true);
    }

    /// <summary>A line of structured text: what it gives the bit, and whether it runs.</summary>
    private (TraceStep Step, bool Decides) Assignment(Walk walk, TraceWriter w, SimPlace value, bool on)
    {
        string given = w.Source.Operands[1];
        string says = $"{w.Written} := {(given.Length > 80 ? given[..80] + "..." : given)}";
        bool? power = PowerAt(w);
        bool always = ConditionOf(w).IsAlways;
        TraceStep step;
        if (value.Bit >= 0 && simulator.Find(w.At.Frame, w.Written) is { Bit: < 0 })
        {
            // A whole word: only a plain copy says which bit this one was.
            if (power == false)
            {
                return (Rung(walk, w, power, $"{says}, but {NotNow(w)}"), false);
            }

            step = Rung(walk, w, power, says);
            if (simulator.Find(w.At.Frame, given) is { Bit: < 0, Node: SimAtom or SimLoose } word && !word.Atom.IsReal && value.Bit < word.Atom.Width)
            {
                step.Add(Bit(walk, $"{given}.{Text(value.Bit)}", word with { Bit = value.Bit }, w.At, w.Rung, "copied from here"));
            }
            else
            {
                step.Detail += "; one bit of that is not traced";
                step.IsCause = true;
            }

            return (step, true);
        }

        if (SimNumber.TryParse(given, out SimNumber number))
        {
            bool sets = !number.IsZero;
            bool acts = power == true;
            step = Rung(walk, w, power, acts ? on == sets ? $"{says}, now" : $"{says}, now, but it is {OnOff(on)}: {Mismatch()}"
                : on == sets ? $"{says}; not now, but it may have before" : $"{says} when it runs");
            if (!always && (power is null || acts == (on == sets)))
            {
                AddConditions(walk, step, w, power);
            }

            if (always && acts && on && sets)
            {
                step.IsCause = true;
                return (step, true);
            }

            // A line that sets it off every scan, for a later one to set on, is not what anybody is after.
            return (step, acts && on == sets && !always);
        }

        if (power == false)
        {
            step = Rung(walk, w, power, $"{says}, but {NotNow(w)}");
            AddConditions(walk, step, w, power);
            return (step, false);
        }

        Condition test = StructuredLines.Of(given, true);
        bool? result = Holds(w, test);
        step = Rung(walk, w, result, result is { } r && r != on ? $"{says}, which is {OnOff(r)} now: {Mismatch()}" : says);
        step.Add(Matter(walk, w, test, result));
        if (w.Line?.Unclear is { } unclear)
        {
            step.Add(Note(walk, unclear, cause: true));
        }

        return (step, true);
    }

    private string Mismatch() => simulator.Scans > 0 ? "a test does not run structured text" : "another line or the next scan decides it";

    private static string NotNow(TraceWriter w) => w.Line is null ? "its rung is off now" : "it does not run now";

    private TraceStep Call(Walk walk, TraceWriter w, AoiInfo aoi, SimPlace value, bool? power)
    {
        TraceStep step;
        if (_writers.Inside(w, aoi) is not { } inside)
        {
            step = Rung(walk, w, power, $"{aoi.Name} writes it, and its logic cannot be read here");
            step.IsCause = true;
        }
        else if (w.Operand > 0)
        {
            TagInfo output = aoi.CallParameters[w.Operand - 1];
            step = Rung(walk, w, power, power == false ? $"an output of {aoi.Name}, but {NotNow(w)}" : $"an output of {aoi.Name}");
            if (power == false)
            {
                AddConditions(walk, step, w, power);
            }
            else if (simulator.Find(inside.Frame, output.Name) is { } own && IsBit(own))
            {
                step.Add(Bit(walk, output.Name, own, inside, -1, $"inside {inside.Frame.Name}"));
            }
            else
            {
                step.IsCause = true;
            }
        }
        else if (_writers.ParameterOf(w, aoi, value) is { } passed)
        {
            step = Rung(walk, w, power, $"{aoi.Name} is given {passed.Given} for {passed.Parameter.Name}");
            if (simulator.Find(w.At.Frame, passed.Given) is { } given && IsBit(given))
            {
                step.Add(Bit(walk, passed.Given.Trim(), given, w.At, w.Rung, string.Empty));
            }
            else
            {
                step.IsCause = true;
            }
        }
        else
        {
            step = Rung(walk, w, power, $"{aoi.Name} follows its rung with it");
            AddConditions(walk, step, w, power);
        }

        return step;
    }

    private string Counting(TraceWriter w, string name, bool? power)
    {
        string timer = w.Source.Operands[0];
        string now = $"at {Value(w.At, timer + ".ACC") ?? "?"} of {Value(w.At, timer + ".PRE") ?? "?"}";
        return name switch
        {
            "CTU" or "CTD" => $"{name}: {now}, one more each time its rung turns on",
            "TOF" => $"TOF: {now} ms, timing while its rung is off",
            _ => power == false ? $"{name}: not timing, {now} ms" : $"{name}: {now} ms, timing while its rung is on",
        };
    }

    private string? MemberOf(TraceWriter w, SimPlace value) =>
        simulator.Find(w.At.Frame, w.Written)?.Node is SimStruct s ? s.Layout.Members.FirstOrDefault(m => ReferenceEquals(s.Member(m), value.Node)) : null;

    private TraceStep Rung(Walk walk, TraceWriter w, bool? power, string detail)
    {
        walk.Steps++;
        return new TraceStep
        {
            Kind = TraceKind.Rung, Text = $"{(w.At.Routine.Language == RoutineLanguage.StructuredText ? "Line" : "Rung")} {Text(Number(w))} of {w.At.Routine.QualifiedName}",
            Detail = detail, Operand = w.IsOpaque ? null : w.Written, IsOn = power, Routine = w.At.Routine, Location = w.Rung, Instance = InstanceOf(w.At),
        };
    }

    // ------------------------------------------------------------------ whether a routine runs

    /// <summary>False only when it is sure: every call of it is off, or there is none.</summary>
    private bool? Runs(Walk walk, TracePlace at)
    {
        (RoutineInfo, SimStruct?) key = (at.Routine, at.Frame.Instance);
        if (walk.Runs.TryGetValue(key, out bool? known))
        {
            return known;
        }

        walk.Runs[key] = null; // Routines that call each other: not told from here.
        bool? runs;
        if (at.Routine.OwnerIsAoi)
        {
            bool? called = at.Call is null ? null : Runs(walk, at.Call.At) == false ? false : PowerAt(at.Call);
            runs = Same(at.Routine.Name, "EnableInFalse") ? !called : Same(at.Routine.Name, "Prescan") || Same(at.Routine.Name, "Postscan") ? false : called;
        }
        else if (walk.Roots.Contains(at.Routine.QualifiedName))
        {
            runs = true;
        }
        else if (_writers.IsCalledFromUnread(at.Routine))
        {
            runs = null;
        }
        else
        {
            runs = false;
            foreach (TraceWriter call in _writers.CallersOf(at.Routine))
            {
                bool? calls = Runs(walk, call.At) == false ? false : PowerAt(call);
                runs = calls == true || runs == true ? true : calls is null || runs is null ? null : false;
            }
        }

        return walk.Runs[key] = runs;
    }

    private bool? PowerAt(TraceWriter w) => Holds(w, ConditionOf(w)) switch
    {
        false => false,
        true when w.Line?.Unclear is null && !Untraced(w).Any() => true,
        _ => null,
    };

    private void AddNotRunning(Walk walk, TraceStep step, TracePlace at)
    {
        List<TraceWriter> calls = at.Routine.OwnerIsAoi ? at.Call is { } one ? [one] : [] : [.. _writers.CallersOf(at.Routine)];
        if (calls.Count == 0)
        {
            step.Add(Note(walk, at.Routine.OwnerIsAoi ? $"{at.Routine.Name} does not run in a normal scan" : $"nothing that is scheduled calls {at.Routine.QualifiedName}", cause: false));
        }

        foreach (TraceWriter call in calls)
        {
            // One level at a time: a call that is off says why, one in an idle routine says that.
            bool idle = Runs(walk, call.At) == false;
            TraceStep caller = Rung(walk, call, idle ? false : PowerAt(call), idle ? "calls it, but is not running either" : $"calls it ({call.Source.Mnemonic})");
            step.Add(caller);
            if (idle && walk.Steps < MostSteps && !ReferenceEquals(call.At.Routine, at.Routine))
            {
                TraceStep? again = null;
                foreach (TraceWriter above in call.At.Routine.OwnerIsAoi ? [] : _writers.CallersOf(call.At.Routine).Where(c => Runs(walk, c.At) != false))
                {
                    again = Rung(walk, above, PowerAt(above), $"calls it ({above.Source.Mnemonic})");
                    caller.Add(again);
                    AddConditions(walk, again, above, PowerAt(above));
                }

                caller.IsCause = again is null;
            }
            else if (!idle)
            {
                AddConditions(walk, caller, call, PowerAt(call));
            }
        }
    }

    private Condition ConditionOf(TraceWriter w) => w.Line?.Guard ?? RungConditions.For(_writers.RungsOf(w.At.Routine)[w.Rung], w.Source) ?? Condition.Always;

    // ------------------------------------------------------------------ what is on a rung

    /// <summary>Whether power gets through. Null when something that cannot be worked out decides it.</summary>
    private bool? Holds(TraceWriter w, Condition condition)
    {
        switch (condition)
        {
            case ConditionLeaf { Instruction: var i }:
                return i.Mnemonic.ToUpperInvariant() switch
                {
                    // By the time anybody looks, the one scan it lets through is over.
                    "ONS" => false,
                    "AFI" => false,
                    _ => simulator.Passes(i, w.At.Routine, w.At.Frame) switch { Power.On => true, Power.Off => false, _ => null },
                };

            case ConditionAll all:
            {
                List<bool?> terms = [.. all.Terms.Select(t => Holds(w, t))];
                return terms.Contains(false) ? false : terms.Contains(null) ? null : true;
            }

            case ConditionAny any:
            {
                List<bool?> terms = [.. any.Terms.Select(t => Holds(w, t))];
                return terms.Contains(true) ? true : terms.Contains(null) ? null : false;
            }

            default:
                return null;
        }
    }

    /// <summary>Conditions in front of it that <see cref="RungConditions"/> does not know.</summary>
    private IEnumerable<Instruction> Untraced(TraceWriter w) => w.Line is not null ? [] : _writers.RungsOf(w.At.Routine)[w.Rung].Instructions.Where(i =>
        i.Position < w.Source.Position && InstructionSignatures.Find(i.Mnemonic)?.IsCondition == true && !RungConditions.IsCondition(i.Mnemonic));

    private void AddConditions(Walk walk, TraceStep step, TraceWriter w, bool? power)
    {
        Condition condition = ConditionOf(w);
        if (condition.IsAlways && power == true)
        {
            step.Add(Note(walk, w.Line is null ? "nothing on the rung is in front of it, so it is always on" : "it runs every scan", cause: true));
            return;
        }

        step.Add(Matter(walk, w, condition, power));
        if (power is null)
        {
            if (w.Line?.Unclear is { } unclear)
            {
                step.Add(Note(walk, unclear, cause: true));
            }

            foreach (Instruction i in Untraced(w))
            {
                step.Add(Note(walk, $"{i.Mnemonic} on this rung is not worked out", cause: true));
            }
        }
    }

    /// <summary>The conditions that make a rung what it is: what blocks it when it is off, what carries it when it is on.</summary>
    private List<TraceStep> Matter(Walk walk, TraceWriter w, Condition condition, bool? power)
    {
        switch (condition)
        {
            case ConditionLeaf leaf:
                return [Leaf(walk, w, leaf)];

            case ConditionAll all:
            {
                List<Condition> terms = [.. all.Terms.Where(t => power == true || Holds(w, t) != true)];
                if (power == false)
                {
                    // A one-shot is off whenever anything else is: alone it is the reason, beside others it is not.
                    List<Condition> off = [.. terms.Where(t => Holds(w, t) == false)];
                    List<Condition> lasting = [.. off.Where(t => t is not ConditionLeaf { Instruction.Mnemonic: var m } || !Same(m, "ONS"))];
                    terms = lasting.Count > 0 ? lasting : off;
                }

                return [.. terms.SelectMany(t => Matter(walk, w, t, Holds(w, t)))];
            }

            case ConditionAny any:
            {
                List<Condition> legs = [.. any.Terms.Where(t => power != true || Holds(w, t) == true)];
                if (legs.Count == 1)
                {
                    return Matter(walk, w, legs[0], power);
                }

                TraceStep group = Group(walk, power == true ? "Any of these keeps it on" : "Any one of these would do", power);
                foreach (Condition leg in legs)
                {
                    List<TraceStep> steps = Matter(walk, w, leg, Holds(w, leg));
                    if (steps.Count == 1)
                    {
                        group.Add(steps[0]);
                    }
                    else
                    {
                        TraceStep together = Group(walk, "All of these together", Holds(w, leg));
                        together.Add(steps);
                        group.Add(together);
                    }
                }

                return [group];
            }

            default:
                return [];
        }
    }

    private TraceStep Leaf(Walk walk, TraceWriter w, ConditionLeaf leaf)
    {
        Instruction i = leaf.Instruction;
        string name = i.Mnemonic.ToUpperInvariant();
        bool? passes = Holds(w, leaf);
        if (name is "XIC" or "XIO" && i.Operands.Count > 0 && simulator.Find(w.At.Frame, i.Operands[0]) is { } value && IsBit(value))
        {
            return Bit(walk, i.Operands[0].Trim(), value, w.At, w.Rung, passes == true ? string.Empty : $"has to be {(name == "XIC" ? "on" : "off")}");
        }

        // "Ready = 1", as text often has it, is a contact in other words.
        if (name is "EQU" or "NEQ" && i.Operands.Count == 2 && SimNumber.TryParse(i.Operands[1], out SimNumber state) && !state.IsReal && state.Integer is 0 or 1
            && simulator.Find(w.At.Frame, i.Operands[0]) is { } bit && (bit.Bit >= 0 || bit.Node is SimAtom { Type: AtomType.Bool }))
        {
            return Bit(walk, i.Operands[0].Trim(), bit, w.At, w.Rung, passes == true ? string.Empty : $"has to be {OnOff(name == "EQU" == (state.Integer == 1))}");
        }

        walk.Steps++;
        TraceStep step = new()
        {
            Kind = TraceKind.Value,
            Text = name switch
            {
                "AFI" => "AFI holds the rung off",
                "ONS" => $"{leaf.Instruction.Operands.FirstOrDefault()} lets it through for one scan only",
                _ => $"{leaf} is {passes switch { true => "true", false => "not true", _ => "not worked out" }}",
            },
            IsOn = passes, IsCause = true, Routine = w.At.Routine, Location = w.Rung, Instance = InstanceOf(w.At),
        };
        if (name is "AFI" or "ONS")
        {
            return step;
        }

        var values = new List<string>();
        foreach (string tag in i.Operands.SelectMany(o => TagReference.FullNames(o)).Select(s => s.Path).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (simulator.Find(w.At.Frame, tag) is not { Node: SimAtom or SimLoose } number)
            {
                continue;
            }

            values.Add($"{tag} is {number.Read()}");
            List<TraceWriter> writers = _writers.Of(number, w.At);
            foreach (TraceWriter from in writers.Take(12))
            {
                bool? power = from.IsOpaque ? null : Runs(walk, from.At) == false ? false : PowerAt(from);
                step.Add(Rung(walk, from, power, $"{(from.Line is not null && from.Source.Mnemonic == ":=" ? $"{from.Written} := {from.Source.Operands[1]}" : $"{from.Source.Mnemonic} writes {tag}")}{power switch { true => string.Empty, false => ", but not now", _ => string.Empty }}"));
            }

            if (writers.Count > 12)
            {
                step.Add(Note(walk, $"and {Text(writers.Count - 12)} more places write {tag}", cause: false));
            }
        }

        step.Detail = string.Join(", ", values);
        return step;
    }

    private static TraceStep Group(Walk walk, string text, bool? power)
    {
        walk.Steps++;
        return new TraceStep { Kind = TraceKind.Group, Text = text, IsOn = power };
    }

    private static TraceStep Note(Walk walk, string text, bool cause)
    {
        walk.Steps++;
        return new TraceStep { Kind = TraceKind.Note, Text = text, IsCause = cause };
    }

    // ------------------------------------------------------------------ words

    private string? Value(TracePlace at, string operand) => simulator.Find(at.Frame, operand) is { Node: SimAtom } p ? p.Read().ToString() : null;

    /// <summary>A module's point has no declared type; a contact on it makes it a bit.</summary>
    private static bool IsBit(SimPlace p) => p.Bit >= 0 || p.Node is SimLoose or SimAtom { Type: AtomType.Bool };

    private static string? InstanceOf(TracePlace at) => at.Frame.Instance is null ? null : at.Frame.Name;

    private static int Number(TraceWriter w) =>
        w.At.Routine.Language == RoutineLanguage.Ladder && w.Rung >= 0 && w.Rung < w.At.Routine.Rungs.Count ? w.At.Routine.Rungs[w.Rung].Number : w.Rung;

    private static string OnOff(bool on) => on ? "on" : "off";

    private static string Joined(string a, string b) => a.Length == 0 ? b : $"{a}; {b}";

    private static string Text(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
