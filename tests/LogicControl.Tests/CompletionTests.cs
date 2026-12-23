using LogicControl.App.ViewModels;
using LogicControl.Core.Analysis;
using LogicControl.Core.Authoring;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;
using Xunit;

namespace LogicControl.Tests;

/// <summary>Names offered while a rung is typed, and one tag put in the place of another.</summary>
public class CompletionTests
{
    private static readonly PlcProject Project = new()
    {
        SourcePath = "test",
        Controller = new ControllerInfo { Name = "C" },
        DataTypes =
        [
            new DataTypeInfo { Name = "Drive", Members = [new("Ready", "BOOL", 0, null), new("Speed", "REAL", 0, null), new("Run", "TIMER", 0, null)] },
            new DataTypeInfo { Name = "Cell", Members = [new("Drives", "Drive", 4, null), new("Count", "DINT", 0, null)] },
        ],
        AddOnInstructions = [new AoiInfo { Name = "Valve", Parameters = [new TagInfo { Name = "Open", DataType = "BOOL" }] }],
        Tags =
        [
            new TagInfo { Name = "Motor_Run", DataType = "BOOL" }, new TagInfo { Name = "Motor_Time", DataType = "TIMER" },
            new TagInfo { Name = "Main_Motor", DataType = "BOOL" }, new TagInfo { Name = "Cell1", DataType = "Cell" },
            new TagInfo { Name = "First", Kind = TagKind.Alias, AliasFor = "Cell1.Drives[0]" }, new TagInfo { Name = "V1", DataType = "Valve" },
            new TagInfo { Name = "Word", DataType = "DINT" }, new TagInfo { Name = "Step", DataType = "DINT" },
        ],
        Programs =
        [
            new ProgramInfo
            {
                Name = "P", MainRoutineName = "Main", Tags = [new TagInfo { Name = "Step", Scope = "P", DataType = "REAL" }],
                Routines = [new RoutineInfo { Name = "Main", Owner = "P" }, new RoutineInfo { Name = "Motors", Owner = "P" }],
            },
            new ProgramInfo { Name = "Q", Tags = [new TagInfo { Name = "Motor_Hidden", Scope = "Q", DataType = "BOOL" }] },
        ],
    };

    private static readonly RungScope Scope = RungScope.ForProgram(new DraftContext(new DevelopmentSet(), Project), "P");

    private static CompletionList At(string text, Func<string, string?>? describe = null)
    {
        int caret = text.IndexOf('|', StringComparison.Ordinal);
        return RungCompletion.At(text.Remove(caret, 1), caret, Scope, ["Local:1:I.Data.3", "Local:2:O.Data.0"], describe);
    }

    [Theory]
    [InlineData("XIC(Mot|", "Motor_Run,Motor_Time,Main_Motor")]
    [InlineData("XIC(A)TON(mot|,?,?)", "Motor_Time,Motor_Run,Main_Motor")]
    [InlineData("XIC(Cell1.|", "Drives,Count")]
    [InlineData("XIC(Cell1.Drives[2].|)", "Ready,Speed,Run")]
    [InlineData("XIC(First.R|)", "Ready,Run")]
    [InlineData("XIC(First.Run.D|)", "DN")]
    [InlineData("XIC(V1.|)", "Open")]
    [InlineData("MOV(Cell1.Drives[Ste|].Speed,Word)", "Step")]
    [InlineData("CPT(Word,(Ste| + 1) MOD 20)", "Step")]
    [InlineData("JSR(Mo|)", "Motors")]
    [InlineData("Valve(|)", "V1,Cell1,First,Main_Motor,Motor_Run,Motor_Time,Step,Word")]
    [InlineData("XIC(Loc|)", "Local:1:I.Data.3,Local:2:O.Data.0")]
    [InlineData("XIC(Local:1|)", "Local:1:I.Data.3")]
    [InlineData("MOV(1.|5,Word)", "")]
    [InlineData("MOV(12|,Word)", "")]
    [InlineData("GSV(Mod|,A,B,Word)", "")]
    [InlineData("XIC(Nothing.|)", "")]
    public void OffersWhatFitsWhereTheCaretIs(string text, string expected) =>
        Assert.Equal(expected, string.Join(',', At(text).Items.Select(i => i.Text)));

    [Theory]
    [InlineData("XIC(Mot|)OTE(B);", "XIC(Motor_Run)OTE(B);")]
    [InlineData("XIC(Mot|?)OTE(B);", "XIC(Motor_Run)OTE(B);")]
    [InlineData("XIC(?Mot|)OTE(B);", "XIC(Motor_Run)OTE(B);")]
    [InlineData("XIC(Mot|xx)", "XIC(Motor_Run)")]
    [InlineData("XIC(Cell1.Dr|)", "XIC(Cell1.Drives)")]
    [InlineData("XIC(Local:1:I.D|ata)", "XIC(Local:1:I.Data.3)")]
    [InlineData("XIC(A)[XIO(B),OT|]", "XIC(A)[XIO(B),OTE()]")]
    [InlineData("XI|(A)", "XIC(A)")]
    public void PutsTheNameInThePlaceOfWhatWasTyped(string text, string expected)
    {
        CompletionList list = At(text);
        string bare = text.Remove(text.IndexOf('|', StringComparison.Ordinal), 1);
        Assert.Equal(expected, bare[..list.Start] + list.Items[0].Text + bare[(list.Start + list.Length)..]);
    }

    [Fact]
    public void SaysWhichOperandItIsAndWhatEachNameIs()
    {
        CompletionList list = At("TON(Motor_Time,Ste|", t => t == "Step" ? "Where the\r\nsequence is" : null);
        Assert.Equal("TON: Preset", list.Hint);
        Assert.Equal(new CompletionItem("Step", "REAL", "Where the sequence is") { IsWhole = true }, Assert.Single(list.Items));

        // Bits only when they mean something.
        Assert.Empty(At("XIC(Word.|)").Items);
        Assert.Equal(["5"], At("XIC(Word.|)", t => t == "Word.5" ? "Jam" : "Status").Items.Select(i => i.Text));
    }

    [Fact]
    public void AnAddOnSeesOnlyItsOwn()
    {
        var aoi = new AoiDraft { Name = "Valve" };
        aoi.Parameters.Add(new AoiParameterDraft { Name = "Motor_In", DataType = "BOOL" });
        RungScope scope = RungScope.ForAoi(new DraftContext(new DevelopmentSet(), Project), aoi);
        Assert.Equal(["Motor_In"], RungCompletion.At("XIC(Mot", 7, scope).Items.Select(i => i.Text));
    }

    [Theory]
    [InlineData("XIC(M1.Run)XIC(M10.Run)OTE(M1);", "M1", "M2", "XIC(M2.Run)XIC(M10.Run)OTE(M2);", 2)]
    [InlineData("XIC(m1.run)OTE(M1.Running);", "M1.Run", "M2.Go", "XIC(M2.Go)OTE(M1.Running);", 1)]
    [InlineData("MOV(A[ A[0] ].X, B);", "A", "Z", "MOV(Z[ Z[0] ].X, B);", 2)]
    [InlineData("MOV(A[1].X,A[10].X);", "A[1]", "A[2]", "MOV(A[2].X,A[10].X);", 1)]
    [InlineData("MOV(A[I],B);", "I", "J", "MOV(A[J],B);", 1)]
    [InlineData("JSR(Motors,1,Motors);", "Motors", "X", "JSR(Motors,1,X);", 1)]
    [InlineData("CPT(D,(D + D2) * ABS(D));", "D", "E", "CPT(E,(E + D2) * ABS(E));", 3)]
    [InlineData("XIC(Local:1:I.Data.3)OTE(Q);", "Local:1:I.Data.3", "Guard", "XIC(Guard)OTE(Q);", 1)]
    [InlineData("[XIC(A),XIO(A)]OTE(XIC);", "XIC", "B", "[XIC(A),XIO(A)]OTE(B);", 1)]
    [InlineData("XIC(A)OTE(B);", "A", "not a tag", "XIC(A)OTE(B);", 0)]
    [InlineData("MOV(10,B);", "10", "C", "MOV(10,B);", 0)]
    public void ReplacesWholeNamesWhereTheyAreTags(string rung, string from, string to, string expected, int count) =>
        Assert.Equal((expected, count), TagReplace.In(rung, from, to));

    // ------------------------------------------------------------------ on the Logic tab

    private static MainViewModel Opened(string routine = "MainProgram/Motors")
    {
        var main = new MainViewModel();
        main.Load(Fixture.Line3Analysed);
        main.OpenSite(new FindingSite(routine, null));
        return main;
    }

    [Fact]
    public void TheRungEditorOpensTheListAsANameIsStarted()
    {
        MainViewModel main = Opened();
        main.EditHereCommand.Execute(main.Routine!.Lines[2]);
        CompletionViewModel list = main.RungEdit!.Completion;

        list.Look("XIC(", 4);
        Assert.False(list.IsOpen);
        list.Look("XIC(", 4, asked: true);
        Assert.True(list.IsOpen);

        list.Look("XIC(Line_R", 10);
        Assert.Equal("Line_Running", list.Selected!.Text);
        Assert.Contains("Line is running", list.Selected.Description, StringComparison.Ordinal);
        list.Look("XIC(Line_Running", 16);
        Assert.False(list.IsOpen);

        // Used in this project, declared by no tag.
        list.Look("XIC(Rack1_AENT:", 15);
        Assert.Contains(list.Items, i => i.Text == "Rack1_AENT:I.Slot[1].Data.0");

        list.Look("XIC(L", 5);
        list.Step(1);
        Assert.Same(list.Items[1], list.Selected);
        list.Step(-9);
        Assert.Same(list.Items[0], list.Selected);
    }

    [Fact]
    public void ReplacingShowsEveryRungFirstAndIsOneRevision()
    {
        MainViewModel main = Opened();
        ReplaceTagViewModel box = main.ReplaceTag;
        main.OpenReplace("Speed_Ref");
        Assert.Equal([1, 5], box.Rows.Select(r => r.Index));
        Assert.False(box.ReplaceCommand.CanExecute(null));

        box.To = "Line_Speed_Pct";
        Assert.False(box.HasWarning);
        Assert.Equal("MOV(Line_Speed_Pct,VFD_101:O.FreqCommand);", box.Rows[0].After);
        box.Rows[1].IsIncluded = false;
        int before = main.Develop.History.Revisions.Count;
        box.ReplaceCommand.Execute(null);

        Assert.False(box.IsOpen);
        List<RungDraft> rungs = main.Develop.Set.Routines.Single().Rungs;
        Assert.Equal("MOV(Line_Speed_Pct,VFD_101:O.FreqCommand);", rungs[1].Text);
        Assert.Contains("Speed_Ref", rungs[5].Text, StringComparison.Ordinal);
        Assert.Single(main.Develop.History.Revisions, r => r.Label.StartsWith("Replaced", StringComparison.Ordinal));
        Assert.True(main.Develop.History.Revisions.Count > before);
        Assert.Contains("1 rung.", main.LogicMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ReplacingLooksAtOneRungWarnsAndMindsWhatCannotBeChanged()
    {
        MainViewModel main = Opened();
        main.SelectLine(main.Routine!.Lines[5]);
        main.OpenReplace("Speed_Ref");
        main.ReplaceTag.ThisRung = true;
        Assert.Equal([5], main.ReplaceTag.Rows.Select(r => r.Index));
        main.ReplaceTag.To = "No_Such_Tag";
        Assert.Contains("not declared", main.ReplaceTag.Warning, StringComparison.Ordinal);
        main.ReplaceTag.To = "bad name";
        Assert.False(main.ReplaceTag.ReplaceCommand.CanExecute(null));
        Assert.Contains(main.ReplaceTag.Rows, r => !r.IsReady);

        // Structured text is not changed here.
        main.OpenSite(new FindingSite("MainProgram/Calc", null));
        Assert.False(main.ReplaceTag.IsOpen);
        main.OpenReplace("Speed_Ref");
        Assert.False(main.ReplaceTag.IsOpen);
        Assert.Contains("ladder", main.LogicMessage, StringComparison.Ordinal);
    }
}
