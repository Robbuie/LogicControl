using System.Text;

namespace LogicControl.Core.Logic;

/// <summary>
/// What has to be true on a rung for power to reach one instruction on it - the "why is this on"
/// of a coil, an alarm bit or a subroutine call, worked out from the branch tree.
///
/// <para>Only instructions that decide power flow are conditions: examine bits, compares, a
/// one-shot, AFI. Everything else on the way (a coil, a timer, a MOV) passes power through and is
/// left out, so the answer reads as logic rather than as a copy of the rung. An instruction this
/// table does not know is left out too - under-report rather than invent.</para>
/// </summary>
public static class RungConditions
{
    private static readonly HashSet<string> Deciding = new(StringComparer.OrdinalIgnoreCase)
    {
        "XIC", "XIO", "EQU", "NEQ", "GRT", "GEQ", "LES", "LEQ", "LIM", "MEQ", "CMP", "ONS", "AFI",
    };

    /// <summary>True for an instruction that decides whether power passes it.</summary>
    public static bool IsCondition(string mnemonic) => Deciding.Contains(mnemonic);

    /// <summary>
    /// The conditions in front of <paramref name="target"/> on <paramref name="rung"/>, or null when
    /// the instruction is not on the rung. An instruction nothing guards gets <see cref="Condition.Always"/>.
    /// </summary>
    public static Condition? For(LadderRung rung, Instruction target)
    {
        ArgumentNullException.ThrowIfNull(rung);
        ArgumentNullException.ThrowIfNull(target);
        (bool found, Condition condition) = Walk(rung.Root, target);
        return found ? condition : null;
    }

    /// <summary>The same call on the same rung: positions are unique within a rung's text.</summary>
    private static bool Same(Instruction a, Instruction b) =>
        a.Position == b.Position && string.Equals(a.Mnemonic, b.Mnemonic, StringComparison.OrdinalIgnoreCase);

    private static (bool Found, Condition Condition) Walk(LadderSeries series, Instruction target)
    {
        var terms = new List<Condition>();

        foreach (LadderNode node in series.Items)
        {
            switch (node)
            {
                case LadderInstruction { Instruction: var i } when Same(i, target):
                    return (true, Condition.AllOf(terms));

                case LadderInstruction { Instruction: var i } when IsCondition(i.Mnemonic):
                    terms.Add(new ConditionLeaf(i));
                    break;

                case LadderBranch branch:
                    var legs = new List<Condition>();
                    foreach (LadderSeries leg in branch.Legs)
                    {
                        (bool found, Condition c) = Walk(leg, target);
                        if (found)
                        {
                            terms.Add(c);
                            return (true, Condition.AllOf(terms));
                        }

                        legs.Add(c);
                    }

                    terms.Add(Condition.AnyOf(legs));
                    break;

                default:
                    break;
            }
        }

        return (false, Condition.AllOf(terms));
    }
}

/// <summary>A rung condition: an instruction, all of several, any of several, or always true.</summary>
public abstract record Condition
{
    public static Condition Always { get; } = new ConditionAll([]);

    public bool IsAlways => this is ConditionAll { Terms.Count: 0 };

    /// <summary>Every instruction in the condition, left to right.</summary>
    public abstract IEnumerable<Instruction> Instructions { get; }

    /// <summary>Terms that must all be true; nested "all" are flattened and "always" dropped.</summary>
    public static Condition AllOf(IEnumerable<Condition> terms)
    {
        var flat = new List<Condition>();
        foreach (Condition t in terms)
        {
            if (t is ConditionAll all)
            {
                flat.AddRange(all.Terms);
            }
            else
            {
                flat.Add(t);
            }
        }

        return flat.Count == 1 ? flat[0] : new ConditionAll(flat);
    }

    /// <summary>Terms of which one is enough. A plain wire among them (always true) makes the whole always true.</summary>
    public static Condition AnyOf(IEnumerable<Condition> terms)
    {
        var flat = new List<Condition>();
        foreach (Condition t in terms)
        {
            if (t.IsAlways)
            {
                return Always;
            }

            if (t is ConditionAny any)
            {
                flat.AddRange(any.Terms);
            }
            else
            {
                flat.Add(t);
            }
        }

        return flat.Count == 1 ? flat[0] : new ConditionAny(flat);
    }

    /// <summary>The terms a reader must see together: the top-level AND, or this one condition.</summary>
    public IReadOnlyList<Condition> RequiredTerms => this is ConditionAll all ? all.Terms : [this];

    /// <summary>Readable logic: <c>Cell.Sts.AirOk AND NOT Req.FaultReset</c>.</summary>
    public override string ToString() => Describe(this, parent: null);

    private static string Describe(Condition c, Condition? parent)
    {
        switch (c)
        {
            case ConditionLeaf leaf:
                return Leaf(leaf.Instruction);

            case ConditionAll { Terms.Count: 0 }:
                return "always";

            case ConditionAll all:
                string and = string.Join(" AND ", all.Terms.Select(t => Describe(t, all)));
                return parent is ConditionAny ? $"({and})" : and;

            case ConditionAny any:
                string or = string.Join(" OR ", any.Terms.Select(t => Describe(t, any)));
                return parent is null ? or : $"({or})";

            default:
                return c.GetType().Name;
        }
    }

    private static string Leaf(Instruction i)
    {
        IReadOnlyList<string> o = i.Operands;
        string Op(int n) => n < o.Count ? o[n] : "?";

        return i.Mnemonic.ToUpperInvariant() switch
        {
            "XIC" => Op(0),
            "XIO" => $"NOT {Op(0)}",
            "EQU" => $"{Op(0)} = {Op(1)}",
            "NEQ" => $"{Op(0)} <> {Op(1)}",
            "GRT" => $"{Op(0)} > {Op(1)}",
            "GEQ" => $"{Op(0)} >= {Op(1)}",
            "LES" => $"{Op(0)} < {Op(1)}",
            "LEQ" => $"{Op(0)} <= {Op(1)}",
            "LIM" => $"{Op(0)} <= {Op(1)} <= {Op(2)}",
            "MEQ" => $"{Op(0)} AND {Op(1)} = {Op(2)}",
            "CMP" => Op(0),
            "ONS" => "(one scan)",
            "AFI" => "ALWAYS FALSE",
            _ => Full(i),
        };
    }

    private static string Full(Instruction i)
    {
        var sb = new StringBuilder(i.Mnemonic).Append('(');
        sb.AppendJoin(',', i.Operands);
        return sb.Append(')').ToString();
    }
}

public sealed record ConditionLeaf(Instruction Instruction) : Condition
{
    public override IEnumerable<Instruction> Instructions => [Instruction];

    public override string ToString() => base.ToString();
}

public sealed record ConditionAll(IReadOnlyList<Condition> Terms) : Condition
{
    public override IEnumerable<Instruction> Instructions => Terms.SelectMany(t => t.Instructions);

    public override string ToString() => base.ToString();
}

public sealed record ConditionAny(IReadOnlyList<Condition> Terms) : Condition
{
    public override IEnumerable<Instruction> Instructions => Terms.SelectMany(t => t.Instructions);

    public override string ToString() => base.ToString();
}
