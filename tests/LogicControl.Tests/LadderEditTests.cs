using LogicControl.App.ViewModels;
using LogicControl.Core.Analysis;
using LogicControl.Core.Logic;
using Xunit;

namespace LogicControl.Tests;

/// <summary>Changing a rung on its drawing: what a click and a key pick, and what is left of the text around a change.</summary>
public class LadderEditTests
{
    // As Studio 5000 exports it, spaces before a branch's commas and all.
    private const string Rung = "XIC(Air)[XIC(Fan) ,XIC(Sim) ]XIC(Card)OTE(Clear);";

    private static LadderSelection Pick(string text, string item)
    {
        int at = text.IndexOf(item, StringComparison.Ordinal);
        return new(at, at + item.Length, item.StartsWith('[') ? -1 : 0);
    }

    private static LadderDiagram Draw(string text, double width = 900) =>
        LadderLayout.Arrange(LadderParser.Parse(text), s => s.Length * 8, minWidth: width);

    // ------------------------------------------------------------------ the text

    [Theory]
    [InlineData("XIC(Air)", "XIC(Air)XIO(?)[XIC(Fan) ,XIC(Sim) ]XIC(Card)OTE(Clear);")]
    [InlineData("XIC(Sim)", "XIC(Air)[XIC(Fan) ,XIC(Sim)XIO(?) ]XIC(Card)OTE(Clear);")]
    [InlineData("[XIC(Fan) ,XIC(Sim) ]", "XIC(Air)[XIC(Fan) ,XIC(Sim) ]XIO(?)XIC(Card)OTE(Clear);")]
    public void WhatIsPutInGoesBesideWhatIsPicked(string picked, string expected)
    {
        LadderChange change = LadderEdit.Insert(Rung, Pick(Rung, picked), "XIO(?);")!;
        Assert.Equal(expected, change.Text);
        Assert.Equal("XIO(?)", change.Text[change.Selection.Start..change.Selection.End]);
        Assert.Equal(0, change.Selection.Operand);
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("XIC(A);OTE(B);")]
    [InlineData("XIC(A)]")]
    [InlineData("")]
    public void OnlyLogicCanBePutIn(string logic) =>
        Assert.Null(LadderEdit.Insert(Rung, LadderSelection.Spot(0), logic));

    [Fact]
    public void ABranchGoesAroundWhatIsPickedAndItsNewLegIsFilled()
    {
        // The rung that was asked about: a branch around one contact, and something under it.
        LadderChange branch = LadderEdit.Branch(Rung, Pick(Rung, "XIC(Card)"))!;
        Assert.Equal("XIC(Air)[XIC(Fan) ,XIC(Sim) ][XIC(Card),]OTE(Clear);", branch.Text);
        Assert.True(branch.Selection.IsSpot);
        LadderChange filled = LadderEdit.Insert(branch.Text, branch.Selection, "XIC(Bypass)")!;
        Assert.Equal("XIC(Air)[XIC(Fan) ,XIC(Sim) ][XIC(Card),XIC(Bypass)]OTE(Clear);", filled.Text);

        LadderChange third = LadderEdit.AddLeg(filled.Text, filled.Selection)!;
        Assert.Contains("[XIC(Card),XIC(Bypass),]", third.Text, StringComparison.Ordinal);
        LadderChange middle = LadderEdit.AddLeg(filled.Text, Pick(filled.Text, "XIC(Card)"))!;
        Assert.Contains("[XIC(Card),,XIC(Bypass)]", middle.Text, StringComparison.Ordinal);
        Assert.Equal(filled.Text, LadderEdit.Delete(middle.Text, middle.Selection)!.Text);
        Assert.Null(LadderEdit.AddLeg(Rung, Pick(Rung, "XIC(Air)")));

        LadderChange empty = LadderEdit.Branch("OTE(B);", LadderSelection.Spot(0))!;
        Assert.Equal("[,]OTE(B);", empty.Text);
        Assert.Equal(1, empty.Selection.Start);
    }

    [Fact]
    public void DeletingLeavesAWireAndDeletingTheWireLeavesNoBranch()
    {
        LadderChange once = LadderEdit.Delete(Rung, Pick(Rung, "XIC(Sim)"))!;
        Assert.Equal("XIC(Air)[XIC(Fan) ,]XIC(Card)OTE(Clear);", once.Text);
        LadderChange twice = LadderEdit.Delete(once.Text, once.Selection)!;
        Assert.Equal("XIC(Air)XIC(Fan)XIC(Card)OTE(Clear);", twice.Text);
        Assert.Equal("XIC(Fan)", twice.Text[twice.Selection.Start..twice.Selection.End]);

        LadderChange top = LadderEdit.Delete(Rung, Pick(Rung, "XIC(Fan)"))!;
        Assert.Equal("XIC(Air)XIC(Sim)XIC(Card)OTE(Clear);", LadderEdit.Delete(top.Text, top.Selection)!.Text);
        Assert.Equal("XIC(Air)XIC(Card)OTE(Clear);", LadderEdit.Delete(Rung, Pick(Rung, "[XIC(Fan) ,XIC(Sim) ]"))!.Text);
        Assert.Equal(";", LadderEdit.Delete("OTE(B) ;", Pick("OTE(B) ;", "OTE(B)"))!.Text);
        Assert.Equal("OTE(B);", LadderEdit.Delete("[,]OTE(B);", LadderSelection.Spot(2))!.Text);
        Assert.Null(LadderEdit.Delete(Rung, LadderSelection.Spot(0)));
    }

    [Theory]
    [InlineData("Speed", "MOV( Speed ,Out[Idx]);")]
    [InlineData("Arr[A,B].X", "MOV( Arr[A,B].X ,Out[Idx]);")]
    [InlineData("", "MOV( ? ,Out[Idx]);")]
    [InlineData("A,B", null)]
    [InlineData("A)XIC(B", null)]
    [InlineData("(A", null)]
    public void AnOperandIsWrittenOnlyAsOneOperand(string value, string? expected) =>
        Assert.Equal(expected, LadderEdit.SetOperand("MOV( Old ,Out[Idx]);", new LadderSelection(0, 19, 0), value)?.Text);

    // ------------------------------------------------------------------ the diagram

    [Fact]
    public void EveryGapIsDrawnOnceAndCanBeClickedAndFilled()
    {
        foreach (string text in new[] { Rung, string.Empty, ";", "XIC(A)[XIC(B),,[XIC(C),]]OTE(D);", "[OTE(A),XIC(B)OTE(C)];", "XIC(A)TON(T,?,?);" })
        {
            LadderRung rung = LadderParser.Parse(text);
            LadderDiagram d = Draw(text);
            Assert.Equal(d.Spots.Count, d.Spots.Select(s => s.Position).Distinct().Count());
            foreach (LadderSpot s in d.Spots)
            {
                Assert.InRange(s.X, s.From, s.To + 14);
                Assert.True(LadderPlaces.IsOn(rung, LadderSelection.Spot(s.Position)));
                Assert.Equal(LadderSelection.Spot(s.Position), LadderPlaces.Pick(d, s.X, s.WireY));
                LadderChange change = LadderEdit.Insert(text, LadderSelection.Spot(s.Position), "XIC(New)")!;
                Assert.True(LadderParser.Parse(change.Text).IsValid);
                Assert.Equal(text, change.Text[..change.Selection.Start] + change.Text[change.Selection.End..]);
            }
        }
    }

    [Fact]
    public void AClickPicksTheTagTheBoxRowOrTheBranch()
    {
        const string text = "XIC(Air)[XIC(Fan) ,XIC(Sim) ]TON(T1,500,0);";
        LadderDiagram d = Draw(text);
        LadderElement sim = d.Elements.Single(e => e.Label == "Sim");
        Assert.Equal(Pick(text, "XIC(Sim)"), LadderPlaces.Pick(d, sim.Symbol.X + 5, sim.Symbol.Y - 8));
        LadderElement ton = d.Elements.Single(e => e.IsBox);
        Assert.Equal(1, LadderPlaces.Pick(d, ton.Symbol.X + 20, ton.Symbol.Y + ton.Rows[1].Top + 4)!.Value.Operand);
        Assert.Equal(-1, LadderPlaces.Pick(d, ton.Symbol.X + 20, ton.Symbol.Y + 4)!.Value.Operand);

        LadderBranchArea b = d.Branches.Single();
        Assert.Equal(Pick(text, "[XIC(Fan) ,XIC(Sim) ]"), LadderPlaces.Pick(d, b.Bounds.X, b.Bounds.CenterY));

        // The long wire up to the output is the gap in front of it.
        Assert.Equal(LadderSelection.Spot(text.IndexOf("TON", StringComparison.Ordinal)), LadderPlaces.Pick(d, ton.Bounds.X - 100, d.WireY + 3));
    }

    [Fact]
    public void ArrowsReachEverythingOnTheRung()
    {
        LadderRung rung = LadderParser.Parse(Rung);
        LadderDiagram d = Draw(Rung);
        var seen = new List<string>();
        for (LadderSelection? at = LadderSelection.Spot(0); at is { } s; at = LadderPlaces.Step(rung, d, s, LadderStep.Right))
        {
            seen.Add(s.IsSpot ? "." : Rung[s.Start..s.End]);
        }

        Assert.Equal([".", "XIC(Air)", ".", ".", "XIC(Fan)", ".", ".", "XIC(Card)", ".", "OTE(Clear)", "."], seen);

        LadderSelection down = LadderPlaces.Step(rung, d, Pick(Rung, "XIC(Fan)"), LadderStep.Down)!.Value;
        Assert.Equal(Pick(Rung, "XIC(Sim)"), down);
        Assert.Equal(Pick(Rung, "XIC(Fan)"), LadderPlaces.Step(rung, d, down, LadderStep.Up));
        Assert.Null(LadderPlaces.Step(rung, d, down, LadderStep.Down));

        // Off the end of the lower leg, back on the wire.
        LadderSelection end = LadderPlaces.Step(rung, d, down, LadderStep.Right)!.Value;
        Assert.Equal(LadderSelection.Spot(Rung.IndexOf("XIC(Card)", StringComparison.Ordinal)), LadderPlaces.Step(rung, d, end, LadderStep.Right));
    }

    [Fact]
    public void ShiftPicksThingsSideBySide()
    {
        LadderRung rung = LadderParser.Parse(Rung);
        LadderSelection both = LadderPlaces.Between(rung, Pick(Rung, "XIC(Air)"), Pick(Rung, "XIC(Sim)"));
        Assert.Equal("XIC(Air)[XIC(Fan) ,XIC(Sim) ]", Rung[both.Start..both.End]);
        LadderSelection legs = LadderPlaces.Between(rung, Pick(Rung, "XIC(Fan)"), Pick(Rung, "XIC(Sim)"));
        Assert.Equal("[XIC(Fan) ,XIC(Sim) ]", Rung[legs.Start..legs.End]);

        LadderSelection anchor = Pick(Rung, "XIC(Card)");
        LadderSelection left = LadderPlaces.Extend(rung, anchor, anchor, right: false);
        Assert.Equal("[XIC(Fan) ,XIC(Sim) ]XIC(Card)", Rung[left.Start..left.End]);
        LadderSelection back = LadderPlaces.Extend(rung, anchor, left, right: true);
        Assert.Equal("XIC(Card)", Rung[back.Start..back.End]);
        LadderSelection on = LadderPlaces.Extend(rung, anchor, back, right: true);
        Assert.Equal("XIC(Card)OTE(Clear)", Rung[on.Start..on.End]);
        Assert.Equal(on, LadderPlaces.Extend(rung, anchor, on, right: true));
    }

    // ------------------------------------------------------------------ on the Logic tab

    private static RungEditViewModel Edit(string? text = null)
    {
        var main = new MainViewModel();
        main.Load(Fixture.Line3Analysed);
        main.OpenSite(new FindingSite("MainProgram/Motors", null));
        main.EditHereCommand.Execute(main.Routine!.Lines[2]);
        RungEditViewModel edit = main.RungEdit!;
        if (text is not null)
        {
            edit.Text = text;
        }

        return edit;
    }

    private static void Enter(RungEditViewModel edit, string text)
    {
        edit.Typing!.Text = text;
        Assert.True(edit.FinishTyping(TypingEnd.Enter), edit.Message);
    }

    [Fact]
    public void AButtonPutsItWhereYouAreAndAsksForTheTag()
    {
        RungEditViewModel edit = Edit("XIC(Line_Running)XIC(Manual_Mode)OTE(Conveyor_Run);");
        Assert.False(edit.IsTextShown);
        edit.Select(Pick(edit.Text, "XIC(Line_Running)"));
        edit.InsertSnippetCommand.Execute("XIO(?)");
        Assert.Equal("XIC(Line_Running)XIO(?)XIC(Manual_Mode)OTE(Conveyor_Run);", edit.Text);

        // Names are found in the box as they are in the text.
        LadderTypingViewModel typing = edit.Typing!;
        Assert.Equal("?", typing.Text);
        typing.Completion.Look("Robot", 5);
        Assert.Equal((0, 5), (typing.Completion.Start, typing.Completion.Length));
        Assert.Contains(typing.Completion.Items, i => i.Text == "Robot_OK" && i.IsWhole);
        Enter(edit, "Robot_OK");
        Assert.Null(edit.Typing);
        Assert.Equal("XIC(Line_Running)XIO(Robot_OK)XIC(Manual_Mode)OTE(Conveyor_Run);", edit.Text);

        // The next one goes after it, or round it, without another click.
        edit.BranchCommand.Execute(null);
        edit.InsertSnippetCommand.Execute("XIC(?)");
        Enter(edit, "Manual_Mode");
        Assert.Equal("XIC(Line_Running)[XIO(Robot_OK),XIC(Manual_Mode)]XIC(Manual_Mode)OTE(Conveyor_Run);", edit.Text);

        // A condition with the output picked goes in front of it.
        edit.Select(Pick(edit.Text, "OTE(Conveyor_Run)"));
        edit.InsertSnippetCommand.Execute("XIC(?)");
        Assert.EndsWith("XIC(?)OTE(Conveyor_Run);", edit.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("xic Robot_OK", "XIC(Robot_OK)", false)]
    [InlineData("XIC", "XIC(?)", true)]
    [InlineData("XIC(Robot_OK", "XIC(Robot_OK)", false)]
    [InlineData("MOV Speed_Ref Step", "MOV(Speed_Ref,Step)", false)]
    [InlineData("CPT Step Step + 1", "CPT(Step,Step + 1)", false)]
    [InlineData("TON", "TON(?,1000,0)", true)]
    [InlineData("MOV Speed_Ref", "MOV(Speed_Ref,?)", true)]
    [InlineData("AFI", "AFI()", false)]
    [InlineData("XIC()", "XIC(?)", true)]
    public void AnInstructionIsTypedByName(string typed, string expected, bool asks)
    {
        RungEditViewModel edit = Edit("OTE(Conveyor_Run);");
        edit.Select(LadderSelection.Spot(0));
        edit.Type(typed[..1]);
        Assert.True(edit.Typing!.IsInstruction);
        Enter(edit, typed);
        Assert.Equal(expected + "OTE(Conveyor_Run);", edit.Text);
        Assert.Equal(asks, edit.Typing is not null);
    }

    [Fact]
    public void AfterTheInstructionItsTagsAreSuggested()
    {
        RungEditViewModel edit = Edit("OTE(Conveyor_Run);");
        edit.Select(LadderSelection.Spot(0));
        edit.TypeInstruction();
        CompletionViewModel list = edit.Typing!.Completion;
        list.Look("XI", 2);
        Assert.Contains(list.Items, i => i.Text == "XIC()");
        list.Look("XIC Rob", 7);
        Assert.Equal((4, 3), (list.Start, list.Length));
        Assert.Contains(list.Items, i => i.Text == "Robot_OK");
    }

    [Fact]
    public void WhatCannotGoInSaysSoAndIsDroppedWhenYouGoOn()
    {
        RungEditViewModel edit = Edit("XIC(Robot_OK)OTE(Conveyor_Run);");
        string before = edit.Text;
        edit.Select(Pick(edit.Text, "XIC(Robot_OK)"));
        edit.Type();
        Assert.Equal("Robot_OK", edit.Typing!.Text);
        Assert.False(edit.Typing.IsTouched);
        edit.Typing.Text = "A,B";
        Assert.False(edit.FinishTyping(TypingEnd.Enter));
        Assert.True(edit.HasMessage);
        Assert.NotNull(edit.Typing);

        edit.TypeInstruction();
        edit.Typing!.Text = "NOPE X";
        Assert.False(edit.FinishTyping(TypingEnd.Enter));
        Assert.Contains("NOPE", edit.Message, StringComparison.Ordinal);
        edit.KeepCommand.Execute(null);
        Assert.Equal(before, edit.Text);
        Assert.Null(edit.Typing);
    }

    [Fact]
    public void TabGoesThroughTheOperands()
    {
        RungEditViewModel edit = Edit("MOV(Speed_Ref,Step);");
        edit.Select(new LadderSelection(0, 19, 0));
        edit.Type();
        edit.FinishTyping(TypingEnd.Next);
        Assert.Equal("Step", edit.Typing!.Text);
        edit.FinishTyping(TypingEnd.Previous);
        Assert.Equal("Speed_Ref", edit.Typing!.Text);
        edit.CancelTyping();

        // Passing through changed nothing, so there is only the text to undo.
        edit.UndoCommand.Execute(null);
        Assert.False(edit.UndoCommand.CanExecute(null));
    }

    [Fact]
    public void UndoGoesBackThroughEveryChange()
    {
        RungEditViewModel edit = Edit();
        string start = edit.Text;
        edit.InsertSnippetCommand.Execute("XIC(?)");
        Enter(edit, "Manual_Mode");
        edit.Text += " ";
        edit.Text += " ";
        string end = edit.Text;
        int steps = 0;
        while (edit.UndoCommand.CanExecute(null))
        {
            edit.UndoCommand.Execute(null);
            steps++;
        }

        Assert.Equal(3, steps);
        Assert.Equal(start, edit.Text);
        while (edit.RedoCommand.CanExecute(null))
        {
            edit.RedoCommand.Execute(null);
        }

        Assert.Equal(end, edit.Text);
    }

    [Theory]
    [InlineData("XIC(?)", false)]
    [InlineData("XIC(?)", true)]
    [InlineData("TON(?,1000,0)", false)]
    public void DeleteRightAfterAddingTakesTheInstructionOutAgain(string added, bool back)
    {
        RungEditViewModel edit = Edit("XIC(Robot_OK)OTE(Conveyor_Run);");
        string before = edit.Text;
        edit.Select(Pick(before, "XIC(Robot_OK)"));
        edit.InsertSnippetCommand.Execute(added);
        Assert.NotNull(edit.Typing);
        Assert.True(edit.DeleteTyped(back));
        Assert.Null(edit.Typing);
        Assert.Equal(before, edit.Text);
        edit.UndoCommand.Execute(null);
        Assert.Contains(added, edit.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void DeleteInANameIsAboutItsLettersUntilNoneAreLeft()
    {
        RungEditViewModel edit = Edit("XIC(Robot_OK)OTE(Conveyor_Run);");
        edit.Select(Pick(edit.Text, "XIC(Robot_OK)"));
        edit.Type();
        Assert.False(edit.DeleteTyped(back: false));
        edit.Typing!.Text = string.Empty;
        Assert.False(edit.DeleteTyped(back: true));
        Assert.True(edit.DeleteTyped(back: false));
        Assert.Equal("OTE(Conveyor_Run);", edit.Text);

        // In the box for a new instruction there is nothing to take out.
        edit.TypeInstruction();
        Assert.False(edit.DeleteTyped(back: false));
    }

    [Fact]
    public void BackspaceTakesAnInstructionButOnlyPicksABranch()
    {
        RungEditViewModel edit = Edit(Rung);
        edit.Select(LadderSelection.Spot(Rung.IndexOf("XIC(Card)", StringComparison.Ordinal)));
        edit.Delete(back: true);
        Assert.Equal(Rung, edit.Text);
        Assert.Equal(Pick(Rung, "[XIC(Fan) ,XIC(Sim) ]"), edit.Selection);
        edit.Delete(back: true);
        Assert.Equal("XIC(Air)XIC(Card)OTE(Clear);", edit.Text);
        edit.Delete(back: true);
        Assert.Equal("XIC(Card)OTE(Clear);", edit.Text);

        edit.Select(Pick(edit.Text, "XIC(Card)"));
        string cut = edit.Copy()!;
        edit.ChangeTo("XIO");
        edit.Paste(cut);
        Assert.Equal("XIO(Card)XIC(Card)OTE(Clear);", edit.Text);
        edit.Paste("nothing");
        Assert.True(edit.HasMessage);
    }

    [Fact]
    public void TextThatCannotBeDrawnIsShownAndTheButtonsWorkAtItsCaret()
    {
        RungEditViewModel edit = Edit("XIC(A)OTE(B);");
        edit.SelectAtCaret(5);
        Assert.Equal(new LadderSelection(0, 6, 0), edit.Selection);
        edit.Text = "XIC(A)[OTE(B);";
        Assert.False(edit.CanEditLadder);
        Assert.True(edit.IsTextShown);
        edit.SelectAtCaret(6);
        edit.InsertSnippetCommand.Execute("XIO(?)");
        Assert.Equal("XIC(A)XIO(?)[OTE(B);", edit.Text);
        edit.Text = "XIC(A)OTE(B);";
        Assert.True(edit.CanEditLadder);
        Assert.True(edit.IsTextShown);
    }

    [Fact]
    public void AnEditStandsInThePlaceOfItsRungAndTheTextStaysAsYouLeftIt()
    {
        var main = new MainViewModel();
        main.Load(Fixture.Line3Analysed);
        main.OpenSite(new FindingSite("MainProgram/Motors", null));
        LogicLineViewModel line = main.Routine!.Lines[2];
        main.EditHereCommand.Execute(line);
        Assert.False(line.IsDrawn);
        main.RungEdit!.ToggleTextCommand.Execute(null);
        Assert.True(main.RungEdit!.IsTextShown);
        main.CancelRungEdit();
        Assert.True(line.IsDrawn);

        main.InsertBelowCommand.Execute(line);
        Assert.True(line.IsDrawn);
        Assert.True(main.RungEdit!.IsTextShown);

        // A new rung is a wire to start on, and what is half typed is kept with the rest.
        main.RungEdit.Type("X");
        main.RungEdit.Typing!.Text = "XIC Manual_Mode";
        main.KeepRungEdit();
        Assert.Equal("XIC(Manual_Mode);", main.Develop.Set.Routines.Single().Rungs[3].Text);
    }
}
