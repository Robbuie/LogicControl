using System.Globalization;
using System.Text;
using System.Text.Json;
using LogicControl.Core.Logic;
using LogicControl.Core.Model;

namespace LogicControl.Core.Assistant;

/// <summary>Who wrote a note - shown beside it, so the engineer can tell what they said from what Claude concluded.</summary>
public enum MemoryAuthor
{
    User,
    Claude,
}

/// <summary>
/// One thing remembered about a controller, or about one of its programs.
/// </summary>
/// <param name="Id">Numbered per controller, never reused, so "forget note 4" means the same note all session.</param>
/// <param name="Program">Null for the whole controller.</param>
/// <param name="RefersTo">Tags, routines (Program/Routine) or programs the note depends on - checked against each export so a note about something since removed says so.</param>
public sealed record MemoryNote(
    int Id,
    string? Program,
    string Text,
    IReadOnlyList<string> RefersTo,
    MemoryAuthor Author,
    DateTimeOffset Saved)
{
    public string ScopeText => Program ?? "controller";
}

/// <summary>
/// What the assistant remembers between chats: short notes kept per controller and per program,
/// in <c>%LOCALAPPDATA%\LogicControl\memory\&lt;controller&gt;.json</c>. A new chat about
/// Line3_PLC starts from what was worked out, or told, the last time - what a program drives,
/// the site's conventions, the cause of last month's fault.
///
/// <para>Keyed by controller name, like accepted findings, so a fresh export of the same
/// controller keeps its notes wherever it is saved; program notes by controller and program,
/// because every controller has a MainProgram. Names are compared ignoring case.</para>
///
/// <para>Nothing here reaches the project or a controller - the notes are the assistant's own,
/// and the engineer sees each one as it is saved and can make it forget any of them. Reading never
/// throws (a damaged file is no notes); a write that fails is reported by <see cref="LastError"/>
/// and the note is kept for the session. A <c>null</c> folder keeps everything in memory.</para>
/// </summary>
public sealed class ProjectMemory
{
    /// <summary>Longest note kept. A note is a fact, not a report.</summary>
    public const int MaxNoteLength = 600;

    /// <summary>Most notes per controller. Past it, old ones have to be merged or forgotten.</summary>
    public const int MaxNotesPerController = 300;

    /// <summary>Roughly how much of the notes a chat starts with; the rest is a memory_read away.</summary>
    public const int SummaryChars = 3000;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private readonly string? _folder;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<string, Stored> _loaded = new(StringComparer.OrdinalIgnoreCase);

    public ProjectMemory(string? folder, Func<DateTimeOffset>? clock = null)
    {
        _folder = folder;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>%LOCALAPPDATA%\LogicControl\memory - beside accepted.json and the logs.</summary>
    public static string DefaultFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "LogicControl",
        "memory");

    /// <summary>Why the last save did not reach the disk, or null.</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// The controller's notes: all of them, or with <paramref name="program"/> the controller-wide
    /// ones and that program's.
    /// </summary>
    public IReadOnlyList<MemoryNote> NotesFor(string controller, string? program = null)
    {
        ArgumentNullException.ThrowIfNull(controller);
        return Load(controller).Notes
            .Where(n => program is null || n.Program is null || Same(n.Program, program))
            .Select(n => n.ToNote())
            .ToList();
    }

    /// <summary>
    /// Remembers <paramref name="text"/>. The same text again in the same place (case and spacing
    /// aside) is the note already kept, not a second one.
    /// </summary>
    public MemoryNote Add(string controller, string? program, string text, IReadOnlyList<string> refersTo, MemoryAuthor author)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(refersTo);
        string clean = Normalise(text);
        if (clean.Length == 0)
        {
            throw new ArgumentException("A note needs some text.");
        }

        if (clean.Length > MaxNoteLength)
        {
            throw new ArgumentException($"A note is at most {MaxNoteLength} characters; this one is {clean.Length}. Keep the fact, drop the explanation.");
        }

        program = string.IsNullOrWhiteSpace(program) ? null : program.Trim();
        Stored stored = Load(controller);
        if (stored.Notes.FirstOrDefault(n => Same(n.Program, program) && Same(n.Text, clean)) is { } existing)
        {
            return existing.ToNote();
        }

        if (stored.Notes.Count >= MaxNotesPerController)
        {
            throw new ArgumentException($"{controller} already has {MaxNotesPerController} notes. Merge or forget some first.");
        }

        var note = new StoredNote
        {
            Id = ++stored.LastId,
            Program = program,
            Text = clean,
            RefersTo = refersTo.Select(r => r.Trim()).Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Author = author,
            Saved = _clock(),
        };

        stored.Notes.Add(note);
        Write(controller, stored);
        return note.ToNote();
    }

    /// <summary>Forgets note <paramref name="id"/>; false if there is none.</summary>
    public bool Remove(string controller, int id)
    {
        ArgumentNullException.ThrowIfNull(controller);
        Stored stored = Load(controller);
        if (stored.Notes.RemoveAll(n => n.Id == id) == 0)
        {
            return false;
        }

        Write(controller, stored);
        return true;
    }

    /// <summary>
    /// What <paramref name="note"/> depends on that <paramref name="project"/> no longer has: its
    /// program, and any tag, routine or program it refers to. Empty when the note still fits.
    /// </summary>
    public static IReadOnlyList<string> Missing(MemoryNote note, PlcProject project)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(project);
        var missing = new List<string>();

        if (note.Program is { } program && !HasProgram(project, program))
        {
            missing.Add("program " + program);
        }

        foreach (string reference in note.RefersTo)
        {
            if (!Exists(project, reference))
            {
                missing.Add(reference);
            }
        }

        return missing;
    }

    /// <summary>
    /// The notes as a chat starts with them: <paramref name="focusProgram"/>'s first, then the
    /// controller's, then the rest, cut at about <see cref="SummaryChars"/> with a count of what
    /// was left out. Empty when there is nothing.
    /// </summary>
    public static string Summary(IReadOnlyList<MemoryNote> notes, PlcProject? project, string? focusProgram)
    {
        ArgumentNullException.ThrowIfNull(notes);
        if (notes.Count == 0)
        {
            return string.Empty;
        }

        IEnumerable<MemoryNote> ordered = notes
            .OrderBy(n => focusProgram is not null && Same(n.Program, focusProgram) ? 0 : n.Program is null ? 1 : 2)
            .ThenByDescending(n => n.Saved);

        var sb = new StringBuilder();
        int shown = 0;
        foreach (MemoryNote note in ordered)
        {
            string line = Line(note, project);
            if (sb.Length + line.Length > SummaryChars && shown > 0)
            {
                break;
            }

            sb.AppendLine(line);
            shown++;
        }

        if (shown < notes.Count)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"... and {notes.Count - shown} more - memory_read lists them all.");
        }

        return sb.ToString();
    }

    /// <summary>"#4 [MainProgram] text (Claude, 2026-12-06)", with what it depends on that is gone.</summary>
    public static string Line(MemoryNote note, PlcProject? project)
    {
        ArgumentNullException.ThrowIfNull(note);
        string line = $"#{note.Id} [{note.ScopeText}] {note.Text} ({(note.Author == MemoryAuthor.User ? "user" : "Claude")}, {note.Saved.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})";
        if (project is not null && Missing(note, project) is { Count: > 0 } missing)
        {
            line += $" - may be out of date: {string.Join(", ", missing)} not in this export";
        }

        return line;
    }

    // ------------------------------------------------------------------ lookups

    private static bool HasProgram(PlcProject project, string name) =>
        project.Programs.Any(p => Same(p.Name, name)) || project.AddOnInstructions.Any(a => Same(a.Name, name));

    private static bool Exists(PlcProject project, string reference)
    {
        int slash = reference.IndexOf('/', StringComparison.Ordinal);
        if (slash > 0)
        {
            string owner = reference[..slash];
            string rest = reference[(slash + 1)..];
            return project.AllRoutines.Any(r => Same(r.Owner, owner) && Same(r.Name, rest))
                || project.Programs.Any(p => Same(p.Name, owner) && p.Tags.Any(t => Same(t.Name, BaseName(rest))));
        }

        string name = BaseName(reference);
        return project.AllTags.Any(t => Same(t.Name, name))
            || HasProgram(project, name)
            || project.AllRoutines.Any(r => Same(r.Name, name))
            || project.Modules.Any(m => Same(m.Name, name))
            || project.DataTypes.Any(d => Same(d.Name, name));
    }

    private static string BaseName(string operand) => TagReference.BaseNames(operand).FirstOrDefault() ?? operand;

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string Normalise(string? text) => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // ------------------------------------------------------------------ the files

    private Stored Load(string controller)
    {
        if (_loaded.TryGetValue(controller, out Stored? stored))
        {
            return stored;
        }

        stored = new Stored { Controller = controller };
        if (_folder is not null)
        {
            try
            {
                string path = PathFor(controller);
                if (File.Exists(path) && JsonSerializer.Deserialize<Stored>(File.ReadAllText(path), Options) is { } read)
                {
                    read.Notes ??= [];
                    read.LastId = Math.Max(read.LastId, read.Notes.Select(n => n.Id).DefaultIfEmpty(0).Max());
                    stored = read;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
            {
                // A damaged file is no notes; the next save replaces it.
            }
        }

        _loaded[controller] = stored;
        return stored;
    }

    private void Write(string controller, Stored stored)
    {
        LastError = null;
        if (_folder is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_folder);
            string path = PathFor(controller);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(stored, Options));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LastError = ex.Message;
        }
    }

    /// <summary>Logix names are letters, digits and underscores; anything else is replaced so the name is always a file name.</summary>
    private string PathFor(string controller)
    {
        var name = new StringBuilder(controller.Length);
        foreach (char c in controller.ToLowerInvariant())
        {
            name.Append(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_');
        }

        return Path.Combine(_folder!, (name.Length == 0 ? "_" : name.ToString()) + ".json");
    }

    /// <summary>The file's shape: plain properties for System.Text.Json.</summary>
    private sealed class Stored
    {
        public string Controller { get; set; } = string.Empty;

        public int LastId { get; set; }

        public List<StoredNote> Notes { get; set; } = [];
    }

    private sealed class StoredNote
    {
        public int Id { get; set; }

        public string? Program { get; set; }

        public string Text { get; set; } = string.Empty;

        public List<string>? RefersTo { get; set; }

        public MemoryAuthor Author { get; set; }

        public DateTimeOffset Saved { get; set; }

        public MemoryNote ToNote() => new(Id, Program, Text, RefersTo ?? [], Author, Saved);
    }
}
