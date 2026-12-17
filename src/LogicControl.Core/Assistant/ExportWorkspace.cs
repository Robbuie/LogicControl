using System.Xml;
using LogicControl.Core.Analysis;

namespace LogicControl.Core.Assistant;

/// <summary>
/// An L5X export in the workspace folder. <see cref="Line"/> is the subfolder it is in, relative to
/// the folder ("" for the folder itself) - a production line, with one export per zone controller.
/// </summary>
public sealed record WorkspaceExport(string Path, string Line, string Controller, string File)
{
    /// <summary>How the tools name it: "LineA/Zone1_PLC", or the controller alone at the top of the folder.</summary>
    public string Reference => Line.Length == 0 ? Controller : $"{Line}/{Controller}";
}

/// <summary>
/// A folder of L5X exports that Claude can read beside the open project - like a folder opened in
/// VS Code. Each subfolder is a line and each export in it a controller (a zone), so Claude can
/// compare one line with another zone by zone.
///
/// <para>Read only, and lazy: listing reads just the start of each file for its controller name;
/// a whole export is read and analysed the first time a tool asks for it, and kept until the file
/// changes. Nothing here writes anywhere - drafts still only go into the open project.</para>
/// </summary>
public sealed class ExportWorkspace
{
    /// <summary>Most exports listed - enough for a plant, few enough that a wrong folder (a whole drive) does not hang.</summary>
    public const int MaxExports = 300;

    /// <summary>How deep subfolders are searched: lines, and one level inside them.</summary>
    public const int MaxDepth = 3;

    private readonly Func<string, ProjectAnalysis> _open;
    private readonly Dictionary<string, (DateTime Stamp, string Controller)> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTime Stamp, ProjectAnalysis Analysis)> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private string? _folder;

    public ExportWorkspace(Func<string, ProjectAnalysis>? open = null) => _open = open ?? ProjectAnalysis.Open;

    /// <summary>The folder, or null for none. Changing it forgets what was loaded.</summary>
    public string? Folder
    {
        get => _folder;
        set
        {
            string? folder = string.IsNullOrWhiteSpace(value) ? null : System.IO.Path.GetFullPath(value.Trim());
            if (!string.Equals(folder, _folder, StringComparison.OrdinalIgnoreCase))
            {
                _folder = folder;
                _loaded.Clear();
            }
        }
    }

    /// <summary>True when the listing stopped at <see cref="MaxExports"/>.</summary>
    public bool Truncated { get; private set; }

    /// <summary>The exports in the folder, by line then file. Never throws: an unreadable folder lists nothing.</summary>
    public IReadOnlyList<WorkspaceExport> Exports()
    {
        Truncated = false;
        var found = new List<WorkspaceExport>();
        if (_folder is null || !Directory.Exists(_folder))
        {
            return found;
        }

        Walk(_folder, 0, found);
        return [.. found.OrderBy(e => e.Line, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.File, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The export read and analysed, kept until the file changes. Throws what <see cref="ProjectAnalysis.Open"/> throws.</summary>
    public ProjectAnalysis Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        DateTime stamp = File.GetLastWriteTimeUtc(path);
        if (_loaded.TryGetValue(path, out var kept) && kept.Stamp == stamp)
        {
            return kept.Analysis;
        }

        ProjectAnalysis analysis = _open(path);
        _loaded[path] = (stamp, analysis);
        return analysis;
    }

    /// <summary>Whether the export at <paramref name="path"/> has been read already - listing says so.</summary>
    public bool IsLoaded(string path) => _loaded.ContainsKey(path);

    private void Walk(string folder, int depth, List<WorkspaceExport> found)
    {
        IEnumerable<string> files;
        IEnumerable<string> folders;
        try
        {
            files = Directory.EnumerateFiles(folder, "*.*").Where(f => f.EndsWith(".l5x", StringComparison.OrdinalIgnoreCase)).ToList();
            folders = depth + 1 < MaxDepth ? Directory.EnumerateDirectories(folder).ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return;
        }

        string line = System.IO.Path.GetRelativePath(_folder!, folder).Replace('\\', '/');
        if (line == ".")
        {
            line = string.Empty;
        }

        foreach (string file in files)
        {
            if (found.Count >= MaxExports)
            {
                Truncated = true;
                return;
            }

            found.Add(new WorkspaceExport(file, line, ControllerName(file), System.IO.Path.GetFileName(file)));
        }

        foreach (string sub in folders)
        {
            string name = System.IO.Path.GetFileName(sub);

            // LogicControl's own and hidden folders are not lines.
            if (name.StartsWith('.') || name.Equals("backups", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Walk(sub, depth + 1, found);
            if (Truncated)
            {
                return;
            }
        }
    }

    /// <summary>The controller's name from the start of the file (the root's TargetName, or the Controller element's Name); the file name if it cannot be read.</summary>
    private string ControllerName(string path)
    {
        string fallback = System.IO.Path.GetFileNameWithoutExtension(path);
        DateTime stamp;
        try
        {
            stamp = File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return fallback;
        }

        if (_names.TryGetValue(path, out var kept) && kept.Stamp == stamp)
        {
            return kept.Controller;
        }

        string name = fallback;
        try
        {
            using XmlReader reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, IgnoreComments = true, IgnoreWhitespace = true });
            string? target = null;
            string? type = null;
            int elements = 0;
            while (reader.Read() && elements < 50)
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                elements++;
                if (reader.Name == "RSLogix5000Content")
                {
                    target = reader.GetAttribute("TargetName");
                    type = reader.GetAttribute("TargetType");
                }
                else if (reader.Name == "Controller" && reader.GetAttribute("Name") is { Length: > 0 } controller)
                {
                    name = controller;
                    break;
                }
            }

            if (name == fallback && target is { Length: > 0 } && (type is null || type == "Controller"))
            {
                name = target;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            name = fallback;
        }

        _names[path] = (stamp, name);
        return name;
    }
}
