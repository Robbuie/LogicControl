using LogicControl.Core.Logic;

namespace LogicControl.Core.Simulation;

/// <summary>A rung after a scan, for drawing it: where power is, which contacts are closed, and the values in its boxes.</summary>
public sealed class SimRungState
{
    private readonly Simulator _simulator;
    private readonly SimRung _rung;
    private readonly SimFrame? _frame;

    internal SimRungState(Simulator simulator, SimRung rung, SimFrame? frame, bool scanned)
    {
        _simulator = simulator;
        _rung = rung;
        _frame = frame;
        Scanned = scanned;
    }

    /// <summary>False when the last pass did not reach it: its routine was not called, or a jump went over it.</summary>
    public bool Scanned { get; }

    /// <summary>The whole rung is left out, and why.</summary>
    public string? Problem => _rung.Problem;

    /// <summary>Power at one of the rung's nets (see <see cref="LadderNets"/>).</summary>
    public Power At(int net) => Scanned && net >= 0 && net < _rung.Nets.Length ? _rung.Nets[net] : Power.Off;

    /// <summary>Why an instruction on it is not simulated, or null.</summary>
    public string? ProblemOf(Instruction instruction)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        return _rung.Instructions.FirstOrDefault(i => i.Source.Position == instruction.Position)?.Problem;
    }

    /// <summary>For a contact, that it is closed; for a coil, that its bit is on. Null for anything else.</summary>
    public bool? IsOn(Instruction instruction)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        return instruction.Mnemonic.ToUpperInvariant() switch
        {
            "XIC" or "OTE" or "OTL" or "OTU" => Point(instruction, 0)?.Place.IsOn,
            "XIO" => !Point(instruction, 0)?.Place.IsOn,
            _ => null,
        };
    }

    /// <summary>The value of an operand now, or null when it has none to show - a literal, a structure, a name.</summary>
    public string? ValueOf(Instruction instruction, int operand) => Point(instruction, operand)?.Text;

    public bool IsForced(Instruction instruction, int operand) => Point(instruction, operand)?.IsForced == true;

    /// <summary>What an operand is on. A timer's or counter's '?' is its preset and accumulator, a FIFO's its length and position.</summary>
    public SimPoint? Point(Instruction instruction, int operand)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        return OperandAt(instruction, operand) is { } text && _frame is not null && _simulator.Find(_frame, text) is { } place ? new SimPoint(text, place) : null;
    }

    /// <summary>The tag an operand stands for: itself, or for the '?' of a preset <c>Timer.PRE</c>.</summary>
    public static string? OperandAt(Instruction instruction, int operand)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        if (operand < 0 || operand >= instruction.Operands.Count)
        {
            return null;
        }

        IReadOnlyList<string> o = instruction.Operands;
        string? member = (instruction.Mnemonic.ToUpperInvariant(), operand) switch
        {
            ("TON" or "TOF" or "RTO" or "CTU" or "CTD", 1) => $"{o[0]}.PRE",
            ("TON" or "TOF" or "RTO" or "CTU" or "CTD", 2) => $"{o[0]}.ACC",
            ("FFL" or "FFU" or "LFL" or "LFU", 3) => $"{o[2]}.LEN",
            ("FFL" or "FFU" or "LFL" or "LFU", 4) => $"{o[2]}.POS",
            ("BSL" or "BSR", 3) => $"{o[1]}.LEN",
            _ => null,
        };
        return member ?? o[operand];
    }
}

/// <summary>A value in the test that a person can look at, change or hold.</summary>
public sealed class SimPoint
{
    internal SimPoint(string operand, SimPlace place)
    {
        Operand = operand;
        Place = place;
    }

    public string Operand { get; }

    internal SimPlace Place { get; }

    /// <summary>It is one value, not a structure or an array.</summary>
    public bool IsValue => Place.Bit >= 0 || Place.Node is SimAtom or SimLoose;

    public bool IsBool => Place.Bit >= 0 || Place.Node is SimAtom { Type: AtomType.Bool };

    public bool IsOn => IsValue && Place.IsOn;

    public string TypeName => Place.Bit >= 0 ? "BOOL" : Place.Node.TypeName;

    public string? Text => IsValue ? Place.Read().ToString() : StringText();

    public bool IsForced => IsValue && Place.Atom.IsForced(Place.Bit);

    /// <summary>Turns a bit over, and says what it is now. A held bit is held at the new value.</summary>
    public bool Toggle()
    {
        bool on = !IsOn;
        Set(SimNumber.Of(on));
        return on;
    }

    /// <summary>Writes a typed value: a number as Logix writes one, or true/false. False when it is not one.</summary>
    public bool TrySet(string? text)
    {
        if (!IsValue || !TryRead(text, out SimNumber value))
        {
            return false;
        }

        Set(value);
        return true;
    }

    private void Set(SimNumber value)
    {
        if (IsForced)
        {
            Place.Atom.Force(Place.Bit, value);
        }
        else
        {
            Place.Write(value);
        }
    }

    /// <summary>Holds it at a value, or where it is now, whatever the logic writes.</summary>
    public bool Force(string? text = null)
    {
        SimNumber value = default;
        if (!IsValue || (text is not null && !TryRead(text, out value)))
        {
            return false;
        }

        Place.Atom.Force(Place.Bit, text is null ? Place.Read() : value);
        return true;
    }

    public void Release()
    {
        if (IsValue)
        {
            Place.Atom.Release(Place.Bit);
        }
    }

    private bool TryRead(string? text, out SimNumber value)
    {
        string t = (text ?? string.Empty).Trim();
        if (t.Equals("true", StringComparison.OrdinalIgnoreCase) || t.Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            value = SimNumber.Of(1);
            return true;
        }

        if (t.Equals("false", StringComparison.OrdinalIgnoreCase) || t.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            value = default;
            return true;
        }

        return SimNumber.TryParse(t, out value) && (!IsBool || (!value.IsReal && value.Integer is 0 or 1));
    }

    private string? StringText()
    {
        if (Place.Node is not SimStruct s || s.Member("LEN") is not SimAtom length || s.Member("DATA") is not SimArray data)
        {
            return null;
        }

        int n = (int)Math.Clamp(length.Read().Integer, 0, data.Items.Count);
        return $"'{string.Concat(data.Items.Take(n).Select(c => (char)(byte)((SimAtom)c).Raw))}'";
    }
}
