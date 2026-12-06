using System.Globalization;
using System.Text.RegularExpressions;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;

namespace LogicControl.Core.Analysis;

/// <summary>
/// Every alarm the project can raise, read from its house conventions (<see cref="AlarmConventions"/>)
/// rather than from ALMD/ALMA: number, text, what sets it, what clears it - the list a GUI
/// developer, a commissioning engineer and the FAT sheet all need - and the findings that come
/// from comparing the texts with the logic.
///
/// <para>Under-report rather than invent: a bit is only "set" by an OTE or OTL that names it
/// directly; an alarm raised through an indirect address is not seen, and nothing is guessed
/// about it.</para>
/// </summary>
public sealed partial class AlarmList
{
    private AlarmList(IReadOnlyList<AlarmEntry> entries, IReadOnlyList<Finding> findings, IReadOnlyList<IReadOnlyList<string>> identical)
    {
        Entries = entries;
        Findings = findings;
        IdenticalPrograms = identical;
    }

    public static AlarmList Empty { get; } = new([], [], []);

    /// <summary>Every alarm, program by program, table alarms before diagnostic calls, by number.</summary>
    public IReadOnlyList<AlarmEntry> Entries { get; }

    /// <summary>LC-ALM-* findings. <see cref="FindingRules"/> merges them into the project's list.</summary>
    public IReadOnlyList<Finding> Findings { get; }

    /// <summary>
    /// Programs whose alarms are the same in every respect - four robot programs from one template.
    /// Each group lists two or more program names; a view can show the alarms once, "x4".
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>> IdenticalPrograms { get; }

    public static AlarmList Build(PlcProject project, AlarmConventions? conventions = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        AlarmConventions c = conventions ?? AlarmConventions.Default;

        var entries = new List<AlarmEntry>();
        var findings = new List<Finding>();

        if (c.Table is { } table)
        {
            foreach ((string program, TagInfo tag, IReadOnlyList<RoutineInfo> routines) in TablesOf(project, table))
            {
                ReadTable(program, tag, routines, table, c, entries, findings);
            }
        }

        if (c.Diagnostic is { } diag)
        {
            foreach (ProgramInfo program in project.Programs)
            {
                ReadDiagnostics(program, diag, c, entries, findings);
            }
        }

        List<AlarmEntry> ordered = entries
            .OrderBy(e => ProgramOrder(project, e.Program))
            .ThenBy(e => e.Source)
            .ThenBy(e => e.Number)
            .ToList();

        return new AlarmList(ordered, findings, Identical(ordered));
    }

    // ------------------------------------------------------------------ alarm tables

    private static IEnumerable<(string Program, TagInfo Tag, IReadOnlyList<RoutineInfo> Routines)> TablesOf(PlcProject project, AlarmTableConvention table)
    {
        TagInfo? controllerTable = project.Tags.FirstOrDefault(t => Named(t, table.TagName));

        foreach (ProgramInfo program in project.Programs)
        {
            if (program.Tags.FirstOrDefault(t => Named(t, table.TagName)) is { } local)
            {
                yield return (program.Name, local, program.Routines);
            }
        }

        if (controllerTable is not null)
        {
            // Every program that does not have its own table of that name writes the controller's.
            List<RoutineInfo> routines = project.Programs
                .Where(p => !p.Tags.Any(t => Named(t, table.TagName)))
                .SelectMany(p => p.Routines)
                .ToList();
            yield return (ControllerScope, controllerTable, routines);
        }
    }

    /// <summary>Shown as the program of a controller-scope alarm table.</summary>
    public const string ControllerScope = "(controller)";

    private static void ReadTable(
        string program, TagInfo tag, IReadOnlyList<RoutineInfo> routines, AlarmTableConvention table, AlarmConventions c,
        List<AlarmEntry> entries, List<Finding> findings)
    {
        int bits = Math.Clamp(table.BitsPerWord, 1, 32);
        var bitPattern = new Regex(
            $@"^{Regex.Escape(tag.Name)}\[(\d+)\]\.(\d+)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));

        // What the descriptions say: [w].b -> text.
        var described = new Dictionary<(int Word, int Bit), (int? Number, string Text)>();
        foreach (KeyValuePair<string, string> comment in tag.Comments)
        {
            if (WordBit().Match(comment.Key) is { Success: true } m
                && Int(m.Groups[1].Value) is int w && Int(m.Groups[2].Value) is int b && b < bits)
            {
                described[(w, b)] = SplitNumber(comment.Value);
            }
        }

        // What the logic does: every OTE, OTL and OTU that names a bit directly.
        var setters = new Dictionary<(int, int), List<Write>>();
        var clearers = new Dictionary<(int, int), List<FindingSite>>();
        foreach (RoutineInfo routine in routines.Where(r => r.Language == RoutineLanguage.Ladder))
        {
            foreach (RungInfo rung in routine.Rungs)
            {
                if (rung.Text.IndexOf(tag.Name, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                LadderRung ladder = LadderParser.Parse(rung.Text);
                foreach (Instruction i in ladder.Instructions)
                {
                    if (i.Mnemonic.ToUpperInvariant() is not ("OTE" or "OTL" or "OTU") || i.Operands.Count == 0
                        || bitPattern.Match(Compact(i.Operands[0])) is not { Success: true } m
                        || Int(m.Groups[1].Value) is not int w || Int(m.Groups[2].Value) is not int b || b >= bits)
                    {
                        continue;
                    }

                    var site = new FindingSite(routine.QualifiedName, rung.Number);
                    if (i.Mnemonic.Equals("OTU", StringComparison.OrdinalIgnoreCase))
                    {
                        Add(clearers, (w, b), site);
                    }
                    else
                    {
                        Add(setters, (w, b), new Write(i, ladder, site));
                    }
                }
            }
        }

        var silent = new List<AlarmEntry>();
        var disabled = new List<AlarmEntry>();
        var misnumbered = new List<string>();
        var untexted = new List<AlarmEntry>();

        foreach ((int w, int b) in described.Keys.Union(setters.Keys).Order())
        {
            int number = (w * bits) + b;
            (int? saysNumber, string? text) = described.TryGetValue((w, b), out var d) ? d : (null, null);
            bool placeholder = IsPlaceholder(text, c);
            List<Write> writes = setters.TryGetValue((w, b), out var s) ? s : [];
            List<FindingSite> clears = clearers.TryGetValue((w, b), out var cl) ? cl : [];

            (AlarmBehaviour behaviour, string? conditions, IReadOnlyList<string> resetBy) = Behaviour(writes, clears, c);

            var entry = new AlarmEntry
            {
                Source = AlarmSource.Table,
                Program = program,
                Number = number,
                Address = $"{tag.Name}[{w}].{b}",
                Text = placeholder ? text : NullIfEmpty(text),
                IsPlaceholder = placeholder,
                Behaviour = behaviour,
                Conditions = conditions,
                ResetBy = resetBy,
                Sites = writes.Select(x => x.Site).Distinct().ToList(),
            };
            entries.Add(entry);

            if (saysNumber is int n && n != number)
            {
                misnumbered.Add($"{entry.Address} says Alarm {n.ToString(CultureInfo.InvariantCulture)}");
            }

            if (writes.Count == 0 && text is not null && !placeholder)
            {
                silent.Add(entry);
            }
            else if (writes.Count > 0 && (text is null || placeholder))
            {
                untexted.Add(entry);
            }

            if (behaviour == AlarmBehaviour.Disabled && !placeholder)
            {
                disabled.Add(entry);
            }
        }

        string where = program == ControllerScope ? tag.Name : $"{program}.{tag.Name}";

        if (silent.Count > 0)
        {
            findings.Add(new Finding(
                FindingSeverity.Warning, "LC-ALM-001", "Alarms", where,
                $"{silent.Count} alarm{Plural(silent.Count)} in {where} {(silent.Count == 1 ? "has" : "have")} text but no rung sets "
                + $"{(silent.Count == 1 ? "it" : "them")}, so the GUI can never show {(silent.Count == 1 ? "it" : "them")}: "
                + List(silent.Select(e => $"{Num(e.Number)} {e.Text}"), 25)));
        }

        if (untexted.Count > 0)
        {
            findings.Add(new Finding(
                FindingSeverity.Warning, "LC-ALM-002", "Alarms", where,
                $"{untexted.Count} alarm{Plural(untexted.Count)} in {where} {(untexted.Count == 1 ? "is" : "are")} set by logic but "
                + "described as unassigned or not at all, so the PLC has no text for what the GUI shows: "
                + List(untexted.Select(e => $"{e.Address} ({Num(e.Number)}){(e.Text is null ? string.Empty : $" \"{e.Text}\"")}"), 25),
                Sites: untexted.SelectMany(e => e.Sites).Distinct().ToList()));
        }

        if (disabled.Count > 0)
        {
            findings.Add(new Finding(
                FindingSeverity.Info, "LC-ALM-003", "Alarms", where,
                $"{disabled.Count} alarm{Plural(disabled.Count)} in {where} can never come on - the rung needs "
                + $"{string.Join(" or ", c.AlwaysOffTags)}: " + List(disabled.Select(e => $"{Num(e.Number)} {e.Text}"), 25),
                Sites: disabled.SelectMany(e => e.Sites).Distinct().ToList()));
        }

        if (misnumbered.Count > 0)
        {
            findings.Add(new Finding(
                FindingSeverity.Warning, "LC-ALM-006", "Alarms", where,
                $"The alarm number in {misnumbered.Count} description{Plural(misnumbered.Count)} does not match the bit "
                + $"(word x {bits.ToString(CultureInfo.InvariantCulture)} + bit), so the text and the GUI's number disagree: "
                + List(misnumbered, 15)));
        }
    }

    // ------------------------------------------------------------------ diagnostic calls

    private static void ReadDiagnostics(
        ProgramInfo program, DiagnosticCallConvention diag, AlarmConventions c, List<AlarmEntry> entries, List<Finding> findings)
    {
        var numberPattern = new Regex(
            $@"^{Regex.Escape(diag.NumberArray)}\[(\d+)\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        var mine = new List<AlarmEntry>();

        foreach (RoutineInfo routine in program.Routines.Where(r => r.Language == RoutineLanguage.Ladder))
        {
            foreach (RungInfo rung in routine.Rungs)
            {
                if (rung.Text.IndexOf(diag.RoutineName, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                LadderRung ladder = LadderParser.Parse(rung.Text);
                Dictionary<int, (string Text, string? Remedy)> texts = CommentTexts(rung.Comment, diag);

                foreach (Instruction call in ladder.Instructions)
                {
                    if (!call.Mnemonic.Equals("JSR", StringComparison.OrdinalIgnoreCase)
                        || call.Operands.Count <= diag.NumberOperand
                        || !call.Operands[0].Trim().Equals(diag.RoutineName, StringComparison.OrdinalIgnoreCase)
                        || numberPattern.Match(Compact(call.Operands[diag.NumberOperand])) is not { Success: true } m
                        || Int(m.Groups[1].Value) is not int number)
                    {
                        continue; // the initialising call, JSR(zZ999_Diagnostics,3,0,0,0), and anything not an alarm
                    }

                    var site = new FindingSite(routine.QualifiedName, rung.Number);
                    (AlarmBehaviour behaviour, string? conditions, IReadOnlyList<string> resetBy) =
                        Behaviour([new Write(call, ladder, site)], [], c);
                    (string text, string? remedy) = texts.TryGetValue(number, out var t) ? t : (string.Empty, null);

                    var entry = new AlarmEntry
                    {
                        Source = AlarmSource.Diagnostic,
                        Program = program.Name,
                        Number = number,
                        Address = $"{diag.NumberArray}[{Num(number)}]",
                        Text = NullIfEmpty(text),
                        Remedy = remedy,
                        Category = Last(Operand(call, diag.CategoryOperand)),
                        Help = Last(Operand(call, diag.HelpOperand)) is { } h && !h.Equals("None", StringComparison.OrdinalIgnoreCase) ? h : null,
                        IsPlaceholder = IsPlaceholder(text, c),
                        Behaviour = behaviour,
                        Conditions = conditions,
                        ResetBy = resetBy,
                        Sites = [site],
                    };
                    mine.Add(entry);

                    if (entry.Text is null)
                    {
                        findings.Add(new Finding(
                            FindingSeverity.Warning, "LC-ALM-005", "Alarms", $"{program.Name} {entry.Address}",
                            $"{routine.QualifiedName} rung {Num(rung.Number)} raises {entry.Address} but its comment has no "
                            + $"<Alarm[{Num(number)}]: text>, so there is nothing to show for it.",
                            Sites: [site]));
                    }
                }
            }
        }

        List<AlarmEntry> off = mine.Where(e => e.Behaviour == AlarmBehaviour.Disabled).ToList();
        if (off.Count > 0)
        {
            string where = $"{program.Name} {diag.RoutineName} calls";
            findings.Add(new Finding(
                FindingSeverity.Info, "LC-ALM-003", "Alarms", where,
                $"{off.Count} diagnostic alarm{Plural(off.Count)} in {program.Name} can never come on - the rung needs "
                + $"{string.Join(" or ", c.AlwaysOffTags)}: " + List(off.Select(e => $"{e.Address} {e.Text}"), 25),
                Sites: off.SelectMany(e => e.Sites).Distinct().ToList()));
        }

        // One number, two different texts: the GUI shows one of them for both.
        foreach (IGrouping<int, AlarmEntry> same in mine.Where(e => e.Text is not null).GroupBy(e => e.Number))
        {
            List<string> distinct = same.Select(e => e.Text!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (distinct.Count > 1)
            {
                findings.Add(new Finding(
                    FindingSeverity.Warning, "LC-ALM-004", "Alarms", $"{program.Name} {same.First().Address}",
                    $"{same.First().Address} is raised with {distinct.Count} different texts in {program.Name}: "
                    + string.Join(" / ", distinct.Select(x => $"\"{x}\"")) + ". Each alarm number should mean one thing.",
                    Sites: same.SelectMany(e => e.Sites).Distinct().ToList()));
            }
        }

        entries.AddRange(mine);
    }

    /// <summary>Every <c>&lt;Alarm[N]: text /*R*/ remedy&gt;</c> in a rung comment.</summary>
    private static Dictionary<int, (string Text, string? Remedy)> CommentTexts(string? comment, DiagnosticCallConvention diag)
    {
        var result = new Dictionary<int, (string, string?)>();
        if (string.IsNullOrEmpty(comment))
        {
            return result;
        }

        foreach (Match m in CommentAlarm().Matches(comment))
        {
            if (Int(m.Groups[1].Value) is not int n)
            {
                continue;
            }

            string body = m.Groups[2].Value;
            int split = body.IndexOf(diag.RemedySeparator, StringComparison.Ordinal);
            string text = Clean(split < 0 ? body : body[..split]);
            string? remedy = split < 0 ? null : NullIfEmpty(Clean(body[(split + diag.RemedySeparator.Length)..]));
            result.TryAdd(n, (text, remedy));
        }

        return result;
    }

    // ------------------------------------------------------------------ behaviour

    private sealed record Write(Instruction Instruction, LadderRung Rung, FindingSite Site);

    /// <summary>
    /// How an alarm behaves, from the rungs that set it: on only while its cause is (momentary),
    /// held by its own contact until a reset opens the hold, latched with OTL, or switched off by
    /// an always-off bit.
    /// </summary>
    private static (AlarmBehaviour, string?, IReadOnlyList<string>) Behaviour(
        IReadOnlyList<Write> writes, IReadOnlyList<FindingSite> clears, AlarmConventions c)
    {
        if (writes.Count == 0)
        {
            return (AlarmBehaviour.NotDriven, null, []);
        }

        var conditions = new List<string>();
        var resets = new List<string>();
        bool disabled = true;
        bool latched = false;
        bool held = false;

        foreach (Write w in writes)
        {
            Condition cond = RungConditions.For(w.Rung, w.Instruction) ?? Condition.Always;
            conditions.Add(cond.ToString());

            disabled &= cond.RequiredTerms.Any(t =>
                t is ConditionLeaf { Instruction: var i }
                && i.Mnemonic.Equals("XIC", StringComparison.OrdinalIgnoreCase)
                && i.Operands.Count > 0
                && c.AlwaysOffTags.Contains(Compact(i.Operands[0]), StringComparer.OrdinalIgnoreCase));

            if (w.Instruction.Mnemonic.Equals("OTL", StringComparison.OrdinalIgnoreCase))
            {
                latched = true;
                continue;
            }

            // A hold: one leg of an OR runs through a contact on a bit this rung itself turns on.
            var coils = new HashSet<string>(
                w.Rung.Instructions
                    .Where(i => i.Mnemonic.ToUpperInvariant() is "OTE" or "OTL" && i.Operands.Count > 0)
                    .Select(i => Compact(i.Operands[0])),
                StringComparer.OrdinalIgnoreCase);

            foreach (ConditionAny any in cond.RequiredTerms.OfType<ConditionAny>())
            {
                foreach (Condition leg in any.Terms)
                {
                    List<Instruction> legInstructions = leg.Instructions.ToList();
                    if (legInstructions.Any(i => i.Mnemonic.Equals("XIC", StringComparison.OrdinalIgnoreCase)
                        && i.Operands.Count > 0 && coils.Contains(Compact(i.Operands[0]))))
                    {
                        held = true;
                        resets.AddRange(legInstructions
                            .Where(i => i.Mnemonic.Equals("XIO", StringComparison.OrdinalIgnoreCase) && i.Operands.Count > 0)
                            .Select(i => Compact(i.Operands[0])));
                    }
                }
            }
        }

        if (latched)
        {
            resets.AddRange(clears.Select(s => $"OTU at {s.Text}"));
        }

        AlarmBehaviour behaviour = disabled ? AlarmBehaviour.Disabled
            : latched ? AlarmBehaviour.Latched
            : held ? AlarmBehaviour.HeldUntilReset
            : AlarmBehaviour.Momentary;

        return (behaviour, string.Join(" | ", conditions.Distinct(StringComparer.Ordinal)), resets.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    // ------------------------------------------------------------------ grouping

    private static List<IReadOnlyList<string>> Identical(IReadOnlyList<AlarmEntry> entries) =>
        entries
            .GroupBy(e => e.Program, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Program: g.Key, Signature: string.Join('\n', g.Select(Signature))))
            .GroupBy(p => p.Signature, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => (IReadOnlyList<string>)g.Select(p => p.Program).ToList())
            .ToList();

    private static string Signature(AlarmEntry e) =>
        string.Join('|', e.Source, Num(e.Number), e.Address, e.Text, e.Remedy, e.Category, e.Behaviour, e.Conditions,
            string.Join(',', e.Sites.Select(s => s.Location?.ToString(CultureInfo.InvariantCulture)
                + s.Routine[(s.Routine.IndexOf('/', StringComparison.Ordinal) + 1)..])));

    // ------------------------------------------------------------------ helpers

    private static bool Named(TagInfo tag, string name) => tag.Name.Equals(name, StringComparison.OrdinalIgnoreCase);

    private static int ProgramOrder(PlcProject project, string program)
    {
        for (int i = 0; i < project.Programs.Count; i++)
        {
            if (project.Programs[i].Name.Equals(program, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return int.MaxValue;
    }

    /// <summary>"Alarm 33 Fanuc Holding Conveyor" -> (33, "Fanuc Holding Conveyor"), whitespace made single.</summary>
    private static (int? Number, string Text) SplitNumber(string description)
    {
        string text = Clean(description);
        Match m = AlarmPrefix().Match(text);
        return m.Success ? (Int(m.Groups[1].Value), text[m.Length..].Trim()) : (null, text);
    }

    private static bool IsPlaceholder(string? text, AlarmConventions c) =>
        !string.IsNullOrWhiteSpace(text)
        && c.PlaceholderWords.Any(w => Regex.IsMatch(
            text, $@"(^|\W){Regex.Escape(w)}(\W|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));

    private static string? Operand(Instruction i, int index) => index >= 0 && index < i.Operands.Count ? i.Operands[index].Trim() : null;

    /// <summary>kDiag.Alarm.SafetyComm -> SafetyComm.</summary>
    private static string? Last(string? operand) =>
        string.IsNullOrEmpty(operand) ? null : operand[(operand.LastIndexOf('.') + 1)..];

    private static void Add<TKey, TValue>(Dictionary<TKey, List<TValue>> map, TKey key, TValue value)
        where TKey : notnull
    {
        if (!map.TryGetValue(key, out List<TValue>? list))
        {
            map[key] = list = [];
        }

        list.Add(value);
    }

    private static string Compact(string operand) => string.Concat(operand.Where(ch => !char.IsWhiteSpace(ch)));

    private static string Clean(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim('#', ' ');

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static int? Int(string s) =>
        int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;

    private static string Num(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static string Plural(int n) => n == 1 ? string.Empty : "s";

    private static string List(IEnumerable<string> items, int max)
    {
        List<string> all = items.ToList();
        return string.Join("; ", all.Take(max)) + (all.Count > max ? $" and {Num(all.Count - max)} more." : ".");
    }

    [GeneratedRegex(@"^\[(\d+)\]\.(\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex WordBit();

    [GeneratedRegex(@"^Alarm\s+(\d+)\b\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AlarmPrefix();

    [GeneratedRegex(@"<\s*Alarm\[(\d+)\]\s*:\s*(.*?)>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex CommentAlarm();
}

/// <summary>Where an alarm comes from: a bit in an alarm table, or a call to the diagnostics routine.</summary>
public enum AlarmSource
{
    Table,
    Diagnostic,
}

public enum AlarmBehaviour
{
    /// <summary>On only while its cause is.</summary>
    Momentary,

    /// <summary>Holds itself on through its own contact until a reset bit opens the hold.</summary>
    HeldUntilReset,

    /// <summary>Set with OTL; stays on until an OTU (or a whole-table clear).</summary>
    Latched,

    /// <summary>Its rung needs an always-off bit, so it can never come on.</summary>
    Disabled,

    /// <summary>Has a slot and maybe a text, but no rung sets it.</summary>
    NotDriven,
}

/// <summary>One alarm.</summary>
public sealed record AlarmEntry
{
    public required AlarmSource Source { get; init; }

    /// <summary>The program that raises it, or <see cref="AlarmList.ControllerScope"/>.</summary>
    public required string Program { get; init; }

    /// <summary>The alarm number: word x 16 + bit for a table, N of kAlarm[N] for a diagnostic.</summary>
    public required int Number { get; init; }

    /// <summary>AlarmActive[2].1 or kAlarm[51].</summary>
    public required string Address { get; init; }

    public string? Text { get; init; }

    /// <summary>A diagnostic's remedy, from after <c>/*R*/</c> in its comment.</summary>
    public string? Remedy { get; init; }

    /// <summary>A diagnostic's category: SafetyComm, ProcessEquip, Gates...</summary>
    public string? Category { get; init; }

    /// <summary>A diagnostic's help reference, when it has one.</summary>
    public string? Help { get; init; }

    /// <summary>A reserved, unassigned or spare slot.</summary>
    public bool IsPlaceholder { get; init; }

    public AlarmBehaviour Behaviour { get; init; }

    /// <summary>What has to be true for it to come on, readable; several rungs are separated by " | ".</summary>
    public string? Conditions { get; init; }

    /// <summary>What clears it: the reset bits that open its hold, or the OTUs that unlatch it.</summary>
    public IReadOnlyList<string> ResetBy { get; init; } = [];

    /// <summary>The rungs that raise it.</summary>
    public IReadOnlyList<FindingSite> Sites { get; init; } = [];

    public string SourceText => Source == AlarmSource.Table ? "GUI table" : "Diagnostic";

    public string BehaviourText => Behaviour switch
    {
        AlarmBehaviour.Momentary => "Momentary",
        AlarmBehaviour.HeldUntilReset => "Held until reset",
        AlarmBehaviour.Latched => "Latched",
        AlarmBehaviour.Disabled => "Disabled",
        _ => "Not driven",
    };
}
