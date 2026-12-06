using System.IO.Compression;
using System.Xml.Linq;
using LogicControl.Core.Analysis;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;
using LogicControl.Core.Reports;
using Xunit;

namespace LogicControl.Tests;

/// <summary>
/// The alarm list against AlarmCell.L5X: an alarm table the GUI reads and diagnostic calls, the
/// two conventions in Encore's paint cells. Each planted fault is marked FINDING in the fixture.
/// </summary>
public class AlarmTests
{
    private static ProjectAnalysis A => Fixture.AlarmCellAnalysed;

    private static AlarmEntry Table(string program, int number) =>
        A.Alarms.Entries.Single(e => e.Source == AlarmSource.Table && e.Program == program && e.Number == number);

    [Fact]
    public void ReadsBitDescriptionsFromTheTagsComments()
    {
        TagInfo table = A.Project.Programs.Single(p => p.Name == "Cell").Tags.Single(t => t.Name == "AlarmActive");
        Assert.Equal("Alarm 1\nAir Pressure\nLow", table.Comments["[0].1"].Replace("\r", string.Empty, StringComparison.Ordinal));
        Assert.True(table.Comments.ContainsKey("[0].1".ToUpperInvariant()));

        // Tags still compare by value with their comments on - the comparison code relies on it.
        Assert.Equal(table, table with { Comments = new OperandComments(table.Comments) });
    }

    [Fact]
    public void NumbersTableAlarmsSixteenToAWord()
    {
        AlarmEntry first = Table("Cell", 16);
        Assert.Equal("AlarmActive[1].0", first.Address);
        Assert.Equal("Word One First Bit", first.Text);

        // Word 2 has a description but no bit descriptions: a data word, not alarms.
        Assert.DoesNotContain(A.Alarms.Entries, e => e.Address.StartsWith("AlarmActive[2]", StringComparison.Ordinal));
    }

    [Fact]
    public void WorksOutHowEachAlarmBehaves()
    {
        AlarmEntry air = Table("Cell", 1);
        Assert.Equal(AlarmBehaviour.Momentary, air.Behaviour);
        Assert.Equal("NOT AirOk", air.Conditions);
        Assert.Equal("Cell/M015_Alarm Rung 0", Assert.Single(air.Sites).Text);

        AlarmEntry gate = Table("Cell", 5);
        Assert.Equal(AlarmBehaviour.HeldUntilReset, gate.Behaviour);
        Assert.Equal("FaultReset", Assert.Single(gate.ResetBy));
        Assert.Equal("GateOpen OR (AlarmActive[0].5 AND NOT FaultReset)", gate.Conditions);

        AlarmEntry latched = Table("Cell", 8);
        Assert.Equal(AlarmBehaviour.Latched, latched.Behaviour);
        Assert.Equal("OTU at Cell/M015_Alarm Rung 6", Assert.Single(latched.ResetBy));

        Assert.Equal(AlarmBehaviour.Disabled, Table("Cell", 6).Behaviour);
        Assert.Equal(AlarmBehaviour.NotDriven, Table("Cell", 2).Behaviour);
        Assert.True(Table("Cell", 3).IsPlaceholder);
    }

    [Fact]
    public void ReadsDiagnosticCallsAndTheirComments()
    {
        List<AlarmEntry> diag = A.Alarms.Entries.Where(e => e.Source == AlarmSource.Diagnostic).ToList();

        // The initialising JSR(zZ999_Diagnostics,3,0,0,0) is not an alarm.
        Assert.Equal(new[] { 51, 52, 52, 53, 54 }, diag.Select(e => e.Number));

        AlarmEntry comm = diag[0];
        Assert.Equal("kAlarm[51]", comm.Address);
        Assert.Equal("Robot Ethernet Comm Faulted", comm.Text);
        Assert.Equal("IP Address 192.168.20.10", comm.Remedy);
        Assert.Equal("SafetyComm", comm.Category);
        Assert.Equal("ENetCommFlt", comm.Help);
        Assert.Equal(AlarmBehaviour.HeldUntilReset, comm.Behaviour);
        Assert.Equal("FaultReset", Assert.Single(comm.ResetBy));

        Assert.Null(diag[1].Help); // kHelp.None
        Assert.Null(diag[3].Text);
        Assert.Equal(AlarmBehaviour.Disabled, diag[4].Behaviour);
    }

    [Fact]
    public void GroupsProgramsWhoseAlarmsAreIdentical()
    {
        IReadOnlyList<string> group = Assert.Single(A.Alarms.IdenticalPrograms);
        Assert.Equal(new[] { "RobotA", "RobotB" }, group);
        Assert.Equal("RobotB", AlarmReport.SameAs(A.Alarms, "RobotA"));
    }

    [Theory]
    [InlineData("LC-ALM-001", 1)]
    [InlineData("LC-ALM-002", 1)]
    [InlineData("LC-ALM-003", 2)]
    [InlineData("LC-ALM-004", 1)]
    [InlineData("LC-ALM-005", 1)]
    [InlineData("LC-ALM-006", 1)]
    public void EachPlantedAlarmFaultTripsItsRuleExactly(string rule, int expected) =>
        Assert.Equal(expected, A.Findings.Count(f => f.Rule == rule));

    [Fact]
    public void AlarmFindingsNameTheRightThings()
    {
        Finding silent = A.Findings.Single(f => f.Rule == "LC-ALM-001");
        Assert.Equal("Cell.AlarmActive", silent.Subject);
        Assert.Contains("2 Conveyor EStop Pressed", silent.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Spare", silent.Message, StringComparison.Ordinal);

        Assert.Contains("AlarmActive[0].7 says Alarm 8", A.Findings.Single(f => f.Rule == "LC-ALM-006").Message, StringComparison.Ordinal);
        Assert.Equal("Cell kAlarm[52]", A.Findings.Single(f => f.Rule == "LC-ALM-004").Subject);
        Assert.Equal("Cell/B001_MapInputs Rung 4", Assert.Single(A.Findings.Single(f => f.Rule == "LC-ALM-005").Sites).Text);

        // Placeholder slots in the robot tables ("Eq1 (Unassigned)") are not reported.
        Assert.DoesNotContain(A.Findings, f => f.Rule.StartsWith("LC-ALM", StringComparison.Ordinal) && f.Subject.StartsWith("Robot", StringComparison.Ordinal));
    }

    [Fact]
    public void ProjectsWithoutTheConventionsHaveNoAlarms()
    {
        Assert.Empty(Fixture.Line3Analysed.Alarms.Entries);
        Assert.DoesNotContain(Fixture.Line3Analysed.Findings, f => f.Rule.StartsWith("LC-ALM", StringComparison.Ordinal));
    }

    [Fact]
    public void ConventionsCanBeChanged()
    {
        var none = new AlarmConventions { Table = null, Diagnostic = null };
        Assert.Empty(AlarmList.Build(A.Project, none).Entries);

        var eightBits = new AlarmConventions { Table = new AlarmTableConvention { BitsPerWord = 8 }, Diagnostic = null };
        Assert.Contains(AlarmList.Build(A.Project, eightBits).Entries, e => e.Address == "AlarmActive[1].0" && e.Number == 8);
    }

    [Theory]
    [InlineData("XIC(A)OTE(B);", "OTE", "A")]
    [InlineData("XIC(A)[XIO(B) ,XIC(C) ]OTE(D);", "OTE", "A AND (NOT B OR C)")]
    [InlineData("[XIC(A) ,XIC(D) XIO(R) ]OTE(D);", "OTE", "A OR (D AND NOT R)")]
    [InlineData("XIC(A)[OTE(B) ,XIC(C) OTE(D) ];", "OTE", "A")]
    [InlineData("[XIC(A) ,]OTE(B);", "OTE", "always")]
    [InlineData("GRT(N,0)LIM(1,X,5)MOV(1,Y)EQU(S,2)JSR(R,0);", "JSR", "N > 0 AND 1 <= X <= 5 AND S = 2")]
    public void SaysWhatMustBeTrueForAnInstruction(string rung, string target, string expected)
    {
        LadderRung ladder = LadderParser.Parse(rung);
        Instruction instruction = ladder.Instructions.First(i => i.Mnemonic == target);
        Assert.Equal(expected, RungConditions.For(ladder, instruction)!.ToString());
    }

    [Fact]
    public void TheWorkbookOpensAsExcelExpects()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lc-{Guid.NewGuid():N}.xlsx");
        try
        {
            AlarmReport.Workbook(A.Alarms).Save(path);
            using ZipArchive zip = ZipFile.OpenRead(path);
            Assert.NotNull(zip.GetEntry("[Content_Types].xml"));

            XNamespace m = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            XDocument book = XDocument.Load(zip.GetEntry("xl/workbook.xml")!.Open());
            Assert.Equal(new[] { "GUI alarm table", "Diagnostics", "Alarm findings" }, book.Descendants(m + "sheet").Select(s => (string)s.Attribute("name")!));

            XDocument sheet = XDocument.Load(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            Assert.Equal("frozen", (string?)sheet.Descendants(m + "pane").Single().Attribute("state"));
            List<XElement> rows = sheet.Descendants(m + "row").ToList();
            Assert.Equal("Program", rows[0].Descendants(m + "t").First().Value);

            // Alarm numbers are numbers; texts are inline strings. Unassigned slots nothing sets are left out.
            XElement air = rows.Single(r => r.Descendants(m + "t").Any(t => t.Value == "Air Pressure Low"));
            Assert.Equal("1", air.Elements(m + "c").ElementAt(1).Element(m + "v")!.Value);
            Assert.DoesNotContain(rows, r => r.Descendants(m + "t").Any(t => t.Value == "Spare"));
            Assert.Contains(rows, r => r.Descendants(m + "t").Any(t => t.Value == "(Unassigned)"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(0, "A")]
    [InlineData(25, "Z")]
    [InlineData(26, "AA")]
    [InlineData(701, "ZZ")]
    [InlineData(702, "AAA")]
    public void ColumnsAreLetteredLikeExcel(int index, string letters) => Assert.Equal(letters, XlsxWorkbook.Column(index));

    [Theory]
    [InlineData("12", true)]
    [InlineData("-3", true)]
    [InlineData("0", true)]
    [InlineData("007", false)]
    [InlineData("1.5", false)]
    [InlineData("1234567890123456", false)]
    [InlineData("", false)]
    public void OnlyPlainWholeNumbersBecomeNumbers(string value, bool number) => Assert.Equal(number, XlsxWorkbook.IsWholeNumber(value));

    [Fact]
    public void SheetNamesFollowExcelsRules()
    {
        Assert.Equal("a-b-c", XlsxWorkbook.SheetName("a/b:c"));
        Assert.Equal(31, XlsxWorkbook.SheetName(new string('x', 40)).Length);
        var book = new XlsxWorkbook().Add("Alarms", new CsvTable("A")).Add("alarms", new CsvTable("A"));
        Assert.Equal(new[] { "Alarms", "alarms (2)" }, book.SheetNames);
    }
}
