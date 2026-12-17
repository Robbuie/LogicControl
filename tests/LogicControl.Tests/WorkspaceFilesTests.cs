using System.Text.Json;
using LogicControl.Core.Analysis;
using LogicControl.Core.Assistant;
using LogicControl.Core.Authoring;
using Xunit;

namespace LogicControl.Tests;

/// <summary>
/// Claude writing files: inside the workspace folder and the open export's folder only, every write
/// backed up and journalled, every one undoable - and drafts into any export through ProjectWriter.
/// </summary>
public class WorkspaceFilesTests
{
    private static string Folder()
    {
        string root = Path.Combine(Path.GetTempPath(), $"lc-files-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "LineA"));
        Directory.CreateDirectory(Path.Combine(root, "LineB"));
        File.Copy(Fixture.PathOf("Line3.L5X"), Path.Combine(root, "LineA", "Zone1.L5X"));
        File.Copy(Fixture.PathOf("Line3.L5X"), Path.Combine(root, "LineB", "Zone1.L5X"));
        return root;
    }

    private static string Backups() => Path.Combine(Path.GetTempPath(), $"lc-file-backups-{Guid.NewGuid():N}");

    private sealed class Host(string folder) : IToolHost
    {
        public List<string> Notices { get; } = [];

        public ProjectAnalysis? Analysis => null;

        public DevelopmentSet Drafts { get; } = new();

        public bool CanOpenProjects => false;

        public ExportWorkspace Workspace { get; } = new() { Folder = folder };

        ExportWorkspace? IToolHost.Workspace => Workspace;

        public WorkspaceFiles Files { get; } = new(() => [folder], Backups());

        WorkspaceFiles? IToolHost.Files => Files;

        public ProjectBackups ExportBackups { get; } = new(Backups());

        ProjectBackups? IToolHost.ExportBackups => ExportBackups;

        public string? OpenProject(string path) => "no";

        public void DraftsChanged(string summary)
        {
        }

        public void FilesChanged(string summary) => Notices.Add(summary);
    }

    private static JsonElement Input(object o) => JsonSerializer.SerializeToElement(o);

    [Fact]
    public void TextFilesAreWrittenEditedAndUndone()
    {
        string root = Folder();
        var files = new WorkspaceFiles(() => [root], Backups());

        FileChange created = files.WriteText("LineA/notes.md", "# Zone 1\nJam timer is 5 s.\n", overwrite: false);
        Assert.Equal(FileChangeKind.Created, created.Kind);
        Assert.Throws<InvalidOperationException>(() => files.WriteText("LineA/notes.md", "again", overwrite: false));

        FileChange edited = files.EditText("LineA/notes.md", "5 s", "8 s");
        Assert.Equal("# Zone 1\nJam timer is 8 s.\n", File.ReadAllText(Path.Combine(root, "LineA", "notes.md")));

        // Undo newest first: the edit, then the new file (kept in the backups, not deleted).
        Assert.Throws<InvalidOperationException>(() => files.Undo(created.Number));
        files.Undo(edited.Number);
        Assert.Contains("5 s", File.ReadAllText(Path.Combine(root, "LineA", "notes.md")), StringComparison.Ordinal);
        files.Undo(created.Number);
        Assert.False(File.Exists(Path.Combine(root, "LineA", "notes.md")));
        Assert.All(files.Changes(), c => Assert.True(c.Undone));
    }

    [Fact]
    public void NothingIsWrittenOutsideTheFoldersOrAsAnExport()
    {
        string root = Folder();
        var files = new WorkspaceFiles(() => [root], Backups());

        Assert.Throws<InvalidOperationException>(() => files.WriteText("../escape.txt", "x", overwrite: false));
        Assert.Throws<InvalidOperationException>(() => files.WriteText(Path.Combine(Path.GetTempPath(), "elsewhere.txt"), "x", overwrite: false));
        Assert.Throws<InvalidOperationException>(() => files.WriteText("LineA/Zone1.L5X", "<not an export/>", overwrite: true));
        Assert.Throws<InvalidOperationException>(() => files.WriteText(".git/config", "x", overwrite: false));
        Assert.Empty(files.Changes());
    }

    [Fact]
    public void ExportsAreCopiedAndOrganisedWithoutWritingOverAnything()
    {
        string root = Folder();
        var files = new WorkspaceFiles(() => [root], Backups());

        files.CreateFolder("LineC");
        FileChange copy = files.Copy("LineA/Zone1.L5X", "LineC");
        Assert.True(File.Exists(Path.Combine(root, "LineC", "Zone1.L5X")));
        Assert.Throws<InvalidOperationException>(() => files.Copy("LineA/Zone1.L5X", "LineC/Zone1.L5X"));

        FileChange moved = files.Move("LineC/Zone1.L5X", "LineC/Zone1_old.L5X");
        files.Undo(moved.Number);
        Assert.True(File.Exists(Path.Combine(root, "LineC", "Zone1.L5X")));
        files.Undo(copy.Number);
        Assert.False(File.Exists(Path.Combine(root, "LineC", "Zone1.L5X")));
    }

    [Fact]
    public void DraftsGoIntoAnotherExportAndCanBeUndone()
    {
        string root = Folder();
        var host = new Host(root);
        var tools = new LogicTools(host);
        Assert.Contains(tools.Definitions, d => d.Name == "write_drafts_into_export");

        string target = Path.Combine(root, "LineB", "Zone1.L5X");
        byte[] before = File.ReadAllBytes(target);
        ToolResult drafted = tools.Execute("draft_data_type", Input(new { name = "LC_Pump", members = new[] { new { name = "Run", data_type = "BOOL" } } }));
        Assert.False(drafted.IsError, drafted.Text);

        ToolResult wrote = tools.Execute("write_drafts_into_export", Input(new { export = "LineB/Zone1" }));
        Assert.False(wrote.IsError, wrote.Text);
        Assert.Contains("LC_Pump", File.ReadAllText(target), StringComparison.Ordinal);
        Assert.Single(host.Notices);
        Assert.Contains("LC_Pump", ProjectAnalysis.Open(target).Project.DataTypes.Select(d => d.Name));

        // The other line's export is untouched, and the write undoes to the byte.
        Assert.DoesNotContain("LC_Pump", File.ReadAllText(Path.Combine(root, "LineA", "Zone1.L5X")), StringComparison.Ordinal);
        ToolResult undone = tools.Execute("undo_file_change", Input(new { number = host.Files.Changes()[0].Number }));
        Assert.False(undone.IsError, undone.Text);
        Assert.Equal(before, File.ReadAllBytes(target));
    }

    [Fact]
    public void ToolsWriteNotesImportFilesAndReports()
    {
        string root = Folder();
        var host = new Host(root);
        var tools = new LogicTools(host);

        Assert.False(tools.Execute("write_file", Input(new { path = "checklist.md", content = "- check guards\n" })).IsError);
        Assert.Equal("- check guards\n", tools.Execute("read_file", Input(new { path = "checklist.md" })).Text);
        Assert.False(tools.Execute("edit_file", Input(new { path = "checklist.md", old_text = "guards", new_text = "guards and E-stops" })).IsError);
        Assert.True(tools.Execute("write_file", Input(new { path = "LineA/Zone1.L5X", content = "x", overwrite = true })).IsError);

        tools.Execute("draft_data_type", Input(new { name = "LC_Valve", members = new[] { new { name = "Open", data_type = "BOOL" } } }));
        ToolResult imports = tools.Execute("write_import_files", Input(new { folder = "imports" }));
        Assert.False(imports.IsError, imports.Text);
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(root, "imports"), "*.L5X"));

        ToolResult report = tools.Execute("write_alarm_report", Input(new { path = "LineA/alarms", export = "LineA/Zone1" }));
        Assert.False(report.IsError, report.Text);
        Assert.True(File.Exists(Path.Combine(root, "LineA", "alarms.xlsx")));

        string changes = tools.Execute("list_file_changes", Input(new { })).Text;
        Assert.Contains("checklist.md", changes, StringComparison.Ordinal);
        Assert.Contains("alarms.xlsx", changes, StringComparison.Ordinal);
    }
}
