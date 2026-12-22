using LogicControl.App.ViewModels;
using LogicControl.Core.Analysis;
using LogicControl.Core.Logic;
using LogicControl.Core.Simulation;
using Xunit;

namespace LogicControl.Tests;

/// <summary>The Logic tab's test mode, from the clicks down.</summary>
public class TestModeTests
{
    private static async Task<MainViewModel> Testing(string routine = "MainProgram/Motors")
    {
        var main = new MainViewModel();
        main.Load(Fixture.Line3Analysed);
        main.OpenSite(new FindingSite(routine, null));
        await main.Test.StartAsync();
        Assert.True(main.Test.IsOn);
        return main;
    }

    private static void Click(MainViewModel main, string operand) => main.FollowCommand.Execute(new LadderTarget(null, operand));

    private static string? Now(MainViewModel main, string operand) => main.Test.PointOf(operand)?.Text;

    [Fact]
    public async Task ItStartsPausedOnTheExportsValuesAndLeavesNothingBehind()
    {
        MainViewModel main = await Testing();
        Assert.False(main.Test.IsRunning);
        Assert.Null(main.Test.Message);
        Assert.StartsWith("Paused", main.Test.Status, StringComparison.Ordinal);
        Assert.NotNull(main.Test.Live);

        main.Test.ScanCommand.Execute(null);
        Click(main, "Manual_Mode");
        main.Test.IsOn = false;
        Assert.Null(main.Test.Live);
        Assert.True(main.Develop.Set.IsEmpty);
        Assert.Null(main.Test.PointOf("Manual_Mode"));

        // Without a test a click cross-references, as before.
        Click(main, "Manual_Mode");
        Assert.True(main.References.IsOpen);
    }

    [Fact]
    public async Task ClickingAContactTurnsItsBitOverAndPowerFollows()
    {
        MainViewModel main = await Testing();
        LogicLineViewModel rung = main.Routine!.Lines[3];
        Instruction coil = RungParser.Parse(rung.RungText!)[1];
        main.Test.ScanCommand.Execute(null);
        Assert.False(main.Test.Live!.StateOf(rung)!.IsOn(coil));

        int tick = main.Test.Tick;
        Click(main, "Manual_Mode");
        Assert.True(main.Test.Tick > tick);
        Assert.False(main.References.IsOpen);
        Assert.Contains("Logic writes it", main.Test.Message, StringComparison.Ordinal);
        main.Test.ScanCommand.Execute(null);
        SimRungState state = main.Test.Live.StateOf(rung)!;
        Assert.True(state.Scanned);
        Assert.True(state.IsOn(coil));
        Assert.Equal(Power.On, state.At(LadderNets.CountIn(LadderParser.Parse(rung.RungText).Root) - 1));
    }

    [Fact]
    public async Task ANumberIsTypedInTheWatchListAndStaysInView()
    {
        MainViewModel main = await Testing();
        bool asked = false;
        main.Test.ValueWanted += (_, _) => asked = true;
        Click(main, "Speed_Ref");
        Click(main, "Speed_Ref");
        WatchRowViewModel row = Assert.Single(main.Test.Watched);
        Assert.True(asked);
        Assert.Same(row, main.Test.SelectedWatch);

        row.Value = "abc";
        Assert.Contains("not a value", main.Test.Message, StringComparison.Ordinal);
        row.Value = "41.5";
        Assert.Equal("41.5", row.Value);

        main.OpenSite(new FindingSite("MainProgram/Comms", null));
        Assert.Equal("41.5", row.Value);

        main.Test.NewWatch = "Nothing_By_This_Name";
        main.Test.AddWatchCommand.Execute(null);
        Assert.Single(main.Test.Watched);
        main.Test.RemoveWatchCommand.Execute(row);
        Assert.Empty(main.Test.Watched);
    }

    [Fact]
    public async Task ATypedValueIsNotOverwrittenWhileItIsTyped()
    {
        MainViewModel main = await Testing();
        main.Test.Watch("Step");
        WatchRowViewModel row = main.Test.Watched[0];
        int told = 0;
        row.PropertyChanged += (_, e) => told += e.PropertyName == nameof(WatchRowViewModel.Value) ? 1 : 0;
        row.IsEditing = true;
        main.Test.ScanCommand.Execute(null);
        Assert.Equal(0, told);
        row.IsEditing = false;
        main.Test.ScanCommand.Execute(null);
        Assert.Equal(1, told);
    }

    [Fact]
    public async Task AForceHoldsAgainstTheLogicUntilReleased()
    {
        MainViewModel main = await Testing();
        main.Test.Force("Conveyor_Run", "1");
        main.Test.ScanCommand.Execute(null);
        Assert.Equal("1", Now(main, "Conveyor_Run"));
        Assert.Equal(1, main.Test.ForceCount);
        Assert.True(main.Test.HasForces);

        main.Test.ReleaseForcesCommand.Execute(null);
        main.Test.ScanCommand.Execute(null);
        Assert.Equal("0", Now(main, "Conveyor_Run"));
        Assert.False(main.Test.HasForces);

        // A restart drops them, and the button that counts them hears of it.
        main.Test.Force("Conveyor_Run", "1");
        int told = 0;
        main.Test.PropertyChanged += (_, e) => told += e.PropertyName == nameof(TestViewModel.HasForces) ? 1 : 0;
        main.Test.RestartCommand.Execute(null);
        Assert.False(main.Test.HasForces);
        Assert.Equal(1, told);
    }

    [Fact]
    public async Task RunningKeepsRealTimeAndPauseStopsIt()
    {
        MainViewModel main = await Testing();
        main.Test.Advance(1000);
        Assert.Contains(" 0 scans", main.Test.Status, StringComparison.Ordinal);
        main.Test.RunCommand.Execute(null);
        Assert.Equal("Pause", main.Test.RunText);
        Assert.False(main.Test.ScanCommand.CanExecute(null));
        main.Test.Advance(50);
        main.Test.Advance(50);
        Assert.Contains(" 5 scans", main.Test.Status, StringComparison.Ordinal);
        main.Test.RunCommand.Execute(null);
        main.Test.Advance(1000);
        Assert.Contains(" 5 scans", main.Test.Status, StringComparison.Ordinal);
        main.Test.RestartCommand.Execute(null);
        Assert.Contains(" 0 scans", main.Test.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEditIsRunAtOnceWithTheTagsAsTheyWere()
    {
        MainViewModel main = await Testing();
        Click(main, "Manual_Mode");
        main.Test.ScanCommand.Execute(null);
        Assert.Equal("1", Now(main, "Conveyor_Run"));

        main.EditHereCommand.Execute(main.Routine!.Lines[3]);
        main.RungEdit!.Text = "XIO(Manual_Mode)OTE(Conveyor_Run);";
        main.RungEdit.KeepCommand.Execute(null);
        Assert.Equal("1", Now(main, "Manual_Mode"));
        main.Test.ScanCommand.Execute(null);
        Assert.Equal("0", Now(main, "Conveyor_Run"));

        // A rung added above moves the rest: each still shows its own state.
        main.InsertAboveCommand.Execute(main.Routine!.Lines[0]);
        main.RungEdit!.Text = "XIC(Manual_Mode)OTE(Robot_OK);";
        main.RungEdit.KeepCommand.Execute(null);
        main.Test.ScanCommand.Execute(null);
        Assert.All(main.Routine!.Lines.Where(l => !l.IsRemoved), l => Assert.True(main.Test.Live!.StateOf(l)!.Scanned));

        // The original is not what runs, so it is drawn plain and says so.
        main.ShowOriginal = true;
        Assert.All(main.Routine!.Lines, l => Assert.Null(main.Test.Live!.StateOf(l)));
        Assert.Contains("own version", main.Test.NotScanned, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LogicNothingCallsSaysSoAndCanBeRunByItself()
    {
        MainViewModel main = await Testing("MainProgram/OldLogic");
        main.Test.ScanCommand.Execute(null);
        Assert.Contains("did not run this routine", main.Test.NotScanned, StringComparison.Ordinal);

        main.Test.Scope = (int)SimScope.Routine;
        main.Test.ScanCommand.Execute(null);
        Assert.Null(main.Test.NotScanned);
        Assert.Contains("OldLogic", main.Test.Status, StringComparison.Ordinal);

        // It keeps running that routine while others are looked at, whatever else is changed.
        main.OpenSite(new FindingSite("MainProgram/Motors", null));
        main.Test.ScanMs = 100;
        Assert.Contains("OldLogic", main.Test.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhatIsLeftOutIsListedAndGoneTo()
    {
        MainViewModel main = await Testing();
        main.Test.ScanCommand.Execute(null);
        SimIssue message = main.Test.Issues.Single(i => i.Routine == "MainProgram/Comms" && i.Rung == 0);
        Assert.Contains(main.Test.Issues, i => i.Text.Contains("GSV", StringComparison.Ordinal));

        main.GoToIssueCommand.Execute(message);
        Assert.Equal("MainProgram/Comms", main.Routine!.Title);
        Assert.True(main.Routine.Lines[0].IsHighlighted);
    }

    [Fact]
    public async Task AnAddOnShowsTheDataOfTheCallThatIsPicked()
    {
        MainViewModel main = await Testing();
        main.Test.ScanCommand.Execute(null);
        Instruction call = RungParser.Parse(main.Routine!.Lines[4].RungText!)[0];
        main.FollowCommand.Execute(new LadderTarget(call, null));
        Assert.True(main.Test.HasInstances);
        Assert.Contains("M101", Assert.Single(main.Test.Instances), StringComparison.Ordinal);
        Assert.Equal(main.Test.Instances[0], main.Test.Instance);
        Assert.NotNull(Now(main, "Sealed"));
    }

    [Fact]
    public async Task ClosingOrTurningOffWhileItStartsLeavesItOff()
    {
        var main = new MainViewModel();
        main.Load(Fixture.Line3Analysed);
        main.OpenSite(new FindingSite("MainProgram/Motors", null));
        Task starting = main.Test.StartAsync();
        Assert.True(main.Test.IsStarting || starting.IsCompleted);
        main.CloseCommand.Execute(null);
        await starting;
        Assert.False(main.Test.IsOn);
        Assert.False(main.Test.ToggleCommand.CanExecute(null));
    }
}
