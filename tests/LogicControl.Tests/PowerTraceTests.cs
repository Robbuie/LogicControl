using System.Text;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;
using LogicControl.Core.Simulation;
using Xunit;

namespace LogicControl.Tests;

/// <summary>Why a bit is off or on: what is said, where it leads, and what is owned up to instead of guessed.</summary>
public class PowerTraceTests
{
    private static Simulator Sim(string tags, params string[] rungs) => Sim(tags, [], [], rungs);

    private static Simulator Sim(string tags, AoiInfo[] aois, RoutineInfo[] more, params string[] rungs) => new(new PlcProject
    {
        SourcePath = "test",
        Controller = new ControllerInfo { Name = "C" },
        AddOnInstructions = aois,
        Programs =
        [
            new ProgramInfo
            {
                Name = "P", MainRoutineName = "Main", Routines = [Ladder("Main", rungs), .. more],
                Tags = [.. tags.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t =>
                {
                    string[] p = t.TrimEnd(']').Split(':', '[');
                    return p[1].StartsWith('=')
                        ? new TagInfo { Name = p[0], Scope = "P", Kind = TagKind.Alias, AliasFor = t[(p[0].Length + 2)..] }
                        : new TagInfo { Name = p[0], Scope = "P", DataType = p[1], Dimensions = p.ElementAtOrDefault(2) };
                })],
            },
        ],
    });

    private static RoutineInfo Ladder(string name, params string[] rungs) => new()
    {
        Name = name, Owner = "P", Language = RoutineLanguage.Ladder, Rungs = [.. rungs.Select((r, i) => new RungInfo(i, r, null, null))],
    };

    private static AoiInfo Starter(params string[] logic) => new()
    {
        Name = "Starter",
        Parameters = [new TagInfo { Name = "Cmd", DataType = "BOOL", Usage = "Input", Required = true }, new TagInfo { Name = "Out", DataType = "BOOL", Usage = "Output", Required = true },
            new TagInfo { Name = "Fault", DataType = "BOOL", Usage = "InOut", Required = true }],
        CallParameters = [new TagInfo { Name = "Cmd", DataType = "BOOL", Usage = "Input", Required = true }, new TagInfo { Name = "Out", DataType = "BOOL", Usage = "Output", Required = true },
            new TagInfo { Name = "Fault", DataType = "BOOL", Usage = "InOut", Required = true }],
        Routines = [Ladder("Logic", logic) with { Owner = "Starter", OwnerIsAoi = true }],
    };

    private static void On(Simulator sim, params string[] tags)
    {
        foreach (string t in tags)
        {
            Assert.True(sim.Point(Ladder("Main"), t)!.TrySet("1"));
        }
    }

    private static TraceResult Why(Simulator sim, string operand, string routine = "Main") => sim.Why(Ladder(routine), operand)!;

    private static string[] Causes(TraceResult r) => [.. r.Causes.Select(c => c.Text)];

    private static string Tree(TraceResult r)
    {
        var sb = new StringBuilder();
        void Line(TraceStep s, int depth)
        {
            sb.Append(' ', depth * 2).Append(s.Text).Append(s.Detail.Length > 0 ? $" [{s.Detail}]" : string.Empty).Append(s.IsCause ? " <<" : string.Empty).Append('\n');
            foreach (TraceStep c in s.Children)
            {
                Line(c, depth + 1);
            }
        }

        Line(r.Root, 0);
        return sb.ToString();
    }

    [Fact]
    public void ItGoesBackThroughTheRungsToWhatNoLogicWrites()
    {
        Simulator sim = Sim("Start:BOOL Stop:BOOL Safe:BOOL Guard:BOOL Motor:BOOL",
            "XIC(Guard)OTE(Safe);", "[XIC(Start),XIC(Motor)]XIO(Stop)XIC(Safe)OTE(Motor);");
        On(sim, "Stop");
        TraceResult r = Why(sim, "Motor");
        Assert.Equal(
            """
            Motor is off
              Rung 1 of P/Main [OTE, so it follows its rung]
                Any one of these would do
                  Start is off [has to be on; no logic here writes it: an HMI, a message, another controller or a person does] <<
                  Motor is off [has to be on; see its other line here]
                Stop is on [has to be off; no logic here writes it: an HMI, a message, another controller or a person does] <<
                Safe is off [has to be on]
                  Rung 0 of P/Main [OTE, so it follows its rung]
                    Guard is off [has to be on; no logic here writes it: an HMI, a message, another controller or a person does] <<

            """.ReplaceLineEndings("\n"), Tree(r));
        Assert.Equal("Motor is off. It comes down to: Stop is on; Start is off; Guard is off.", r.Summary);
        Assert.Equal((1, "P/Main"), (r.Causes[0].Location, r.Causes[0].Routine!.QualifiedName));
        Assert.True(r.IsWhole);
    }

    [Fact]
    public void WhatIsOnIsExplainedByTheWayPowerTakes()
    {
        Simulator sim = Sim("A:BOOL B:BOOL C:BOOL M:BOOL", "[XIC(A),XIC(B)]XIO(C)OTE(M);");
        On(sim, "B", "M");
        Assert.Equal(["B is on", "C is off"], Causes(Why(sim, "M")));
    }

    [Fact]
    public void ALatchSaysWhatSetItOrThatItWasSetBefore()
    {
        Simulator sim = Sim("Set:BOOL Reset:BOOL L:BOOL", "XIC(Set)OTL(L);", "XIC(Reset)OTU(L);");
        Assert.Contains("Set is off", Causes(Why(sim, "L")));
        Assert.DoesNotContain("Reset is off", Causes(Why(sim, "L")));

        On(sim, "L");
        TraceResult kept = Why(sim, "L");
        Assert.Contains("turned on earlier", kept.Root.Detail, StringComparison.Ordinal);
        Assert.Equal(["Reset is off"], Causes(kept));

        On(sim, "Set");
        Assert.Equal(["Set is on", "Reset is off"], Causes(Why(sim, "L")));
    }

    [Fact]
    public void ATimerStillTimingIsTheReason()
    {
        Simulator sim = Sim("Run:BOOL T:TIMER Done:BOOL", "XIC(Run)TON(T,?,?);", "XIC(T.DN)OTE(Done);");
        Assert.True(sim.Point(Ladder("Main"), "T.PRE")!.TrySet("1000"));
        Assert.Equal(["Run is off"], Causes(Why(sim, "Done")));

        sim.Restart(null);
        Assert.True(sim.Point(Ladder("Main"), "T.PRE")!.TrySet("1000"));
        On(sim, "Run");
        for (int i = 0; i < 11; i++)
        {
            sim.Scan();
        }

        TraceResult r = Why(sim, "Done");
        Assert.Equal("Rung 0 of P/Main", r.Causes[0].Text);
        Assert.Contains("at 200 of ", r.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void AComparisonShowsItsValuesAndWhoWritesThem()
    {
        Simulator sim = Sim("Step:DINT Go:BOOL Ready:BOOL", "EQU(Step,10)OTE(Ready);", "XIC(Go)MOV(10,Step);");
        TraceStep cause = Assert.Single(Why(sim, "Ready").Causes);
        Assert.Equal("Step = 10 is not true", cause.Text);
        Assert.Equal("Step is 0", cause.Detail);
        Assert.Equal((1, "MOV writes Step, but not now"), (cause.Children[0].Location, cause.Children[0].Detail));
    }

    [Fact]
    public void ARoutineThatIsNotCalledIsTheReasonAndNotItsContacts()
    {
        Simulator sim = Sim("Auto:BOOL A:BOOL M:BOOL", [], [Ladder("Seq", "XIC(A)OTE(M);"), Ladder("Old", "OTL(A);")], "XIC(Auto)JSR(Seq,0);");
        On(sim, "A");
        Assert.Equal(["Auto is off"], Causes(Why(sim, "M", "Seq")));
        On(sim, "Auto");
        Assert.Equal("OTE; its rung is on now, so the next scan turns it on unless something else holds it", Why(sim, "M", "Seq").Root.Children[0].Detail);

        // Logic that never runs is shown, but it is not why: the bit is where the trail ends.
        TraceResult dead = Why(sim, "A", "Seq");
        Assert.Contains(dead.Root.All, s => s.Text == "nothing that is scheduled calls P/Old");
        Assert.Equal(["A is on"], Causes(dead));
    }

    [Fact]
    public void AnAliasAndAWordAreTheSameBit()
    {
        Simulator sim = Sim("Word:DINT Src:DINT Eye:=Word.3 In:=Local:1:I.Data.4 M:BOOL N:BOOL", "XIC(Eye)XIC(In)OTE(M);", "MOV(Src,Word);", "XIC(Word.2)OTE(N);", "XIC(M)OTE(Word.2);");
        TraceResult r = Why(sim, "M");
        Assert.Equal(["In is off", "Src.3 is off"], Causes(r).Order());
        Assert.Contains("Local:1:I.Data.4", r.Causes[0].Detail + r.Causes[1].Detail, StringComparison.Ordinal);

        // The coil on bit 2 is no writer of bit 3.
        Assert.DoesNotContain(r.Root.All, s => s.Location == 3);
        Assert.Contains(Why(sim, "N").Root.All, s => s.Location == 3);
    }

    [Fact]
    public void ItGoesIntoAnAddOnAndBackOutThroughItsOperands()
    {
        AoiInfo aoi = Starter("XIC(Cmd)XIO(Fault)OTE(Out);", "XIC(Cmd)XIO(Out)OTL(Fault);");
        Simulator sim = Sim("S1:Starter S2:Starter C1:BOOL C2:BOOL R1:BOOL R2:BOOL F1:BOOL F2:BOOL", [aoi], [],
            "Starter(S1,C1,R1,F1);", "Starter(S2,C2,R2,F2);");
        On(sim, "C1", "S1.Cmd", "F2");
        Assert.Contains("C2 is off", Causes(Why(sim, "R2")));
        TraceResult r = Why(sim, "R2");
        Assert.Contains(r.Root.All, s => s is { Instance: "S2", Text: "Cmd is off" });
        Assert.DoesNotContain(r.Root.All, s => s.Text.Contains("C1", StringComparison.Ordinal) || s.Instance == "S1");
        Assert.Contains(r.Root.All, s => s is { Text: "Fault is on", Instance: "S2" });

        // Asked from inside, it is the first call's.
        TraceResult inside = sim.Why(aoi.Routines[0], "Cmd")!;
        Assert.Equal(["C1 is on"], Causes(inside));
        Assert.Equal("S1", inside.Root.Instance);
    }

    [Fact]
    public void WhatCannotBeFollowedIsSaid()
    {
        RoutineInfo text = new() { Name = "Calc", Owner = "P", Language = RoutineLanguage.StructuredText, StructuredText = ["", "M := A;"] };
        Simulator sim = Sim("A:BOOL M:BOOL N:BOOL K:BOOL X:BOOL Arr:BOOL[32] I:DINT", [], [text], "JSR(Calc,0);", "XIC(M)AFI()OTE(N);", "XIC(A)ONS(X)OTL(K);", "XIC(A)OTE(Arr[I]);");
        TraceStep line = Assert.Single(Why(sim, "M").Causes);
        Assert.Equal(("Line 1 of P/Calc", 1), (line.Text, line.Location));
        Assert.Contains("AFI holds the rung off", Causes(Why(sim, "N")));
        Assert.Equal(["A is off"], Causes(Why(sim, "K")));
        On(sim, "A");
        Assert.Equal(["X lets it through for one scan only"], Causes(Why(sim, "K")));
        Assert.Contains(Why(sim, "Arr[0]").Root.Children, s => s.Location == 3);
        Assert.Empty(Why(sim, "Arr[5]").Root.Children);
        Assert.Null(sim.Why(Ladder("Main"), "I"));
        Assert.Null(sim.Why(Ladder("Main"), "Nobody"));
    }

    [Fact]
    public void AForceIsTheReason()
    {
        Simulator sim = Sim("A:BOOL M:BOOL", "XIC(A)OTE(M);");
        Assert.True(sim.Point(Ladder("Main"), "M")!.Force("1"));
        TraceResult r = Why(sim, "M");
        Assert.Equal("M is on: held on by a force in the test.", r.Summary);
    }

    [Fact]
    public void AskingChangesNothing()
    {
        Simulator sim = Sim("A:BOOL X:BOOL T:TIMER M:BOOL", "XIC(A)ONS(X)TON(T,?,?)OTE(M);");
        On(sim, "A");
        string Values() => string.Join(',', new[] { "A", "X", "T.ACC", "T.EN", "M" }.Select(t => sim.Point(Ladder("Main"), t)!.Text));
        string before = Values();
        Why(sim, "M");
        Why(sim, "X");
        Assert.Equal(before, Values());
        Assert.Equal(0, sim.Scans);
    }

    [Fact]
    public void TheSampleProjectIsTracedWhole()
    {
        PlcProject project = Fixture.Line3Analysed.Project;
        var sim = new Simulator(project);
        foreach (RoutineInfo routine in project.AllRoutines)
        {
            foreach (string operand in routine.Rungs.SelectMany(r => RungParser.Parse(r.Text)).SelectMany(i => i.Operands).Distinct())
            {
                if (sim.Point(routine, operand) is { IsBool: true })
                {
                    TraceResult r = sim.Why(routine, operand)!;
                    Assert.True(r.IsWhole);
                    Assert.NotEmpty(r.Causes);
                }
            }
        }

        TraceResult run = sim.Why(project.AllRoutines.First(r => r.QualifiedName == "MainProgram/Motors"), "VFD_101:O.Start")!;
        Assert.Contains("E_Stop_OK is off", run.Causes.Select(c => c.Text));
        Assert.Contains("VFD_101:I.Ready is off", run.Causes.Select(c => c.Text));
    }
}
