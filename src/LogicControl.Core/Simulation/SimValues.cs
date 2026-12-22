using LogicControl.Core.Authoring;

namespace LogicControl.Core.Simulation;

/// <summary>The data types a single value can have. Loose is a value nothing declares the type of - module data the export does not describe.</summary>
public enum AtomType : byte
{
    Bool,
    Sint,
    Int,
    Dint,
    Lint,
    Usint,
    Uint,
    Udint,
    Ulint,
    Real,
    Lreal,
    Loose,
}

/// <summary>Something test mode does not work out, with the reason in words. The instruction is marked, never guessed at.</summary>
public sealed class SimCannotException(string message) : Exception(message);

/// <summary>What would be a major fault in a controller: the test stops there.</summary>
public sealed class SimFaultException(string message) : Exception(message);

/// <summary>
/// A tag's data while logic is being tested, or a part of it: a single value, a structure or an
/// array. Nodes keep their identity for as long as the test runs - a copy writes into them - so an
/// operand can be found once and used every scan.
/// </summary>
public abstract class SimValue
{
    public abstract string TypeName { get; }

    /// <summary>Takes another value of the same shape. What is forced stays as it is forced.</summary>
    public abstract void CopyFrom(SimValue other);

    /// <summary>Zeroes everything in it.</summary>
    public abstract void Clear();

    public abstract SimValue Clone();

    /// <summary>The same data type, so that copying one to the other is copying member by member.</summary>
    public abstract bool SameShape(SimValue other);

    /// <summary>Takes over what an earlier version of this tag held - values and forces - as far as the two still match.</summary>
    internal abstract void Inherit(SimValue old);

    internal abstract IEnumerable<SimAtom> Atoms { get; }
}

/// <summary>One value: a BOOL, an integer or a REAL.</summary>
public sealed class SimAtom(AtomType type) : SimValue
{
    /// <summary>The integer, or a real number's bits.</summary>
    private long _bits;

    private bool _looseReal;
    private Forced? _force;

    /// <summary>For an integer, the bits that are held and at what; for a real, the whole value.</summary>
    private sealed record Forced(long Mask, long Bits);

    public AtomType Type { get; } = type;

    public override string TypeName => Type == AtomType.Loose ? "(module data)" : Type.ToString().ToUpperInvariant();

    public bool IsReal => Type is AtomType.Real or AtomType.Lreal || (Type == AtomType.Loose && _looseReal);

    /// <summary>How many bits it has; 0 for a real.</summary>
    public int Width => Type switch
    {
        AtomType.Bool => 1,
        AtomType.Sint or AtomType.Usint => 8,
        AtomType.Int or AtomType.Uint => 16,
        AtomType.Dint or AtomType.Udint or AtomType.Loose => 32,
        AtomType.Lint or AtomType.Ulint => 64,
        _ => 0,
    };

    public SimNumber Read() => Type switch
    {
        AtomType.Real => new(NumberKind.Single, 0, BitConverter.Int64BitsToDouble(_bits)),
        AtomType.Lreal => new(NumberKind.Double, 0, BitConverter.Int64BitsToDouble(_bits)),
        AtomType.Loose when _looseReal => new(NumberKind.Single, 0, BitConverter.Int64BitsToDouble(_bits)),
        AtomType.Lint or AtomType.Ulint or AtomType.Udint => new(NumberKind.Int64, _bits, 0),
        _ => new(NumberKind.Int32, _bits, 0),
    };

    public void Write(SimNumber value)
    {
        if (Type == AtomType.Loose)
        {
            _looseReal = value.IsReal;
        }

        Store(IsReal
            ? BitConverter.DoubleToInt64Bits(Type == AtomType.Lreal ? value.AsDouble : (float)value.AsDouble)
            : Fit(Type == AtomType.Bool ? (value.IsZero ? 0 : 1) : value.AsInteger));
    }

    public bool GetBit(int bit) => (_bits >> bit & 1) != 0;

    public void SetBit(int bit, bool on) => Store(Fit(on ? _bits | 1L << bit : _bits & ~(1L << bit)));

    /// <summary>The value without its sign extended - what a logical instruction works on.</summary>
    internal long Raw => Width is > 0 and < 64 ? _bits & ((1L << Width) - 1) : _bits;

    // ------------------------------------------------------------------ forces

    public bool HasForce => _force is not null;

    public bool IsForced(int bit) => _force is { } f && (bit < 0 ? f.Mask != 0 : (f.Mask >> bit & 1) != 0);

    /// <summary>Holds a bit (or with -1 the whole value) at <paramref name="value"/> whatever logic writes, until it is released.</summary>
    public void Force(int bit, SimNumber value)
    {
        if (bit >= 0)
        {
            long one = 1L << bit;
            Forced was = _force ?? new Forced(0, 0);
            _force = new Forced(was.Mask | one, value.IsZero ? was.Bits & ~one : was.Bits | one);
            Store(_bits);
        }
        else
        {
            _force = null;
            Write(value);
            _force = new Forced(-1, _bits);
        }
    }

    public void Release(int bit)
    {
        if (_force is { } f)
        {
            long left = bit < 0 ? 0 : f.Mask & ~(1L << bit);
            _force = left == 0 ? null : f with { Mask = left };
        }
    }

    // ------------------------------------------------------------------ SimValue

    public override void CopyFrom(SimValue other)
    {
        if (other is SimAtom a)
        {
            if (a.Type == Type)
            {
                _looseReal = a._looseReal;
                Store(a._bits);
            }
            else
            {
                Write(a.Read());
            }
        }
    }

    public override void Clear() => Store(0);

    public override SimValue Clone()
    {
        var copy = new SimAtom(Type);
        copy.CopyFrom(this);
        return copy;
    }

    public override bool SameShape(SimValue other) => other is SimAtom a && a.Type == Type;

    internal override void Inherit(SimValue old)
    {
        if (old is SimAtom a && a.Type == Type)
        {
            CopyFrom(a);
            _force = a._force;
        }
    }

    internal override IEnumerable<SimAtom> Atoms => [this];

    private void Store(long bits) => _bits = _force is { } f ? Fit(bits & ~f.Mask | f.Bits & f.Mask) : bits;

    /// <summary>Cuts a value to the type: the upper bits are lost, as Logix loses them.</summary>
    private long Fit(long v) => unchecked(Type switch
    {
        AtomType.Bool => v & 1,
        AtomType.Sint => (sbyte)v,
        AtomType.Int => (short)v,
        AtomType.Dint => (int)v,
        AtomType.Usint => (byte)v,
        AtomType.Uint => (ushort)v,
        AtomType.Udint => (uint)v,
        AtomType.Loose when !_looseReal => (int)v,
        _ => v,
    });

    /// <summary>The atom type a declaration names, or null for a structure.</summary>
    internal static AtomType? TypeOf(string? name) =>
        string.Equals(name, "BIT", StringComparison.OrdinalIgnoreCase) ? AtomType.Bool
        : LogixTypes.IsAtomic(name) && Enum.TryParse(name, ignoreCase: true, out AtomType type) ? type
        : null;
}

/// <summary>A structure type's members, shared by every value of it.</summary>
public sealed class SimLayout
{
    private readonly Dictionary<string, int> _index = new(StringComparer.OrdinalIgnoreCase);

    public SimLayout(string name, IEnumerable<string> members, IReadOnlyDictionary<string, string>? aliases = null)
    {
        Name = name;
        foreach (string m in members)
        {
            _index.TryAdd(m, _index.Count);
        }

        Members = [.. _index.OrderBy(p => p.Value).Select(p => p.Key)];
        Aliases = aliases ?? new Dictionary<string, string>();
    }

    public string Name { get; }

    public IReadOnlyList<string> Members { get; }

    /// <summary>Add-On parameters that stand for a part of a local tag, with what they stand for.</summary>
    public IReadOnlyDictionary<string, string> Aliases { get; }

    public int IndexOf(string member) => _index.GetValueOrDefault(member, -1);
}

public sealed class SimStruct(SimLayout layout, SimValue[] items) : SimValue
{
    public SimLayout Layout { get; } = layout;

    public IReadOnlyList<SimValue> Items { get; } = items;

    /// <summary>For a timer: the test's clock when it was last scanned.</summary>
    internal long LastTime { get; set; }

    public override string TypeName => Layout.Name;

    public SimValue? Member(string name) => Layout.IndexOf(name) is >= 0 and var i ? Items[i] : null;

    /// <summary>A member that is a single value - .PRE, .DN - of a structure that must have it.</summary>
    internal SimAtom Atom(string name) => Member(name) as SimAtom ?? throw new SimCannotException($"{TypeName} has no {name}.");

    public override void CopyFrom(SimValue other)
    {
        if (other is SimStruct s)
        {
            for (int i = 0; i < Items.Count; i++)
            {
                if ((ReferenceEquals(s.Layout, Layout) ? s.Items[i] : s.Member(Layout.Members[i])) is { } from)
                {
                    Items[i].CopyFrom(from);
                }
            }

            LastTime = s.LastTime;
        }
    }

    public override void Clear()
    {
        foreach (SimValue v in Items)
        {
            v.Clear();
        }
    }

    public override SimValue Clone() => new SimStruct(Layout, [.. Items.Select(i => i.Clone())]) { LastTime = LastTime };

    public override bool SameShape(SimValue other) => other is SimStruct s && string.Equals(s.TypeName, TypeName, StringComparison.OrdinalIgnoreCase);

    internal override void Inherit(SimValue old)
    {
        if (old is SimStruct s)
        {
            for (int i = 0; i < Items.Count; i++)
            {
                if (s.Member(Layout.Members[i]) is { } from)
                {
                    Items[i].Inherit(from);
                }
            }

            LastTime = s.LastTime;
        }
    }

    internal override IEnumerable<SimAtom> Atoms => Items.SelectMany(i => i.Atoms);
}

public sealed class SimArray(int[] dimensions, SimValue[] items) : SimValue
{
    public IReadOnlyList<int> Dimensions { get; } = dimensions;

    public IReadOnlyList<SimValue> Items { get; } = items;

    public override string TypeName => $"{(Items.Count > 0 ? Items[0].TypeName : "?")}[{string.Join(',', Dimensions)}]";

    public override void CopyFrom(SimValue other)
    {
        if (other is SimArray a)
        {
            for (int i = 0; i < Math.Min(Items.Count, a.Items.Count); i++)
            {
                Items[i].CopyFrom(a.Items[i]);
            }
        }
    }

    public override void Clear()
    {
        foreach (SimValue v in Items)
        {
            v.Clear();
        }
    }

    public override SimValue Clone() => new SimArray([.. Dimensions], [.. Items.Select(i => i.Clone())]);

    public override bool SameShape(SimValue other) =>
        other is SimArray a && a.Items.Count == Items.Count && (Items.Count == 0 || Items[0].SameShape(a.Items[0]));

    internal override void Inherit(SimValue old)
    {
        if (old is SimArray a && a.Dimensions.Count == Dimensions.Count && (Dimensions.Count == 1 || a.Dimensions.SequenceEqual(Dimensions)))
        {
            for (int i = 0; i < Math.Min(Items.Count, a.Items.Count); i++)
            {
                Items[i].Inherit(a.Items[i]);
            }
        }
    }

    internal override IEnumerable<SimAtom> Atoms => Items.SelectMany(i => i.Atoms);
}

/// <summary>
/// Data whose type the export does not say: a module's tags in an export without their data, or a
/// type that is source-protected. Its parts come into being as logic uses them, so inputs can still
/// be driven by hand.
/// </summary>
public sealed class SimLoose : SimValue
{
    private readonly Dictionary<string, SimLoose> _parts = new(StringComparer.OrdinalIgnoreCase);

    public SimAtom Own { get; } = new(AtomType.Loose);

    public override string TypeName => Own.TypeName;

    public SimLoose Part(string step)
    {
        if (!_parts.TryGetValue(step, out SimLoose? part))
        {
            _parts[step] = part = new SimLoose();
        }

        return part;
    }

    public override void CopyFrom(SimValue other)
    {
        if (other is SimLoose from)
        {
            Own.CopyFrom(from.Own);
            foreach ((string step, SimLoose part) in from._parts)
            {
                Part(step).CopyFrom(part);
            }
        }
    }

    public override void Clear()
    {
        foreach (SimAtom a in Atoms)
        {
            a.Clear();
        }
    }

    public override SimValue Clone()
    {
        var copy = new SimLoose();
        copy.CopyFrom(this);
        return copy;
    }

    /// <summary>Never: what the other parts of it are is not known.</summary>
    public override bool SameShape(SimValue other) => false;

    internal override void Inherit(SimValue old)
    {
        if (old is SimLoose from)
        {
            Own.Inherit(from.Own);
            foreach ((string step, SimLoose part) in from._parts)
            {
                Part(step).Inherit(part);
            }
        }
    }

    internal override IEnumerable<SimAtom> Atoms => _parts.Values.SelectMany(p => p.Atoms).Prepend(Own);
}

/// <summary>
/// Where an operand points: a value, a bit of it (or -1), and the array it is an element of, for
/// the instructions that go on from there.
/// </summary>
public readonly record struct SimPlace(SimValue Node, int Bit = -1, SimArray? In = null, int At = 0)
{
    public SimAtom Atom => Node as SimAtom ?? (Node as SimLoose)?.Own
        ?? throw new SimCannotException($"a whole {Node.TypeName} is not a single value.");

    public SimNumber Read() => Bit >= 0 ? SimNumber.Of(Atom.GetBit(Bit)) : Atom.Read();

    public bool IsOn => Bit >= 0 ? Atom.GetBit(Bit) : !Atom.Read().IsZero;

    public void Write(SimNumber value)
    {
        if (Bit >= 0)
        {
            Atom.SetBit(Bit, !value.IsZero);
        }
        else
        {
            Atom.Write(value);
        }
    }

    public void Write(bool on) => Write(SimNumber.Of(on));
}
