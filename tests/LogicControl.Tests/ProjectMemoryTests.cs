using System.Text.Json;
using LogicControl.Core.Analysis;
using LogicControl.Core.Assistant;
using LogicControl.Core.Authoring;
using Xunit;

namespace LogicControl.Tests;

/// <summary>
/// Notes the assistant keeps per controller and program, so a new chat about Line3_PLC starts
/// from what was worked out before.
/// </summary>
public sealed class ProjectMemoryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lc-memory-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private sealed class Host(ProjectMemory memory, bool withProject = true) : IToolHost
    {
        public ProjectAnalysis? Analysis { get; } = withProject ? Fixture.Line3Analysed : null;

        public DevelopmentSet Drafts { get; } = new();

        public bool CanOpenProjects => false;

        public ProjectMemory? Memory => memory;

        public List<string> Notices { get; } = [];

        public string? OpenProject(string path) => "no";

        public void DraftsChanged(string summary)
        {
        }

        public void MemoryChanged(string summary) => Notices.Add(summary);
    }

    private static JsonElement Input(object value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public void NotesAreKeptPerControllerAndProgramAndSurviveARestart()
    {
        var memory = new ProjectMemory(_folder);
        memory.Add("Line3_PLC", null, "Line 3 is the case packer line.", [], MemoryAuthor.User);
        memory.Add("Line3_PLC", "MainProgram", "Motors routine runs the infeed conveyors.", [], MemoryAuthor.Claude);
        memory.Add("Line3_PLC", "Fast", "Fast is the reject gate.", [], MemoryAuthor.Claude);
        memory.Add("RobotCell", null, "Fanuc R-30iB.", [], MemoryAuthor.Claude);

        var reopened = new ProjectMemory(_folder);

        // Names are case-insensitive, as everywhere in Logix.
        Assert.Equal(3, reopened.NotesFor("LINE3_plc").Count);
        List<MemoryNote> main = reopened.NotesFor("Line3_PLC", "mainprogram").ToList();
        Assert.Equal(2, main.Count);
        Assert.Contains("Line 3 is the case packer line.", main.Select(n => n.Text));
        Assert.Contains("Motors routine runs the infeed conveyors.", main.Select(n => n.Text));
        Assert.Single(reopened.NotesFor("RobotCell"));
        Assert.Empty(reopened.NotesFor("SomeOtherPLC"));
    }

    [Fact]
    public void SavingTheSameNoteTwiceKeepsOneAndForgettingRemovesIt()
    {
        var memory = new ProjectMemory(_folder);
        MemoryNote first = memory.Add("Line3_PLC", "Fast", "Reject gate", [], MemoryAuthor.Claude);
        MemoryNote again = memory.Add("line3_plc", "FAST", "  reject   GATE ", [], MemoryAuthor.Claude);

        Assert.Equal(first.Id, again.Id);
        Assert.Single(memory.NotesFor("Line3_PLC"));

        Assert.True(memory.Remove("Line3_PLC", first.Id));
        Assert.False(memory.Remove("Line3_PLC", first.Id));
        Assert.Empty(new ProjectMemory(_folder).NotesFor("Line3_PLC"));
    }

    [Fact]
    public void WithoutAFolderNothingIsWritten()
    {
        var memory = new ProjectMemory(null);
        memory.Add("Line3_PLC", null, "In memory only.", [], MemoryAuthor.User);

        Assert.Single(memory.NotesFor("Line3_PLC"));
        Assert.False(Directory.Exists(_folder));
    }

    [Fact]
    public void ADamagedFileIsReadAsNoNotes()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "line3_plc.json"), "{ not json");

        Assert.Empty(new ProjectMemory(_folder).NotesFor("Line3_PLC"));
    }

    [Fact]
    public void ANoteIsFlaggedWhenWhatItRefersToIsNoLongerInTheExport()
    {
        var memory = new ProjectMemory(_folder);
        MemoryNote fine = memory.Add("Line3_PLC", "MainProgram", "ok", ["Line_Running", "MainProgram/Motors", "Line_Running.Something"], MemoryAuthor.Claude);
        MemoryNote gone = memory.Add("Line3_PLC", "MainProgram", "stale", ["Old_Tag", "MainProgram/OldRoutine", "line_running"], MemoryAuthor.Claude);
        MemoryNote noProgram = memory.Add("Line3_PLC", "Retired", "was here", [], MemoryAuthor.Claude);

        Assert.Empty(ProjectMemory.Missing(fine, Fixture.Line3));
        Assert.Equal(["Old_Tag", "MainProgram/OldRoutine"], ProjectMemory.Missing(gone, Fixture.Line3));
        Assert.Equal(["program Retired"], ProjectMemory.Missing(noProgram, Fixture.Line3));
    }

    [Fact]
    public void TheToolsSaveReadAndForgetForTheOpenController()
    {
        var host = new Host(new ProjectMemory(_folder));
        var tools = new LogicTools(host);

        ToolResult empty = tools.Execute("memory_read", Input(new { }));
        Assert.False(empty.IsError, empty.Text);
        Assert.Contains("Nothing remembered for Line3_PLC", empty.Text);

        ToolResult saved = tools.Execute("memory_save", Input(new { note = "Motors drives the infeed conveyors M101-M104.", program = "MainProgram", refers_to = new[] { "MainProgram/Motors" } }));
        Assert.False(saved.IsError, saved.Text);
        Assert.False(saved.ChangedDrafts);
        Assert.Single(host.Notices);
        Assert.Contains("Line3_PLC/MainProgram", host.Notices[0]);

        tools.Execute("memory_save", Input(new { note = "Old_Tag is the HMI reset.", refers_to = "[\"Old_Tag\"]" }));

        ToolResult read = tools.Execute("memory_read", Input(new { }));
        Assert.Contains("#1 [MainProgram] Motors drives the infeed conveyors M101-M104.", read.Text);
        Assert.Contains("#2 [controller] Old_Tag is the HMI reset.", read.Text);
        Assert.Contains("may be out of date: Old_Tag", read.Text);

        // Replacing a note is one step: the old one goes, the new one is saved.
        ToolResult replaced = tools.Execute("memory_save", Input(new { note = "Reset_PB is the HMI reset.", replaces = 2 }));
        Assert.False(replaced.IsError, replaced.Text);
        read = tools.Execute("memory_read", Input(new { }));
        Assert.DoesNotContain("Old_Tag", read.Text);
        Assert.Contains("Reset_PB is the HMI reset.", read.Text);

        ToolResult forgot = tools.Execute("memory_forget", Input(new { id = 1 }));
        Assert.False(forgot.IsError, forgot.Text);
        Assert.True(tools.Execute("memory_forget", Input(new { id = 1 })).IsError);
        Assert.DoesNotContain("Motors drives", tools.Execute("memory_read", Input(new { })).Text);
    }

    [Fact]
    public void TheToolsRefuseWhatTheyCannotKeep()
    {
        var tools = new LogicTools(new Host(new ProjectMemory(_folder)));

        Assert.True(tools.Execute("memory_save", Input(new { note = "   " })).IsError);
        Assert.True(tools.Execute("memory_save", Input(new { note = new string('x', ProjectMemory.MaxNoteLength + 1) })).IsError);
        Assert.True(tools.Execute("memory_save", Input(new { note = "x", program = "NoSuchProgram" })).IsError);

        var closed = new LogicTools(new Host(new ProjectMemory(_folder), withProject: false));
        ToolResult noProject = closed.Execute("memory_save", Input(new { note = "x" }));
        Assert.True(noProject.IsError);
        Assert.Contains("per controller", noProject.Text);
    }

    [Fact]
    public void AHostWithoutMemoryDoesNotOfferTheTools()
    {
        Assert.DoesNotContain("memory_save", string.Join(' ', LogicTools.DefinitionsFor(canOpenProjects: false, hasMemory: false).Select(d => d.Name)));
        Assert.Contains("memory_save", LogicTools.DefinitionsFor(canOpenProjects: false, hasMemory: true).Select(d => d.Name));
    }

    [Fact]
    public void TheSummaryForAChatListsTheProgramsNotesFirstAndStaysShort()
    {
        var memory = new ProjectMemory(_folder);
        memory.Add("Line3_PLC", "Fast", "Fast is the reject gate.", [], MemoryAuthor.Claude);
        memory.Add("Line3_PLC", null, "Line 3 is the case packer line.", [], MemoryAuthor.User);
        for (int i = 0; i < 60; i++)
        {
            memory.Add("Line3_PLC", "MainProgram", $"Note number {i} about the main program, padded out to look like a real note.", [], MemoryAuthor.Claude);
        }

        string summary = ProjectMemory.Summary(memory.NotesFor("Line3_PLC"), Fixture.Line3, focusProgram: "Fast");

        Assert.True(summary.IndexOf("reject gate", StringComparison.Ordinal) < summary.IndexOf("case packer", StringComparison.Ordinal));
        Assert.True(summary.Length <= ProjectMemory.SummaryChars + 200, summary.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("more - memory_read", summary);
        Assert.Equal(string.Empty, ProjectMemory.Summary([], Fixture.Line3, null));
    }
}
