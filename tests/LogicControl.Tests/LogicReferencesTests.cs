using LogicControl.Core.Analysis;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;
using Xunit;

namespace LogicControl.Tests;

/// <summary>What an operand is, what writes it and where a call goes.</summary>
public class LogicReferencesTests
{
    private static readonly LogicReferences Logic = new(Fixture.Line3Analysed);

    private static RoutineInfo Routine(string name) => Logic.Routine(name)!;

    [Theory]
    [InlineData("Robot.Slot[1].Ready", "Robot.Slot[1].Ready")]
    [InlineData("Recipe[Idx].Speed", "Recipe[Idx].Speed|Idx")]
    [InlineData("(Step + 1) MOD 20", "Step")]
    [InlineData("Local:1:I.Data.0", "Local:1:I.Data.0")]
    [InlineData("IF Speed_Ref > 60.0 THEN Speed_Ref := 60.0; END_IF;", "Speed_Ref|Speed_Ref")]
    [InlineData("16#FF", "")]
    [InlineData("Arr[Arr[0]].X", "Arr[Arr[0]].X|Arr[0]")]
    public void FullNamesKeepTheWholePath(string text, string expected) =>
        Assert.Equal(expected, string.Join('|', TagReference.FullNames(text).Select(s => s.Path)));

    [Fact]
    public void AClickInALineMeansTheTagUnderIt()
    {
        const string line = "Recipe[Idx].Speed := Step;";
        Assert.Equal("Recipe[Idx].Speed", TagReference.At(line, 2)?.Path);
        Assert.Equal("Idx", TagReference.At(line, 8)?.Path);
        Assert.Equal("Step", TagReference.At(line, 22)?.Path);
        Assert.Null(TagReference.At(line, 18));
    }

    [Theory]
    [InlineData("Robot", "Robot.Ready", true)]
    [InlineData("Robot.Ready", "Robot.Fault", false)]
    [InlineData("Robot.Run", "Robot.Running", false)]
    [InlineData("Alarm[3].5", "Alarm[Idx]", true)]
    [InlineData("Alarm[3].5", "Alarm[4].5", false)]
    [InlineData("alarm[3].5", "ALARM[3].5", true)]
    public void PathsOverlapWhenTheyCanBeTheSameData(string a, string b, bool expected)
    {
        Assert.Equal(expected, TagReference.Overlaps(a, b));
        Assert.Equal(expected, TagReference.Overlaps(b, a));
    }

    [Fact]
    public void AMemberIsNarrowedButAWriteToTheWholeTagCounts()
    {
        OperandReferences ready = Logic.Find(Routine("MainProgram/Comms"), "Robot_Data.Ready")!;

        // XIC(Robot_Data.Ready) and the message that fills Robot_Data; not XIO(Robot_Data.Fault).
        List<ReferenceHit> mine = ready.Hits.Where(h => h.Overlaps).ToList();
        Assert.Contains(mine, h => h.Use.Operand == "Robot_Data.Ready");
        Assert.Contains(mine, h => h.Use.Instruction.StartsWith("MSG", StringComparison.Ordinal) && h.Use.Access == TagAccess.Write);
        Assert.Contains(ready.Hits, h => h.Use.Operand == "Robot_Data.Fault" && !h.Overlaps);
    }

    [Fact]
    public void AliasesAreFollowedBothWays()
    {
        OperandReferences alias = Logic.Find(Routine("MainProgram/MainRoutine"), "E_Stop_OK")!;
        Assert.Equal("Local:1:I.Data.15", alias.AliasOf);
        Assert.Contains(alias.Hits, h => h.Use.Operand == "E_Stop_OK" && h.Overlaps);

        // From the address: the alias's use is listed; .Data.0 is another bit of the same card.
        OperandReferences address = Logic.Find(Routine("MainProgram/MainRoutine"), "Local:1:I.Data.15")!;
        Assert.Contains(address.Hits, h => h.Via == "E_Stop_OK" && h.Overlaps);
        Assert.Contains(address.Hits, h => h.Use.Operand == "Local:1:I.Data.0" && !h.Overlaps);
        Assert.DoesNotContain(address.Hits, h => h.Use.Routine == "(alias)");
    }

    [Fact]
    public void ACallKnowsWhereItGoesAndWhereItIsCalledFrom()
    {
        RoutineInfo main = Routine("MainProgram/MainRoutine");
        Instruction jsr = RungParser.Parse(main.Rungs[0].Text)[0];
        Assert.Equal("MainProgram/Motors", Logic.TargetOf(main, jsr)?.QualifiedName);
        TagUse caller = Assert.Single(Logic.CallersOf(Routine("MainProgram/Motors")));
        Assert.Equal("MainProgram/MainRoutine", caller.Routine);

        RoutineInfo motors = Routine("MainProgram/Motors");
        Instruction aoi = RungParser.Parse(motors.Rungs[4].Text)[0];
        RoutineInfo logic = Logic.TargetOf(motors, aoi)!;
        Assert.True(logic.OwnerIsAoi);
        Assert.Equal(4, Assert.Single(Logic.CallersOf(logic)).Location);
        Assert.Null(Logic.TargetOf(motors, RungParser.Parse(motors.Rungs[0].Text)[0]));
    }

    [Fact]
    public void NothingIsFoundForWhatIsNotATag()
    {
        RoutineInfo old = Routine("MainProgram/OldLogic");
        Assert.Null(Logic.Find(old, "10"));
        Assert.Null(Logic.Find(old, "Mystery_Bit"));
        Assert.Null(Logic.Find(old, null));
        Assert.Contains("Line is running", Logic.Describe(old, "Line_Running")!, StringComparison.Ordinal);
    }

    [Fact]
    public void RungEditsChangeOnlyWhatWasAsked()
    {
        const string rung = "XIC(A)XIC(B)OTE(XIC_Out);";
        Instruction second = RungParser.Parse(rung)[1];
        Assert.Equal("XIC(A)XIO(B)OTE(XIC_Out);", RungEdit.WithMnemonic(rung, second, "XIO"));
        Assert.Null(RungEdit.WithMnemonic("OTE(B);", second, "XIO"));
        Assert.Equal(["OTE", "OTU"], RungEdit.Alternatives("OTL"));
        Assert.Empty(RungEdit.Alternatives("TON"));

        string held = RungEdit.ToggleHeldFalse(rung);
        Assert.Equal("AFI()" + rung, held);
        Assert.True(RungEdit.IsHeldFalse(held));
        Assert.Equal(rung, RungEdit.ToggleHeldFalse(held));

        // An AFI in a branch does not hold the whole rung.
        Assert.False(RungEdit.IsHeldFalse("[AFI(),XIC(A)]OTE(B);"));
    }
}
