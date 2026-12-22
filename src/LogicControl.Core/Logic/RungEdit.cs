namespace LogicControl.Core.Logic;

/// <summary>
/// Small changes to a rung's neutral text that a click can ask for. Each returns the new text and
/// leaves everything else on the rung exactly as it was written.
/// </summary>
public static class RungEdit
{
    private static readonly string[][] Families = [["XIC", "XIO"], ["OTE", "OTL", "OTU"]];

    /// <summary>What <paramref name="mnemonic"/> can be swapped for with the same operand: XIC for XIO, OTE for OTL or OTU.</summary>
    public static IReadOnlyList<string> Alternatives(string mnemonic) =>
        [.. Families.FirstOrDefault(f => f.Contains(mnemonic, StringComparer.OrdinalIgnoreCase))
            ?.Where(m => !m.Equals(mnemonic, StringComparison.OrdinalIgnoreCase)) ?? []];

    /// <summary>Swaps one instruction's mnemonic. Null when <paramref name="instruction"/> is not at its place in the text.</summary>
    public static string? WithMnemonic(string text, Instruction instruction, string mnemonic)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(instruction);
        int at = instruction.Position;
        int end = at + instruction.Mnemonic.Length;
        return end <= text.Length && text[at..end].Equals(instruction.Mnemonic, StringComparison.OrdinalIgnoreCase)
            ? text[..at] + mnemonic + text[end..]
            : null;
    }

    /// <summary>The rung starts with AFI, so its conditions are never true.</summary>
    public static bool IsHeldFalse(string? text) =>
        LadderParser.Parse(text).Root.Items.FirstOrDefault() is LadderInstruction { Instruction.Mnemonic: var m }
        && m.Equals("AFI", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Puts AFI() first on the rung, or takes it off: the usual way to hold a rung false for a test.
    /// The rung is still scanned, so an OTE on it turns off and a TON resets.
    /// </summary>
    public static string ToggleHeldFalse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!IsHeldFalse(text))
        {
            return "AFI()" + text.TrimStart();
        }

        int close = text.IndexOf(')', StringComparison.Ordinal);
        return text[(close + 1)..].TrimStart();
    }
}
