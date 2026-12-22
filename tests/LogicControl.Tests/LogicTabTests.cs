using LogicControl.App.ViewModels;
using LogicControl.Core.Analysis;
using LogicControl.Core.Logic;
using Xunit;

namespace LogicControl.Tests;

/// <summary>Following logic and changing it without leaving the Logic tab.</summary>
public class LogicTabTests
{
    private static MainViewModel Opened(string routine = "MainProgram/MainRoutine")
    {
        var main = new MainViewModel();
        main.Load(Fixture.Line3Analysed);
        main.OpenSite(new FindingSite(routine, null));
        return main;
    }

    private static LadderTarget On(MainViewModel main, int line, int instruction, string? operand)
    {
        Instruction i = RungParser.Parse(main.Routine!.Lines[line].RungText!)[instruction];
        return new LadderTarget(i, operand);
    }

    // ------------------------------------------------------------------ getting around

    [Fact]
    public void ClickingAnOperandListsItsUsesUnderTheLogic()
    {
        MainViewModel main = Opened();
        main.SelectLine(main.Routine!.Lines[1]);
        main.FollowCommand.Execute(On(main, 1, 2, "E_Stop_OK"));

        Assert.Equal(MainViewModel.LogicTab, main.SelectedTab);
        Assert.Equal("MainProgram/MainRoutine", main.Routine.Title);
        Assert.True(main.References.IsOpen);
        Assert.Equal("E_Stop_OK", main.References.Operand);
        Assert.Contains("Safety relay healthy", main.References.Detail, StringComparison.Ordinal);
        Assert.Equal(1, main.References.Selected?.Use.Location);
        Assert.Contains("XIC(E_Stop_OK)", main.References.Selected!.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AUseIsGoneToAndBackComesBack()
    {
        MainViewModel main = Opened();
        main.SelectLine(main.Routine!.Lines[1]);
        main.CrossReferenceCommand.Execute("Line_Running");
        int scrolled = -1;
        main.LineFocusRequested += (_, i) => scrolled = i;

        main.GoToUse(main.References.Rows.First(r => r.Routine == "MainProgram/Motors" && r.Use.Location == 2));
        Assert.Equal("MainProgram/Motors", main.Routine!.Title);
        Assert.True(main.Routine.Lines[2].IsHighlighted);
        Assert.Equal(2, scrolled);
        Assert.True(main.References.IsOpen);

        main.BackCommand.Execute(null);
        Assert.Equal("MainProgram/MainRoutine", main.Routine!.Title);
        Assert.True(main.Routine.Lines[1].IsHighlighted);
        Assert.Equal(1, scrolled);

        main.ForwardCommand.Execute(null);
        Assert.Equal("MainProgram/Motors", main.Routine!.Title);
        Assert.True(main.Routine.Lines[2].IsHighlighted);
        Assert.False(main.ForwardCommand.CanExecute(null));
    }

    [Fact]
    public void BackReturnsToTheTabAJumpStartedFrom()
    {
        MainViewModel main = Opened();
        main.SelectedTab = MainViewModel.TagsTab;
        main.OpenSiteCommand.Execute(main.Tags.Single(t => t.Name == "Speed_Ref").Uses.Single(u => u.Routine == "Fast/MainRoutine"));
        Assert.Equal(MainViewModel.LogicTab, main.SelectedTab);
        main.BackCommand.Execute(null);
        Assert.Equal(MainViewModel.TagsTab, main.SelectedTab);
    }

    [Fact]
    public void GoingToTheWriterCyclesThroughBothCoils()
    {
        // LC-LOG-001's planted fault: Conveyor_Run has an OTE on rungs 2 and 3.
        MainViewModel main = Opened("MainProgram/Motors");
        main.SelectLine(main.Routine!.Lines[4]);
        main.GoToWriterCommand.Execute("Conveyor_Run");
        int first = main.SelectedLine!.ProjectLocation;
        Assert.Contains("places write", main.LogicMessage, StringComparison.Ordinal);
        main.GoToWriterCommand.Execute(null);
        Assert.NotEqual(first, main.SelectedLine!.ProjectLocation);

        main.GoToWriterCommand.Execute("Local:1:I.Data.0");
        Assert.Contains("Nothing in this export's logic writes", main.LogicMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void CallsAreSteppedIntoAndCallersListed()
    {
        MainViewModel main = Opened();
        main.FollowCommand.Execute(On(main, 0, 1, "Comms"));
        Assert.Equal("MainProgram/Comms", main.Routine!.Title);

        main.ShowCallersCommand.Execute(null);
        Assert.Equal("Call", Assert.Single(main.References.Rows).Access);
        main.GoToUse(main.References.Rows[0]);
        Assert.Equal("MainProgram/MainRoutine", main.Routine!.Title);

        main.OpenSite(new FindingSite("MainProgram/Motors", null));
        main.FollowCommand.Execute(On(main, 4, 0, null));
        Assert.True(main.Routine!.Routine.OwnerIsAoi);

        // A row of the AOI's box is a tag, not the call.
        main.OpenSite(new FindingSite("MainProgram/Motors", null));
        main.FollowCommand.Execute(On(main, 4, 0, "M101"));
        Assert.Equal("MainProgram/Motors", main.Routine!.Title);
        Assert.Equal("M101", main.References.Operand);
    }

    [Fact]
    public void NextAndPreviousWalkTheListedUses()
    {
        MainViewModel main = Opened("MainProgram/Motors");
        main.CrossReferenceCommand.Execute("Line_Running");
        main.References.Selected = null;
        main.NextUseCommand.Execute(null);
        Assert.Same(main.References.Rows[0], main.References.Selected);
        main.NextUseCommand.Execute(null);
        Assert.Same(main.References.Rows[1], main.References.Selected);
        main.PreviousUseCommand.Execute(null);
        main.PreviousUseCommand.Execute(null);
        Assert.Same(main.References.Rows[^1], main.References.Selected);

        main.References.WritesOnly = true;
        Assert.All(main.References.Rows, r => Assert.True(r.IsWrite));
        Assert.Contains(" of ", main.References.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void GoToFindsRungsRoutinesAndTags()
    {
        MainViewModel main = Opened("MainProgram/Motors");
        void Go(string query)
        {
            main.GoTo.Open();
            main.GoTo.Query = query;
            main.GoTo.GoCommand.Execute(null);
            Assert.False(main.GoTo.IsOpen);
        }

        Go("5");
        Assert.True(main.Routine!.Lines[5].IsHighlighted);
        Go("comms 2");
        Assert.Equal("MainProgram/Comms", main.Routine!.Title);
        Assert.True(main.Routine.Lines[2].IsHighlighted);
        Go("Robot_Data.Ready");
        Assert.Equal("Robot_Data.Ready", main.References.Operand);
        Assert.DoesNotContain(main.References.Rows, r => r.Use.Operand == "Robot_Data.Fault");
        Go("Motor_Ctrl");
        Assert.True(main.Routine!.Routine.OwnerIsAoi);
        Assert.Empty(GoToViewModel.Find(Fixture.Line3, null, "no such thing"));
    }

    [Fact]
    public void TheOrganizerFollowsTheRoutineOnScreen()
    {
        MainViewModel main = Opened();
        main.OpenSite(new FindingSite("MainProgram/Motors", 3));
        Assert.Same(main.Routine!.Routine, main.SelectedNode?.Target);
        Assert.True(main.SelectedNode!.IsSelected);

        // The tree reports the selection back; that must not be a visit that loses the rung.
        main.SelectedNode = main.SelectedNode;
        Assert.True(main.Routine.Lines[3].IsHighlighted);
    }

    // ------------------------------------------------------------------ editing in place

    [Fact]
    public void ARungIsEditedWhereItIsDrawn()
    {
        MainViewModel main = Opened("MainProgram/Motors");
        main.EditHereCommand.Execute(main.Routine!.Lines[2]);
        RungEditViewModel edit = main.Routine.Lines[2].Edit!;
        Assert.Same(edit, main.RungEdit);
        Assert.False(main.RoutineHasEdits);

        edit.Text = "XIC(Line_Running)XIO(Nobody)OTE(Conveyor_Run)";
        Assert.Contains(edit.Problems, p => p.Contains("Nobody", StringComparison.Ordinal));
        edit.Text = "XIC(Line_Running)XIO(Manual_Mode)OTE(Conveyor_Run)";
        Assert.Empty(edit.Problems);
        edit.KeepCommand.Execute(null);

        Assert.Equal(MainViewModel.LogicTab, main.SelectedTab);
        Assert.Null(main.RungEdit);
        Assert.Equal("Changed", main.Routine!.Lines[2].Change);
        Assert.Equal("XIC(Line_Running)XIO(Manual_Mode)OTE(Conveyor_Run);", main.Routine.Lines[2].RungText);
        Assert.True(main.Routine.Lines[2].IsHighlighted);
        Assert.Equal(main.Routine.Lines[2].RungText, main.Develop.Set.Routines.Single().Rungs[2].Text);
        Assert.Contains("Edited rung 2", main.Develop.History.Revisions[^1].Label, StringComparison.Ordinal);
    }

    [Fact]
    public void CancelLeavesNothingBehind()
    {
        MainViewModel main = Opened("MainProgram/Motors");
        main.InsertBelowCommand.Execute(main.Routine!.Lines[2]);
        main.RungEdit!.Text = "XIC(Manual_Mode)OTE(Robot_OK);";
        main.RungEdit.CancelCommand.Execute(null);
        Assert.All(main.Routine.Lines, l => Assert.Null(l.Edit));
        Assert.True(main.Develop.Set.IsEmpty);
    }

    [Fact]
    public void InsertDeleteHoldAndSwapAreEachOneRevision()
    {
        MainViewModel main = Opened("MainProgram/Motors");
        main.InsertAboveCommand.Execute(main.Routine!.Lines[0]);
        main.RungEdit!.Text = "XIC(Manual_Mode)OTE(Robot_OK);";
        main.RungEdit.KeepCommand.Execute(null);
        Assert.Equal("Added", main.Routine!.Lines[0].Change);
        Assert.Equal(8, main.Develop.Set.Routines[0].Rungs.Count);

        LogicLineViewModel jog = main.Routine.Lines.Single(l => l.ProjectLocation == 3);
        main.ChangeInstruction(jog, RungParser.Parse(jog.RungText!)[0], "XIO");
        Assert.Equal("XIO(Manual_Mode)OTE(Conveyor_Run);", main.Develop.Set.Routines[0].Rungs[4].Text);

        main.ToggleHeldFalseCommand.Execute(main.Routine!.Lines[4]);
        Assert.StartsWith("AFI()", main.Develop.Set.Routines[0].Rungs[4].Text, StringComparison.Ordinal);

        main.DeleteRungCommand.Execute(main.Routine!.Lines[1]);
        Assert.Equal(7, main.Develop.Set.Routines[0].Rungs.Count);

        // Started, added, swapped, held, deleted.
        Assert.Equal(5, main.Develop.History.Revisions.Count(r => r.Label.Contains("Motors", StringComparison.Ordinal)));
    }

    [Fact]
    public void EachKindOfChangeCanBePutBack()
    {
        MainViewModel main = Opened("MainProgram/Motors");
        main.DeleteRungCommand.Execute(main.Routine!.Lines[2]);
        main.ToggleHeldFalseCommand.Execute(main.Routine!.Lines[0]);
        main.InsertBelowCommand.Execute(main.Routine!.Lines[0]);
        main.RungEdit!.Text = "XIC(Manual_Mode)OTE(Robot_OK);";
        main.RungEdit.KeepCommand.Execute(null);

        for (int i = 0; i < 3; i++)
        {
            LogicLineViewModel changed = main.Routine!.Lines.First(l => l.Change.Length > 0);
            Assert.True(main.RestoreRungCommand.CanExecute(changed));
            main.RestoreRungCommand.Execute(changed);
        }

        Assert.All(main.Routine!.Lines, l => Assert.Equal(string.Empty, l.Change));
        Assert.Equal(
            main.Routine.Routine.Rungs.Select(r => (r.Text, r.Comment)),
            main.Develop.Set.Routines[0].Rungs.Select(r => (r.Text, r.Comment)));
    }

    [Fact]
    public void GoingElsewhereKeepsWhatWasTyped()
    {
        MainViewModel main = Opened("MainProgram/Motors");
        main.EditHereCommand.Execute(main.Routine!.Lines[3]);
        main.RungEdit!.Text = "XIC(Manual_Mode)XIC(Line_Running)OTE(Conveyor_Run);";
        main.OpenSite(new FindingSite("MainProgram/Comms", 0));
        Assert.Null(main.RungEdit);
        Assert.Equal("MainProgram/Comms", main.Routine!.Title);
        Assert.Equal("XIC(Manual_Mode)XIC(Line_Running)OTE(Conveyor_Run);", main.Develop.Set.Routines.Single().Rungs[3].Text);

        // And starting on another rung of the same routine.
        main.BackCommand.Execute(null);
        main.InsertAboveCommand.Execute(main.Routine!.Lines[0]);
        main.RungEdit!.Text = "XIC(Manual_Mode)OTE(Robot_OK);";
        main.EditHereCommand.Execute(main.Routine!.Lines[6]);
        Assert.Equal(7, main.RungEdit!.Index);
        Assert.Equal("CPT(Step,(Step + 1) MOD 20);", main.RungEdit.Text);
        Assert.Same(main.RungEdit, main.Routine!.Lines[7].Edit);
    }

    [Fact]
    public void AnEditFindsItsRungWhenTheRoutineChangesUnderIt()
    {
        MainViewModel main = Opened("MainProgram/Motors");
        main.EditHereCommand.Execute(main.Routine!.Lines[3]);
        main.RungEdit!.Text = "XIO(Manual_Mode)OTE(Conveyor_Run);";

        main.Develop.EditRungs(main.Routine.Routine, "Claude added a rung", r => r.Insert(0, new("NOP();")));
        Assert.NotNull(main.RungEdit);
        Assert.NotNull(main.Routine!.Lines[4].Edit);
        main.RungEdit!.KeepCommand.Execute(null);

        Assert.Equal("NOP();", main.Develop.Set.Routines[0].Rungs[0].Text);
        Assert.Equal("XIO(Manual_Mode)OTE(Conveyor_Run);", main.Develop.Set.Routines[0].Rungs[4].Text);
        Assert.Equal(8, main.Develop.Set.Routines[0].Rungs.Count);
    }

    [Fact]
    public void WhatCannotBeChangedOffersNoEdit()
    {
        MainViewModel main = Opened("MainProgram/Calc");
        Assert.False(main.EditHereCommand.CanExecute(main.Routine!.Lines[0]));

        main.OpenSite(new FindingSite("MainProgram/Motors", null));
        main.ToggleHeldFalseCommand.Execute(main.Routine!.Lines[0]);
        main.ShowOriginal = true;
        Assert.False(main.CanEditHere);
    }

    [Fact]
    public void AnAoisLogicIsEditedInPlaceToo()
    {
        MainViewModel main = Opened("MainProgram/Motors");
        main.FollowCommand.Execute(On(main, 4, 0, null));
        string before = main.Routine!.Lines[0].RungText!;
        main.ToggleHeldFalseCommand.Execute(main.Routine.Lines[0]);
        Assert.Equal("AFI()" + before, main.Develop.Set.AddOnInstructions.Single().Logic[0].Text);
        Assert.Equal("Changed", main.Routine!.Lines[0].Change);
    }
}
