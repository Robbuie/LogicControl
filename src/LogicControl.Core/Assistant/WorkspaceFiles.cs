using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LogicControl.Core.Authoring;

namespace LogicControl.Core.Assistant;

/// <summary>What a write did - and so what undoing it does.</summary>
public enum FileChangeKind
{
    /// <summary>A new file. Undo moves it into the backups.</summary>
    Created,

    /// <summary>A file written over. Undo puts the backup back.</summary>
    Replaced,

    /// <summary>A text file changed in place. Undo puts the backup back.</summary>
    Edited,

    /// <summary>A copy made. Undo moves the copy into the backups.</summary>
    Copied,

    /// <summary>A file moved or renamed. Undo moves it back.</summary>
    Moved,

    /// <summary>A folder made. Undo removes it if it is still empty.</summary>
    FolderCreated,

    /// <summary>Drafts written into an export by ProjectWriter. Undo puts its backup back.</summary>
    ExportWritten,
}

/// <summary>One write, as the journal keeps it. <see cref="Backup"/> is the file as it was (or where an undone new file went).</summary>
public sealed record FileChange(int Number, DateTime Time, FileChangeKind Kind, string Path, string? From, string? Backup, string Summary, bool Undone = false);

/// <summary>
/// The files Claude may create and change: inside the workspace folder and the open export's folder,
/// never on a network location (company policy), never inside a .git folder. Every change is backed
/// up first and written to a journal, so each can be undone - after a restart too.
///
/// <para>Text files (notes, CSV, JSON, ST ...) are written and edited as text. Exports are never
/// edited as text: drafts go into them through <see cref="ProjectWriter"/>, which checks and reads
/// back what it wrote. Any file can be copied, moved or renamed; nothing is ever written over by a
/// copy or a move, and nothing is deleted - an undone new file is moved into the backups.</para>
/// </summary>
public sealed class WorkspaceFiles
{
    /// <summary>Extensions written and edited as text.</summary>
    public static IReadOnlySet<string> TextExtensions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".txt", ".csv", ".tsv", ".json", ".xml", ".log", ".st", ".ini", ".yaml", ".yml", ".html", ".htm",
    };

    /// <summary>Longest text read_file returns, and largest text file written.</summary>
    public const int MaxTextChars = 400_000;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    private readonly Func<IEnumerable<string?>> _roots;
    private readonly string _folder;
    private readonly Func<DateTime> _clock;
    private List<FileChange>? _journal;

    /// <param name="roots">The folders writes may go into, asked each time (they change as projects and folders open).</param>
    /// <param name="folder">Where backups and the journal go - %LOCALAPPDATA%\LogicControl\backups\files in the app.</param>
    public WorkspaceFiles(Func<IEnumerable<string?>> roots, string folder, Func<DateTime>? clock = null)
    {
        _roots = roots ?? throw new ArgumentNullException(nameof(roots));
        _folder = folder ?? throw new ArgumentNullException(nameof(folder));
        _clock = clock ?? (() => DateTime.Now);
    }

    public static string DefaultFolder { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "LogicControl", "backups", "files");

    /// <summary>The folders that exist now, full paths, first one first (relative paths start there).</summary>
    public IReadOnlyList<string> Roots =>
        [.. _roots().Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => Full(r!)).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase)];

    // ------------------------------------------------------------------ paths

    /// <summary>
    /// A path Claude gave, made full and checked: relative paths start at the first root; the result
    /// must be inside a root. Writes are refused on network locations and inside .git.
    /// </summary>
    public string Resolve(string path, bool forWrite)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        IReadOnlyList<string> roots = Roots;
        if (roots.Count == 0)
        {
            throw new InvalidOperationException("There is no folder to work in: open an export, or a folder for Claude (File > Open folder for Claude...).");
        }

        string given = path.Trim().Trim('"');
        string full = Full(System.IO.Path.IsPathRooted(given) ? given : System.IO.Path.Combine(roots[0], given));
        if (!roots.Any(r => Inside(full, r)))
        {
            throw new InvalidOperationException($"{full} is outside the folders Claude may use: {string.Join(", ", roots)}.");
        }

        if (full.Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar).Any(p => p.Equals(".git", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Claude does not touch git's own files.");
        }

        if (forWrite && (ProjectWriter.IsNetworkLocation(given) || ProjectWriter.IsNetworkLocation(full)))
        {
            throw new InvalidOperationException($"{full} is on a network location, and LogicControl does not write to network file servers (company policy). Save it on this computer instead.");
        }

        return full;
    }

    /// <summary>How a path is shown: relative to the root it is in.</summary>
    public string Show(string full)
    {
        foreach (string root in Roots)
        {
            if (Inside(full, root))
            {
                string rel = System.IO.Path.GetRelativePath(root, full);
                return rel == "." ? root : rel;
            }
        }

        return full;
    }

    private static string Full(string path) => System.IO.Path.GetFullPath(path).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);

    private static bool Inside(string full, string root) =>
        full.Equals(root, StringComparison.OrdinalIgnoreCase)
        || full.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void RequireText(string full)
    {
        if (!TextExtensions.Contains(System.IO.Path.GetExtension(full)))
        {
            throw new InvalidOperationException(
                $"{System.IO.Path.GetFileName(full)} is not a text file Claude writes ({string.Join(" ", TextExtensions)}). "
                + "Exports change only through drafts (write_drafts_into_export); other files can be copied or moved.");
        }
    }

    // ------------------------------------------------------------------ reading

    public string ReadText(string path)
    {
        string full = Resolve(path, forWrite: false);
        RequireText(full);
        string text = File.ReadAllText(full);
        return text.Length <= MaxTextChars ? text : text[..MaxTextChars] + "\n... (cut: the file is longer)";
    }

    /// <summary>A folder's files and subfolders: name, folder or not, size, last change.</summary>
    public IReadOnlyList<(string Name, bool IsFolder, long Bytes, DateTime Modified)> List(string? path)
    {
        string full = path is { Length: > 0 } ? Resolve(path, forWrite: false) : Roots.FirstOrDefault() ?? Resolve(".", forWrite: false);
        var dir = new DirectoryInfo(full);
        if (!dir.Exists)
        {
            throw new InvalidOperationException($"There is no folder {Show(full)}.");
        }

        return
        [
            .. dir.EnumerateDirectories().Where(d => !d.Name.StartsWith('.')).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(d => (d.Name, true, 0L, d.LastWriteTime)),
            .. dir.EnumerateFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(f => (f.Name, false, f.Length, f.LastWriteTime)),
        ];
    }

    // ------------------------------------------------------------------ writing

    /// <summary>Creates a text file, or with <paramref name="overwrite"/> replaces one (backed up first).</summary>
    public FileChange WriteText(string path, string content, bool overwrite)
    {
        ArgumentNullException.ThrowIfNull(content);
        string full = Resolve(path, forWrite: true);
        RequireText(full);
        if (content.Length > MaxTextChars)
        {
            throw new InvalidOperationException($"That is more than {MaxTextChars} characters - too much for one file from Claude.");
        }

        bool exists = File.Exists(full);
        if (exists && !overwrite)
        {
            throw new InvalidOperationException($"{Show(full)} already exists. Read it and use edit_file, or pass overwrite to replace it (it is backed up first).");
        }

        string? backup = exists ? Backup(full) : null;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, new UTF8Encoding(false));
        return Record(exists ? FileChangeKind.Replaced : FileChangeKind.Created, full, null, backup,
            $"{(exists ? "Replaced" : "Created")} {Show(full)} ({content.Length.ToString(CultureInfo.InvariantCulture)} characters)");
    }

    /// <summary>
    /// Writes a file LogicControl makes - an import file, a report - with <paramref name="write"/>.
    /// A file already there is backed up first.
    /// </summary>
    public FileChange Save(string path, Action<string> write, string what)
    {
        ArgumentNullException.ThrowIfNull(write);
        string full = Resolve(path, forWrite: true);
        bool exists = File.Exists(full);
        string? backup = exists ? Backup(full) : null;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        write(full);
        return Record(exists ? FileChangeKind.Replaced : FileChangeKind.Created, full, null, backup, $"{(exists ? "Replaced" : "Created")} {Show(full)} - {what}");
    }

    /// <summary>Replaces <paramref name="oldText"/>, which must occur exactly once, with <paramref name="newText"/>. Backed up first.</summary>
    public FileChange EditText(string path, string oldText, string newText)
    {
        ArgumentException.ThrowIfNullOrEmpty(oldText);
        ArgumentNullException.ThrowIfNull(newText);
        string full = Resolve(path, forWrite: true);
        RequireText(full);
        if (!File.Exists(full))
        {
            throw new InvalidOperationException($"There is no file {Show(full)}. write_file creates one.");
        }

        string text = File.ReadAllText(full);

        // Claude writes \n; a Windows file has \r\n. Match the file's line ends.
        if (!text.Contains(oldText, StringComparison.Ordinal) && text.Contains("\r\n", StringComparison.Ordinal))
        {
            oldText = oldText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);
            newText = newText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);
        }

        int at = text.IndexOf(oldText, StringComparison.Ordinal);
        if (at < 0)
        {
            throw new InvalidOperationException($"The text to replace is not in {Show(full)}. read_file shows what is there - copy it exactly.");
        }

        if (text.IndexOf(oldText, at + 1, StringComparison.Ordinal) >= 0)
        {
            throw new InvalidOperationException($"The text to replace is in {Show(full)} more than once. Include more of the lines around it.");
        }

        string backup = Backup(full);
        File.WriteAllText(full, string.Concat(text.AsSpan(0, at), newText, text.AsSpan(at + oldText.Length)), new UTF8Encoding(false));
        return Record(FileChangeKind.Edited, full, null, backup, $"Edited {Show(full)}");
    }

    /// <summary>Copies a file. Never over an existing one.</summary>
    public FileChange Copy(string from, string to)
    {
        string source = Resolve(from, forWrite: false);
        string target = Target(source, to);
        File.Copy(source, target, overwrite: false);
        return Record(FileChangeKind.Copied, target, source, null, $"Copied {Show(source)} to {Show(target)}");
    }

    /// <summary>Moves or renames a file. Never over an existing one.</summary>
    public FileChange Move(string from, string to)
    {
        string source = Resolve(from, forWrite: true);
        string target = Target(source, to);
        File.Move(source, target, overwrite: false);
        return Record(FileChangeKind.Moved, target, source, null, $"Moved {Show(source)} to {Show(target)}");
    }

    public FileChange CreateFolder(string path)
    {
        string full = Resolve(path, forWrite: true);
        if (Directory.Exists(full))
        {
            throw new InvalidOperationException($"{Show(full)} already exists.");
        }

        Directory.CreateDirectory(full);
        return Record(FileChangeKind.FolderCreated, full, null, null, $"Created folder {Show(full)}");
    }

    /// <summary>The file a copy or move goes to: <paramref name="to"/>, or a file of the same name in it when it is a folder.</summary>
    private string Target(string source, string to)
    {
        if (!File.Exists(source))
        {
            throw new InvalidOperationException($"There is no file {Show(source)}.");
        }

        string target = Resolve(to, forWrite: true);
        if (Directory.Exists(target))
        {
            target = System.IO.Path.Combine(target, System.IO.Path.GetFileName(source));
        }

        if (File.Exists(target) || Directory.Exists(target))
        {
            throw new InvalidOperationException($"{Show(target)} already exists - nothing is written over by a copy or a move. Pick another name.");
        }

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
        return target;
    }

    // ------------------------------------------------------------------ the journal

    /// <summary>Every change, newest first.</summary>
    public IReadOnlyList<FileChange> Changes() => [.. Journal().OrderByDescending(c => c.Number)];

    /// <summary>Records a change made elsewhere - drafts written into an export, with ProjectWriter's backup.</summary>
    public FileChange Record(FileChangeKind kind, string path, string? from, string? backup, string summary)
    {
        List<FileChange> journal = Journal();
        var change = new FileChange(journal.Count == 0 ? 1 : journal.Max(c => c.Number) + 1, _clock(), kind, path, from, backup, summary);
        journal.Add(change);
        Save();
        return change;
    }

    /// <summary>Undoes change <paramref name="number"/>. What is there now is backed up first, so nothing is lost.</summary>
    public FileChange Undo(int number)
    {
        List<FileChange> journal = Journal();
        FileChange change = journal.FirstOrDefault(c => c.Number == number)
            ?? throw new InvalidOperationException($"There is no change #{number}. list_file_changes shows them.");
        if (change.Undone)
        {
            throw new InvalidOperationException($"Change #{number} has been undone already.");
        }

        if (journal.Any(c => c.Number > number && !c.Undone && SamePath(c.Path, change.Path)))
        {
            throw new InvalidOperationException($"{Show(change.Path)} was changed again after #{number}. Undo the later changes first, newest first.");
        }

        string done;
        switch (change.Kind)
        {
            case FileChangeKind.Created:
            case FileChangeKind.Copied:
                done = File.Exists(change.Path)
                    ? $"Took {Show(change.Path)} away (kept at {Park(change.Path)})"
                    : $"{Show(change.Path)} was already gone";
                break;

            case FileChangeKind.Replaced:
            case FileChangeKind.Edited:
            case FileChangeKind.ExportWritten:
                if (change.Backup is null || !File.Exists(change.Backup))
                {
                    throw new InvalidOperationException($"The backup for #{number} is gone, so it cannot be undone.");
                }

                string now = File.Exists(change.Path) ? Backup(change.Path) : "(nothing)";
                File.Copy(change.Backup, change.Path, overwrite: true);
                done = $"Put {Show(change.Path)} back as it was before #{number} (what was there is kept at {now})";
                break;

            case FileChangeKind.Moved:
                if (change.From is null || File.Exists(change.From))
                {
                    throw new InvalidOperationException($"Something is at {change.From} again, so {Show(change.Path)} cannot be moved back.");
                }

                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(change.From)!);
                File.Move(change.Path, change.From);
                done = $"Moved {Show(change.Path)} back to {Show(change.From)}";
                break;

            case FileChangeKind.FolderCreated:
                if (Directory.Exists(change.Path) && Directory.EnumerateFileSystemEntries(change.Path).Any())
                {
                    throw new InvalidOperationException($"{Show(change.Path)} is not empty any more, so it is left as it is.");
                }

                if (Directory.Exists(change.Path))
                {
                    Directory.Delete(change.Path);
                }

                done = $"Removed the empty folder {Show(change.Path)}";
                break;

            default:
                throw new InvalidOperationException($"Change #{number} cannot be undone.");
        }

        FileChange undone = change with { Undone = true };
        journal[journal.IndexOf(change)] = undone;
        Save();
        return undone with { Summary = done };
    }

    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Copies a file into its own backup folder; returns the copy's path.</summary>
    private string Backup(string full)
    {
        string dir = NewBackupFolder();
        string copy = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(full));
        File.Copy(full, copy);
        return copy;
    }

    /// <summary>Moves a file into the backups instead of deleting it; returns where it went.</summary>
    private string Park(string full)
    {
        string dir = NewBackupFolder();
        string parked = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(full));
        File.Move(full, parked);
        return parked;
    }

    private string NewBackupFolder()
    {
        string dir = System.IO.Path.Combine(_folder, _clock().ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private string JournalPath => System.IO.Path.Combine(_folder, "journal.json");

    private List<FileChange> Journal()
    {
        if (_journal is not null)
        {
            return _journal;
        }

        try
        {
            _journal = File.Exists(JournalPath) ? JsonSerializer.Deserialize<List<FileChange>>(File.ReadAllText(JournalPath), Json) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            _journal = [];
        }

        return _journal;
    }

    private void Save()
    {
        Directory.CreateDirectory(_folder);
        string temp = JournalPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_journal, Json));
        File.Move(temp, JournalPath, overwrite: true);
    }
}
