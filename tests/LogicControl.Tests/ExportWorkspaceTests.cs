using System.Text.Json;
using LogicControl.Core.Analysis;
using LogicControl.Core.Assistant;
using LogicControl.Core.Authoring;
using Xunit;

namespace LogicControl.Tests;

/// <summary>
/// Claude reading more than the open project: a workspace folder of exports - a subfolder per line,
/// an export per zone controller - read with export=, compared export to export and line to line,
/// and searched all at once.
/// </summary>
public class ExportWorkspaceTests
{
    private sealed class Host(ProjectAnalysis? open, ExportWorkspace? workspace) : IToolHost
    {
        public ProjectAnalysis? Analysis { get; } = open;

        public DevelopmentSet Drafts { get; } = new();

        public bool CanOpenProjects => false;

        public ExportWorkspace? Workspace { get; } = workspace;

        public string? OpenProject(string path) => "no";

        public void DraftsChanged(string summary)
        {
        }
    }

    /// <summary>LineA: Zone1 (Line3) and Zone2 (RobotCell). LineB: Zone1 (Line3) only.</summary>
    private static string Plant()
    {
        string root = Path.Combine(Path.GetTempPath(), $"lc-workspace-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "LineA"));
        Directory.CreateDirectory(Path.Combine(root, "LineB"));
        Directory.CreateDirectory(Path.Combine(root, "backups"));
        File.Copy(Fixture.PathOf("Line3.L5X"), Path.Combine(root, "LineA", "Zone1.L5X"));
        File.Copy(Fixture.PathOf("RobotCell.L5X"), Path.Combine(root, "LineA", "Zone2.L5X"));
        File.Copy(Fixture.PathOf("Line3.L5X"), Path.Combine(root, "LineB", "Zone1.L5X"));
        File.Copy(Fixture.PathOf("Line3.L5X"), Path.Combine(root, "backups", "Old.L5X"));
        File.WriteAllText(Path.Combine(root, "notes.txt"), "not an export");
        return root;
    }

    private static JsonElement Input(object o) => JsonSerializer.SerializeToElement(o);

    private static string Line3 => Fixture.Line3.Controller.Name;

    [Fact]
    public void TheFolderListsLinesAndZonesWithTheirControllerNames()
    {
        var workspace = new ExportWorkspace { Folder = Plant() };
        IReadOnlyList<WorkspaceExport> exports = workspace.Exports();

        Assert.Equal(new[] { "LineA/Zone1.L5X", "LineA/Zone2.L5X", "LineB/Zone1.L5X" }, exports.Select(e => $"{e.Line}/{e.File}"));
        Assert.Equal(Line3, exports[0].Controller);
        Assert.Equal(ProjectAnalysis.Open(exports[1].Path).Project.Controller.Name, exports[1].Controller);
        Assert.Equal($"LineB/{Line3}", exports[2].Reference);

        // Nothing is read whole until asked for, and then it is kept.
        Assert.False(workspace.IsLoaded(exports[2].Path));
        ProjectAnalysis read = workspace.Load(exports[2].Path);
        Assert.Same(read, workspace.Load(exports[2].Path));
    }

    [Fact]
    public void ReadToolsReadAnotherExportByName()
    {
        var workspace = new ExportWorkspace { Folder = Plant() };
        var tools = new LogicTools(new Host(Fixture.RobotCellAnalysed, workspace));

        string list = tools.Execute("list_exports", Input(new { })).Text;
        Assert.Contains("Line LineA - 2 export(s)", list, StringComparison.Ordinal);
        Assert.Contains($"LineB/{Line3}", list, StringComparison.Ordinal);
        Assert.Contains("export=", tools.Definitions.Single(d => d.Name == "read_routine").InputSchema.ToJsonString(), StringComparison.Ordinal);

        ToolResult other = tools.Execute("project_overview", Input(new { export = $"LineB/{Line3}" }));
        Assert.False(other.IsError, other.Text);
        Assert.StartsWith($"[Export LineB/{Line3} (Zone1.L5X)", other.Text, StringComparison.Ordinal);

        // The same controller is on two lines: the bare name is ambiguous, and says what to use.
        ToolResult ambiguous = tools.Execute("project_overview", Input(new { export = Line3 }));
        Assert.True(ambiguous.IsError);
        Assert.Contains($"LineA/{Line3}", ambiguous.Text, StringComparison.Ordinal);

        // A file name on a line works too, and after a read the open project is the open project again.
        Assert.False(tools.Execute("list_routines", Input(new { export = "LineA/Zone2" })).IsError);
        Assert.DoesNotContain("[Export", tools.Execute("project_overview", Input(new { })).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void LinesAreComparedZoneByZone()
    {
        var workspace = new ExportWorkspace { Folder = Plant() };
        var tools = new LogicTools(new Host(Fixture.Line3Analysed, workspace));

        ToolResult result = tools.Execute("compare_lines", Input(new { line_a = "LineA", line_b = "lineb" }));
        Assert.False(result.IsError, result.Text);
        Assert.Contains($"- LineA/{Line3} -> LineB/{Line3}: no differences", result.Text, StringComparison.Ordinal);
        Assert.Contains("Only in line A (no partner): LineA/", result.Text, StringComparison.Ordinal);

        // Pairs can be given when the names do not line up.
        string robot = workspace.Exports()[1].Reference;
        ToolResult given = tools.Execute("compare_lines", Input(new { line_a = "LineA", line_b = "LineB", pairs = new[] { $"{robot} = LineB/Zone1" } }));
        Assert.Contains($"- {robot} -> LineB/{Line3}: ", given.Text, StringComparison.Ordinal);
        Assert.Contains("differences (", given.Text, StringComparison.Ordinal);

        ToolResult two = tools.Execute("compare_exports", Input(new { from = robot, to = "LineB/Zone1" }));
        Assert.False(two.IsError, two.Text);
        Assert.Contains("differences", two.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchingTheExportsSaysWhereOnEachLine()
    {
        var workspace = new ExportWorkspace { Folder = Plant() };
        var tools = new LogicTools(new Host(null, workspace));
        string tag = Fixture.Line3.AllRoutines.SelectMany(r => r.Rungs).Select(r => r.Text).First(t => t.StartsWith("XIC(", StringComparison.Ordinal))[4..].Split(')')[0];

        ToolResult hits = tools.Execute("search_exports", Input(new { text = tag, line = "LineB" }));
        Assert.False(hits.IsError, hits.Text);
        Assert.Contains("found in 1 of 1 export(s)", hits.Text, StringComparison.Ordinal);
        Assert.Contains($"LineB/{Line3}", hits.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ZonesPairByNameHoweverTheLinesAreNumbered()
    {
        static List<(string, string)> Pair(string[] a, string[] b) => LogicTools.PairByName(a, b, x => x);

        Assert.Equal(
            new[] { ("L1_Zone1_PLC", "L2_Zone01_PLC"), ("L1_Zone2_PLC", "L2_Zone2_PLC") },
            Pair(["L1_Zone1_PLC", "L1_Zone2_PLC", "L1_Zone3_PLC"], ["L2_Zone2_PLC", "L2_Zone01_PLC"]));
        Assert.Equal(
            new[] { ("PaintLine3_Prime", "PaintLine4_Prime"), ("PaintLine3_Base", "PaintLine4_Base") },
            Pair(["PaintLine3_Prime", "PaintLine3_Base"], ["PaintLine4_Base", "PaintLine4_Prime"]));
        Assert.Single(Pair(["Line3_PLC"], ["Line4_PLC"]));
    }
}
