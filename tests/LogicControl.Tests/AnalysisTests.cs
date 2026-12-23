using LogicControl.Core.Analysis;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;
using Xunit;

namespace LogicControl.Tests;

/// <summary>
/// The whole pipeline against Line3.L5X. Every deliberate fault in the fixture is marked there
/// with the rule it should trip; these tests hold each rule to exactly that.
/// </summary>
public class AnalysisTests
{
    private static ProjectAnalysis A => Fixture.Line3Analysed;

    [Fact]
    public void RebuildsTheIoTree()
    {
        HardwareNode root = Assert.Single(A.Hardware);
        Assert.Equal("Local", root.Module.Name);
        Assert.Equal("Slot 0", root.AddressText);

        Assert.Equal(new[] { "Local_IB16", "Local_OB16", "ENBT_2" }, root.Children.Select(c => c.Module.Name));

        HardwareNode enbt = root.Children[2];
        Assert.Equal(
            new[] { "Robot_PLC", "Rack1_AENT", "VFD_101", "VFD_102", "Scale_1", "Valve_Bank" },
            enbt.Children.Select(c => c.Module.Name));

        HardwareNode rack = enbt.Children[1];
        Assert.Equal("Local > ENBT_2 > Rack1_AENT", rack.Path);
        Assert.Equal("Rack1_IB8", Assert.Single(rack.Children).Module.Name);
        Assert.Equal(11, root.SelfAndDescendants().Count());
    }

    [Fact]
    public void MapsEveryKindOfCommunication()
    {
        IReadOnlyList<CommLink> c = A.Communications;

        Assert.Equal(7, c.Count(l => l.Kind == CommKind.Io));
        Assert.Equal(1, c.Count(l => l.Kind == CommKind.Produced));
        Assert.Equal(2, c.Count(l => l.Kind == CommKind.Consumed));
        Assert.Equal(2, c.Count(l => l.Kind == CommKind.Message));
        Assert.Equal(1, c.Count(l => l.Kind == CommKind.StatusRead));

        CommLink read = c.Single(l => l.Kind == CommKind.Message && l.Source!.StartsWith("Robot_Read", StringComparison.Ordinal));
        Assert.Equal("Robot_PLC, slot 0", read.To);
        Assert.Equal("192.168.10.5", read.Address);
        Assert.Contains("MainProgram/Comms Rung 0", read.Source, StringComparison.Ordinal);

        CommLink consumed = c.Single(l => l.Kind == CommKind.Consumed && l.From == "Robot_PLC");
        Assert.Equal("192.168.10.5", consumed.Address);
        Assert.Equal(50.0, consumed.RpiMs);
    }

    [Fact]
    public void CrossReferencesReadsWritesAndScopes()
    {
        CrossReference x = A.CrossReference;
        PlcProject p = A.Project;

        IReadOnlyList<TagUse> conveyor = x.UsesOf(p.Tags.Single(t => t.Name == "Conveyor_Run"));
        Assert.Equal(2, conveyor.Count(u => u.Access == TagAccess.Write));
        Assert.Equal(1, conveyor.Count(u => u.Access == TagAccess.Read));

        // Program scope wins over controller scope, and ST assignments are writes.
        TagInfo step = p.Programs[0].Tags.Single(t => t.Name == "Step");
        Assert.Contains(x.UsesOf(step), u => u.Instruction == "CPT" && u.Access == TagAccess.Write);

        TagInfo speed = p.Tags.Single(t => t.Name == "Speed_Ref");
        Assert.Contains(x.UsesOf(speed), u => u.IsStructuredText && u.Access == TagAccess.Write);

        // A fired read message writes its local element.
        TagInfo robotData = p.Tags.Single(t => t.Name == "Robot_Data");
        Assert.Contains(x.UsesOf(robotData), u => u.Instruction == "MSG Robot_Read" && u.Access == TagAccess.Write);

        // AOI internals resolve against the AOI, not the controller.
        Assert.True(x.Uses.ContainsKey("Motor_Ctrl.Sealed"));

        Assert.Equal(new[] { "Mystery_Bit" }, x.Unresolved.Keys);
        Assert.True(x.ModuleTagUses.ContainsKey("Local:1"));
        Assert.True(x.ModuleTagUses.ContainsKey("Local:2"));
        Assert.True(x.ModuleTagUses.ContainsKey("Rack1_AENT"));
        Assert.Contains("MainProgram/Calc", x.CalledRoutines);
    }

    [Theory]
    [InlineData("LC-HW-001", 1)]
    [InlineData("LC-HW-002", 1)]
    [InlineData("LC-HW-003", 3)]
    [InlineData("LC-HW-004", 1)]
    [InlineData("LC-HW-005", 1)]
    [InlineData("LC-COM-001", 1)]
    [InlineData("LC-COM-002", 1)]
    [InlineData("LC-MSG-001", 1)]
    [InlineData("LC-MSG-002", 1)]
    [InlineData("LC-LOG-001", 1)]
    [InlineData("LC-LOG-002", 1)]
    [InlineData("LC-LOG-003", 0)]
    [InlineData("LC-LOG-011", 0)]
    [InlineData("LC-LOG-006", 1)]
    [InlineData("LC-LOG-007", 1)]
    [InlineData("LC-LOG-008", 1)]
    [InlineData("LC-LOG-009", 1)]
    [InlineData("LC-LOG-010", 1)]
    [InlineData("LC-HW-006", 1)]
    [InlineData("LC-COM-003", 1)]
    [InlineData("LC-MSG-003", 1)]
    public void EachPlantedFaultTripsItsRuleExactly(string rule, int expected) =>
        Assert.Equal(expected, A.Findings.Count(f => f.Rule == rule));

    [Fact]
    public void FindingsNameTheRightThings()
    {
        Assert.Equal("192.168.10.31", A.Findings.Single(f => f.Rule == "LC-HW-001").Subject);
        Assert.Equal("Scale_1", A.Findings.Single(f => f.Rule == "LC-HW-005").Subject);
        Assert.Equal("Conveyor_Run", A.Findings.Single(f => f.Rule == "LC-LOG-001").Subject);
        Assert.Equal("MainProgram/OldLogic", A.Findings.Single(f => f.Rule == "LC-LOG-007").Subject);
        Assert.Contains("Unused_Count", A.Findings.Single(f => f.Rule == "LC-LOG-002").Message, StringComparison.Ordinal);
        Assert.Equal("Rack1_AENT", A.Findings.Single(f => f.Rule == "LC-HW-006").Subject);
        Assert.Equal("Speed_Ref", A.Findings.Single(f => f.Rule == "LC-LOG-010").Subject);
        Assert.Equal("VFD_101", A.Findings.Single(f => f.Rule == "LC-COM-003").Subject);
        Assert.Equal("Robot_Read", A.Findings.Single(f => f.Rule == "LC-MSG-003").Subject);
        Assert.Contains("UDT_Spare", A.Findings.Single(f => f.Rule == "LC-LOG-009").Message, StringComparison.Ordinal);
        Assert.DoesNotContain("UDT_RobotStatus", A.Findings.Single(f => f.Rule == "LC-LOG-009").Message, StringComparison.Ordinal);
        Assert.Equal(21, A.Findings.Count);
        Assert.Equal(FindingSeverity.Error, A.Findings[0].Severity);
    }

    [Fact]
    public void LogicThatIsNotReadIsSaidAndNothingIsGuessedAboutIt()
    {
        // MainProgram gains a function block routine: it might be what calls OldLogic.
        ProgramInfo main = A.Project.Programs.Single(p => p.Name == "MainProgram");
        var fbd = new RoutineInfo { Name = "Blend", Owner = "MainProgram", Language = RoutineLanguage.FunctionBlock, GraphicalElementCount = 2 };
        PlcProject p = A.Project with
        {
            Programs = [.. A.Project.Programs.Select(x => x == main ? x with { Routines = [.. x.Routines, fbd] } : x)],
        };
        ProjectAnalysis analysis = ProjectAnalysis.Analyse(p);

        Finding unread = Assert.Single(analysis.Findings, f => f.Rule == "LC-LOG-011");
        Assert.Contains("MainProgram/Blend (FBD)", unread.Message, StringComparison.Ordinal);
        Assert.Equal("MainProgram/Blend", Assert.Single(unread.Sites).Routine);
        Assert.DoesNotContain(analysis.Findings, f => f.Rule == "LC-LOG-007" && f.Subject.StartsWith("MainProgram/", StringComparison.Ordinal));
        Assert.Contains("cannot read", analysis.Findings.Single(f => f.Rule == "LC-LOG-002").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FindingsCarryTheRungsTheyAreAbout()
    {
        Finding coil = A.Findings.Single(f => f.Rule == "LC-LOG-001");
        Assert.Equal(new[] { "MainProgram/Motors Rung 2", "MainProgram/Motors Rung 3" }, coil.Sites.Select(s => s.Text));

        Finding twoTasks = A.Findings.Single(f => f.Rule == "LC-LOG-010");
        Assert.Contains(twoTasks.Sites, s => s.Routine == "MainProgram/Calc" && s.IsStructuredText);
        Assert.Contains(twoTasks.Sites, s => s.Routine == "Fast/MainRoutine" && s.Location == 1);

        Finding uncalled = A.Findings.Single(f => f.Rule == "LC-LOG-007");
        Assert.Null(Assert.Single(uncalled.Sites).Location);

        Assert.Empty(A.Findings.Single(f => f.Rule == "LC-HW-001").Sites);
    }

    [Fact]
    public void NoRpiFindingWithoutAPeriodicTask()
    {
        PlcProject p = A.Project with { Tasks = A.Project.Tasks.Where(t => t.Name == "MainTask").ToList() };
        ProjectAnalysis again = ProjectAnalysis.Analyse(p);
        Assert.DoesNotContain(again.Findings, f => f.Rule is "LC-HW-006" or "LC-LOG-010");
    }

    [Fact]
    public void HandledMessagesAndWatchedStatusAreNotFlagged()
    {
        ProjectAnalysis again = WithExtraRungs(
            "XIC(Robot_Read.DN)OTE(Robot_OK);",
            "XIC(Robot_Read.ER)OTU(Poll_Bit);",
            "NEQ(VFD101_Status,16#4000)OTE(Manual_Mode);");
        Assert.DoesNotContain(again.Findings, f => f.Rule is "LC-MSG-003" or "LC-COM-003");
    }

    private ProjectAnalysis WithExtraRungs(params string[] rungs)
    {
        ProgramInfo main = A.Project.Programs.Single(p => p.Name == "MainProgram");
        RoutineInfo comms = main.Routines.Single(r => r.Name == "Comms");
        RoutineInfo more = comms with
        {
            Rungs = [.. comms.Rungs, .. rungs.Select((t, i) => new RungInfo(comms.Rungs.Count + i, t, null, "N"))],
        };
        ProgramInfo changed = main with { Routines = main.Routines.Select(r => r == comms ? more : r).ToList() };
        return ProjectAnalysis.Analyse(A.Project with { Programs = A.Project.Programs.Select(p => p == main ? changed : p).ToList() });
    }

    [Theory]
    [InlineData("ENBT_2, 2, 192.168.10.5, 1, 0", "Robot_PLC, slot 0", "192.168.10.5")]
    [InlineData("ENBT_2, 2, 10.0.0.9", "10.0.0.9", "10.0.0.9")]
    [InlineData("Robot_PLC", "Robot_PLC", null)]
    [InlineData("1, 3", "Backplane 1, 3", "1, 3")]
    [InlineData("", "(no path)", null)]
    public void ResolvesMessagePaths(string path, string name, string? address)
    {
        var byIp = new Dictionary<string, string> { ["192.168.10.5"] = "Robot_PLC" };
        MessageTarget target = CommsMap.ParsePath(path, byIp);

        Assert.Equal(name, target.Name);
        Assert.Equal(address, target.Address);
    }

    [Theory]
    [InlineData("IF A THEN M := 1; END_IF;", "M", "A")]
    [InlineData("IF A THEN M := B; ELSE N := A; END_IF;", "M,N", "A,B,A")]
    [InlineData("M := 0; Arr[I].0 := A;", "M,Arr", "I,A")]
    [InlineData("M[:=]A; N [:=] B;", "M,N", "A,B")]
    [InlineData("FOR I:=0 TO J DO Arr[I]:=A; END_FOR;", "I,Arr", "J,I,A")]
    [InlineData("1: M := A >= B; // N := 1;", "M", "A,B")]
    [InlineData("M := A", "M", "A")]
    [InlineData("  AND B;", "", "B")]
    public void ALineOfTextSaysWhatItWritesAndWhatItReads(string line, string written, string read)
    {
        var project = new PlcProject
        {
            SourcePath = "test",
            Controller = new ControllerInfo { Name = "C" },
            Tags = [.. new[] { "A", "B", "M", "N", "I", "J", "Arr" }.Select(n => new TagInfo { Name = n, DataType = "DINT" })],
            Programs = [new ProgramInfo { Name = "P", Routines = [new RoutineInfo { Name = "R", Owner = "P", Language = RoutineLanguage.StructuredText, StructuredText = [line] }] }],
        };
        CrossReference x = CrossReference.Build(project);
        string Named(TagAccess access) => string.Join(',', x.Uses.SelectMany(u => u.Value.Where(v => v.Access == access).Select(_ => u.Key)).Order());
        Assert.Equal(string.Join(',', written.Split(',').Order()), Named(TagAccess.Write));
        Assert.Equal(string.Join(',', read.Split(',').Order()), Named(TagAccess.Read));
        Assert.Empty(x.Unresolved);
    }
}
