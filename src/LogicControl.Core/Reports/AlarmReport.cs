using System.Globalization;
using LogicControl.Core.Analysis;

namespace LogicControl.Core.Reports;

/// <summary>
/// The alarm list as tables: one for the GUI's alarm table, one for diagnostic calls, one for the
/// alarm findings - what goes to the GUI developer, the commissioning engineer and the FAT sheet.
///
/// <para>Unassigned and reserved slots that nothing sets are left out: they are the template's
/// empty rows, not alarms. A placeholder that logic does set stays in - it is an alarm without a
/// text, which is exactly what someone reading the list needs to see.</para>
/// </summary>
public static class AlarmReport
{
    public static IEnumerable<AlarmEntry> Listed(IEnumerable<AlarmEntry> entries) =>
        entries.Where(e => !(e.IsPlaceholder && e.Behaviour == AlarmBehaviour.NotDriven));

    public static CsvTable TableAlarms(AlarmList alarms)
    {
        ArgumentNullException.ThrowIfNull(alarms);
        var t = new CsvTable("Program", "Alarm", "Bit", "Text", "Behaviour", "Comes on when", "Reset by", "Set at", "Same as");
        foreach (AlarmEntry e in Listed(alarms.Entries).Where(e => e.Source == AlarmSource.Table))
        {
            t.Add(e.Program, N(e.Number), e.Address, e.Text, e.BehaviourText, e.Conditions, Join(e.ResetBy), Sites(e), SameAs(alarms, e.Program));
        }

        return t;
    }

    public static CsvTable DiagnosticAlarms(AlarmList alarms)
    {
        ArgumentNullException.ThrowIfNull(alarms);
        var t = new CsvTable("Program", "Alarm", "Text", "Remedy", "Category", "Help", "Behaviour", "Comes on when", "Reset by", "Raised at", "Same as");
        foreach (AlarmEntry e in Listed(alarms.Entries).Where(e => e.Source == AlarmSource.Diagnostic))
        {
            t.Add(e.Program, N(e.Number), e.Text, e.Remedy, e.Category, e.Help, e.BehaviourText, e.Conditions, Join(e.ResetBy), Sites(e), SameAs(alarms, e.Program));
        }

        return t;
    }

    public static CsvTable Findings(AlarmList alarms)
    {
        ArgumentNullException.ThrowIfNull(alarms);
        var t = new CsvTable("Severity", "Rule", "Subject", "Message", "Where");
        foreach (Finding f in alarms.Findings.OrderBy(f => f.Severity).ThenBy(f => f.Rule, StringComparer.Ordinal))
        {
            t.Add(f.Severity.ToString(), f.Rule, f.Subject, f.Message, string.Join("; ", f.Sites.Select(s => s.Text)));
        }

        return t;
    }

    /// <summary>The alarm list workbook: a sheet per source that has alarms, then the findings.</summary>
    public static XlsxWorkbook Workbook(AlarmList alarms)
    {
        ArgumentNullException.ThrowIfNull(alarms);
        var book = new XlsxWorkbook();
        CsvTable table = TableAlarms(alarms);
        CsvTable diag = DiagnosticAlarms(alarms);

        if (table.Rows.Count > 0 || diag.Rows.Count == 0)
        {
            book.Add("GUI alarm table", table);
        }

        if (diag.Rows.Count > 0)
        {
            book.Add("Diagnostics", diag);
        }

        book.Add("Alarm findings", Findings(alarms));
        return book;
    }

    /// <summary>The other programs whose alarms are identical to this one's: "RC2, RC3, RC4".</summary>
    public static string SameAs(AlarmList alarms, string program)
    {
        ArgumentNullException.ThrowIfNull(alarms);
        IReadOnlyList<string>? group = alarms.IdenticalPrograms.FirstOrDefault(g => g.Contains(program, StringComparer.OrdinalIgnoreCase));
        return group is null ? string.Empty : string.Join(", ", group.Where(p => !p.Equals(program, StringComparison.OrdinalIgnoreCase)));
    }

    private static string Sites(AlarmEntry e) => string.Join("; ", e.Sites.Select(s => s.Text));

    private static string Join(IReadOnlyList<string> items) => string.Join(", ", items);

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
}
