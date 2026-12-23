using LogicControl.App.ViewModels;
using LogicControl.Core.Analysis;
using Xunit;

namespace LogicControl.Tests;

/// <summary>Several routines open on the Logic tab, each where it was left.</summary>
public class OpenRoutineTests
{
    private static MainViewModel Opened()
    {
        var main = new MainViewModel();
        main.Load(Fixture.Line3Analysed);
        return main;
    }

    private static string[] Titles(MainViewModel main) => [.. main.OpenRoutines.Select(r => r.Title)];

    private static string[] Ladders(int count) =>
        [.. Fixture.Line3Analysed.Project.AllRoutines.Where(r => r.Rungs.Count > 0 && r.QualifiedName != "MainProgram/Motors").Select(r => r.QualifiedName).Take(count)];

    [Fact]
    public void EachRoutineOpensOnceAndIsComeBackToWhereItWasLeft()
    {
        MainViewModel main = Opened();
        string first = Assert.Single(Titles(main));
        Assert.False(main.HasSeveralRoutines);
        Assert.False(main.CloseRoutineCommand.CanExecute(null));

        main.OpenSite(new FindingSite("MainProgram/Motors", 2));
        Assert.Equal([first, "MainProgram/Motors"], Titles(main));
        int asked = -1;
        main.TopLineRequested += (_, at) => asked = at;
        main.TopLine = () => 1;
        main.ShowRoutineCommand.Execute(main.OpenRoutines[0]);
        Assert.Equal(first, main.Routine!.Title);
        Assert.True(main.OpenRoutines[0].IsCurrent);
        Assert.False(main.OpenRoutines[1].IsCurrent);

        main.TopLine = () => 0;
        main.NextRoutineCommand.Execute(null);
        Assert.Equal("MainProgram/Motors", main.Routine!.Title);
        Assert.Equal(2, main.SelectedLine!.ProjectLocation);
        Assert.Equal(1, asked);

        main.OpenSite(new FindingSite(first, null));
        Assert.Equal(2, main.OpenRoutines.Count);
        main.BackCommand.Execute(null);
        Assert.Equal("MainProgram/Motors", main.Routine!.Title);
        Assert.Equal(2, main.OpenRoutines.Count);
    }

    [Fact]
    public void ClosingGoesToTheOneUsedBeforeAndBackOpensItAgain()
    {
        MainViewModel main = Opened();
        string first = main.Routine!.Title;
        main.OpenSite(new FindingSite("MainProgram/Motors", 2));
        main.EditHereCommand.Execute(main.SelectedLine);
        main.RungEdit!.Text = "XIO(Manual_Mode)OTE(Conveyor_Run);";
        main.CloseRoutineCommand.Execute(null);
        Assert.Equal([first], Titles(main));
        Assert.Equal(first, main.Routine!.Title);
        Assert.Contains(main.Develop.Set.Routines.Single().Rungs, r => r.Text == "XIO(Manual_Mode)OTE(Conveyor_Run);");

        // The last one stays.
        main.CloseRoutineCommand.Execute(null);
        Assert.NotNull(main.Routine);

        main.BackCommand.Execute(null);
        Assert.Equal("MainProgram/Motors", main.Routine!.Title);
        Assert.True(main.Routine.IsEdited);
        main.CloseOtherRoutinesCommand.Execute(main.OpenRoutines[1]);
        Assert.Equal(["MainProgram/Motors"], Titles(main));
    }

    [Fact]
    public void ReadingTheExportAgainKeepsThemAndAnotherControllerDoesNot()
    {
        MainViewModel main = Opened();
        main.OpenSite(new FindingSite("MainProgram/Motors", 2));
        string[] open = Titles(main);
        main.Load(ProjectAnalysis.Analyse(Fixture.Line3Analysed.Project));
        Assert.Equal(open, Titles(main));
        Assert.Equal("MainProgram/Motors", main.Routine!.Title);
        Assert.Equal(2, main.SelectedLine!.ProjectLocation);
        main.Close();
        Assert.Empty(main.OpenRoutines);
        Assert.Null(main.Routine);
    }

    // ------------------------------------------------------------------ the ladder editor in the Develop tab

    [Fact]
    public void TheSelectedDraftRungIsEditedOnItsLadder()
    {
        MainViewModel main = Opened();
        main.OpenSite(new FindingSite("MainProgram/Motors", null));
        main.Develop.Edit(main.Routine!.Routine, 2);
        var rungs = ((LogicControl.App.ViewModels.Develop.IRungHost)main.Develop.Editor!).Rungs;
        var rung = rungs.Selected!;
        RungEditViewModel edit = rung.Edit!;
        Assert.True(edit.IsLive);
        Assert.False(rung.IsPlain);
        Assert.All(rungs.Items.Where(r => r != rung), r => Assert.Null(r.Edit));

        edit.InsertSnippetCommand.Execute("XIC(?)");
        Assert.Contains("XIC(?)", rung.Draft.Text, StringComparison.Ordinal);
        edit.Typing!.Completion.Look("Robot", 5);
        Assert.Contains(edit.Typing.Completion.Items, i => i.Text == "Robot_OK");
        edit.Typing.Completion.Look("Rack1_AENT:", 11);
        Assert.NotEmpty(edit.Typing.Completion.Items);

        // Half typed when it is saved, or another rung is picked: it is part of the rung.
        edit.Typing.Text = "Robot_OK";
        main.Develop.CommitPending();
        Assert.Contains("XIC(Robot_OK)", rung.Draft.Text, StringComparison.Ordinal);
        Assert.Contains("XIC(Robot_OK)", main.Routine!.Lines.Single(l => l.Location == 2).RungText!, StringComparison.Ordinal);
        edit.Type();
        edit.Typing!.Text = "Manual_Mode";
        rungs.Selected = rungs.Items[0];
        Assert.Contains("XIC(Manual_Mode)", rung.Draft.Text, StringComparison.Ordinal);
        Assert.True(rung.IsPlain);

        rungs.AddCommand.Execute(null);
        RungEditViewModel added = rungs.Selected!.Edit!;
        Assert.Equal(0, added.Selection.Start);
        Assert.Equal(0, added.Selection.Operand);
        added.Type("M");
        Assert.Equal("M", added.Typing!.Text);
    }

    [Fact]
    public void TheTextShowsOnBothTabsOnceAskedFor()
    {
        MainViewModel main = Opened();
        main.OpenSite(new FindingSite("MainProgram/Motors", null));
        main.EditHereCommand.Execute(main.Routine!.Lines[2]);
        main.RungEdit!.ToggleTextCommand.Execute(null);
        main.CancelRungEdit();
        main.Develop.Edit(main.Routine.Routine, 1);
        var rungs = ((LogicControl.App.ViewModels.Develop.IRungHost)main.Develop.Editor!).Rungs;
        Assert.True(rungs.Selected!.Edit!.IsTextShown);
        rungs.Selected.Edit.Text = "XIC(Robot_OK)OTE(Conveyor_Run);";
        Assert.Equal("XIC(Robot_OK)OTE(Conveyor_Run);", rungs.Selected.Draft.Text);
    }

    [Fact]
    public void ManyOpenRoutinesCloseTheOneLookedAtLongestAgo()
    {
        MainViewModel main = Opened();
        foreach (string name in Ladders(MainViewModel.MostOpenRoutines + 5))
        {
            main.OpenSite(new FindingSite(name, null));
        }

        Assert.InRange(main.OpenRoutines.Count, 1, MainViewModel.MostOpenRoutines);
        Assert.Equal(main.Routine!.Title, main.OpenRoutines.Single(r => r.IsCurrent).Title);
    }
}
