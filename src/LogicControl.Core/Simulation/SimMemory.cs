using System.Globalization;
using LogicControl.Core.Analysis;
using LogicControl.Core.Authoring;
using LogicControl.Core.Model;

namespace LogicControl.Core.Simulation;

/// <summary>
/// What names mean while a piece of logic runs: a program's tags then the controller's, or - in an
/// Add-On - the instance it was called with and what its InOut parameters were given.
/// </summary>
public sealed class SimFrame
{
    internal SimFrame(string? program, SimStruct? instance, string name)
    {
        Program = program;
        Instance = instance;
        Name = name;
    }

    public string? Program { get; }

    public SimStruct? Instance { get; }

    /// <summary>For an Add-On: the instance as the calling rung names it.</summary>
    public string Name { get; }

    internal Dictionary<string, SimPlace> InOut { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The pass in which this last ran, to tell a rung that was skipped from one that was not.</summary>
    internal long LastPass { get; set; }

    /// <summary>Checking operands before anything runs: an index still at some odd value is not a fault then.</summary>
    internal bool Checking { get; init; }
}

/// <summary>Every tag's data during a test, made from the project's declarations and filled with the export's values.</summary>
public sealed class SimMemory
{
    private const int TooDeep = 16;

    private readonly Dictionary<string, DataTypeInfo> _types = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AoiInfo> _aois = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SimLayout> _layouts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SimValue> _tags = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TagInfo> _aliases = new(StringComparer.OrdinalIgnoreCase);
    private readonly ExportValues _values;

    public SimMemory(PlcProject project, ExportValues? values = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        _values = values ?? new ExportValues();
        foreach (DataTypeInfo t in project.DataTypes)
        {
            _types.TryAdd(t.Name, t);
        }

        foreach (AoiInfo a in project.AddOnInstructions)
        {
            _aois.TryAdd(a.Name, a);
        }

        foreach (TagInfo tag in project.AllTags)
        {
            if (tag.Kind == TagKind.Alias)
            {
                _aliases.TryAdd(tag.QualifiedName, tag);
                continue;
            }

            TagData? data = _values.Tags.GetValueOrDefault(tag.QualifiedName);
            SimValue value = Create(tag.DataType, tag.Dimensions, data);
            Fill(value, data);
            _tags.TryAdd(tag.QualifiedName, value);
        }

        Dictionary<string, ModuleInfo> modules = project.Modules
            .GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach ((string module, string suffix, TagData data) in _values.Modules)
        {
            if (modules.TryGetValue(module, out ModuleInfo? m))
            {
                SimValue value = Shaped(data);
                Fill(value, data);
                _tags.TryAdd($"{ModuleTags.PrefixOf(m, modules)}:{suffix}", value);
            }
        }
    }

    /// <summary>S:FS - on for the first scan of a test.</summary>
    public SimAtom FirstScan { get; } = new(AtomType.Bool);

    /// <summary>Every declared tag's data, by qualified name.</summary>
    public IReadOnlyDictionary<string, SimValue> Tags => _tags;

    public int ForceCount => _tags.Values.Sum(t => t.Atoms.Count(a => a.HasForce));

    public void ReleaseAll()
    {
        foreach (SimAtom a in _tags.Values.SelectMany(t => t.Atoms).Where(a => a.HasForce))
        {
            a.Release(-1);
        }
    }

    /// <summary>After an edit: every tag that is still there goes on with what it held.</summary>
    internal void Inherit(SimMemory old)
    {
        foreach ((string name, SimValue was) in old._tags)
        {
            if (_tags.TryGetValue(name, out SimValue? now))
            {
                now.Inherit(was);
            }
            else if (was is SimLoose)
            {
                _tags[name] = was;
            }
        }

        FirstScan.Inherit(old.FirstScan);
    }

    // ------------------------------------------------------------------ names

    /// <summary>What a base name is in a frame.</summary>
    internal SimPlace Find(SimFrame frame, string name, int depth = 0)
    {
        if (name.Contains(':', StringComparison.Ordinal))
        {
            return new SimPlace(Module(name));
        }

        if (frame.Instance is { } instance)
        {
            return frame.InOut.TryGetValue(name, out SimPlace passed) ? passed
                : MemberOf(instance, name, frame, depth) ?? throw new SimCannotException($"{name} is not declared in {instance.TypeName}.");
        }

        if (frame.Program is { } program && Declared($"{program}.{name}") is { } local)
        {
            return local;
        }

        return Declared(name) ?? throw new SimCannotException($"{name} is not declared.");

        SimPlace? Declared(string key)
        {
            if (_tags.TryGetValue(key, out SimValue? value))
            {
                return new SimPlace(value);
            }

            if (!_aliases.TryGetValue(key, out TagInfo? alias))
            {
                return null;
            }

            return depth < 8 && SimPath.Of(alias.AliasFor) is { } target
                ? target.Resolve(this, new SimFrame(alias.Scope, null, string.Empty) { Checking = frame.Checking }, depth + 1)
                : throw new SimCannotException($"{alias.Name} is an alias that leads nowhere.");
        }
    }

    internal SimPlace? MemberOf(SimStruct owner, string name, SimFrame frame, int depth = 0)
    {
        if (owner.Member(name) is { } member)
        {
            return new SimPlace(member);
        }

        return owner.Layout.Aliases.TryGetValue(name, out string? target) && depth < 8 && SimPath.Of(target) is { } path
            ? path.Resolve(this, new SimFrame(null, owner, string.Empty) { Checking = frame.Checking }, depth + 1)
            : null;
    }

    private SimValue Module(string name)
    {
        if (name.Equals("S:FS", StringComparison.OrdinalIgnoreCase))
        {
            return FirstScan;
        }

        if (name.StartsWith("S:", StringComparison.OrdinalIgnoreCase))
        {
            throw new SimCannotException($"the status bit {name} is not simulated.");
        }

        if (!_tags.TryGetValue(name, out SimValue? value))
        {
            _tags[name] = value = new SimLoose();
        }

        return value;
    }

    // ------------------------------------------------------------------ making values

    /// <summary>A zeroed value of a declared type. <paramref name="data"/> gives the shape of a type the export does not define.</summary>
    internal SimValue Create(string? type, string? dimensions = null, TagData? data = null, int depth = 0)
    {
        int[] sizes = Sizes(dimensions);
        if (sizes.Length == 0)
        {
            return One(type, data, depth);
        }

        long count = sizes.Aggregate(1L, (n, d) => n * d);
        if (count > 2_000_000)
        {
            return new SimLoose();
        }

        var items = new SimValue[count];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = One(type, data?.Parts.ElementAtOrDefault(i).Data ?? data?.Parts.FirstOrDefault().Data, depth);
        }

        return new SimArray(sizes, items);
    }

    private SimValue One(string? type, TagData? data, int depth)
    {
        if (SimAtom.TypeOf(type) is { } atom)
        {
            return new SimAtom(atom);
        }

        if (type is null || depth > TooDeep)
        {
            return new SimLoose();
        }

        if (_types.TryGetValue(type, out DataTypeInfo? udt))
        {
            SimLayout layout = LayoutOf(type, () => new SimLayout(udt.Name, udt.Members.Select(m => m.Name)));
            var items = new SimValue[layout.Members.Count];
            foreach (DataTypeMember m in udt.Members)
            {
                items[layout.IndexOf(m.Name)] ??= Create(m.DataType, m.Dimension.ToString(CultureInfo.InvariantCulture), null, depth + 1);
            }

            return new SimStruct(layout, items);
        }

        if (_aois.TryGetValue(type, out AoiInfo? aoi) && !aoi.IsProtected)
        {
            return Instance(aoi, depth);
        }

        if (BuiltIn(type) is { } known)
        {
            return known;
        }

        return data is { Parts.Count: > 0 } ? Shaped(data) : new SimLoose();
    }

    /// <summary>An Add-On's instance data: its own parameters and local tags, at their defaults. InOut parameters are not kept in it.</summary>
    private SimStruct Instance(AoiInfo aoi, int depth)
    {
        List<TagInfo> own = [.. aoi.Parameters.Where(p => !IsInOut(p)).Concat(aoi.LocalTags)];
        List<TagInfo> kept = [.. own.Where(t => t.AliasFor is null)];
        SimLayout layout = LayoutOf(aoi.Name, () => new SimLayout(aoi.Name, kept.Select(t => t.Name),
            own.Where(t => t.AliasFor is not null).GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().AliasFor!, StringComparer.OrdinalIgnoreCase)));
        var items = new SimValue[layout.Members.Count];
        foreach (TagInfo t in kept)
        {
            if (items[layout.IndexOf(t.Name)] is null)
            {
                TagData? defaults = _values.Tags.GetValueOrDefault($"{aoi.Name}.{t.Name}");
                SimValue value = Create(t.DataType, t.Dimensions, defaults, depth + 1);
                Fill(value, defaults);
                items[layout.IndexOf(t.Name)] = value;
            }
        }

        return new SimStruct(layout, items);
    }

    internal static bool IsInOut(TagInfo parameter) => string.Equals(parameter.Usage, "InOut", StringComparison.OrdinalIgnoreCase);

    private SimLayout LayoutOf(string type, Func<SimLayout> make)
    {
        if (!_layouts.TryGetValue(type, out SimLayout? layout))
        {
            _layouts[type] = layout = make();
        }

        return layout;
    }

    /// <summary>The built-in structures ladder works with. The rest take their shape from the export's data.</summary>
    private SimStruct? BuiltIn(string type)
    {
        (string Name, AtomType Type, int Size)[]? members = type.ToUpperInvariant() switch
        {
            "TIMER" => [("PRE", AtomType.Dint, 0), ("ACC", AtomType.Dint, 0), .. Bits("EN", "TT", "DN")],
            "COUNTER" => [("PRE", AtomType.Dint, 0), ("ACC", AtomType.Dint, 0), .. Bits("CU", "CD", "DN", "OV", "UN")],
            "CONTROL" => [("LEN", AtomType.Dint, 0), ("POS", AtomType.Dint, 0), .. Bits("EN", "EU", "DN", "EM", "ER", "UL", "IN", "FD")],
            "STRING" => [("LEN", AtomType.Dint, 0), ("DATA", AtomType.Sint, 82)],
            _ => null,
        };
        if (members is null)
        {
            return null;
        }

        SimLayout layout = LayoutOf(type, () => new SimLayout(LogixTypes.Canonical(type), members.Select(m => m.Name)));
        return new SimStruct(layout, [.. members.Select(m => m.Size == 0 ? (SimValue)new SimAtom(m.Type)
            : new SimArray([m.Size], [.. Enumerable.Range(0, m.Size).Select(_ => new SimAtom(m.Type))]))]);

        static IEnumerable<(string, AtomType, int)> Bits(params string[] names) => names.Select(n => (n, AtomType.Bool, 0));
    }

    /// <summary>A value shaped by the export's own data - a module's, whose type is defined nowhere in the file.</summary>
    private SimValue Shaped(TagData data, int depth = 0)
    {
        if (data.Dimensions is { } dimensions)
        {
            return Create(data.DataType, dimensions, data, depth);
        }

        if (data.Parts.Count > 0)
        {
            var layout = new SimLayout(data.DataType ?? "(structure)", data.Parts.Select(p => p.Name));
            var items = new SimValue[layout.Members.Count];
            foreach ((string name, TagData part) in data.Parts)
            {
                items[layout.IndexOf(name)] ??= part.Parts.Count > 0 || part.Dimensions is not null ? Shaped(part, depth + 1) : One(part.DataType, null, depth + 1);
            }

            return new SimStruct(layout, items);
        }

        return One(data.DataType, null, depth);
    }

    private static void Fill(SimValue value, TagData? data)
    {
        if (data is null)
        {
            return;
        }

        switch (value)
        {
            case SimAtom atom when SimNumber.TryParse(data.Value, out SimNumber number):
                atom.Write(number);
                break;

            case SimAtom atom when data.Value is { Length: > 0 } text && text[0] == '\'':
                // An ASCII radix: the characters are the bytes, highest first.
                atom.Write(SimNumber.Of(TagData.Decode(text).Aggregate(0L, (n, b) => n << 8 | b)));
                break;

            case SimStruct s when data.Characters is { } characters && s.Member("DATA") is SimArray text:
                (s.Member("LEN") as SimAtom)?.Write(SimNumber.Of(Math.Min(characters.Length, text.Items.Count)));
                Characters(text, characters);
                break;

            case SimStruct s:
                foreach ((string name, TagData part) in data.Parts)
                {
                    if (s.Member(name) is { } member)
                    {
                        Fill(member, part);
                    }
                }

                break;

            case SimArray a when data.Characters is { } characters:
                Characters(a, characters);
                break;

            case SimArray a:
                for (int i = 0; i < Math.Min(a.Items.Count, data.Parts.Count); i++)
                {
                    Fill(a.Items[i], data.Parts[i].Data);
                }

                break;

            default:
                break;
        }

        static void Characters(SimArray into, byte[] characters)
        {
            for (int i = 0; i < Math.Min(into.Items.Count, characters.Length); i++)
            {
                (into.Items[i] as SimAtom)?.Write(SimNumber.Of((long)characters[i]));
            }
        }
    }

    private static int[] Sizes(string? dimensions) =>
        [.. (dimensions ?? string.Empty).Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)
            .Select(d => int.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0).Where(n => n > 0)];
}
