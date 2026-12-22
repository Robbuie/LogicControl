using System.Text;
using LogicControl.App.ViewModels;
using LogicControl.Core.Analysis;
using LogicControl.Core.Authoring;
using LogicControl.Core.L5x;
using LogicControl.Core.Logic;
using Xunit;

namespace LogicControl.Tests;

/// <summary>Which description an operand has, and where it goes on a rung.</summary>
public class DescriptionTests
{
    private const string Export = """
        <RSLogix5000Content SchemaRevision="1.0"><Controller Name="C">
        <DataTypes>
        <DataType Name="Drive"><Members>
          <Member Name="Ready" DataType="BIT"><Description>Drive ready</Description></Member>
          <Member Name="Speed" DataType="REAL"/>
        </Members></DataType>
        <DataType Name="Cell"><Members>
          <Member Name="Drives" DataType="Drive" Dimension="4"><Description>Cell drives</Description></Member>
        </Members></DataType>
        </DataTypes>
        <Modules>
        <Module Name="Local" ParentModule="Local"><Ports><Port Id="1" Address="0" Type="ICP" Upstream="false"/></Ports></Module>
        <Module Name="Inputs" ParentModule="Local" ParentModPortId="1"><Ports><Port Id="1" Address="1" Type="ICP" Upstream="true"/></Ports>
          <Communications><Connections><Connection Name="In"><InputTag><Comments>
            <Comment Operand=".DATA.3">Guard door closed</Comment><Comment Operand=".DATA.4">Air pressure OK</Comment>
          </Comments></InputTag></Connection></Connections></Communications></Module>
        </Modules>
        <AddOnInstructionDefinitions><AddOnInstructionDefinition Name="Valve"><Parameters>
          <Parameter Name="Open" DataType="BOOL" Usage="Input"><Description>Open it</Description></Parameter>
        </Parameters></AddOnInstructionDefinition></AddOnInstructionDefinitions>
        <Tags>
        <Tag Name="C1" TagType="Base" DataType="Cell"><Description>Cell one</Description>
          <Comments><Comment Operand=".Drives[2].Ready">Infeed ready</Comment></Comments></Tag>
        <Tag Name="Word" TagType="Base" DataType="DINT"><Description>Status word</Description>
          <Comments><Comment Operand=".5">Jam</Comment></Comments></Tag>
        <Tag Name="V1" TagType="Base" DataType="Valve"/>
        <Tag Name="Door" TagType="Alias" AliasFor="Local:1:I.Data.3"/>
        <Tag Name="Air" TagType="Alias" AliasFor="Local:1:I.Data.4"><Description>Plant air</Description></Tag>
        <Tag Name="First" TagType="Alias" AliasFor="C1.Drives[0]"><Description>First drive</Description></Tag>
        <Tag Name="Both" TagType="Base" DataType="DINT"><Description>Controller's</Description></Tag>
        <Tag Name="Bare" TagType="Base" DataType="DINT"/>
        </Tags>
        <Programs><Program Name="P" MainRoutineName="Main"><Tags>
        <Tag Name="Both" TagType="Base" DataType="DINT"><Description>Program's</Description></Tag>
        </Tags><Routines><Routine Name="Main" Type="RLL"><RLLContent><Rung Number="0"><Text>NOP();</Text></Rung></RLLContent></Routine></Routines></Program></Programs>
        </Controller></RSLogix5000Content>
        """;

    private static readonly LogicReferences Logic = Read();

    private static LogicReferences Read()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Export));
        return new LogicReferences(ProjectAnalysis.Analyse(L5xReader.Load(stream, "test")));
    }

    [Theory]
    [InlineData("C1", "Cell one")]
    [InlineData("C1.Drives[2].Ready", "Infeed ready")]
    [InlineData("c1.drives[1].ready", "Drive ready")]
    [InlineData("C1.Drives[Bare].Ready", "Drive ready")]
    [InlineData("C1.Drives[1].Speed", "Cell drives")]
    [InlineData("Word.5", "Jam")]
    [InlineData("Word.6", "Status word")]
    [InlineData("V1.Open", "Open it")]
    [InlineData("Local:1:I.Data.3", "Guard door closed")]
    [InlineData("Door", "Guard door closed")]
    [InlineData("Air", "Plant air")]
    [InlineData("First.Ready", "Drive ready")]
    [InlineData("First.Speed", "First drive")]
    [InlineData("Both", "Program's")]
    [InlineData("Bare", null)]
    [InlineData("Local:1:I.Data.9", null)]
    [InlineData("Undeclared", null)]
    [InlineData("10", null)]
    [InlineData("?", null)]
    [InlineData("(Word + 1) MOD 20", null)]
    public void TheNearestDescriptionIsTheOne(string operand, string? expected) =>
        Assert.Equal(expected, Logic.DescriptionOf(Logic.Routine("P/Main"), operand));

    private static double Seven(string text) => text.Length * 7;

    [Fact]
    public void AContactsDescriptionGetsRoomAboveItsLabelAndABoxesUnderItsRow()
    {
        LadderRung rung = LadderParser.Parse("XIC(A)[XIC(B),XIC(C)]MOV(A,D);");
        LadderDiagram plain = LadderLayout.Arrange(rung, Seven);
        LadderDiagram d = LadderLayout.Arrange(rung, Seven, descriptions: o => o == "D" ? null : $"What {o} is, said at some length so that it wraps");
        LadderMetrics m = LadderMetrics.Default;

        Assert.True(d.Height > plain.Height);
        Assert.All(d.Elements.Where(e => !e.IsBox), e =>
        {
            Assert.InRange(e.Description.Count, 2, 3);
            Assert.True(e.Symbol.Y - m.LabelHeight - e.Description.Count * m.DescriptionHeight >= e.Bounds.Y - 0.01);
        });

        // The lower leg's text stays clear of the leg above.
        Assert.True(d.Elements[2].Bounds.Y >= d.Elements[1].Bounds.Bottom);

        LadderElement box = d.Elements[3];
        Assert.NotNull(box.Rows[0].Description);
        Assert.Null(box.Rows[1].Description);
        Assert.Equal(box.Rows[0].Top + box.Rows[0].Height, box.Rows[1].Top);
        Assert.True(box.Rows[1].Top + box.Rows[1].Height <= box.Symbol.Height);
        Assert.All(plain.Elements, e => Assert.Empty(e.Description));
    }

    [Fact]
    public void ARoutineNameIsNotDescribedAsATag()
    {
        LadderDiagram d = LadderLayout.Arrange(LadderParser.Parse("JSR(Motors,1,Speed);"), Seven, descriptions: _ => "x");
        Assert.Null(d.Elements[0].Rows[0].Description);
        Assert.Equal("x", d.Elements[0].Rows[2].Description);
    }

    [Theory]
    [InlineData("Line\r\nup", "Line up")]
    [InlineData("Infeed conveyor is running", "Infeed|conveyor|is running")]
    [InlineData("One two three four five six seven eight", "One two|three four|five si...")]
    [InlineData("Supercalifragilistic", "Supercalif|ragilistic")]
    [InlineData("  ", "")]
    [InlineData(null, "")]
    public void DescriptionsWrapAndAreCutWithoutHidingThatTheyWere(string? text, string expected)
    {
        Assert.Equal(expected, string.Join('|', LadderLayout.Wrap(text, 10, 3, t => t.Length)));
    }

    [Fact]
    public void TheLogicTabWritesThemUntilTheyAreTurnedOff()
    {
        var main = new MainViewModel();
        main.Load(Fixture.Line3Analysed);
        main.OpenSite(new FindingSite("MainProgram/MainRoutine", null));
        Assert.Contains("Line is running", main.Descriptions!("Line_Running")!, StringComparison.Ordinal);

        // A tag that is only drafted so far has the draft's.
        int told = 0;
        main.PropertyChanged += (_, e) => told += e.PropertyName == nameof(MainViewModel.Descriptions) ? 1 : 0;
        main.Develop.Set.Tags.Add(new TagDraft { Name = "New_Bit", DataType = "BOOL", Description = "Mine" });
        main.Develop.EditRungs(main.Routine!.Routine, "Added a rung", r => r.Add(new("XIC(New_Bit)OTE(Seq_Done);")));
        Assert.Equal(1, told);
        Assert.Equal("Mine", main.Descriptions!("New_Bit"));

        main.ShowDescriptions = false;
        Assert.Null(main.Descriptions);
        Assert.Equal(2, told);
    }
}
