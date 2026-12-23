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

    private readonly Dictionary<string, DataTypeInfo> _types = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The descriptions on I/O points, by the module tag's name.</summary>
    private readonly Dictionary<string, OperandComments> _moduleComments = new(StringComparer.OrdinalIgnoreCase);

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

        foreach (DataTypeInfo type in _project.DataTypes)
        {
            _types.TryAdd(type.Name, type);
        }

        Dictionary<string, ModuleInfo> modules = _project.Modules
            .GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (ModuleInfo module in modules.Values)
        {
            foreach ((string suffix, OperandComments comments) in module.TagComments)
            {
                _moduleComments.TryAdd($"{ModuleTags.PrefixOf(module, modules)}:{suffix}", comments);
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
        return new OperandReferences(key, operand, tag, DescriptionAt(new Address(key, rest)), Same(asked.Key, key) ? null : Text(asked), sorted);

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

    /// <summary>
    /// The description an operand has in Studio 5000, or null: what to write beside it on a rung.
    /// Only for an operand that is one tag, or a part of one - not a literal or an expression.
    /// </summary>
    public string? DescriptionOf(RoutineInfo? routine, string? operand)
    {
        string bare = string.Concat((operand ?? string.Empty).Where(c => !char.IsWhiteSpace(c)));
        return TagReference.FullNames(bare).FirstOrDefault() is { } span && span.Path.Length == bare.Length
            && _xref.KeyOf(routine?.Owner, routine?.OwnerIsAoi ?? false, span.BaseName) is { } key
            ? DescriptionAt(new Address(key, span.Path[span.BaseName.Length..]))
            : null;
    }

    /// <summary>
    /// The I/O points somebody has used or named, whole - <c>Local:1:I.Data.3</c>. No tag declares
    /// them, so these are the ones there is reason to offer.
    /// </summary>
    public IReadOnlyList<string> Points => _points ??=
    [
        .. _xref.Uses.Where(u => u.Key.Contains(':', StringComparison.Ordinal))
            .SelectMany(u => u.Value.SelectMany(x => TagReference.FullNames(x.Routine == "(alias)" ? _tags.GetValueOrDefault(x.Operand)?.AliasFor : x.Operand)))
            .Select(s => s.Path)
            .Concat(_moduleComments.SelectMany(m => m.Value.Keys.Select(k => m.Key + k)))
            .Where(p => p.Contains(':', StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase),
    ];

    private IReadOnlyList<string>? _points;

    /// <summary>
    /// The nearest description there is. First one on exactly this: the tag's own comment on the
    /// member, or its data type's. Then, step by step, on what it is part of. At each step an alias's
    /// own comes before that of what it stands for.
    /// </summary>
    private string? DescriptionAt(Address own)
    {
        Address target = Follow(own);
        bool alias = !Same(target.Key, own.Key);
        List<string> steps = TagReference.Steps(target.Rest);

        // An alias stands for a part already: the last steps of the target are the ones it was asked with.
        int asked = TagReference.Steps(own.Rest).Count;
        for (int up = 0; up <= steps.Count; up++)
        {
            if (up <= asked && Exactly(own.Key, TagReference.Steps(own.Rest)[..^up]) is { } mine)
            {
                return mine;
            }

            if (alias && Exactly(target.Key, steps[..^up]) is { } its)
            {
                return its;
            }
        }

        return null;
    }

    private string? Exactly(string key, List<string> steps)
    {
        string rest = string.Concat(steps);
        TagInfo? tag = _tags.GetValueOrDefault(key);
        if (tag is null)
        {
            return _moduleComments.GetValueOrDefault(key)?.TryGetValue(rest, out string? point) == true ? point : null;
        }

        if (steps.Count == 0)
        {
            return tag.Description;
        }

        return tag.Comments.TryGetValue(rest, out string? text) ? text : MemberDescription(tag.DataType, steps);
    }

    /// <summary>What the data type or Add-On says about a member, for <c>.Station[2].Ready</c> of a tag of it.</summary>
    private string? MemberDescription(string? type, List<string> steps)
    {
        string? text = null;
        foreach (string step in steps)
        {
            text = null;
            if (step[0] == '[')
            {
                continue;
            }

            if (type is null)
            {
                return null;
            }

            string name = step[1..];
            if (_types.GetValueOrDefault(type)?.Members.FirstOrDefault(m => Same(m.Name, name)) is { } member)
            {
                (type, text) = (member.DataType, member.Description);
            }
            else if (_tags.GetValueOrDefault($"{type}.{name}") is { } parameter && _aois.ContainsKey(type))
            {
                (type, text) = (parameter.DataType, parameter.Description);
            }
            else
            {
                return null;
            }
        }

        return text;
    }

    private string Text(Address at) => (_tags.GetValueOrDefault(at.Key)?.Name ?? at.Key) + at.Rest;

    /// <summary>The name a tag is written by in logic: its key without the program.</summary>
    private string Bare(string key) => _tags.GetValueOrDefault(key)?.Name ?? key;

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>An operand looked up: what it is and every use of the tag it belongs to.</summary>
/// <param name="Key">The tag's qualified name, or a module tag's own name.</param>
/// <param name="Operand">What was asked about, as written: <c>Robot.Ready</c>.</param>
/// <param name="Description">The nearest description there is: the member's own, its data type's, or the tag's.</param>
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
