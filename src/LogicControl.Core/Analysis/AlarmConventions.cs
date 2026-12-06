namespace LogicControl.Core.Analysis;

/// <summary>
/// How a project raises its alarms. Projects that never use ALMD/ALMA still have alarms - they are
/// bits and subroutine calls laid out by a house standard - and this says where to look.
///
/// <para>The defaults are the two standards found in Encore's paint cells, side by side in one
/// controller:</para>
/// <list type="bullet">
/// <item><b>An alarm table</b> (<see cref="Table"/>): a program-scoped DINT array, <c>AlarmActive</c>,
/// that a GUI reads. Only the low 16 bits of each word are alarms, so alarm number = word x 16 + bit,
/// and each bit's text is its tag description ("Alarm 33 Fanuc Holding Conveyor").</item>
/// <item><b>Diagnostic calls</b> (<see cref="Diagnostic"/>): <c>JSR(zZ999_Diagnostics,3,kDiag.Alarm.&lt;Category&gt;,kAlarm[N],kHelp.&lt;x&gt;)</c>,
/// with the text in the rung comment as <c>&lt;Alarm[N]: text /*R*/ remedy&gt;</c>.</item>
/// </list>
/// Either can be switched off by setting it to null.
/// </summary>
public sealed record AlarmConventions
{
    public AlarmTableConvention? Table { get; init; } = new();

    public DiagnosticCallConvention? Diagnostic { get; init; } = new();

    /// <summary>
    /// Text that marks a slot as not an alarm yet. Placeholder slots are listed but never reported
    /// as missing their logic.
    /// </summary>
    public IReadOnlyList<string> PlaceholderWords { get; init; } = ["Unassigned", "Reserved", "Spare", "Not Used"];

    /// <summary>
    /// Bits that are never on by design. An alarm whose rung needs one of these is switched off
    /// in the logic, not missing - listed as disabled.
    /// </summary>
    public IReadOnlyList<string> AlwaysOffTags { get; init; } = ["AlwaysOff"];

    public static AlarmConventions Default { get; } = new();
}

/// <summary>An array of alarm words whose bits are the alarms and whose bit descriptions are the texts.</summary>
public sealed record AlarmTableConvention
{
    /// <summary>The array's name, at program or controller scope.</summary>
    public string TagName { get; init; } = "AlarmActive";

    /// <summary>Alarm bits per word: 16 when a DINT carries an INT's worth of alarms, as the GUI expects.</summary>
    public int BitsPerWord { get; init; } = 16;
}

/// <summary>A subroutine called once per alarm, with the alarm's number and text on the calling rung.</summary>
public sealed record DiagnosticCallConvention
{
    /// <summary>The routine the JSR calls.</summary>
    public string RoutineName { get; init; } = "zZ999_Diagnostics";

    /// <summary>The constant array that holds alarm numbers: kAlarm[51] is alarm 51.</summary>
    public string NumberArray { get; init; } = "kAlarm";

    /// <summary>Which JSR operand is the alarm's category (0 is the routine name).</summary>
    public int CategoryOperand { get; init; } = 2;

    /// <summary>Which JSR operand is the alarm number.</summary>
    public int NumberOperand { get; init; } = 3;

    /// <summary>Which JSR operand is the help reference.</summary>
    public int HelpOperand { get; init; } = 4;

    /// <summary>Separates the alarm text from the remedy inside the comment's &lt;Alarm[N]: ...&gt;.</summary>
    public string RemedySeparator { get; init; } = "/*R*/";
}
