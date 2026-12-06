using LogicControl.Core.Authoring;
using LogicControl.Core.L5x;
using LogicControl.Core.Model;
using Xunit;

namespace LogicControl.Tests;

/// <summary>
/// Writing drafts into the open export itself: a checked backup first, the export replaced only by
/// a file that read back, and nothing changed when any step fails.
/// </summary>
public sealed class ProjectWriterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lc-writer-" + Guid.NewGuid().ToString("N"));

    public ProjectWriterTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string CopyOfLine3()
    {
        string path = Path.Combine(_root, "Line3.L5X");
        File.Copy(Fixture.PathOf("Line3.L5X"), path, overwrite: true);
        return path;
    }

    private ProjectBackups Backups => new(Path.Combine(_root, "backups"));

    private static DevelopmentSet AlarmDrafts(string program) => LogicTemplates.Find("alarm")!.Generate(new TemplateRequest
    {
        Instances = ["AL1"],
        TypeName = "Alarm",
        Program = program,
        RoutineName = "Alarms",
    });

    [Fact]
    public void TheExportGetsTheDraftsAndTheBackupIsTheExportAsItWas()
    {
        string path = CopyOfLine3();
        byte[] before = File.ReadAllBytes(path);
        string program = Fixture.Line3.Programs.First().Name;

        ApplyResult result = ProjectWriter.Apply(path, AlarmDrafts(program), Backups);

        PlcProject after = L5xReader.Load(path);
        Assert.Contains(after.Programs.Single(p => p.Name == program).Routines, r => r.Name == "Alarms" && r.Rungs.Count == 5);
        Assert.Equal(Fixture.Line3.Modules.Count, after.Modules.Count);
        Assert.Contains("Data type Alarm", result.Report.Added);

        Assert.True(before.AsSpan().SequenceEqual(File.ReadAllBytes(result.Backup.Path)));
        Assert.Contains("before writing", result.Backup.Reason);
        Assert.False(File.Exists(path + ".lcnew"));

        ProjectBackup listed = Assert.Single(Backups.List(path));
        Assert.Equal(result.Backup.Path, listed.Path);
        Assert.Equal(result.Backup.Reason, listed.Reason);
    }

    [Fact]
    public void ARestoreBringsTheOldExportBackAndCanItselfBeUndone()
    {
        string path = CopyOfLine3();
        byte[] original = File.ReadAllBytes(path);
        ApplyResult applied = ProjectWriter.Apply(path, AlarmDrafts(Fixture.Line3.Programs.First().Name), Backups);
        byte[] changed = File.ReadAllBytes(path);

        ProjectBackup undo = Backups.Restore(path, applied.Backup);

        Assert.True(original.AsSpan().SequenceEqual(File.ReadAllBytes(path)));
        Assert.True(changed.AsSpan().SequenceEqual(File.ReadAllBytes(undo.Path)));
        Assert.Equal(2, Backups.List(path).Count);
    }

    [Fact]
    public void NothingIsChangedWhenTheExportIsNotAWholeController()
    {
        string path = CopyOfLine3();
        string partial = File.ReadAllText(path).Replace("TargetType=\"Controller\"", "TargetType=\"Program\"", StringComparison.Ordinal);
        File.WriteAllText(path, partial);

        Assert.Throws<L5xFormatException>(() => ProjectWriter.Apply(path, AlarmDrafts("MainProgram"), Backups));
        Assert.Equal(partial, File.ReadAllText(path));
        Assert.Empty(Backups.List(path));
    }

    [Fact]
    public void SafetyProgramsAreNotWritten()
    {
        string path = CopyOfLine3();
        string program = Fixture.Line3.Programs.First().Name;
        string safety = File.ReadAllText(path).Replace($"<Program Name=\"{program}\"", $"<Program Name=\"{program}\" Class=\"Safety\"", StringComparison.Ordinal);
        File.WriteAllText(path, safety);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => ProjectWriter.Apply(path, AlarmDrafts(program), Backups));
        Assert.Contains("safety", ex.Message);
        Assert.Equal(safety, File.ReadAllText(path));
    }

    [Fact]
    public void NetworkLocationsAndEmptySetsAreRefused()
    {
        Assert.True(ProjectWriter.IsNetworkLocation(@"\\plantserver\projects\Line3.L5X"));
        Assert.False(ProjectWriter.IsNetworkLocation(Path.Combine(_root, "Line3.L5X")));
        Assert.Throws<InvalidOperationException>(() => ProjectWriter.Apply(@"\\plantserver\projects\Line3.L5X", AlarmDrafts("MainProgram"), Backups));
        Assert.Throws<InvalidOperationException>(() => ProjectWriter.Apply(CopyOfLine3(), new DevelopmentSet(), Backups));
    }
}

/// <summary>The same through Claude's tools, as the --mcp host offers them.</summary>
public sealed class ProjectWriterToolTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lc-writer-tools-" + Guid.NewGuid().ToString("N"));

    public ProjectWriterToolTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static System.Text.Json.JsonElement Input(object value) => System.Text.Json.JsonSerializer.SerializeToElement(value);

    [Fact]
    public void ClaudeDraftsAppliesListsAndRestores()
    {
        string path = Path.Combine(_root, "Line3.L5X");
        File.Copy(Fixture.PathOf("Line3.L5X"), path);
        byte[] original = File.ReadAllBytes(path);
        var host = new LogicControl.Core.Assistant.FileToolHost(Path.Combine(_root, "drafts.lcdev"), TextWriter.Null, null, new ProjectBackups(Path.Combine(_root, "backups")));
        var tools = new LogicControl.Core.Assistant.LogicTools(host);
        Assert.Contains("apply_drafts_to_project", tools.Definitions.Select(d => d.Name));

        Assert.False(tools.Execute("open_project", Input(new { path })).IsError);
        Assert.True(tools.Execute("apply_drafts_to_project", Input(new { })).IsError);

        // A rung with an error is not written.
        tools.Execute("draft_routine", Input(new { program = "MainProgram", routine = "Added", rungs = new[] { new { text = "XIC(Line_Running)OTE(" } } }));
        LogicControl.Core.Assistant.ToolResult refused = tools.Execute("apply_drafts_to_project", Input(new { }));
        Assert.True(refused.IsError, refused.Text);
        Assert.True(original.AsSpan().SequenceEqual(File.ReadAllBytes(path)));

        tools.Execute("draft_routine", Input(new { program = "MainProgram", routine = "Added", rungs = new[] { new { text = "XIC(Line_Running)NOP();" } } }));
        LogicControl.Core.Assistant.ToolResult applied = tools.Execute("apply_drafts_to_project", Input(new { }));
        Assert.False(applied.IsError, applied.Text);
        Assert.Contains("Backup of the file as it was", applied.Text);
        Assert.Contains(host.Analysis!.Project.AllRoutines, r => r.QualifiedName == "MainProgram/Added");

        Assert.Contains("before writing", tools.Execute("list_project_backups", Input(new { })).Text);
        LogicControl.Core.Assistant.ToolResult restored = tools.Execute("restore_project_backup", Input(new { number = 1 }));
        Assert.False(restored.IsError, restored.Text);
        Assert.True(original.AsSpan().SequenceEqual(File.ReadAllBytes(path)));
        Assert.DoesNotContain(host.Analysis!.Project.AllRoutines.Select(r => r.QualifiedName), n => n == "MainProgram/Added");
    }

    [Fact]
    public void AHostWithoutBackupsDoesNotOfferTheWriteTools()
    {
        var host = new LogicControl.Core.Assistant.FileToolHost(Path.Combine(_root, "d.lcdev"), TextWriter.Null);
        Assert.DoesNotContain("apply_drafts_to_project", new LogicControl.Core.Assistant.LogicTools(host).Definitions.Select(d => d.Name));
    }
}
