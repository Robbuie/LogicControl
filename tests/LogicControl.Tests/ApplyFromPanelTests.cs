using System.Text.Json;
using LogicControl.App.ViewModels;
using LogicControl.App.ViewModels.Assistant;
using LogicControl.Core.Assistant;
using LogicControl.Core.Authoring;
using Xunit;

namespace LogicControl.Tests;

/// <summary>Claude in the panel writing into the open export: the window shows the new file at once, and says so.</summary>
public sealed class ApplyFromPanelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lc-panel-apply-" + Guid.NewGuid().ToString("N"));

    public ApplyFromPanelTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static JsonElement Input(object value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public async Task ClaudesApplyReloadsTheProjectAndLeavesABackupToRestore()
    {
        string path = Path.Combine(_root, "Line3.L5X");
        File.Copy(Fixture.PathOf("Line3.L5X"), path);
        byte[] original = File.ReadAllBytes(path);
        var main = new MainViewModel(backups: new ProjectBackups(Path.Combine(_root, "backups")));
        await main.OpenAsync(path);
        var tools = new LogicTools(main.Assistant);

        Assert.False(tools.Execute("draft_routine", Input(new { program = "MainProgram", routine = "Added", rungs = new[] { new { text = "XIC(Line_Running)NOP();" } } })).IsError);
        ToolResult applied = tools.Execute("apply_drafts_to_project", Input(new { }));

        Assert.False(applied.IsError, applied.Text);
        Assert.Contains(main.Analysis!.Project.AllRoutines, r => r.QualifiedName == "MainProgram/Added");
        Assert.Contains(main.Assistant.Items.OfType<ChatNoticeViewModel>(), n => n.Text.Contains("backed up at", StringComparison.Ordinal));
        Assert.Single(main.ListBackups());

        Assert.False(tools.Execute("restore_project_backup", Input(new { number = 1 })).IsError);
        Assert.True(original.AsSpan().SequenceEqual(File.ReadAllBytes(path)));
        Assert.DoesNotContain(main.Analysis!.Project.AllRoutines, r => r.QualifiedName == "MainProgram/Added");
    }
}
