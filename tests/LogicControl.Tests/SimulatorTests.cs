using System.Text;
using LogicControl.Core.Authoring;
using LogicControl.Core.L5x;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;
using LogicControl.Core.Simulation;
using Xunit;

namespace LogicControl.Tests;

/// <summary>Running logic offline: what each instruction does over a few scans, and what is left out rather than guessed.</summary>
public class SimulatorTests
{
    /// <summary>One program whose main routine is these rungs. Tags are "Name:TYPE" or "Name:TYPE[10]".</summary>
    private static Simulator Run(string tags, params string[] rungs) => Run(tags, [], [], rungs);

    private static Simulator Run(string tags, AoiInfo[] aois, RoutineInfo[] more, params string[] rungs)
    {
        var sim = new Simulator(Project(tags, aois, more, rungs));
        sim.Restart(null);
        return sim;
    }

    private static PlcProject Project(string tags, AoiInfo[] aois, RoutineInfo[] more, params string[] rungs) => new()
    {
        SourcePath = "test",
        Controller = new ControllerInfo { Name = "C" },
        AddOnInstructions = aois,
        DataTypes = [new DataTypeInfo { Name = "UDT_Part", Members = [new("Id", "DINT", 0, null), new("Bad", "BOOL", 0, null), new("Dims", "REAL", 3, null)] }],
        Programs = [new ProgramInfo { Name = "P", MainRoutineName = "Main", Tags = Tags(tags), Routines = [Ladder("Main", rungs), .. more] }],
    };

    private static List<TagInfo> Tags(string tags) => [.. tags.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t =>
    {
        string[] p = t.TrimEnd(']').Split(':', '[');
        return new TagInfo { Name = p[0], Scope = "P", DataType = p[1], Dimensions = p.ElementAtOrDefault(2) };
    })];

    private static RoutineInfo Ladder(string name, params string[] rungs) => new()
    {
        Name = name, Owner = "P", Language = RoutineLanguage.Ladder, Rungs = [.. rungs.Select((r, i) => new RungInfo(i, r, null, null))],
    };

    private static RoutineInfo MainOf(Simulator sim) => Ladder("Main");

    private static string? Get(Simulator sim, string tag) => sim.Point(MainOf(sim), tag)?.Text;

    private static void Set(Simulator sim, string tag, string value) => Assert.True(sim.Point(MainOf(sim), tag)!.TrySet(value));

    private static void Scan(Simulator sim, int times = 1)
    {
        for (int i = 0; i < times; i++)
        {
            sim.Scan();
        }

        Assert.Null(sim.Fault);
    }

    // ------------------------------------------------------------------ bits and power

    [Fact]
    public void ASealInHoldsUntilItIsStopped()
    {
        Simulator sim = Run("Start:BOOL Stop:BOOL Motor:BOOL", "[XIC(Start),XIC(Motor)]XIO(Stop)OTE(Motor);");
        Scan(sim);
        Assert.Equal("0", Get(sim, "Motor"));
        Set(sim, "Start", "1");
        Scan(sim);
        Set(sim, "Start", "0");
        Scan(sim, 3);
        Assert.Equal("1", Get(sim, "Motor"));
        Set(sim, "Stop", "1");
        Scan(sim);
        Assert.Equal("0", Get(sim, "Motor"));
    }

    [Fact]
    public void PowerIsKnownAtEveryPointTheDrawingHas()
    {
        const string text = "XIC(A)[XIC(B),XIC(C)[XIC(D),]]OTE(E);";
        Simulator sim = Run("A:BOOL B:BOOL C:BOOL D:BOOL E:BOOL", text);
        Set(sim, "A", "1");
        Set(sim, "C", "1");
        Scan(sim);
        SimRungState state = sim.StateOf("P/Main", 0, text)!;
        Assert.True(state.Scanned);

        LadderRung rung = LadderParser.Parse(text);
        LadderDiagram d = LadderLayout.Arrange(rung, s => s.Length * 7, minWidth: 900);
        Power Out(string tag) => state.At(d.Elements.Single(e => e.Label == tag).NetOut);
        Assert.Equal((Power.On, Power.Off, Power.On, Power.Off, Power.On), (Out("A"), Out("B"), Out("C"), Out("D"), Out("E")));
        Assert.All(d.Elements, e => Assert.InRange(e.NetOut, 1, LadderNets.CountIn(rung.Root) - 1));
        Assert.Equal(LadderNets.CountIn(rung.Root) - 1, d.Elements.Single(e => e.Label == "E").NetOut);
        Assert.Contains(d.Wires, w => w.Net == LadderNets.CountIn(rung.Root) - 1);
        Assert.Null(sim.StateOf("P/Main", 0, "XIC(A)OTE(E);"));
    }

    [Fact]
    public void AOneShotFiresOnceAndNotOnTheFirstScan()
    {
        Simulator sim = Run("A:BOOL S:BOOL N:DINT", "XIC(A)ONS(S)ADD(N,1,N);");
        Scan(sim);
        Set(sim, "A", "1");
        Scan(sim, 5);
        Assert.Equal("1", Get(sim, "N"));

        // On when the test starts: armed by the prescan, as in a controller.
        sim = Run("A:BOOL S:BOOL N:DINT", "XIO(A)ONS(S)ADD(N,1,N);");
        Scan(sim, 3);
        Assert.Equal("0", Get(sim, "N"));
    }

    [Fact]
    public void EdgesHaveOutputsForOneScan()
    {
        Simulator sim = Run("A:BOOL S1:BOOL S2:BOOL Up:BOOL Down:BOOL", "XIC(A)OSR(S1,Up);", "XIC(A)OSF(S2,Down);");
        var seen = new StringBuilder();
        foreach (string a in new[] { "0", "1", "1", "0", "0" })
        {
            Set(sim, "A", a);
            Scan(sim);
            seen.Append(Get(sim, "Up")).Append(Get(sim, "Down")).Append(' ');
        }

        Assert.Equal("00 10 00 01 00 ", seen.ToString());
    }

    [Fact]
    public void TheFirstScanBitIsOnForOneScan()
    {
        Simulator sim = Run("N:DINT", "XIC(S:FS)ADD(N,1,N);");
        Scan(sim, 4);
        Assert.Equal("1", Get(sim, "N"));
    }

    // ------------------------------------------------------------------ timers and counters

    [Fact]
    public void TimersKeepTheTestsOwnTime()
    {
        Simulator sim = Run("A:BOOL On:TIMER Off:TIMER Keep:TIMER", "XIC(A)TON(On,100,0);", "XIC(A)TOF(Off,100,0);", "XIC(A)RTO(Keep,100,0);");
        sim.ScanMs = 20;
        Scan(sim);
        Assert.Equal("0", Get(sim, "Off.DN"));
        Set(sim, "A", "1");
        Scan(sim, 3);
        Assert.Equal(("40", "1", "0"), (Get(sim, "On.ACC"), Get(sim, "On.TT"), Get(sim, "On.DN")));
        Assert.Equal(("0", "1"), (Get(sim, "Off.ACC"), Get(sim, "Off.DN")));
        Scan(sim, 3);
        Assert.Equal(("100", "0", "1"), (Get(sim, "On.ACC"), Get(sim, "On.TT"), Get(sim, "On.DN")));
        Set(sim, "A", "0");
        Scan(sim, 3);
        Assert.Equal(("0", "0"), (Get(sim, "On.ACC"), Get(sim, "On.DN")));
        Assert.Equal(("40", "1", "1"), (Get(sim, "Off.ACC"), Get(sim, "Off.TT"), Get(sim, "Off.DN")));
        Assert.Equal(("100", "1", "0"), (Get(sim, "Keep.ACC"), Get(sim, "Keep.DN"), Get(sim, "Keep.EN")));
        Scan(sim, 3);
        Assert.Equal(("0", "0"), (Get(sim, "Off.DN"), Get(sim, "Off.TT")));
    }

    [Fact]
    public void CountersCountEdgesAndReset()
    {
        Simulator sim = Run("A:BOOL R:BOOL C:COUNTER", "XIC(A)CTU(C,2,0);", "XIC(R)RES(C);");
        foreach (string a in new[] { "1", "0", "1", "1", "0" })
        {
            Set(sim, "A", a);
            Scan(sim);
        }

        // The first one is held back: the prescan sets .CU so a rung already true does not count.
        Assert.Equal(("1", "0"), (Get(sim, "C.ACC"), Get(sim, "C.DN")));
        Set(sim, "A", "1");
        Scan(sim);
        Assert.Equal(("2", "1"), (Get(sim, "C.ACC"), Get(sim, "C.DN")));
        Set(sim, "A", "0");
        Set(sim, "R", "1");
        Scan(sim);
        Assert.Equal(("0", "0", "2"), (Get(sim, "C.ACC"), Get(sim, "C.DN"), Get(sim, "C.PRE")));
    }

    // ------------------------------------------------------------------ numbers

    [Theory]
    [InlineData("MOV(2.5,I);", "I", "2")]
    [InlineData("MOV(3.5,I);", "I", "4")]
    [InlineData("MOV(65665,S);", "S", "-127")]
    [InlineData("DIV(7,2,I);", "I", "3")]
    [InlineData("DIV(7,2,R);", "R", "3.5")]
    [InlineData("DIV(7,0,I);", "I", "7")]
    [InlineData("DIV(7,0,R);", "R", "1.$")]
    [InlineData("ADD(2147483647,1,I);", "I", "-2147483648")]
    [InlineData("CPT(I,(2 + 3) * 4 - 10 MOD 4);", "I", "18")]
    [InlineData("CPT(R,1 / 4 + 2 ** 3);", "R", "8.25")]
    [InlineData("CPT(I,-3 + ABS(-5));", "I", "2")]
    [InlineData("CPT(I,16#0F AND 6 OR 1);", "I", "7")]
    [InlineData("AND(16#FF0F,16#00FF,I);", "I", "15")]
    [InlineData("MOV(-1,S)AND(S,16#FFFF,I);", "I", "255")]
    [InlineData("MOV(16#FFFF_FFFF,I);", "I", "-1")]
    [InlineData("MOV(240,I)BTD(5,0,I,8,4);", "I", "1520")]
    [InlineData("MOV(255,I)MVM(0,16#0F,I);", "I", "240")]
    [InlineData("TOD(1234,I)FRD(I,I);", "I", "1234")]
    [InlineData("SQR(17,I);", "I", "4")]
    [InlineData("CMP(R < 1.5)MOV(9,I);", "I", "9")]
    [InlineData("LIM(10,5,1)MOV(9,I);", "I", "0")]
    [InlineData("LIM(10,12,1)MOV(9,I);", "I", "9")]
    [InlineData("MOV(3,X)MOV(8,Arr[X + 1]);", "Arr[4]", "8")]
    [InlineData("MOV(3,X)OTL(I.[X]);", "I", "8")]
    [InlineData("MOV(1,Part.Dims[2]);", "Part.Dims[2]", "1.0")]
    public void ArithmeticIsLogixs(string rung, string tag, string expected)
    {
        Simulator sim = Run("I:DINT S:SINT R:REAL X:DINT Arr:DINT[10] Part:UDT_Part", rung);
        Scan(sim);
        Assert.Empty(sim.Issues());
        Assert.Equal(expected, Get(sim, tag));
    }

    // ------------------------------------------------------------------ files

    [Fact]
    public void CopiesAndFillsWholeElements()
    {
        Simulator sim = Run("Q:UDT_Part[5] One:UDT_Part D:DINT[2] B:SINT[8]",
            "MOV(7,One.Id)OTL(One.Bad)COP(One,Q[1],1)COP(Q[0],Q[1],3);", "COP(D[0],B[0],8);", "FLL(0,Q[3],2);");
        Set(sim, "D[1]", "258");
        Scan(sim);
        Assert.Empty(sim.Issues());
        Assert.Equal(("0", "7", "1", "0"), (Get(sim, "Q[1].Id"), Get(sim, "Q[2].Id"), Get(sim, "Q[2].Bad"), Get(sim, "Q[3].Id")));
        Assert.Equal(("2", "1"), (Get(sim, "B[4]"), Get(sim, "B[5]")));
    }

    [Fact]
    public void AFifoTracksParts()
    {
        Simulator sim = Run("In:BOOL Out:BOOL Id:DINT Got:DINT Q:DINT[4] C:CONTROL", "XIC(In)FFL(Id,Q[0],C,?,?);", "XIC(Out)FFU(Q[0],Got,C,?,?);");
        Set(sim, "C.LEN", "3");
        foreach (string id in new[] { "11", "12", "13", "14" })
        {
            Set(sim, "In", "0");
            Scan(sim);
            Set(sim, "Id", id);
            Set(sim, "In", "1");
            Scan(sim, 2);
        }

        Assert.Equal(("3", "1", "0"), (Get(sim, "C.POS"), Get(sim, "C.DN"), Get(sim, "Q[3]")));
        Set(sim, "Out", "1");
        Scan(sim, 2);
        Assert.Equal(("11", "12", "2", "0"), (Get(sim, "Got"), Get(sim, "Q[0]"), Get(sim, "C.POS"), Get(sim, "C.DN")));
    }

    [Fact]
    public void ABitShiftMovesAcrossWords()
    {
        Simulator sim = Run("A:BOOL B:BOOL W:DINT[2] C:CONTROL", "XIC(A)BSL(W[0],C,B,40);");
        Set(sim, "C.LEN", "40");
        Set(sim, "W[0]", "16#8000_0000");
        Set(sim, "B", "1");
        Set(sim, "A", "1");
        Scan(sim, 3);
        Assert.Equal(("1", "1", "0"), (Get(sim, "W[0]"), Get(sim, "W[1]"), Get(sim, "C.UL")));
    }

    // ------------------------------------------------------------------ program flow

    [Fact]
    public void SubroutinesTakeAndReturnValues()
    {
        Simulator sim = Run("Go:BOOL In:DINT Out:DINT", [], [Ladder("Double", "SBR(X);", "MUL(X,2,X)RET(X);", "MOV(99,X);")], "XIC(Go)JSR(Double,1,In,Out);");
        Assert.Contains("X is not declared", string.Join(' ', sim.Issues().Select(i => i.Text)), StringComparison.Ordinal);

        sim = Run("Go:BOOL In:DINT Out:DINT X:DINT", [], [Ladder("Double", "SBR(X);", "MUL(X,2,X)RET(X);", "MOV(99,X);")], "XIC(Go)JSR(Double,1,In,Out);");
        Set(sim, "In", "21");
        Scan(sim);
        Assert.Equal("0", Get(sim, "Out"));
        Assert.False(sim.StateOf("P/Double", 1, "MUL(X,2,X)RET(X);")!.Scanned);
        Set(sim, "Go", "1");
        Scan(sim);
        Assert.Equal(("42", "42"), (Get(sim, "Out"), Get(sim, "X")));
        Assert.True(sim.StateOf("P/Double", 1, "MUL(X,2,X)RET(X);")!.Scanned);
        Assert.False(sim.StateOf("P/Double", 2, "MOV(99,X);")!.Scanned);
    }

    [Fact]
    public void JumpsSkipRungsAndZonesTurnThemOff()
    {
        Simulator sim = Run("Skip:BOOL Zone:BOOL A:BOOL B:BOOL C:BOOL", "XIC(Skip)JMP(Past);", "OTE(A);", "LBL(Past)XIC(Zone)MCR();", "OTE(B);", "MCR();", "OTE(C);");
        Set(sim, "Zone", "1");
        Scan(sim);
        Assert.Equal(("1", "1", "1"), (Get(sim, "A"), Get(sim, "B"), Get(sim, "C")));
        Set(sim, "A", "0");
        Set(sim, "Skip", "1");
        Set(sim, "Zone", "0");
        Scan(sim);
        Assert.Equal(("0", "0", "1"), (Get(sim, "A"), Get(sim, "B"), Get(sim, "C")));
    }

    [Fact]
    public void WhatWouldFaultAControllerStopsTheTest()
    {
        Simulator sim = Run("X:DINT Arr:DINT[10]", "MOV(1,Arr[X]);");
        Scan(sim);
        Set(sim, "X", "10");
        sim.Scan();
        Assert.Contains("P/Main rung 0", sim.Fault, StringComparison.Ordinal);
        Assert.Contains("index 10", sim.Fault, StringComparison.Ordinal);

        sim = Run("X:DINT", "LBL(Top)ADD(X,1,X);", "JMP(Top);");
        sim.Scan();
        Assert.Contains("never ends", sim.Fault, StringComparison.Ordinal);
    }

    [Fact]
    public void PeriodicTasksRunOnTheirOwnTime()
    {
        PlcProject p = Project("N:DINT", [], [], "ADD(N,1,N);") with
        {
            Tasks = [new TaskInfo { Name = "T", Type = "PERIODIC", RateMs = 100, ScheduledPrograms = ["P"] }],
        };
        var sim = new Simulator(p) { ScanMs = 20 };
        sim.Restart(null);
        Scan(sim, 10);
        Assert.Equal("2", Get(sim, "N"));
    }

    // ------------------------------------------------------------------ Add-Ons

    private static TagInfo Parameter(string name, string type, string usage, bool required = true) =>
        new() { Name = name, Scope = "Hold", DataType = type, Usage = usage, Required = required };

    /// <summary>Counts scans while it is on, latches Out, and adds one to an array it is given.</summary>
    private static AoiInfo Hold(params string[] logic)
    {
        TagInfo[] call = [Parameter("In", "BOOL", "Input"), Parameter("Out", "BOOL", "Output"), Parameter("Log", "DINT", "InOut") with { Dimensions = "3" }];
        return new AoiInfo
        {
            Name = "Hold",
            Parameters = [Parameter("EnableIn", "BOOL", "Input", false), Parameter("EnableOut", "BOOL", "Output", false), .. call,
                Parameter("Total", "DINT", "Output", false) with { Kind = TagKind.Alias, AliasFor = "Count" }],
            CallParameters = call,
            LocalTags = [new TagInfo { Name = "Count", Scope = "Hold", DataType = "DINT" }],
            Routines = [new RoutineInfo { Name = "Logic", Owner = "Hold", OwnerIsAoi = true, Language = RoutineLanguage.Ladder, Rungs = [.. logic.Select((r, i) => new RungInfo(i, r, null, null))] }],
        };
    }

    [Fact]
    public void EachInstanceOfAnAddOnHasItsOwnData()
    {
        const string rung = "XIC(In)OTL(Out)ADD(Count,1,Count)ADD(Log[1],1,Log[1]);";
        AoiInfo aoi = Hold(rung);
        Simulator sim = Run("On:BOOL A:BOOL B:BOOL QA:BOOL QB:BOOL H1:Hold H2:Hold L:DINT[3]", [aoi], [],
            "XIC(On)Hold(H1,A,QA,L);", "Hold(H2,B,QB,L);");
        Assert.Empty(sim.Issues());
        Set(sim, "A", "1");
        Set(sim, "B", "1");
        Scan(sim);
        Assert.Equal("0", Get(sim, "QA"));
        Assert.Equal("1", Get(sim, "H1.In"));
        Set(sim, "On", "1");
        Scan(sim, 3);
        Assert.Equal(("1", "1", "3", "4", "7"), (Get(sim, "QA"), Get(sim, "QB"), Get(sim, "H1.Total"), Get(sim, "H2.Count"), Get(sim, "L[1]")));

        // The logic shows one instance at a time.
        RoutineInfo logic = aoi.Routines[0];
        Assert.Equal(["H1", "H2"], sim.InstancesOf("Hold"));
        Assert.Equal("3", sim.Point(logic, "Count")!.Text);
        sim.ShowInstance("Hold", "H2");
        Assert.Equal("4", sim.Point(logic, "Count")!.Text);
        Assert.True(sim.StateOf("Hold/Logic", 0, rung)!.IsOn(RungParser.Parse(rung)[0]));
    }

    [Fact]
    public void AnAddOnCanBeTestedOnItsOwn()
    {
        AoiInfo aoi = Hold("XIC(In)ADD(Count,1,Count);");
        Simulator sim = Run("X:DINT", [aoi], [], "NOP();");
        sim.Choose(SimScope.Routine, aoi.Routines[0]);
        sim.Restart(null);
        sim.Scan();
        Assert.True(sim.Point(aoi.Routines[0], "In")!.Toggle());
        sim.Scan();
        sim.Scan();
        Assert.Null(sim.Fault);
        Assert.Equal("2", sim.Point(aoi.Routines[0], "Count")!.Text);
    }

    // ------------------------------------------------------------------ not guessing

    [Fact]
    public void WhatIsNotSimulatedIsMarkedAndNotGuessed()
    {
        Simulator sim = Run("A:BOOL M:BOOL N:DINT D:DINT Q:DINT[4] C:CONTROL",
            "XIC(A)GSV(Module,X,EntryStatus,D)OTE(M);",
            "SQI(Q[0],16#FF,N,C,?,?)[OTE(A),XIO(A)MOV(5,N)];",
            "XIC(Nowhere)OTE(M);");
        Set(sim, "A", "1");
        Set(sim, "D", "44");
        Scan(sim);
        Assert.Equal(("1", "44"), (Get(sim, "M"), Get(sim, "D")));

        // Past an unknown condition nothing is written either way.
        Assert.Equal(("1", "0"), (Get(sim, "A"), Get(sim, "N")));
        Assert.Equal(["GSV", "SQI", "XIC"], sim.Issues().Select(i => i.Text[..3]));
        Assert.Equal([0, 1, 2], sim.Issues().Select(i => i.Rung));
        SimRungState state = sim.StateOf("P/Main", 1, "SQI(Q[0],16#FF,N,C,?,?)[OTE(A),XIO(A)MOV(5,N)];")!;
        Assert.Equal(Power.Unknown, state.At(1));
        Assert.Equal(Power.Unknown, state.At(2));
    }

    [Fact]
    public void ARungWithAMistakeIsNotRun()
    {
        Simulator sim = Run("A:BOOL", "XIO(A)[OTE(A);");
        Scan(sim);
        Assert.Equal("0", Get(sim, "A"));
        Assert.Contains("mistake", Assert.Single(sim.Issues()).Text, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ forces and edits

    [Fact]
    public void AForceHoldsAgainstTheLogic()
    {
        Simulator sim = Run("A:BOOL W:DINT N:DINT", "OTE(A)OTE(W.3)OTE(W.4)ADD(N,1,N);");
        sim.Point(MainOf(sim), "A")!.Force("0");
        sim.Point(MainOf(sim), "W.3")!.Force("0");
        sim.Point(MainOf(sim), "N")!.Force("5");
        Scan(sim, 2);
        Assert.Equal(("0", "16", "5"), (Get(sim, "A"), Get(sim, "W"), Get(sim, "N")));
        Assert.Equal(3, sim.Memory.ForceCount);
        Assert.False(sim.Point(MainOf(sim), "W.4")!.IsForced);
        sim.Memory.ReleaseAll();
        Scan(sim);
        Assert.Equal(("1", "24", "6"), (Get(sim, "A"), Get(sim, "W"), Get(sim, "N")));
    }

    [Fact]
    public void AnEditGoesOnFromWhereTheTestIs()
    {
        var sim = new Simulator(Project("A:BOOL N:DINT T:TIMER", [], [], "ADD(N,1,N);"));
        sim.Restart(null);
        Scan(sim, 4);
        sim.Point(MainOf(sim), "A")!.Force("1");
        sim.Change(new DevelopmentSet
        {
            Tags = [new TagDraft("Extra", "TIMER", program: "P")],
            Routines = [new RoutineDraft { Name = "Main", Program = "P", Rungs = [new RungDraft("XIC(A)ADD(N,10,N)TON(Extra,40,0);")] }],
        });
        Scan(sim, 3);
        Assert.Empty(sim.Issues());
        Assert.Equal(("34", "40", "1"), (Get(sim, "N"), Get(sim, "Extra.PRE"), Get(sim, "Extra.DN")));
        Assert.True(sim.Point(MainOf(sim), "A")!.IsForced);
    }

    // ------------------------------------------------------------------ exports

    [Fact]
    public void AWholeExportRunsAndSaysWhatItLeavesOut()
    {
        var sim = new Simulator(Fixture.Line3, null, ExportValues.Read(Fixture.PathOf("Line3.L5X")));
        sim.Restart(null);
        RoutineInfo motors = Fixture.Line3.AllRoutines.Single(r => r.QualifiedName == "MainProgram/Motors");
        foreach (string input in new[] { "Local:1:I.Data.0", "E_Stop_OK", "VFD_101:I.Ready" })
        {
            sim.Point(motors, input)!.Toggle();
        }

        Scan(sim, 3);
        Assert.Equal("1", sim.Point(motors, "Local:1:I.Data.15")!.Text);
        Assert.Equal("1", sim.Point(motors, "Line_Running")!.Text);
        Assert.Equal("1", sim.Point(motors, "VFD_101:O.Start")!.Text);
        Assert.Equal("3", sim.Point(motors, "Step")!.Text);
        List<string> left = [.. sim.Issues().Select(i => i.Text[..3])];
        Assert.Equal(["JSR", "MSG", "GSV"], left);
        Assert.Contains("only ladder", sim.Issues()[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void StartsFromTheExportsValues()
    {
        const string xml = """
            <RSLogix5000Content><Controller Name="C">
            <DataTypes><DataType Name="Rec" Family="NoFamily"><Members>
              <Member Name="Speed" DataType="REAL" Dimension="0"/><Member Name="On" DataType="BIT" Dimension="0"/><Member Name="Steps" DataType="INT" Dimension="2"/></Members></DataType></DataTypes>
            <Modules><Module Name="Local" CatalogNumber="1756-L83E" ParentModule="Local"><Ports><Port Id="1" Address="0" Type="ICP" Upstream="false"/></Ports></Module>
            <Module Name="In1" CatalogNumber="1756-IB16" ParentModule="Local"><Ports><Port Id="1" Address="3" Type="ICP" Upstream="true"/></Ports>
              <Communications><Connections><Connection Name="S"><InputTag><Data Format="Decorated"><Structure DataType="AB:1756_DI:I:0">
              <DataValueMember Name="Fault" DataType="DINT" Radix="Binary" Value="2#0000_0000_0000_0000_0000_0000_0000_0000"/>
              <DataValueMember Name="Data" DataType="DINT" Radix="Binary" Value="2#0000_0000_0000_0000_0000_0000_0000_0101"/></Structure></Data></InputTag></Connection></Connections></Communications></Module></Modules>
            <Tags>
            <Tag Name="N" TagType="Base" DataType="DINT"><Data Format="L5K"><![CDATA[9]]></Data><Data Format="Decorated"><DataValue DataType="DINT" Value="-12"/></Data></Tag>
            <Tag Name="T" TagType="Base" DataType="TIMER"><Data Format="Decorated"><Structure DataType="TIMER"><DataValueMember Name="PRE" DataType="DINT" Value="5000"/><DataValueMember Name="ACC" DataType="DINT" Value="12"/></Structure></Data></Tag>
            <Tag Name="Msg" TagType="Base" DataType="STRING"><Data Format="String" Length="5"><![CDATA['It$'s$0A']]></Data></Tag>
            <Tag Name="R" TagType="Base" DataType="Rec" Dimensions="2"><Data Format="Decorated"><Array DataType="Rec" Dimensions="2">
              <Element Index="[0]"><Structure DataType="Rec"><DataValueMember Name="Speed" DataType="REAL" Value="1.5"/></Structure></Element>
              <Element Index="[1]"><Structure DataType="Rec"><DataValueMember Name="Speed" DataType="REAL" Value="2.5e+001"/><DataValueMember Name="On" DataType="BOOL" Value="1"/>
                <ArrayMember Name="Steps" DataType="INT" Dimensions="2"><Element Index="[0]" Value="16#00ff"/><Element Index="[1]" Value="7"/></ArrayMember></Structure></Element></Array></Data></Tag>
            </Tags>
            <Programs><Program Name="P"><Tags><Tag Name="N" TagType="Base" DataType="SINT"><Data Format="Decorated"><DataValue DataType="SINT" Value="3"/></Data></Tag></Tags><Routines/></Program></Programs>
            </Controller></RSLogix5000Content>
            """;
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        var sim = new Simulator(L5xReader.Load(new MemoryStream(bytes), "x"), null, ExportValues.Read(new MemoryStream(bytes)));
        RoutineInfo inP = Ladder("Main");
        string? At(string tag) => sim.Point(inP, tag)?.Text;
        Assert.Equal(("3", "5000", "'It's\n'"), (At("N"), At("T.PRE"), At("Msg")));
        Assert.Equal("-12", sim.Point(null, "N")!.Text);
        Assert.Equal(("25.0", "1", "255", "7"), (At("R[1].Speed"), At("R[1].On"), At("R[1].Steps[0]"), At("R[1].Steps[1]")));
        Assert.Equal(("1", "0", "5"), (At("Local:3:I.Data.0"), At("Local:3:I.Data.1"), At("Local:3:I.Data")));
        Assert.Null(sim.Point(inP, "Local:3:I.Nothing"));
    }
}
