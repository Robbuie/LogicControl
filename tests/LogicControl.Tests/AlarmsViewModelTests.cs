using LogicControl.App.ViewModels;
using LogicControl.Core.Analysis;
using Xunit;

namespace LogicControl.Tests;

/// <summary>The Alarms tab over AlarmCell.L5X.</summary>
public class AlarmsViewModelTests
{
    private static AlarmsViewModel Open()
    {
        var vm = new AlarmsViewModel(() => Fixture.AlarmCellAnalysed);
        vm.Refresh();
        return vm;
    }

    [Fact]
    public void IdenticalProgramsAreShownOnceUnlessAskedFor()
    {
        AlarmsViewModel vm = Open();
        Assert.Contains(vm.Rows, r => r.Program == "RobotA" && r.SameAs == "RobotB");
        Assert.DoesNotContain(vm.Rows, r => r.Program == "RobotB");

        vm.ShowEveryProgram = true;
        Assert.Contains(vm.Rows, r => r.Program == "RobotB");
    }

    [Fact]
    public void UnassignedSlotsNothingSetsAreHiddenUnlessAskedFor()
    {
        AlarmsViewModel vm = Open();
        Assert.DoesNotContain(vm.Rows, r => r.Text == "Spare");
        Assert.Contains(vm.Rows, r => r.Text == "(Unassigned)"); // set by logic: shown, and a problem

        vm.ShowPlaceholders = true;
        Assert.Contains(vm.Rows, r => r.Text == "Spare");
    }

    [Fact]
    public void FiltersBySourceProblemsAndText()
    {
        AlarmsViewModel vm = Open();

        vm.Source = 2;
        Assert.All(vm.Rows, r => Assert.Equal(AlarmSource.Diagnostic, r.Entry.Source));
        Assert.Equal(5, vm.Rows.Count);

        vm.Source = 0;
        vm.OnlyProblems = true;
        Assert.Equal(
            new[] { "Conveyor EStop Pressed", "(Unassigned)", "Old Warning", "(no text)", "Old Air Diagnostic" },
            vm.Rows.Select(r => r.Text));

        vm.OnlyProblems = false;
        vm.Query = "faultreset";
        Assert.All(vm.Rows, r => Assert.Contains("FaultReset", r.SearchText, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, vm.Rows.Count); // Gate Open (held) and the comm diagnostic

        vm.ClearQueryCommand.Execute(null);
        Assert.Equal(string.Empty, vm.Query);
    }

    [Fact]
    public void TheHeaderCountsAlarmsNotSlots()
    {
        AlarmsViewModel vm = Open();
        int real = Fixture.AlarmCellAnalysed.Alarms.Entries.Count(e => !e.IsPlaceholder);
        Assert.Equal($"Alarms  {real}", vm.Header);
        Assert.True(vm.HasAlarms);

        var none = new AlarmsViewModel(() => Fixture.Line3Analysed);
        none.Refresh();
        Assert.Equal("Alarms", none.Header);
        Assert.Contains("No alarms found", none.Summary, StringComparison.Ordinal);
    }
}
