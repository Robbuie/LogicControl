using LogicControl.Core.Analysis;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;

namespace LogicControl.Core.Simulation;

/// <summary>A routine with the data its names mean, and for an Add-On's the call it was reached by.</summary>
internal sealed record TracePlace(RoutineInfo Routine, SimFrame Frame, TraceWriter? Call);

/// <summary>An instruction, or a line of structured text, that writes something.</summary>
/// <param name="Rung">The row of the rung, or the line of text.</param>
/// <param name="Operand">Which operand is written; -1 when all that is known is that it writes.</param>
internal sealed record TraceWriter(TracePlace At, int Rung, Instruction Source, int Operand, string Written)
{
    /// <summary>For structured text: when the line runs.</summary>
    public StructuredLine? Line { get; init; }

    public bool IsOpaque => Operand < 0;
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
    private readonly Dictionary<RoutineInfo, IReadOnlyList<StructuredLine>?> _lines = new(ReferenceEqualityComparer.Instance);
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

    /// <summary>What a routine of structured text does, or null when it could not be read.</summary>
    private IReadOnlyList<StructuredLine>? LinesOf(RoutineInfo routine)
    {
        if (!_lines.TryGetValue(routine, out IReadOnlyList<StructuredLine>? lines))
        {
            _lines[routine] = lines = StructuredLines.Read(routine.StructuredText);
        }

        return lines;
    }

    /// <summary>A routine of structured text that names a tag and could not be read, or null.</summary>
    public RoutineInfo? UnreadNaming(string name) => _lines.Where(l => l.Value is null).Select(l => l.Key)
        .FirstOrDefault(r => r.StructuredText.Any(t => TagReference.BaseNames(t).Contains(name, StringComparer.OrdinalIgnoreCase)));

    /// <summary>The JSRs to a routine.</summary>
    public IEnumerable<TraceWriter> CallersOf(RoutineInfo routine) => _programs.Calls.Where(c =>
        Same(c.Source.Mnemonic, "JSR") && Same(c.At.Routine.Owner, routine.Owner) && c.Source.Operands.Count > 0 && Same(c.Source.Operands[0], routine.Name));

    /// <summary>Structured text that could not be read calls it, so whether it runs cannot be told.</summary>
    public bool IsCalledFromUnread(RoutineInfo routine) => _xref.Value.Instructions.Any(s =>
        s.Routine.Language == RoutineLanguage.StructuredText && LinesOf(s.Routine) is null && Same(s.Instruction.Mnemonic, "JSR") && Same(s.Routine.Owner, routine.Owner)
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

    public AoiInfo? AoiOf(TraceWriter w) => w.IsOpaque || InstructionCatalog.IsKnown(w.Source.Mnemonic) ? null : _simulator.AddOn(w.Source.Mnemonic);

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
        if (aoi.IsProtected || LogicReferences.LogicOf(aoi) is not { IsProtected: false, Language: RoutineLanguage.Ladder or RoutineLanguage.StructuredText } logic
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
        var named = new Dictionary<string, TracePlace>(StringComparer.OrdinalIgnoreCase);
        foreach (TracePlace at in places.Where(p => !p.Routine.IsProtected))
        {
            named.TryAdd(at.Routine.QualifiedName, at);
            if (at.Routine.Language == RoutineLanguage.StructuredText)
            {
                foreach (StructuredLine line in LinesOf(at.Routine) ?? [])
                {
                    Read(index, at, line.Line, line.Does, line);
                }

                if (LinesOf(at.Routine) is null)
                {
                    foreach ((int line, string written) in StructuredLines.Assigned(at.Routine.StructuredText))
                    {
                        Put(index, new TraceWriter(at, line, new Instruction(":=", [written], line), -1, written));
                    }
                }
            }

            LadderRung[] rungs = at.Routine.Language == RoutineLanguage.Ladder ? RungsOf(at.Routine) : [];
            for (int n = 0; n < rungs.Length; n++)
            {
                foreach (Instruction i in rungs[n].IsValid ? rungs[n].Instructions : [])
                {
                    Read(index, at, n, i, null);
                }
            }
        }

        // What a message writes is worked out by the cross-reference.
        if (_project.AllTags.Any(t => t.IsMessage))
        {
            foreach (TagUse use in _xref.Value.Uses.Values.SelectMany(u => u).Where(u => u.Access == TagAccess.Write))
            {
                if (use.Instruction.StartsWith("MSG ", StringComparison.OrdinalIgnoreCase) && named.TryGetValue(use.Routine, out TracePlace? at))
                {
                    int row = use.IsStructuredText ? use.Location : at.Routine.Rungs.ToList().FindIndex(r => r.Number == use.Location);
                    Put(index, new TraceWriter(at, row, new Instruction("MSG", [use.Operand], -1), -1, use.Operand));
                }
            }
        }

        return index;
    }

    private void Read(Index index, TracePlace at, int rung, Instruction i, StructuredLine? line)
    {
        AoiInfo? aoi = InstructionCatalog.IsKnown(i.Mnemonic) ? null : _simulator.AddOn(i.Mnemonic);
        if (aoi is not null || Same(i.Mnemonic, "JSR"))
        {
            index.Calls.Add(new TraceWriter(at, rung, i, 0, i.Operands.FirstOrDefault() ?? string.Empty) { Line = line });
        }

        for (int o = 0; o < i.Operands.Count; o++)
        {
            bool writes = i.Mnemonic == ":=" ? o == 0
                : aoi is null ? InstructionCatalog.RoleOf(i, o) == OperandRole.Write
                : o == 0 || (o <= aoi.CallParameters.Count && (SimMemory.IsInOut(aoi.CallParameters[o - 1]) || Same(aoi.CallParameters[o - 1].Usage, "Output")));
            if (writes)
            {
                Put(index, new TraceWriter(at, rung, i, o, i.Operands[o]) { Line = line });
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

        if (name is "TONR" or "TOFR" or "RTOR")
        {
            // Its enable, preset and reset are what the lines around it write.
            return new[] { "ACC", "EN", "TT", "DN" }.Select(m => _simulator.Find(w.At.Frame, $"{w.Written}.{m}")).OfType<SimPlace>().SelectMany(p => p.Node.Atoms);
        }

        if (place.Node is SimStruct s && w is { IsOpaque: false, Operand: >= 0 } && InstructionCatalog.IsKnown(name))
        {
            // A preset or a length is a setting: nobody looks for a timer's own instruction behind it.
            return s.Items.Where((_, i) => s.Layout.Members[i] is not ("PRE" or "LEN")).SelectMany(x => x.Atoms);
        }

        return place.Node.Atoms;
    }

    /// <summary>
    /// The bit a copy or a fill takes this one from. <c>Reached</c> is false when its length stops short of it now.
    /// No place when what it is copied from cannot be told, which is when the two are laid out differently.
    /// </summary>
    public (bool Reached, string Name, SimPlace? Place) CopiedFrom(TraceWriter w, SimPlace value)
    {
        IReadOnlyList<string> o = w.Source.Operands;
        if (o.Count < 3 || _simulator.Find(w.At.Frame, o[1]) is not { Bit: < 0 } dest)
        {
            return (true, string.Empty, null);
        }

        bool fill = Same(w.Source.Mnemonic, "FLL");
        long length = SimNumber.TryParse(o[2], out SimNumber n) ? n.AsInteger
            : _simulator.Find(w.At.Frame, o[2]) is { Node: SimAtom } held ? held.Read().AsInteger : int.MaxValue;
        int element = 0;
        SimValue? to = null;
        foreach (SimValue v in SimInstructions.From(dest))
        {
            if (v.Atoms.Contains(value.Atom, ReferenceEqualityComparer.Instance))
            {
                to = v;
                break;
            }

            element++;
        }

        if (to is null)
        {
            return (true, string.Empty, null);
        }

        if (element >= length)
        {
            return (false, string.Empty, null);
        }

        if (_simulator.Find(w.At.Frame, o[0]) is not { Bit: < 0 } start)
        {
            return (true, string.Empty, null);
        }

        List<SimValue> from = [.. SimInstructions.From(start)];
        if (from.Count == 0)
        {
            return (true, string.Empty, null);
        }

        if (from[0].SameShape(to))
        {
            int at = fill ? 0 : element;
            return at < from.Count && Alike(to, from[at], value.Atom, string.Empty) is { } found
                ? (true, Element(o[0], start, at) + found.Path + (value.Bit >= 0 ? "." + Text(value.Bit) : string.Empty), new SimPlace(found.Atom, value.Bit))
                : (true, string.Empty, null);
        }

        // Numbers of another size: the bytes go over in order, the low one first.
        int wide = SimInstructions.BytesIn(to), narrow = SimInstructions.BytesIn(from[0]);
        if (!fill && value.Bit >= 0 && wide > 0 && narrow > 0 && !from[0].Atoms.First().IsReal)
        {
            long bit = ((long)element * wide * 8) + value.Bit;
            int at = (int)Math.Min(bit / (narrow * 8), int.MaxValue);
            if (at < from.Count)
            {
                int b = (int)(bit % (narrow * 8));
                return (true, $"{Element(o[0], start, at)}.{Text(b)}", new SimPlace(from[at], b));
            }
        }

        return (true, string.Empty, null);
    }

    /// <summary>The same piece of another value of the same type, and how it is named.</summary>
    private static (SimAtom Atom, string Path)? Alike(SimValue a, SimValue b, SimAtom sought, string path)
    {
        if (ReferenceEquals(a, sought))
        {
            return b is SimAtom same ? (same, path) : null;
        }

        IEnumerable<(SimValue A, SimValue B, string Step)> parts = (a, b) switch
        {
            (SimStruct x, SimStruct y) when x.Items.Count == y.Items.Count => x.Items.Select((v, i) => (v, y.Items[i], "." + x.Layout.Members[i])),
            (SimArray x, SimArray y) when x.Items.Count == y.Items.Count => x.Items.Select((v, i) => (v, y.Items[i], IndexOf(x, i))),
            _ => [],
        };
        foreach ((SimValue x, SimValue y, string step) in parts)
        {
            if (x.Atoms.Contains(sought, ReferenceEqualityComparer.Instance))
            {
                return Alike(x, y, sought, path + step);
            }
        }

        return null;
    }

    /// <summary>The element <paramref name="by"/> on from where an operand starts, by its own index.</summary>
    private static string Element(string operand, SimPlace start, int by)
    {
        string name = operand.Trim();
        return start.Node is SimArray whole ? name + IndexOf(whole, by)
            : start.In is { } array && name.EndsWith(']') ? name[..Opening(name)] + IndexOf(array, start.At + by)
            : name;
    }

    /// <summary>Where the last index of a name begins; an index can have one of its own in it.</summary>
    private static int Opening(string name)
    {
        int depth = 0;
        for (int i = name.Length - 1; i >= 0; i--)
        {
            depth += name[i] == ']' ? 1 : name[i] == '[' ? -1 : 0;
            if (depth == 0)
            {
                return i;
            }
        }

        return name.Length;
    }

    private static string IndexOf(SimArray array, int flat)
    {
        var index = new string[array.Dimensions.Count];
        for (int d = index.Length - 1; d >= 0; d--)
        {
            index[d] = Text(flat % array.Dimensions[d]);
            flat /= array.Dimensions[d];
        }

        return $"[{string.Join(',', index)}]";
    }

    private static string Text(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private bool Touches(TraceWriter w, SimPlace value) =>
        value.Bit < 0 || _simulator.Find(w.At.Frame, w.Written) is not { Bit: >= 0 } to || to.Bit == value.Bit || !ReferenceEquals(to.Atom, value.Atom);

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
