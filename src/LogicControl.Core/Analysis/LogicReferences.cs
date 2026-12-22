using System.Globalization;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;

namespace LogicControl.Core.Analysis;

/// <summary>
/// Answers what somebody reading logic asks of an operand on a rung: what is it, where else is it
/// used, what writes it, and - for a call - where does it go.
///
/// <para><see cref="CrossReference"/> files uses under a tag's base name. This narrows them to the
/// member asked about (<c>Robot.Ready</c> is not <c>Robot.Fault</c>, but a copy over the whole of
/// <c>Robot</c> writes both) and follows aliases both ways, because the coil that drives
/// <c>E_Stop_OK</c> may be written with the module address it stands for.</para>
/// </summary>
public sealed class LogicReferences
{
    private readonly PlcProject _project;
    private readonly CrossReference _xref;
    private readonly Dictionary<string, TagInfo> _tags = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RoutineInfo> _routines = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AoiInfo> _aois = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each routine's place in the project, to list uses in.</summary>
    private readonly Dictionary<string, int> _order = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Aliases by the key of the tag they finally stand for.</summary>
    private readonly ILookup<string, (string Key, Address Target)> _aliases;

    public LogicReferences(ProjectAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        _project = analysis.Project;
        _xref = analysis.CrossReference;

        foreach (TagInfo tag in _project.AllTags)
        {
            _tags.TryAdd(tag.QualifiedName, tag);
        }

        foreach (AoiInfo aoi in _project.AddOnInstructions)
        {
            _aois.TryAdd(aoi.Name, aoi);
            foreach (TagInfo tag in aoi.Parameters.Concat(aoi.LocalTags))
            {
                _tags.TryAdd($"{aoi.Name}.{tag.Name}", tag);
            }
        }

        foreach (RoutineInfo routine in _project.AllRoutines)
        {
            _routines.TryAdd(routine.QualifiedName, routine);
            _order.TryAdd(routine.QualifiedName, _order.Count);
        }

        _aliases = _project.AllTags
            .Where(t => t.Kind == TagKind.Alias)
            .Select(t => (Key: t.QualifiedName, Target: Follow(new Address(t.QualifiedName, string.Empty))))
            .Where(a => !Same(a.Key, a.Target.Key))
            .ToLookup(a => a.Target.Key, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A tag by key, and the part of it meant: "MainProgram.Robot", ".Ready".</summary>
    private readonly record struct Address(string Key, string Rest);

    public RoutineInfo? Routine(string qualifiedName) => _routines.GetValueOrDefault(qualifiedName);

    /// <summary>
    /// What <paramref name="operand"/> means in <paramref name="routine"/>, with every use of it.
    /// Null when there is no tag in it - a literal, a routine name, a name nothing declares.
    /// </summary>
    public OperandReferences? Find(RoutineInfo? routine, string? operand)
    {
        if (TagReference.FullNames(operand).FirstOrDefault() is not { } span
            || _xref.KeyOf(routine?.Owner, routine?.OwnerIsAoi ?? false, span.BaseName) is not { } key)
        {
            return null;
        }

        return Find(key, span.Path, span.Path[span.BaseName.Length..]);
    }

    /// <summary>Every use of a declared tag, or of its member <paramref name="rest"/> (<c>.Ready</c>), whatever routine is on screen.</summary>
    public OperandReferences Find(TagInfo tag, string rest = "")
    {
        ArgumentNullException.ThrowIfNull(tag);
        ArgumentNullException.ThrowIfNull(rest);
        return Find(tag.QualifiedName, tag.Name + rest, rest);
    }

    private OperandReferences Find(string key, string operand, string rest)
    {
        Address asked = Follow(new Address(key, rest));
        var hits = new List<ReferenceHit>();
        Collect(asked.Key, string.Empty);
        foreach ((string alias, Address target) in _aliases[asked.Key])
        {
            Collect(alias, target.Rest);
        }

        // Project order across the tag and its aliases, as one list.
        List<ReferenceHit> sorted = [.. hits.Distinct().OrderBy(h => _order.GetValueOrDefault(h.Use.Routine, int.MaxValue)).ThenBy(h => h.Use.Location)];

        TagInfo? tag = _tags.GetValueOrDefault(key);
        return new OperandReferences(key, operand, tag, DescriptionOf(tag, rest), Same(asked.Key, key) ? null : Text(asked), sorted);

        void Collect(string from, string prefix)
        {
            string bare = Bare(from);
            foreach (TagUse use in _xref.Uses.GetValueOrDefault(from) ?? [])
            {
                if (use.Routine == "(alias)")
                {
                    continue;
                }

                // The same name can stand in one operand twice (Arr[Arr[0]]): any of them counts.
                List<string> paths = [.. TagReference.FullNames(use.Operand)
                    .Where(s => Same(s.BaseName, bare))
                    .Select(s => prefix + s.Path[s.BaseName.Length..])];
                bool overlaps = paths.Count == 0 || paths.Any(p => TagReference.Overlaps("x" + p, "x" + asked.Rest));
                hits.Add(new ReferenceHit(use, overlaps, Same(from, key) ? null : bare));
            }
        }
    }

    /// <summary>Where a rung's call goes: the routine a JSR names, or an AOI's logic. Null for any other instruction.</summary>
    public RoutineInfo? TargetOf(RoutineInfo? from, Instruction? instruction)
    {
        if (instruction is null)
        {
            return null;
        }

        if (Same(instruction.Mnemonic, "JSR") && instruction.Operands.Count > 0)
        {
            return RoutineBeside(from, instruction.Operands[0]);
        }

        return InstructionCatalog.IsKnown(instruction.Mnemonic) ? null : LogicOf(_aois.GetValueOrDefault(instruction.Mnemonic));
    }

    /// <summary>The routine called <paramref name="name"/> in the same program as <paramref name="from"/>.</summary>
    public RoutineInfo? RoutineBeside(RoutineInfo? from, string? name) =>
        from is null || name is null ? null : _routines.GetValueOrDefault($"{from.Owner}/{name.Trim()}");

    /// <summary>An AOI's Logic routine, or the first it has.</summary>
    public static RoutineInfo? LogicOf(AoiInfo? aoi) =>
        aoi?.Routines.FirstOrDefault(r => Same(r.Name, "Logic")) ?? aoi?.Routines.FirstOrDefault();

    /// <summary>Every call of a routine: the JSRs to it, or for an AOI's logic every rung that uses the AOI.</summary>
    public IReadOnlyList<TagUse> CallersOf(RoutineInfo routine)
    {
        ArgumentNullException.ThrowIfNull(routine);
        return [.. _xref.Instructions
            .Where(s => routine.OwnerIsAoi
                ? Same(s.Instruction.Mnemonic, routine.Owner)
                : Same(s.Instruction.Mnemonic, "JSR") && Same(s.Routine.Owner, routine.Owner) && !s.Routine.OwnerIsAoi
                    && s.Instruction.Operands.Count > 0 && Same(s.Instruction.Operands[0], routine.Name))
            .Select(s => new TagUse(s.Routine.QualifiedName, s.Location, s.Instruction.Mnemonic, string.Join(", ", s.Instruction.Operands),
                TagAccess.Read, s.Routine.Language == RoutineLanguage.StructuredText))];
    }

    /// <summary>The rung or line a use is on, as text, for a list that shows it without going there.</summary>
    public string TextAt(string routine, int location)
    {
        RoutineInfo? r = Routine(routine);
        return r is null ? string.Empty
            : r.Language == RoutineLanguage.StructuredText
                ? r.StructuredText.ElementAtOrDefault(location)?.Trim() ?? string.Empty
                : (r.Rungs.ElementAtOrDefault(location) is { } at && at.Number == location ? at : r.Rungs.FirstOrDefault(x => x.Number == location))?.Text.Trim() ?? string.Empty;
    }

    /// <summary>A few lines about an operand: its type and scope, its description, and how often it is used.</summary>
    public string? Describe(RoutineInfo? routine, string? operand)
    {
        if (Find(routine, operand) is not { } found)
        {
            return null;
        }

        var lines = new List<string> { found.Heading };
        if (found.Description is { Length: > 0 } text)
        {
            lines.Add(text);
        }

        if (found.AliasOf is { } alias)
        {
            lines.Add($"Alias of {alias}");
        }

        int writes = found.Hits.Count(h => h.Overlaps && h.Use.Access == TagAccess.Write);
        int reads = found.Hits.Count(h => h.Overlaps && h.Use.Access == TagAccess.Read);
        lines.Add(string.Create(CultureInfo.InvariantCulture, $"Read {reads}×, written {writes}×"));
        return string.Join('\n', lines);
    }

    private Address Follow(Address at)
    {
        // An alias of an alias is allowed; a loop is not, but a broken export must not hang the app.
        for (int i = 0; i < 8; i++)
        {
            if (_tags.GetValueOrDefault(at.Key) is not { Kind: TagKind.Alias } alias
                || TagReference.FullNames(alias.AliasFor).FirstOrDefault() is not { } span
                || _xref.KeyOf(alias.Scope, ownerIsAoi: false, span.BaseName) is not { } key)
            {
                return at;
            }

            at = new Address(key, span.Path[span.BaseName.Length..] + at.Rest);
        }

        return at;
    }

    /// <summary>The comment on the exact member, then on the nearest thing around it, then the tag's own.</summary>
    private static string? DescriptionOf(TagInfo? tag, string rest)
    {
        for (string at = rest; tag is not null && at.Length > 0;)
        {
            if (tag.Comments.TryGetValue(at, out string? text))
            {
                return text;
            }

            int cut = Math.Max(at.LastIndexOf('.'), at.LastIndexOf('['));
            at = cut <= 0 ? string.Empty : at[..cut];
        }

        return tag?.Description;
    }

    private string Text(Address at) => (_tags.GetValueOrDefault(at.Key)?.Name ?? at.Key) + at.Rest;

    /// <summary>The name a tag is written by in logic: its key without the program.</summary>
    private string Bare(string key) => _tags.GetValueOrDefault(key)?.Name ?? key;

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>An operand looked up: what it is and every use of the tag it belongs to.</summary>
/// <param name="Key">The tag's qualified name, or a module tag's own name.</param>
/// <param name="Operand">What was asked about, as written: <c>Robot.Ready</c>.</param>
/// <param name="Description">The member's own description when it has one, otherwise the tag's.</param>
/// <param name="AliasOf">What the tag finally stands for, when it is an alias.</param>
/// <param name="Hits">Every use of the tag and its aliases, in project order.</param>
public sealed record OperandReferences(
    string Key, string Operand, TagInfo? Tag, string? Description, string? AliasOf, IReadOnlyList<ReferenceHit> Hits)
{
    /// <summary>"Robot.Ready : member of UDT_RobotStatus, controller" - the first line about it.</summary>
    public string Heading
    {
        get
        {
            string type = Tag?.DataType is not { } t ? string.Empty
                : string.Equals(Operand, Tag.Name, StringComparison.OrdinalIgnoreCase) ? $" : {t}{(Tag.Dimensions is null ? string.Empty : $"[{Tag.Dimensions}]")}"
                : $" (in {t})";
            return $"{Operand}{type} · {(Tag is null ? "module tag" : Tag.Scope ?? (Key.Contains('.', StringComparison.Ordinal) ? Key[..Key.IndexOf('.', StringComparison.Ordinal)] : "controller"))}";
        }
    }
}

/// <summary>One use of a tag: whether it touches the member asked about, and the alias it was written with, if any.</summary>
public sealed record ReferenceHit(TagUse Use, bool Overlaps, string? Via);
