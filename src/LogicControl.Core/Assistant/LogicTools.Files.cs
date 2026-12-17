using System.Globalization;
using System.Text;
using System.Text.Json;
using LogicControl.Core.Analysis;
using LogicControl.Core.Authoring;
using LogicControl.Core.Reports;

namespace LogicControl.Core.Assistant;

/// <summary>
/// The file tools: Claude creates, edits, copies, moves and organises files in the workspace folder
/// and the open export's folder, writes drafts into any export there, and makes import files and
/// reports. The user decided (Dec 2026) that Claude may do this without asking first, as long as
/// every write is backed up, shown in the chat, and can be undone - see <see cref="WorkspaceFiles"/>.
/// Never on a network location, never the .ACD or a controller, never safety logic.
/// </summary>
public sealed partial class LogicTools
{
    private static IEnumerable<ToolDefinition> FileDefinitions() =>
    [
        new("list_files", "List a folder Claude may work in: the workspace folder and the open export's folder, and their subfolders. Paths are relative to the workspace folder (or the export's folder when there is none).",
            Schema(("path", "string", "Folder; omit for the top", false)), Writes: false),
        new("read_file", "Read a text file (notes, CSV, JSON, ST ...) in those folders. Read before editing.",
            Schema(("path", "string", "File path", true)), Writes: false),
        new("write_file", "Create a text file (.md .txt .csv .json .xml .st ...) - notes, checklists, tag lists, write-ups. Replacing a file that exists needs overwrite; it is backed up first. The user sees every write and can undo it.",
            Schema(
                ("path", "string", "File path, relative to the workspace folder or full", true),
                ("content", "string", "The whole file", true),
                ("overwrite", "boolean", "Replace the file if it exists; default false", false)), Writes: true),
        new("edit_file", "Change a text file in place: replace old_text, which must occur exactly once, with new_text. Backed up first. Read the file first and copy old_text exactly.",
            Schema(
                ("path", "string", "File path", true),
                ("old_text", "string", "Exact text to replace", true),
                ("new_text", "string", "Replacement", true)), Writes: true),
        new("copy_file", "Copy any file, an export included - into a folder, or under a new name. Never writes over a file.",
            Schema(("from", "string", "File to copy", true), ("to", "string", "New path, or a folder", true)), Writes: true),
        new("move_file", "Move or rename any file - to organise exports into line folders, say. Never writes over a file; the open export cannot be moved.",
            Schema(("from", "string", "File to move", true), ("to", "string", "New path, or a folder", true)), Writes: true),
        new("create_folder", "Create a folder, e.g. a folder for a line.",
            Schema(("path", "string", "Folder path", true)), Writes: true),
        new("write_drafts_into_export", "Write every draft in the Develop tab into an export in those folders - another zone or line - like apply_drafts_to_project does for the open one: a checked backup first, read back before it replaces the file. Refused for checker errors against that export, safety programs and network locations. Changes the L5X only, never an .ACD or a controller.",
            Schema(("export", "string", "The export, as list_exports names it", true)), Writes: true),
        new("write_import_files", "Write the drafts as Studio 5000 import files (one L5X per data type, AOI, program or routine, numbered in import order) into a folder. Refused while a draft has checker errors.",
            Schema(("folder", "string", "Folder to write them into", true)), Writes: true),
        new("write_alarm_report", "Write an export's alarm list as an Excel workbook (GUI alarm table, diagnostics, alarm findings).",
            Schema(
                ("path", "string", "The .xlsx file to write", true),
                ("export", "string", "Which export; omit for the open project", false)), Writes: true),
        new("list_file_changes", "Every file Claude has written, edited, copied, moved or created, newest first, with its number for undo_file_change.",
            Schema(), Writes: false),
        new("undo_file_change", "Undo one file change by its number: a new file or copy is taken away (kept in the backups), an edited or replaced file - or an export drafts were written into - is put back, a move is moved back. What is there now is backed up first.",
            Schema(("number", "integer", "The change's number from list_file_changes", true)), Writes: true),
    ];

    private WorkspaceFiles Files() =>
        Host.Files ?? throw new InvalidOperationException("This LogicControl does not let Claude write files.");

    /// <summary>A write done: tell the host (the chat shows it), and answer with the change's number for undo.</summary>
    private ToolResult Wrote(FileChange change, string? more = null)
    {
        Host.FilesChanged($"Claude: {change.Summary} (change #{change.Number} - ask Claude to undo it)");
        return ToolResult.Ok($"{change.Summary}. Change #{change.Number}; undo_file_change undoes it.{(more is null ? string.Empty : "\n" + more)}");
    }

    private ToolResult ListFiles(JsonElement input)
    {
        WorkspaceFiles files = Files();
        string? path = Optional(input, "path");
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Folders Claude may work in: {string.Join("; ", files.Roots)}");
        IReadOnlyList<(string Name, bool IsFolder, long Bytes, DateTime Modified)> entries = files.List(path);
        sb.AppendLine(CultureInfo.InvariantCulture, $"{(path ?? files.Roots.FirstOrDefault())}: {entries.Count} entries");
        foreach ((string name, bool isFolder, long bytes, DateTime modified) in entries.Take(400))
        {
            sb.AppendLine(isFolder
                ? $"  {name}/"
                : string.Create(CultureInfo.InvariantCulture, $"  {name}  {(bytes < 10_240 ? bytes + " B" : (bytes / 1024) + " KB")}  {modified:yyyy-MM-dd HH:mm}"));
        }

        return ToolResult.Ok(sb.ToString());
    }

    private ToolResult ReadFile(JsonElement input) => ToolResult.Ok(Files().ReadText(Required(input, "path")));

    private ToolResult WriteFile(JsonElement input) =>
        Wrote(Files().WriteText(Required(input, "path"), RawString(input, "content"), OptionalBool(input, "overwrite") ?? false));

    private ToolResult EditFile(JsonElement input) =>
        Wrote(Files().EditText(Required(input, "path"), RawString(input, "old_text"), RawString(input, "new_text")));

    private ToolResult CopyFile(JsonElement input) => Wrote(Files().Copy(Required(input, "from"), Required(input, "to")));

    private ToolResult MoveFile(JsonElement input)
    {
        WorkspaceFiles files = Files();
        string from = files.Resolve(Required(input, "from"), forWrite: true);
        foreach (ProjectAnalysis open in new[] { Host.Analysis, Host.Comparison }.OfType<ProjectAnalysis>().Concat(Host.OtherExports))
        {
            if (string.Equals(System.IO.Path.GetFullPath(open.Project.SourcePath), from, StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Fail($"{System.IO.Path.GetFileName(from)} is open in LogicControl, so it is not moved. Copy it instead, or ask the user to close it first.");
            }
        }

        return Wrote(files.Move(from, Required(input, "to")));
    }

    private ToolResult CreateFolder(JsonElement input) => Wrote(Files().CreateFolder(Required(input, "path")));

    private ToolResult WriteDraftsIntoExport(JsonElement input)
    {
        WorkspaceFiles files = Files();
        Known target = Resolve(Required(input, "export"));
        string path = target.Path ?? throw new InvalidOperationException($"{target.Reference} has no file to write into.");
        if (Host.Analysis is { } open && SamePath(open.Project.SourcePath, path))
        {
            // The open project: the same path as apply_drafts_to_project, so it reloads in the window.
            return ApplyDraftsToProject();
        }

        string full = files.Resolve(path, forWrite: true);
        ProjectBackups backups = Host.ExportBackups ?? throw new InvalidOperationException("This LogicControl does not write into exports.");
        if (Host.Drafts.IsEmpty)
        {
            return ToolResult.Fail("There are no drafts to write. Draft the change first.");
        }

        List<DraftIssue> errors = [.. DraftChecker.Check(Host.Drafts, target.Get().Project).Where(i => i.IsError)];
        if (errors.Count > 0)
        {
            return ToolResult.Fail($"Fix these first - checked against {target.Reference}, nothing was written:\n" + string.Join("\n", errors.Take(30).Select(e => $"  {e.Location}: {e.Message}")));
        }

        ApplyResult result;
        try
        {
            result = ProjectWriter.Apply(full, Host.Drafts, backups);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or L5x.L5xFormatException or System.Xml.XmlException)
        {
            return ToolResult.Fail($"Nothing was written: {ex.Message}");
        }

        FileChange change = files.Record(FileChangeKind.ExportWritten, full, null, result.Backup.Path, $"Wrote the drafts into {target.Reference} ({files.Show(full)})");
        bool inWindow = (Host.Comparison is { } c && SamePath(c.Project.SourcePath, full)) || Host.OtherExports.Any(o => SamePath(o.Project.SourcePath, full));
        return Wrote(change, result.Report.ToString()
            + "\nOnly the L5X file changed: the .ACD and the controller do not change until it is opened or imported in Studio 5000."
            + (inWindow ? "\nThat export is also open in the window (comparison or System view); reopen it there to see the change." : string.Empty));
    }

    private ToolResult WriteImportFiles(JsonElement input)
    {
        WorkspaceFiles files = Files();
        string folder = files.Resolve(Required(input, "folder"), forWrite: true);
        if (Host.Drafts.IsEmpty)
        {
            return ToolResult.Fail("There are no drafts to export. Draft the change first.");
        }

        List<DraftIssue> errors = [.. DraftChecker.Check(Host.Drafts, Host.Analysis?.Project).Where(i => i.IsError)];
        if (errors.Count > 0)
        {
            return ToolResult.Fail("Fix these first - nothing was written:\n" + string.Join("\n", errors.Take(30).Select(e => $"  {e.Location}: {e.Message}")));
        }

        var sb = new StringBuilder();
        foreach ((string name, System.Xml.Linq.XDocument doc) in L5xWriter.ExportAll(Host.Drafts))
        {
            FileChange change = files.Save(System.IO.Path.Combine(folder, name), p => L5xWriter.Save(doc, p), "Studio 5000 import file");
            Host.FilesChanged($"Claude: {change.Summary} (change #{change.Number})");
            sb.AppendLine(CultureInfo.InvariantCulture, $"#{change.Number} {change.Summary}");
        }

        sb.AppendLine("Import them in number order in Studio 5000: data types and AOIs from the Controller Organizer, programs on a task, routines on their program."
            + (Host.Drafts.Modules.Count > 0 ? " Modules are not import files - write_drafts_into_export puts them into an export." : string.Empty));
        return ToolResult.Ok(sb.ToString());
    }

    private ToolResult WriteAlarmReport(JsonElement input)
    {
        WorkspaceFiles files = Files();
        string path = Required(input, "path");
        if (!path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            path += ".xlsx";
        }

        ProjectAnalysis analysis = OpenOrNamed(Optional(input, "export"));
        XlsxWorkbook workbook = AlarmReport.Workbook(analysis.Alarms);
        return Wrote(files.Save(path, workbook.Save, $"alarm list of {analysis.Project.Controller.Name}"));
    }

    private ToolResult ListFileChanges()
    {
        IReadOnlyList<FileChange> changes = Files().Changes();
        if (changes.Count == 0)
        {
            return ToolResult.Ok("Claude has not written any files yet.");
        }

        var sb = new StringBuilder("Newest first. number | when | what\n");
        foreach (FileChange c in changes.Take(100))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"#{c.Number} | {c.Time:yyyy-MM-dd HH:mm} | {c.Summary}{(c.Undone ? " (undone)" : string.Empty)}");
        }

        return ToolResult.Ok(sb.ToString());
    }

    private ToolResult UndoFileChange(JsonElement input)
    {
        int number = OptionalInt(input, "number") ?? throw new ArgumentException("'number' is required.");
        FileChange undone = Files().Undo(number);
        Host.FilesChanged($"Claude undid change #{number}: {undone.Summary}");
        return ToolResult.Ok($"Undid #{number}: {undone.Summary}.");
    }

    /// <summary>A string argument as given - spaces, blank lines and all (Optional trims nothing but drops empty strings).</summary>
    private static string RawString(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? string.Empty
            : throw new ArgumentException($"'{name}' is required.");
}
