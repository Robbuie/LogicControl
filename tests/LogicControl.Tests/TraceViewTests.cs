using LogicControl.App.ViewModels;
using LogicControl.Core.Analysis;
using LogicControl.Core.Logic;
using Xunit;

namespace LogicControl.Tests;

/// <summary>"Why is this off?" on the Logic tab.</summary>
public class TraceViewTests
{
    private static MainViewModel Open(string routine = "MainProgram/Motors")
    {
        var main = new MainViewModel();
        main.Load(Fixture.Line3Analysed);
        main.OpenSite(new FindingSite(routine, null));
        return main;
    }

    private static IEnumerable<TraceRowViewModel> All(IEnumerable<TraceRowViewModel> rows) => rows.SelectMany(r => All(r.Children).Prepend(r));

    [Fact]
    public async Task WithoutATestItGoesByTheExportsValuesAndSaysSo()
    {
        MainViewModel main = Open();
        main.FollowCommand.Execute(new LadderTarget(null, "Conveyor_Run"));
        Assert.True(main.References.IsOpen);

        await main.WhyAsync(null);
        Assert.True(main.Trace.IsOpen);
        Assert.False(main.References.IsOpen);
        Assert.True(main.IsLogicPaneOpen);
        Assert.StartsWith("Conveyor_Run is off. It comes down to: ", main.Trace.Summary, StringComparison.Ordinal);
        Assert.Contains("saved in the export", main.Trace.Basis, StringComparison.Ordinal);
        Assert.False(main.Test.IsOn);
        Assert.True(main.Develop.Set.IsEmpty);

        // The cross-reference takes its place back.
        main.FollowCommand.Execute(new LadderTarget(null, "Line_Running"));
        Assert.False(main.Trace.IsOpen);
        Assert.True(main.IsLogicPaneOpen);
        main.References.IsOpen = false;
        Assert.False(main.IsLogicPaneOpen);
    }

    [Fact]
    public async Task ALineGoesToItsRungAndBackComesBack()
    {
        MainViewModel main = Open();
        await main.WhyAsync("Line_Running");
        TraceRowViewModel cause = All(main.Trace.Rows).First(r => r.Text == "Local:1:I.Data.0 is off");
        Assert.True(cause.IsCause);
        Assert.Equal("MainProgram/MainRoutine, rung 1", cause.Where);

        main.GoToTraceCommand.Execute(cause);
        Assert.Equal("MainProgram/MainRoutine", main.Routine!.Title);
        Assert.Equal(1, main.SelectedLine!.Location);
        Assert.True(main.Trace.IsOpen);
        main.BackCommand.Execute(null);
        Assert.Equal("MainProgram/Motors", main.Routine!.Title);

        // Into the Add-On that a call runs.
        await main.WhyAsync("Local:2:O.Data.0");
        TraceRowViewModel inside = All(main.Trace.Rows).First(r => r.Step.Routine!.OwnerIsAoi && r.Step.Location >= 0);
        main.GoToTrace(inside);
        Assert.Equal("Motor_Ctrl/Logic", main.Routine!.Title);
    }

    [Fact]
    public async Task APausedTestKeepsItUpToDate()
    {
        MainViewModel main = Open();
        await main.Test.StartAsync();
        await main.WhyAsync("Conveyor_Run");
        Assert.StartsWith("In the test, at ", main.Trace.Basis, StringComparison.Ordinal);
        Assert.Contains("Manual_Mode is off", main.Trace.Summary, StringComparison.Ordinal);

        main.FollowCommand.Execute(new LadderTarget(null, "Manual_Mode"));
        Assert.DoesNotContain("Manual_Mode is off", main.Trace.Summary, StringComparison.Ordinal);
        main.Test.ScanCommand.Execute(null);
        Assert.StartsWith("Conveyor_Run is on", main.Trace.Summary, StringComparison.Ordinal);
        Assert.True(main.Trace.IsOpen);
    }

    [Fact]
    public async Task WhatIsNotABitIsSaidAndAnotherProjectClosesIt()
    {
        MainViewModel main = Open();
        await main.WhyAsync("RunTimer");
        Assert.Contains("is not a bit", main.Trace.Summary, StringComparison.Ordinal);
        Assert.Empty(main.Trace.Rows);

        await main.WhyAsync("Manual_Mode");
        Assert.NotEmpty(main.Trace.Rows);
        main.Load(Fixture.Line3Analysed);
        Assert.False(main.Trace.IsOpen);
        Assert.Empty(main.Trace.Rows);
        Assert.False(main.Trace.AgainCommand.CanExecute(null));
    }

    [Fact]
    public async Task ItIsAboutTheEditedLogic()
    {
        MainViewModel main = Open();
        LogicLineViewModel line = main.Routine!.Lines[2];
        Assert.Equal("XIC(Line_Running)OTE(Conveyor_Run);", line.RungText);
        main.ToggleHeldFalseCommand.Execute(line);
        await main.WhyAsync("Conveyor_Run");
        Assert.Contains("AFI holds the rung off", main.Trace.Summary, StringComparison.Ordinal);
    }
}
