using System.Globalization;

namespace LogicControl.Core.Simulation;

/// <summary>What a calculation is done in, lowest rank first: Logix converts every operand to the highest one present.</summary>
public enum NumberKind
{
    Int32,
    Int64,
    Single,
    Double,
}

/// <summary>A number on its way through an instruction, with the arithmetic it is in.</summary>
public readonly record struct SimNumber(NumberKind Kind, long Integer, double Real)
{
    public static SimNumber Zero { get; }

    public bool IsReal => Kind >= NumberKind.Single;

    public bool IsZero => IsReal ? Real == 0 : Integer == 0;

    public double AsDouble => IsReal ? Real : Integer;

    /// <summary>As an integer. A REAL rounds to the nearest, a half to the even one, as Logix converts it.</summary>
    public long AsInteger => !IsReal ? Integer
        : double.IsNaN(Real) ? 0
        : Real >= long.MaxValue ? long.MaxValue
        : Real <= long.MinValue ? long.MinValue
        : (long)Math.Round(Real, MidpointRounding.ToEven);

    public static SimNumber Of(long value) => new(value is >= int.MinValue and <= int.MaxValue ? NumberKind.Int32 : NumberKind.Int64, value, 0);

    public static SimNumber Of(bool value) => new(NumberKind.Int32, value ? 1 : 0, 0);

    public static SimNumber Of(double value, bool isDouble = false) =>
        isDouble ? new(NumberKind.Double, 0, value) : new(NumberKind.Single, 0, (float)value);

    /// <summary>The same value in another arithmetic: 32-bit integers wrap, a REAL keeps single precision.</summary>
    public SimNumber In(NumberKind kind) => kind switch
    {
        _ when kind == Kind => this,
        NumberKind.Int32 => new(kind, unchecked((int)AsInteger), 0),
        NumberKind.Int64 => new(kind, AsInteger, 0),
        NumberKind.Single => new(kind, 0, (float)AsDouble),
        _ => new(kind, 0, AsDouble),
    };

    public static int Compare(SimNumber a, SimNumber b)
    {
        NumberKind kind = Max(a.Kind, b.Kind);
        return kind >= NumberKind.Single ? a.In(kind).Real.CompareTo(b.In(kind).Real) : a.Integer.CompareTo(b.Integer);
    }

    /// <summary>The arithmetic two operands share. A 64-bit integer with a REAL needs a LREAL.</summary>
    public static NumberKind Max(NumberKind a, NumberKind b) =>
        a == b ? a
        : (a, b) is (NumberKind.Int64, NumberKind.Single) or (NumberKind.Single, NumberKind.Int64) ? NumberKind.Double
        : a > b ? a : b;

    public override string ToString() => IsReal ? TextOf(Real, Kind == NumberKind.Double) : Integer.ToString(CultureInfo.InvariantCulture);

    internal static string TextOf(double value, bool isDouble)
    {
        if (double.IsNaN(value))
        {
            return "1.#QNAN";
        }

        if (double.IsInfinity(value))
        {
            return value > 0 ? "1.$" : "-1.$";
        }

        string text = isDouble ? value.ToString("R", CultureInfo.InvariantCulture) : ((float)value).ToString("R", CultureInfo.InvariantCulture);
        return text.Contains('.', StringComparison.Ordinal) || text.Contains('E', StringComparison.Ordinal) ? text : text + ".0";
    }

    /// <summary>
    /// A literal as Logix writes one: <c>-12</c>, <c>1_000</c>, <c>16#00FF</c>, <c>2#1010_0001</c>,
    /// <c>8#17</c>, <c>1.5e3</c>. A based number too big for 32 signed bits is that bit pattern.
    /// </summary>
    public static bool TryParse(string? text, out SimNumber number)
    {
        number = default;
        string t = (text ?? string.Empty).Trim().Replace("_", string.Empty, StringComparison.Ordinal);
        if (t.Length == 0)
        {
            return false;
        }

        int hash = t.IndexOf('#', StringComparison.Ordinal);
        if (hash > 0 && t[0] is not ('-' or '+') && char.IsAsciiDigit(t[0]) && !t.Contains('.', StringComparison.Ordinal))
        {
            if (t[..hash] is not ("2" or "8" or "16"))
            {
                return false;
            }

            try
            {
                string digits = t[(hash + 1)..];
                int radix = int.Parse(t[..hash], CultureInfo.InvariantCulture);
                long value = unchecked((long)Convert.ToUInt64(digits, radix));
                number = value is > int.MaxValue and <= uint.MaxValue ? Of(unchecked((int)value)) : Of(value);
                return true;
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
            {
                return false;
            }
        }

        if (long.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long whole))
        {
            number = Of(whole);
            return true;
        }

        if (ulong.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out ulong big))
        {
            number = Of(unchecked((long)big));
            return true;
        }

        if (t is "1.$" or "-1.$")
        {
            number = Of(t[0] == '-' ? double.NegativeInfinity : double.PositiveInfinity);
            return true;
        }

        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double real) && t.Any(char.IsAsciiDigit))
        {
            number = Of(real);
            return true;
        }

        return false;
    }
}
