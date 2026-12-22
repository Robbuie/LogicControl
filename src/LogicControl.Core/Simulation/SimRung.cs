using LogicControl.Core.Logic;

namespace LogicControl.Core.Simulation;

/// <summary>Whether power reaches a point on a rung. Unknown is past a condition test mode cannot work out.</summary>
public enum Power : byte
{
    Off,
    On,
    Unknown,
}

/// <summary>
/// A rung made ready to scan. Every point where power can differ is a numbered net, counted the way
/// <see cref="LadderLayout"/> counts them, so what a scan leaves in <see cref="Nets"/> is what the
/// drawing lights up.
/// </summary>
internal sealed class SimRung
{
    private readonly LadderSeries _root;
    private readonly Dictionary<Instruction, SimInstruction> _instructions = new(ReferenceEqualityComparer.Instance);

    public SimRung(string text, Func<Instruction, SimInstruction> compile)
    {
        Text = text;
        LadderRung parsed = LadderParser.Parse(text);
        _root = parsed.Root;
        Problem = parsed.IsValid ? null : $"The rung has a mistake in it, so it is not run: {parsed.Problems[0]}";
        foreach (Instruction i in parsed.Instructions)
        {
            _instructions[i] = compile(i);
        }

        Nets = new Power[LadderNets.CountIn(_root)];
    }

    public string Text { get; }

    /// <summary>The whole rung is left out, and why.</summary>
    public string? Problem { get; }

    public IEnumerable<SimInstruction> Instructions => _instructions.Values;

    public Power[] Nets { get; private set; }

    /// <summary>The pass that last scanned it.</summary>
    public long Pass { get; private set; }

    public void Scan(SimRun run, SimFrame frame, bool record)
    {
        if (Problem is not null)
        {
            return;
        }

        // Another instance of the Add-On is being looked at: scan without leaving a trace here.
        Power[] nets = record ? Nets : new Power[Nets.Length];
        nets[0] = run.InZone || run.Prescan ? Power.Off : Power.On;
        int next = 1;
        Series(_root, nets[0], run, frame, nets, ref next);
        if (record)
        {
            Pass = run.Pass;
        }
    }

    private Power Series(LadderSeries series, Power power, SimRun run, SimFrame frame, Power[] nets, ref int next)
    {
        foreach (LadderNode node in series.Items)
        {
            if (node is LadderBranch branch)
            {
                Power any = Power.Off;
                foreach (LadderSeries leg in branch.Legs)
                {
                    Power end = Series(leg, power, run, frame, nets, ref next);
                    any = end == Power.On || any == Power.On ? Power.On : end == Power.Unknown ? end : any;
                }

                power = any;
            }
            else if (node is LadderInstruction { Instruction: var i })
            {
                power = _instructions[i].Scan(run, frame, power);
            }

            nets[next++] = power;
        }

        return power;
    }
}

/// <summary>One instruction made ready to scan: what it does, or why it is not simulated.</summary>
internal sealed class SimInstruction(Instruction source, Func<SimRun, SimFrame, bool, Power>? run, string? problem, bool decidesPower)
{
    public Instruction Source { get; } = source;

    /// <summary>Why it is not simulated: found when it was made ready, or the last time it ran.</summary>
    public string? Problem { get; private set; } = problem;

    public Power Scan(SimRun state, SimFrame frame, Power power)
    {
        if (run is null)
        {
            // An output that is left out does nothing and the rung goes on past it. What a condition,
            // or an Add-On, would have let through is not known.
            return decidesPower && power != Power.Off ? Power.Unknown : power;
        }

        if (power == Power.Unknown)
        {
            // Neither what it would do on a true rung nor on a false one: it is left as it was.
            return power;
        }

        try
        {
            Power result = run(state, frame, power == Power.On);
            Problem = null;
            return result;
        }
        catch (SimCannotException ex)
        {
            Problem = $"{Source.Mnemonic}: {ex.Message}";
            return decidesPower && power == Power.On ? Power.Unknown : power;
        }
    }
}
