using LogicControl.Core.Analysis;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;

namespace LogicControl.Core.Simulation;

/// <summary>A routine with the data its names mean, and for an Add-On's the call it was reached by.</summary>
internal sealed record TracePlace(RoutineInfo Routine, SimFrame Frame, TraceWriter? Call);

/// <summary>An instruction, or a line of structured text, that writes something.</summary>
/// <param name="Operand">Which operand is written; -1 for a line of text.</param>
internal sealed record TraceWriter(TracePlace At, int Rung, Instruction Source, int Operand, string Written)
{
    public bool IsText => Operand < 0;
}

/// <summary>
/// Who writes each piece of a test's data. It goes by the data and not by the name, so an alias, a
/// program's tag, a copy over a whole structure and an Add-On's InOut all lead to the same place.
/// </summary>
internal sealed class TraceWriters
{
    private readonly Simulator _simulator;
    private readonly PlcProject _project;
    private readonly Dictionary<RoutineInfo, LadderRung[]> _rungs = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SimStruct, Index> _inside = new(ReferenceEqualityComparer.Instance);
    private readonly Lazy<CrossReference> _xref;
    private readonly Index _programs;

    public TraceWriters(Simulator simulator, PlcProject project)
    {
        _simulator = simulator;
        _project = project;
        _xref = new Lazy<CrossReference>(() => CrossReference.Build(project));
        _programs = Read([.. project.Programs.SelectMany(p => p.Routines).Select(r => new TracePlace(r, simulator.FrameOf(r.Owner), null))]);
    }

    /// <summary>The writers in one lot of logic.</summary>
    private sealed class Index
    {
        public Dictionary<SimAtom, List<TraceWriter>> ByAtom { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Those whose place can change between scans - an index that is a tag - or that is not all known yet.</summary>
        public List<TraceWriter> Moving { get; } = [];

        public List<TraceWriter> Calls { get; } = [];
    }

    public LadderRung[] RungsOf(RoutineInfo routine)
    {
        if (!_rungs.TryGetValue(routine, out LadderRung[]? rungs))
        {
            _rungs[routine] = rungs = [.. routine.Rungs.Select(r => LadderParser.Parse(r.Text))];
        }

        return rungs;
    }

    /// <summary>The JSRs to a routine.</summary>
    public IEnumerable<TraceWriter> CallersOf(RoutineInfo routine) => _programs.Calls.Where(c =>
        Same(c.Source.Mnemonic, "JSR") && Same(c.At.Routine.Owner, routine.Owner) && c.Source.Operands.Count > 0 && Same(c.Source.Operands[0], routine.Name));

    /// <summary>A line of structured text calls it, which is as much as can be told.</summary>
    public bool IsCalledFromText(RoutineInfo routine) => _xref.Value.Instructions.Any(s =>
        s.Routine.Language == RoutineLanguage.StructuredText && Same(s.Instruction.Mnemonic, "JSR") && Same(s.Routine.Owner, routine.Owner)
        && s.Instruction.Operands.Count > 0 && Same(s.Instruction.Operands[0], routine.Name));

    /// <summary>
    /// Everything that writes a value, as seen from <paramref name="at"/>. A call of an Add-On whose own logic
    /// can be read gives way to the instructions in it; one that only passes a value in stays, to be
    /// followed to its operand.
    /// </summary>
    public List<TraceWriter> Of(SimPlace value, TracePlace at)
    {
        var found = new List<TraceWriter>();
        var seen = new HashSet<(object?, string, int, int, int)>();
        for (TracePlace? p = at; p?.Frame.Instance is not null; p = p.Call?.At)
        {
            Collect(InsideOf(p), value, found, seen);
        }

        Collect(_programs, value, found, seen);
        return found;
    }

    private void Collect(Index index, SimPlace value, List<TraceWriter> found, HashSet<(object?, string, int, int, int)> seen)
    {
        IEnumerable<TraceWriter> writers = (index.ByAtom.GetValueOrDefault(value.Atom) ?? []).Concat(index.Moving.Where(w => Now(w).Contains(value.Atom, ReferenceEqualityComparer.Instance)));
        foreach (TraceWriter w in writers)
        {
            if (!Touches(w, value) || !seen.Add((w.At.Frame.Instance, w.At.Routine.QualifiedName, w.Rung, w.Source.Position, w.Operand)))
            {
                continue;
            }

            if (AoiOf(w) is not { } aoi || Inside(w, aoi) is not { } inside)
            {
                found.Add(w);
                continue;
            }

            // An Output is handed over after the logic has run: that is a write of its own.
            if (w.Operand > 0 && !SimMemory.IsInOut(aoi.CallParameters[w.Operand - 1]))
            {
                found.Add(w);
                continue;
            }

            int before = found.Count;
            Collect(InsideOf(inside), value, found, seen);
            if (found.Count == before && w.Operand == 0 && (ParameterOf(w, aoi, value) is not null || IsEnable(w, value)))
            {
                found.Add(w);
            }
        }
    }

    public AoiInfo? AoiOf(TraceWriter w) => w.IsText || InstructionCatalog.IsKnown(w.Source.Mnemonic) ? null : _simulator.AddOn(w.Source.Mnemonic);

    /// <summary>The input parameter of a call that is this value, with what the call gives it, or null.</summary>
    public (TagInfo Parameter, string Given)? ParameterOf(TraceWriter call, AoiInfo aoi, SimPlace value)
    {
        if (_simulator.Find(call.At.Frame, call.Source.Operands[0]) is not { Node: SimStruct data })
        {
            return null;
        }

        for (int i = 0; i < aoi.CallParameters.Count && i + 1 < call.Source.Operands.Count; i++)
        {
            TagInfo p = aoi.CallParameters[i];
            if (!SimMemory.IsInOut(p) && !Same(p.Usage, "Output") && data.Member(p.Name) is { } node && node.Atoms.Contains(value.Atom, ReferenceEqualityComparer.Instance))
            {
                return (p, call.Source.Operands[i + 1]);
            }
        }

        return null;
    }

    /// <summary>EnableIn and EnableOut follow the rung the call is on.</summary>
    public bool IsEnable(TraceWriter call, SimPlace value) =>
        _simulator.Find(call.At.Frame, call.Source.Operands[0]) is { Node: SimStruct data }
        && (ReferenceEquals(data.Member("EnableIn"), value.Node) || ReferenceEquals(data.Member("EnableOut"), value.Node));

    /// <summary>The logic of an Add-On as one call runs it, or null when it cannot be read.</summary>
    public TracePlace? Inside(TraceWriter call, AoiInfo aoi)
    {
        if (aoi.IsProtected || LogicReferences.LogicOf(aoi) is not { IsProtected: false, Language: RoutineLanguage.Ladder } logic
            || call.Source.Operands.Count != aoi.CallParameters.Count + 1
            || _simulator.Find(call.At.Frame, call.Source.Operands[0]) is not { Node: SimStruct data } || !Same(data.TypeName, aoi.Name))
        {
            return null;
        }

        string name = call.At.Frame.Instance is null ? call.Source.Operands[0] : $"{call.At.Frame.Name} > {call.Source.Operands[0]}";
        var frame = new SimFrame(null, data, name);
        for (int i = 0; i < aoi.CallParameters.Count; i++)
        {
            if (SimMemory.IsInOut(aoi.CallParameters[i]) && _simulator.Find(call.At.Frame, call.Source.Operands[i + 1]) is { } passed)
            {
                frame.InOut[aoi.CallParameters[i].Name] = passed;
            }
        }

        return new TracePlace(logic, frame, call);
    }

    /// <summary>A routine as it is shown: a program's, or an Add-On's for the instance the test shows, else the first call there is.</summary>
    public TracePlace? PlaceOf(RoutineInfo routine)
    {
        if (!routine.OwnerIsAoi)
        {
            return new TracePlace(routine, _simulator.FrameOf(routine.Owner), null);
        }

        SimFrame? shown = _simulator.ShownFrame(routine.Owner);
        var waiting = new Queue<TraceWriter>(_programs.Calls);
        for (int tried = 0; waiting.Count > 0 && tried < 20_000; tried++)
        {
            TraceWriter call = waiting.Dequeue();
            if (AoiOf(call) is not { } aoi || Inside(call, aoi) is not { } inside)
            {
                continue;
            }

            if (Same(aoi.Name, routine.Owner) && (shown is null || ReferenceEquals(shown.Instance, inside.Frame.Instance)))
            {
                return inside with { Routine = routine };
            }

            foreach (TraceWriter nested in InsideOf(inside).Calls)
            {
                waiting.Enqueue(nested);
            }
        }

        return shown is null ? null : new TracePlace(routine, shown, null);
    }

    private Index InsideOf(TracePlace place)
    {
        if (!_inside.TryGetValue(place.Frame.Instance!, out Index? index))
        {
            AoiInfo? aoi = _simulator.AddOn(place.Routine.Owner);
            _inside[place.Frame.Instance!] = index = Read([.. (aoi?.Routines ?? []).Select(r => place with { Routine = r })]);
        }

        return index;
    }

    // ------------------------------------------------------------------ reading logic

    private Index Read(List<TracePlace> places)
    {
        var index = new Index();
        var text = new Dictionary<string, TracePlace>(StringComparer.OrdinalIgnoreCase);
        foreach (TracePlace at in places.Where(p => !p.Routine.IsProtected))
        {
            text.TryAdd(at.Routine.QualifiedName, at);
            LadderRung[] rungs = at.Routine.Language == RoutineLanguage.Ladder ? RungsOf(at.Routine) : [];
            for (int n = 0; n < rungs.Length; n++)
            {
                foreach (Instruction i in rungs[n].IsValid ? rungs[n].Instructions : [])
                {
                    Read(index, at, n, i);
                }
            }
        }

        // What a line of text or a message writes is worked out by the cross-reference already.
        if (places.Exists(p => p.Routine.Language == RoutineLanguage.StructuredText) || _project.AllTags.Any(t => t.IsMessage))
        {
            foreach (TagUse use in _xref.Value.Uses.Values.SelectMany(u => u).Where(u => u.Access == TagAccess.Write))
            {
                bool message = use.Instruction.StartsWith("MSG ", StringComparison.OrdinalIgnoreCase);
                if ((use.IsStructuredText || message) && text.TryGetValue(use.Routine, out TracePlace? at))
                {
                    int row = use.IsStructuredText ? use.Location : at.Routine.Rungs.ToList().FindIndex(r => r.Number == use.Location);
                    Put(index, new TraceWriter(at, row, new Instruction(message ? "MSG" : ":=", [use.Operand], -1), -1, use.Operand));
                }
            }
        }

        return index;
    }

    private void Read(Index index, TracePlace at, int rung, Instruction i)
    {
        AoiInfo? aoi = InstructionCatalog.IsKnown(i.Mnemonic) ? null : _simulator.AddOn(i.Mnemonic);
        if (aoi is not null || Same(i.Mnemonic, "JSR"))
        {
            index.Calls.Add(new TraceWriter(at, rung, i, 0, i.Operands.FirstOrDefault() ?? string.Empty));
        }

        for (int o = 0; o < i.Operands.Count; o++)
        {
            bool writes = aoi is null ? InstructionCatalog.RoleOf(i, o) == OperandRole.Write
                : o == 0 || (o <= aoi.CallParameters.Count && (SimMemory.IsInOut(aoi.CallParameters[o - 1]) || Same(aoi.CallParameters[o - 1].Usage, "Output")));
            if (writes)
            {
                Put(index, new TraceWriter(at, rung, i, o, i.Operands[o]));
            }
        }
    }

    private void Put(Index index, TraceWriter w)
    {
        int open = w.Written.IndexOf('[', StringComparison.Ordinal);
        bool moves = open >= 0 && w.Written[open..].Any(c => char.IsAsciiLetter(c)) && TagReference.BaseNames(w.Written).Count > 1;
        if (moves || (_simulator.Find(w.At.Frame, w.Written) is { Node: SimLoose } && w.Source.Mnemonic.ToUpperInvariant() is "COP" or "CPS" or "FLL"))
        {
            index.Moving.Add(w);
            return;
        }

        foreach (SimAtom atom in Now(w))
        {
            (index.ByAtom.TryGetValue(atom, out List<TraceWriter>? list) ? list : index.ByAtom[atom] = []).Add(w);
        }
    }

    /// <summary>The data it writes, with its indexes as they are now.</summary>
    private IEnumerable<SimAtom> Now(TraceWriter w)
    {
        if (_simulator.Find(w.At.Frame, w.Written) is not { } place)
        {
            return [];
        }

        string name = w.Source.Mnemonic.ToUpperInvariant();
        IReadOnlyList<string> o = w.Source.Operands;
        if (name is "COP" or "CPS" or "FLL" && o.Count > 2)
        {
            // It fills elements from the one named on, and stops at the end of the array.
            int length = SimNumber.TryParse(o[2], out SimNumber n) ? (int)Math.Clamp(n.AsInteger, 0, int.MaxValue) : int.MaxValue;
            return place.In is { } array ? array.Items.Skip(place.At).Take(length).SelectMany(x => x.Atoms)
                : place.Node is SimArray whole ? whole.Items.Take(length).SelectMany(x => x.Atoms)
                : place.Node.Atoms;
        }

        if (place.Node is SimStruct s && w is { IsText: false, Operand: >= 0 } && InstructionCatalog.IsKnown(name))
        {
            // A preset or a length is a setting: nobody looks for a timer's own instruction behind it.
            return s.Items.Where((_, i) => s.Layout.Members[i] is not ("PRE" or "LEN")).SelectMany(x => x.Atoms);
        }

        return place.Node.Atoms;
    }

    private bool Touches(TraceWriter w, SimPlace value) =>
        value.Bit < 0 || _simulator.Find(w.At.Frame, w.Written) is not { Bit: >= 0 } to || to.Bit == value.Bit || !ReferenceEquals(to.Atom, value.Atom);

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
