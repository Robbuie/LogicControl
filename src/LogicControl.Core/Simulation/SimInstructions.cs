using LogicControl.Core.Logic;
using LogicControl.Core.Model;

namespace LogicControl.Core.Simulation;

/// <summary>
/// Makes instructions ready to scan. What each does, on a true rung, a false one and the prescan,
/// follows Rockwell's instruction reference; what is not here is marked on the rung and left alone.
/// </summary>
internal sealed class SimInstructions(SimMemory memory, Simulator simulator)
{
    /// <summary>The operation an instruction with two sources and a destination does.</summary>
    private static readonly Dictionary<string, string> TwoSources = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ADD"] = "+", ["SUB"] = "-", ["MUL"] = "*", ["DIV"] = "/", ["MOD"] = "MOD", ["XPY"] = "**",
    };

    private static readonly HashSet<string> OneSource = new(StringComparer.OrdinalIgnoreCase)
    {
        "NEG", "ABS", "SQR", "SQRT", "SIN", "COS", "TAN", "ASN", "ACS", "ATN", "LN", "LOG", "DEG", "RAD", "TRN",
    };

    /// <param name="check">Data to try the operands on, so a name that means nothing is said before the first scan.</param>
    public SimInstruction Compile(Instruction source, RoutineInfo routine, SimFrame check)
    {
        string name = source.Mnemonic.ToUpperInvariant();
        bool aoi = !InstructionCatalog.IsKnown(name) && InstructionSignatures.Find(name) is null;
        bool decides = aoi || InstructionSignatures.Find(name)?.IsCondition == true;
        try
        {
            if (InstructionSignatures.Find(name) is { } shape && source.Operands.Count < shape.MinOperands)
            {
                throw new SimCannotException($"it takes {shape.MinOperands} operands and has {source.Operands.Count}.");
            }

            Func<SimRun, SimFrame, bool, Power> run = aoi ? AddOn(source, check) : BuiltIn(name, source.Operands, routine, check);
            return new SimInstruction(source, run, null, decides);
        }
        catch (Exception ex) when (ex is SimCannotException or SimFaultException)
        {
            return new SimInstruction(source, null, $"{source.Mnemonic}: {ex.Message}", decides);
        }
    }

    private Func<SimRun, SimFrame, bool, Power> BuiltIn(string name, IReadOnlyList<string> o, RoutineInfo routine, SimFrame check)
    {
        SimPath Place(int i) => Checked(o[i], check);
        SimExpression Value(int i)
        {
            var e = SimExpression.Parse(o[i]);
            e.Value(memory, check);
            return e;
        }

        switch (name)
        {
            case "XIC" or "XIO":
            {
                SimPath bit = Bit(o[0], check);
                bool wanted = name == "XIC";
                return Condition((_, f) => bit.Resolve(memory, f).IsOn == wanted);
            }

            case "AFI":
                return (_, _, _) => Power.Off;

            case "NOP" or "UID" or "UIE" or "LBL":
                return (_, _, on) => Through(on);

            case "OTE":
            {
                SimPath bit = Bit(o[0], check);
                return (_, f, on) =>
                {
                    bit.Resolve(memory, f).Write(on);
                    return Through(on);
                };
            }

            case "OTL" or "OTU":
            {
                SimPath bit = Bit(o[0], check);
                return WhenTrue(f => bit.Resolve(memory, f).Write(name == "OTL"));
            }

            case "ONS":
            {
                SimPath storage = Bit(o[0], check);
                return (run, f, on) =>
                {
                    SimPlace s = storage.Resolve(memory, f);
                    bool was = s.IsOn;
                    s.Write(on || run.Prescan);
                    return Through(on && !was);
                };
            }

            case "OSR" or "OSF":
            {
                SimPath storage = Bit(o[0], check);
                SimPath output = Bit(o[1], check);
                bool rising = name == "OSR";
                return (run, f, on) =>
                {
                    SimPlace s = storage.Resolve(memory, f);
                    bool was = s.IsOn;
                    s.Write(run.Prescan ? rising : on);
                    output.Resolve(memory, f).Write(!run.Prescan && (rising ? on && !was : !on && was));
                    return Through(on);
                };
            }

            case "TON" or "TOF" or "RTO":
                return Timer(name, Structure(o[0], "PRE", "TT", check));

            case "CTU" or "CTD":
                return Counter(name == "CTU", Structure(o[0], "PRE", "CU", check));

            case "RES":
            {
                SimPath target = Structure(o[0], null, null, check);
                if (target.Resolve(memory, check).Node is not SimStruct { TypeName: "TIMER" or "COUNTER" or "CONTROL" })
                {
                    throw new SimCannotException($"{o[0]} is not a timer, counter or control.");
                }

                return WhenTrue(f =>
                {
                    var s = (SimStruct)target.Resolve(memory, f).Node;
                    for (int i = 0; i < s.Items.Count; i++)
                    {
                        if (s.Layout.Members[i] is not ("PRE" or "LEN"))
                        {
                            s.Items[i].Clear();
                        }
                    }
                });
            }

            case "EQU" or "NEQ" or "GRT" or "GEQ" or "LES" or "LEQ":
            {
                SimExpression a = Value(0), b = Value(1);
                return Condition((_, f) =>
                {
                    int c = SimNumber.Compare(a.Value(memory, f), b.Value(memory, f));
                    return name switch { "EQU" => c == 0, "NEQ" => c != 0, "GRT" => c > 0, "GEQ" => c >= 0, "LES" => c < 0, _ => c <= 0 };
                });
            }

            case "LIM":
            {
                SimExpression low = Value(0), test = Value(1), high = Value(2);
                return Condition((_, f) =>
                {
                    SimNumber l = low.Value(memory, f), t = test.Value(memory, f), h = high.Value(memory, f);
                    bool above = SimNumber.Compare(t, l) >= 0, below = SimNumber.Compare(t, h) <= 0;
                    return SimNumber.Compare(l, h) <= 0 ? above && below : above || below;
                });
            }

            case "MEQ":
            {
                SimExpression source = Value(0), mask = Value(1), compare = Value(2);
                return Condition((_, f) => ((source.Raw(memory, f) ^ compare.Raw(memory, f)) & mask.Raw(memory, f)) == 0);
            }

            case "CMP":
            {
                SimExpression e = Value(0);
                return Condition((_, f) => !e.Value(memory, f).IsZero);
            }

            case "MOV":
            {
                SimExpression source = Value(0);
                SimPath dest = Number(o[1], check);
                return WhenTrue(f => dest.Resolve(memory, f).Write(source.Value(memory, f)));
            }

            case "MVM":
            {
                SimExpression source = Value(0), mask = Value(1);
                SimPath dest = Number(o[2], check);
                return WhenTrue(f =>
                {
                    long m = mask.Raw(memory, f);
                    dest.Resolve(memory, f).Write(SimNumber.Of(source.Raw(memory, f) & m | dest.Raw(memory, f) & ~m));
                });
            }

            case "BTD":
            {
                SimExpression source = Value(0), from = Value(1), to = Value(3), length = Value(4);
                SimPath dest = Number(o[2], check);
                return WhenTrue(f =>
                {
                    long n = length.Value(memory, f).AsInteger, s = from.Value(memory, f).AsInteger, d = to.Value(memory, f).AsInteger;
                    if (n is < 0 or > 32 || s is < 0 or > 31 || d is < 0 or > 31)
                    {
                        throw new SimCannotException("a bit or length outside 0 to 32.");
                    }

                    long m = ((1L << (int)n) - 1) << (int)d;
                    long moved = source.Raw(memory, f) >> (int)s << (int)d;
                    dest.Resolve(memory, f).Write(SimNumber.Of(moved & m | dest.Raw(memory, f) & ~m));
                });
            }

            case "CLR":
            {
                SimPath dest = Number(o[0], check);
                return WhenTrue(f => dest.Resolve(memory, f).Write(SimNumber.Zero));
            }

            case "AND" or "OR" or "XOR":
            {
                SimExpression a = Value(0), b = Value(1);
                SimPath dest = Number(o[2], check);
                return WhenTrue(f =>
                {
                    long x = a.Raw(memory, f), y = b.Raw(memory, f);
                    dest.Resolve(memory, f).Write(SimNumber.Of(name switch { "AND" => x & y, "OR" => x | y, _ => x ^ y }));
                });
            }

            case "NOT":
            {
                SimExpression a = Value(0);
                SimPath dest = Number(o[1], check);
                return WhenTrue(f => dest.Resolve(memory, f).Write(SimNumber.Of(~a.Raw(memory, f))));
            }

            case "CPT":
                Value(1);
                return Compute(SimExpression.Parse(o[1]), Number(o[0], check));

            case "TOD" or "FRD":
            {
                SimExpression a = Value(0);
                SimPath dest = Number(o[1], check);
                return WhenTrue(f => dest.Resolve(memory, f).Write(SimNumber.Of(Bcd(a.Value(memory, f).AsInteger, name == "TOD"))));
            }

            case "COP" or "CPS" or "FLL":
                return Copy(name == "FLL", o, Place(1), Value(2), check);

            case "FFL":
                return Load(o, Place(1), Structure(o[2], "POS", "EU", check), check);

            case "FFU":
                return Unload(Place(0), Place(1), Structure(o[2], "POS", "EU", check));

            case "BSL" or "BSR":
                return Shift(name == "BSL", Place(0), Structure(o[1], "POS", "UL", check), Bit(o[2], check));

            case "JSR":
                return Call(o, routine, check);

            case "SBR":
            {
                List<SimPath> into = [.. o.Select((_, i) => Place(i))];
                return (run, f, on) =>
                {
                    for (int i = 0; on && i < Math.Min(into.Count, run.Passed.Count); i++)
                    {
                        Assign(into[i].Resolve(memory, f), run.Passed[i]);
                    }

                    return Through(on);
                };
            }

            case "RET":
            {
                List<SimExpression> values = [.. o.Select((_, i) => Argument(o[i], check))];
                return (run, f, on) =>
                {
                    if (on)
                    {
                        run.Returned = [.. values.Select(v => Snapshot(v, f))];
                        run.EndRoutine = true;
                    }

                    return Through(on);
                };
            }

            case "TND":
                return (run, _, on) =>
                {
                    run.EndRoutine |= on;
                    return Through(on);
                };

            case "JMP":
                if (!simulator.LabelsIn(routine).ContainsKey(o[0]))
                {
                    throw new SimCannotException($"there is no label {o[0]} in this routine.");
                }

                return (run, _, on) =>
                {
                    run.JumpTo = on ? o[0] : run.JumpTo;
                    return Through(on);
                };

            case "MCR":
                return (run, _, on) =>
                {
                    // The first of a pair starts a zone when it is false; the second always ends it.
                    run.InZone = !run.Prescan && !run.InZone && !on;
                    return Through(on);
                };

            default:
                break;
        }

        if (TwoSources.TryGetValue(name, out string? operation))
        {
            Value(0);
            Value(1);
            return Compute(new SimOperation(operation, SimExpression.Parse(o[0]), SimExpression.Parse(o[1])), Number(o[2], check));
        }

        if (OneSource.Contains(name))
        {
            Value(0);
            return Compute(new SimOperation(name, SimExpression.Parse(o[0])), Number(o[1], check));
        }

        throw new SimCannotException("it is not simulated. Its results stay as they are; set them by hand.");
    }

    // ------------------------------------------------------------------ operands

    private SimPath Checked(string operand, SimFrame check)
    {
        SimPath path = SimPath.Of(operand) ?? throw new SimCannotException(operand is "?" or "" ? "an operand is missing." : $"{operand} is not a tag.");
        path.Resolve(memory, check);
        return path;
    }

    private SimPath Bit(string operand, SimFrame check)
    {
        SimPath path = Checked(operand, check);
        SimPlace at = path.Resolve(memory, check);
        return at.Bit >= 0 || at.Node is SimLoose or SimAtom { Type: AtomType.Bool } ? path : throw new SimCannotException($"{operand} is a {at.Node.TypeName}, not a bit.");
    }

    private SimPath Number(string operand, SimFrame check)
    {
        SimPath path = Checked(operand, check);
        _ = path.Resolve(memory, check).Atom;
        return path;
    }

    /// <summary>A timer, counter or control: a structure that has the two members that tell it from the others.</summary>
    private SimPath Structure(string operand, string? one, string? two, SimFrame check)
    {
        SimPath path = Checked(operand, check);
        if (path.Resolve(memory, check).Node is not SimStruct s || (one is not null && s.Member(one) is not SimAtom) || (two is not null && s.Member(two) is not SimAtom))
        {
            throw new SimCannotException($"{operand} is not the kind of structure it takes.");
        }

        return path;
    }

    private SimStruct At(SimPath path, SimFrame f) => (SimStruct)path.Resolve(memory, f).Node;

    // ------------------------------------------------------------------ power

    private static Power Through(bool on) => on ? Power.On : Power.Off;

    private static Func<SimRun, SimFrame, bool, Power> Condition(Func<SimRun, SimFrame, bool> test) =>
        (run, f, on) => Through(on && test(run, f));

    private static Func<SimRun, SimFrame, bool, Power> WhenTrue(Action<SimFrame> act) => (_, f, on) =>
    {
        if (on)
        {
            act(f);
        }

        return Through(on);
    };

    /// <summary>Works in the highest type of the sources and the destination, as Logix does.</summary>
    private Func<SimRun, SimFrame, bool, Power> Compute(SimExpression e, SimPath dest) => WhenTrue(f =>
    {
        SimPlace to = dest.Resolve(memory, f);
        to.Write(e.In(SimNumber.Max(e.KindIn(memory, f), to.Read().Kind), memory, f));
    });

    // ------------------------------------------------------------------ timers and counters

    private Func<SimRun, SimFrame, bool, Power> Timer(string name, SimPath path) => (run, f, on) =>
    {
        SimStruct t = At(path, f);
        SimAtom pre = t.Atom("PRE"), acc = t.Atom("ACC"), en = t.Atom("EN"), tt = t.Atom("TT"), dn = t.Atom("DN");
        void Set(SimAtom bit, bool value) => bit.Write(SimNumber.Of(value));
        bool On(SimAtom bit) => !bit.Read().IsZero;

        if (run.Prescan)
        {
            Set(en, false);
            Set(tt, false);
            if (name != "RTO")
            {
                Set(dn, false);
                acc.Write(name == "TOF" ? pre.Read() : SimNumber.Zero);
            }

            return Power.Off;
        }

        // A TOF times while its rung is false; the other two while it is true.
        bool timing = name == "TOF" ? !on : on;
        if (timing)
        {
            bool starting = name == "TOF" ? On(en) : !On(en);
            if (starting)
            {
                t.LastTime = run.Now;
            }

            Set(en, on);
            bool finished = name == "TOF" ? !On(dn) : On(dn);
            if (!finished)
            {
                long preset = pre.Read().Integer, sum = acc.Read().Integer;
                if (preset < 0 || sum < 0)
                {
                    throw new SimFaultException("a timer's preset or accumulator is negative (major fault, type 4 code 34).");
                }

                sum = Math.Min(int.MaxValue, sum + Math.Max(0, run.Now - t.LastTime));
                acc.Write(SimNumber.Of(sum));
                finished = sum >= preset;
                if (finished)
                {
                    Set(dn, name != "TOF");
                }
            }

            Set(tt, !finished);
            t.LastTime = run.Now;
        }
        else
        {
            Set(en, on);
            Set(tt, false);
            if (name != "RTO")
            {
                Set(dn, name == "TOF");
                acc.Write(SimNumber.Zero);
            }
        }

        return Through(on);
    };

    private Func<SimRun, SimFrame, bool, Power> Counter(bool up, SimPath path) => (run, f, on) =>
    {
        SimStruct c = At(path, f);
        SimAtom enabled = c.Atom(up ? "CU" : "CD"), acc = c.Atom("ACC");
        if (run.Prescan)
        {
            enabled.Write(SimNumber.Of(true));
            return Power.Off;
        }

        if (on && enabled.Read().IsZero)
        {
            long was = acc.Read().Integer;
            if (was == (up ? int.MaxValue : int.MinValue))
            {
                c.Atom(up ? "OV" : "UN").Write(SimNumber.Of(true));
            }

            acc.Write(SimNumber.Of(up ? was + 1 : was - 1));
        }

        enabled.Write(SimNumber.Of(on));
        c.Atom("DN").Write(SimNumber.Of(acc.Read().Integer >= c.Atom("PRE").Read().Integer));
        return Through(on);
    };

    // ------------------------------------------------------------------ files

    /// <summary>The values from a place on: the rest of its array, or itself.</summary>
    internal static IEnumerable<SimValue> From(SimPlace at) =>
        at.Bit >= 0 ? throw new SimCannotException("a bit cannot be copied as a file.")
        : at.Node is SimArray whole ? whole.Items
        : at.In is { } array ? array.Items.Skip(at.At)
        : [at.Node];

    private Func<SimRun, SimFrame, bool, Power> Copy(bool fill, IReadOnlyList<string> o, SimPath dest, SimExpression length, SimFrame check)
    {
        SimExpression source = Argument(o[0], check);
        CheckTypes(check);
        return WhenTrue(CopyNow);

        void CheckTypes(SimFrame f)
        {
            SimValue to = From(dest.Resolve(memory, f)).First();
            if (fill && source is SimLiteral { Number.IsZero: true })
            {
                return;
            }

            SimValue? from = source is SimPath path ? From(path.Resolve(memory, f)).First() : null;
            bool same = from?.SameShape(to) == true || (fill && from is null && to is SimAtom { IsReal: false });
            if (!same && (fill || from is null || BytesIn(from) == 0 || BytesIn(to) == 0))
            {
                throw new SimCannotException($"from {from?.TypeName ?? o[0]} to {to.TypeName} depends on how Logix lays the two out in memory.");
            }
        }

        void CopyNow(SimFrame f)
        {
            CheckTypes(f);
            SimPlace start = dest.Resolve(memory, f);
            long count = length.Value(memory, f).AsInteger;
            List<SimValue> to = [.. From(start).Take((int)Math.Clamp(count, 0, int.MaxValue))];
            if (count > to.Count && !dest.IsBaseTag)
            {
                throw new SimCannotException($"{count} elements run past the end of {o[1]} into the members after it.");
            }

            if (fill)
            {
                SimValue? value = source is SimPath p ? From(p.Resolve(memory, f)).First().Clone() : null;
                foreach (SimValue v in to)
                {
                    if (value is not null)
                    {
                        v.CopyFrom(value);
                    }
                    else if (v is SimAtom atom)
                    {
                        atom.Write(source.Value(memory, f));
                    }
                    else
                    {
                        v.Clear();
                    }
                }

                return;
            }

            IEnumerable<SimValue> from = From(((SimPath)source).Resolve(memory, f));
            if (from.First().SameShape(to.FirstOrDefault() ?? from.First()))
            {
                // Copied aside first: the two can be the same array, a place apart.
                List<SimValue> values = [.. from.Take(to.Count).Select(v => v.Clone())];
                for (int i = 0; i < values.Count; i++)
                {
                    to[i].CopyFrom(values[i]);
                }

                return;
            }

            byte[] bytes = [.. from.Take(to.Count * 8).SelectMany(v => Bytes((SimAtom)v))];
            int size = BytesIn(to[0]);
            for (int i = 0; i < to.Count && (i + 1) * size <= bytes.Length; i++)
            {
                FromBytes((SimAtom)to[i], bytes.AsSpan(i * size, size));
            }
        }
    }

    /// <summary>The bytes a number takes in a copy; 0 for what does not lie there by itself.</summary>
    internal static int BytesIn(SimValue v) => v is SimAtom { Type: not (AtomType.Bool or AtomType.Loose) } a
        ? a.Type switch { AtomType.Real => 4, AtomType.Lreal => 8, _ => a.Width / 8 } : 0;

    private static byte[] Bytes(SimAtom a) => a.Type switch
    {
        AtomType.Real => BitConverter.GetBytes((float)a.Read().Real),
        AtomType.Lreal => BitConverter.GetBytes(a.Read().Real),
        _ => BitConverter.GetBytes(a.Read().Integer)[..BytesIn(a)],
    };

    private static void FromBytes(SimAtom a, ReadOnlySpan<byte> bytes)
    {
        Span<byte> all = stackalloc byte[8];
        all.Clear();
        bytes.CopyTo(all);
        a.Write(a.Type switch
        {
            AtomType.Real => SimNumber.Of(BitConverter.ToSingle(all)),
            AtomType.Lreal => SimNumber.Of(BitConverter.ToDouble(all), isDouble: true),
            _ => SimNumber.Of(BitConverter.ToInt64(all)),
        });
    }

    /// <summary>.EM and .DN from the length and position. A FIFO with no length is both.</summary>
    private static void Fullness(SimStruct control)
    {
        long length = control.Atom("LEN").Read().Integer, position = control.Atom("POS").Read().Integer;
        bool none = length <= 0 || position < 0;
        control.Atom("EM").Write(SimNumber.Of(none || position == 0));
        control.Atom("DN").Write(SimNumber.Of(none || position >= length));
    }

    private Func<SimRun, SimFrame, bool, Power> Load(IReadOnlyList<string> o, SimPath fifo, SimPath control, SimFrame check)
    {
        SimExpression source = Argument(o[0], check);
        SimValue into = From(fifo.Resolve(memory, check)).First();
        if (into is not SimAtom && !(source is SimPath s && s.Resolve(memory, check).Node.SameShape(into)))
        {
            throw new SimCannotException($"{o[0]} is not the FIFO's type, {into.TypeName}.");
        }

        return (run, f, on) =>
        {
            SimStruct c = At(control, f);
            SimAtom enabled = c.Atom("EN"), position = c.Atom("POS");
            bool rising = on && enabled.Read().IsZero;
            enabled.Write(SimNumber.Of(on || run.Prescan));
            Fullness(c);
            if (rising && c.Atom("DN").Read().IsZero)
            {
                SimValue at = From(fifo.Resolve(memory, f)).ElementAtOrDefault((int)position.Read().Integer) ?? throw PastEnd();
                Assign(new SimPlace(at), Snapshot(source, f));
                position.Write(SimNumber.Of(position.Read().Integer + 1));
                Fullness(c);
            }

            return Through(on);
        };
    }

    private Func<SimRun, SimFrame, bool, Power> Unload(SimPath fifo, SimPath dest, SimPath control) => (run, f, on) =>
    {
        SimStruct c = At(control, f);
        SimAtom enabled = c.Atom("EU"), position = c.Atom("POS");
        bool rising = on && enabled.Read().IsZero;
        enabled.Write(SimNumber.Of(on || run.Prescan));
        Fullness(c);
        if (rising)
        {
            SimPlace to = dest.Resolve(memory, f);
            if (!c.Atom("EM").Read().IsZero)
            {
                to.Node.Clear();
            }
            else
            {
                List<SimValue> all = [.. From(fifo.Resolve(memory, f))];
                int length = (int)c.Atom("LEN").Read().Integer;
                if (length > all.Count)
                {
                    throw PastEnd();
                }

                Assign(to, all[0] is SimAtom first ? first.Read() : all[0]);
                for (int i = 1; i < length; i++)
                {
                    all[i - 1].CopyFrom(all[i]);
                }

                all[length - 1].Clear();
                position.Write(SimNumber.Of(position.Read().Integer - 1));
                Fullness(c);
            }
        }

        return Through(on);
    };

    private Func<SimRun, SimFrame, bool, Power> Shift(bool left, SimPath array, SimPath control, SimPath source) => (run, f, on) =>
    {
        SimStruct c = At(control, f);
        SimAtom enabled = c.Atom("EN");
        bool rising = on && enabled.Read().IsZero;
        if (!on)
        {
            foreach (string bit in new[] { "EN", "DN", "ER", "POS" })
            {
                c.Atom(bit).Clear();
            }
        }
        else if (rising)
        {
            enabled.Write(SimNumber.Of(true));
            long length = c.Atom("LEN").Read().Integer;
            if (length < 0)
            {
                c.Atom("ER").Write(SimNumber.Of(true));
                return Through(on);
            }

            List<SimValue> words = [.. From(array.Resolve(memory, f))];
            if (words[0] is not SimAtom { Type: AtomType.Dint })
            {
                throw new SimCannotException("it shifts an array of DINT.");
            }

            if (length > words.Count * 32L)
            {
                throw PastEnd();
            }

            bool carry = source.Resolve(memory, f).IsOn;
            for (int i = 0; i < length; i++)
            {
                int at = left ? i : (int)length - 1 - i;
                var word = (SimAtom)words[at / 32];
                bool was = word.GetBit(at % 32);
                word.SetBit(at % 32, carry);
                carry = was;
            }

            c.Atom("UL").Write(SimNumber.Of(carry));
            c.Atom("POS").Write(SimNumber.Of(length));
            c.Atom("DN").Write(SimNumber.Of(true));
        }

        return Through(on);
    };

    private static SimFaultException PastEnd() => new("the length or position is past the end of the array (major fault, type 4 code 20).");

    private static long Bcd(long value, bool to)
    {
        long result = 0, scale = 1;
        for (long left = value; left > 0; left /= to ? 10 : 16)
        {
            result += left % (to ? 10 : 16) * scale;
            scale *= to ? 16 : 10;
        }

        return result;
    }

    // ------------------------------------------------------------------ calls

    /// <summary>Something passed by value: a number, or a whole structure or array.</summary>
    private SimExpression Argument(string operand, SimFrame check)
    {
        var e = SimExpression.Parse(operand);
        if (e is SimPath path)
        {
            path.Resolve(memory, check);
        }
        else
        {
            e.Value(memory, check);
        }

        return e;
    }

    private object Snapshot(SimExpression e, SimFrame f) =>
        e is SimPath path && path.Resolve(memory, f) is { Bit: < 0, Node: SimStruct or SimArray } at ? at.Node.Clone() : e.Value(memory, f);

    private static void Assign(SimPlace to, object value)
    {
        if (value is SimNumber number)
        {
            to.Write(number);
        }
        else if (value is SimValue v && to.Bit < 0 && v.SameShape(to.Node))
        {
            to.Node.CopyFrom(v);
        }
        else
        {
            throw new SimCannotException($"a {(value as SimValue)?.TypeName} was passed where a {to.Node.TypeName} is taken.");
        }
    }

    private Func<SimRun, SimFrame, bool, Power> Call(IReadOnlyList<string> o, RoutineInfo from, SimFrame check)
    {
        RoutineInfo target = simulator.RoutineIn(from, o[0]) ?? throw new SimCannotException($"there is no routine {o[0]} here.");
        simulator.MustBeLadder(target);
        int inputs = o.Count > 1 && SimNumber.TryParse(o[1], out SimNumber n) ? (int)n.Integer : 0;
        if (o.Count < 2 + inputs && inputs > 0)
        {
            throw new SimCannotException("it has fewer input parameters than it says.");
        }

        List<SimExpression> give = [.. o.Skip(2).Take(inputs).Select(a => Argument(a, check))];
        List<SimPath> take = [.. o.Skip(2 + inputs).Select(a => Checked(a, check))];
        return (run, f, on) =>
        {
            if (run.Prescan)
            {
                run.Call(target, f);
                return Power.Off;
            }

            if (on)
            {
                run.Passed = [.. give.Select(g => Snapshot(g, f))];
                run.Returned = [];
                run.Call(target, f);
                for (int i = 0; i < Math.Min(take.Count, run.Returned.Count); i++)
                {
                    Assign(take[i].Resolve(memory, f), run.Returned[i]);
                }

                run.Returned = [];
            }

            return Through(on);
        };
    }

    private Func<SimRun, SimFrame, bool, Power> AddOn(Instruction source, SimFrame check)
    {
        AoiInfo aoi = simulator.AddOn(source.Mnemonic) ?? throw new SimCannotException("it is not simulated. Its results stay as they are; set them by hand.");
        if (aoi.IsProtected)
        {
            throw new SimCannotException("its logic is source-protected.");
        }

        RoutineInfo logic = Analysis.LogicReferences.LogicOf(aoi) ?? throw new SimCannotException("it has no logic in this export.");
        simulator.MustBeLadder(logic);
        IReadOnlyList<string> o = source.Operands;
        if (o.Count != aoi.CallParameters.Count + 1)
        {
            throw new SimCannotException($"it takes {aoi.CallParameters.Count + 1} operands and has {o.Count}.");
        }

        SimPath instance = Checked(o[0], check);
        if (instance.Resolve(memory, check).Node is not SimStruct s || !string.Equals(s.TypeName, aoi.Name, StringComparison.OrdinalIgnoreCase))
        {
            throw new SimCannotException($"{o[0]} is not a {aoi.Name}.");
        }

        var ins = new List<(string Name, SimExpression From)>();
        var outs = new List<(string Name, SimPath To)>();
        var references = new List<(string Name, SimPath To)>();
        for (int i = 0; i < aoi.CallParameters.Count; i++)
        {
            TagInfo p = aoi.CallParameters[i];
            if (SimMemory.IsInOut(p))
            {
                references.Add((p.Name, Checked(o[i + 1], check)));
            }
            else if (string.Equals(p.Usage, "Output", StringComparison.OrdinalIgnoreCase))
            {
                outs.Add((p.Name, Checked(o[i + 1], check)));
            }
            else
            {
                ins.Add((p.Name, Argument(o[i + 1], check)));
            }
        }

        RoutineInfo? whenFalse = Named("EnableInFalse", aoi.ExecuteEnableInFalse);
        RoutineInfo? prescan = Named("Prescan", aoi.ExecutePrescan);
        return (run, f, on) =>
        {
            var data = (SimStruct)instance.Resolve(memory, f).Node;
            SimFrame inside = simulator.FrameOf(aoi, data, f.Instance is null ? o[0] : $"{f.Name} > {o[0]}");
            foreach ((string name, SimExpression from) in ins)
            {
                Assign(Inside(name), Snapshot(from, f));
            }

            inside.LastPass = run.Pass;
            Enable("EnableIn", on);
            Enable("EnableOut", on);
            if (!on && !run.Prescan && whenFalse is null)
            {
                return Power.Off;
            }

            foreach ((string name, SimPath to) in references)
            {
                inside.InOut[name] = to.Resolve(memory, f);
            }

            if (run.Prescan)
            {
                run.Call(logic, inside);
                if (prescan is not null)
                {
                    run.Prescan = false;
                    run.Call(prescan, inside);
                    run.Prescan = true;
                }
            }
            else
            {
                run.Call(on ? logic : whenFalse!, inside);
            }

            foreach ((string name, SimPath to) in outs)
            {
                to.Resolve(memory, f).Write(Inside(name).Read());
            }

            return Through(on && (data.Member("EnableOut") is not SimAtom enabled || !enabled.Read().IsZero));

            SimPlace Inside(string name) => memory.MemberOf(data, name, inside) ?? throw new SimCannotException($"it has no parameter {name}.");

            void Enable(string name, bool value) => (data.Member(name) as SimAtom)?.Write(SimNumber.Of(value));
        };

        RoutineInfo? Named(string name, bool used)
        {
            RoutineInfo? found = used ? aoi.Routines.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)) : null;
            if (found is not null)
            {
                simulator.MustBeLadder(found);
            }

            return found;
        }
    }
}
