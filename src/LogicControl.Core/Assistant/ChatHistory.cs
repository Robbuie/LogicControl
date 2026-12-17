using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LogicControl.Core.Assistant;

/// <summary>What a line of a saved chat was.</summary>
public enum ChatEntryKind
{
    User,
    Assistant,
    Notice,
    Error,
    Tool,
}

/// <summary>
/// One line of a saved chat, as the panel showed it. A tool line keeps the tool's name, the
/// summary shown (<see cref="Text"/>), what it returned (<see cref="Detail"/>) and its level.
/// </summary>
public sealed record ChatEntry(ChatEntryKind Kind, string Text, string? Name = null, string? Detail = null, string? Level = null);

/// <summary>Which saved chats the history list shows.</summary>
public enum ChatScope
{
    /// <summary>Chats about the program on screen, in the open controller.</summary>
    Program,

    /// <summary>Chats about the open controller.</summary>
    Controller,

    /// <summary>Chats held while comparing the open controller with the same other controller.</summary>
    Compare,

    /// <summary>Every chat.</summary>
    All,
}

/// <summary>
/// A chat as it was saved: what it was about, how to pick it up again, and - when loaded whole -
/// what was said. <see cref="ChatHistory.Recent"/> gives the chats without <see cref="Entries"/>
/// and <see cref="Resume"/>; <see cref="ChatHistory.Load"/> gives them whole.
/// </summary>
public sealed record SavedChat
{
    public required string Id { get; init; }

    /// <summary>The first question, cut short - what the list shows.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>The open controller when the chat started; null when nothing was open.</summary>
    public string? Controller { get; init; }

    /// <summary>File name of the open export.</summary>
    public string? ProjectFile { get; init; }

    /// <summary>Programs the chat was about: on screen when a question was asked, or read or drafted by Claude.</summary>
    public IReadOnlyList<string> Programs { get; init; } = [];

    /// <summary>The other export's controller, when the chat was held during a comparison.</summary>
    public string? CompareController { get; init; }

    public string? CompareFile { get; init; }

    /// <summary>"ClaudeCode" or "ApiKey" - a chat goes on with the back end it was held with.</summary>
    public string Backend { get; init; } = string.Empty;

    public string Model { get; init; } = string.Empty;

    public DateTimeOffset Started { get; init; }

    public DateTimeOffset Updated { get; init; }

    /// <summary>
    /// What the back end needs to go on (see <see cref="IConversation.Snapshot"/>): Claude Code's
    /// session id, or the API conversation's messages. Null when it cannot be picked up - the chat
    /// is still shown.
    /// </summary>
    public string? Resume { get; init; }

    public IReadOnlyList<ChatEntry> Entries { get; init; } = [];

    /// <summary>The list's title for a chat that starts with <paramref name="question"/>.</summary>
    public static string TitleFor(string question)
    {
        string flat = string.Join(' ', (question ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= 80 ? flat : flat[..77].TrimEnd() + "...";
    }

    public bool IsAbout(ChatScope scope, string? controller, string? program, string? compareController) => scope switch
    {
        ChatScope.All => true,
        ChatScope.Controller => controller is not null && Same(Controller, controller),
        ChatScope.Program => controller is not null && program is not null && Same(Controller, controller)
            && Programs.Any(p => Same(p, program)),
        ChatScope.Compare => controller is not null && compareController is not null && Same(Controller, controller)
            && Same(CompareController, compareController),
        _ => false,
    };

    private static bool Same(string? a, string? b) => a is not null && b is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The assistant panel's past chats, so one can be picked up again - after a restart, an update,
/// or a New chat - like the chat history in VS Code. One file per chat in
/// <c>%LOCALAPPDATA%\LogicControl\chats\</c> plus <c>index.json</c>, the list without the
/// transcripts.
///
/// <para>The chats are the panel's own: nothing here reaches the project or a controller. A damaged
/// file is a chat that is not listed; a damaged or missing index is rebuilt from the files. A save
/// that fails is kept for the session and reported by <see cref="LastError"/>. A <c>null</c> folder
/// keeps everything in memory (tests, and anything else that does not want files).</para>
/// </summary>
public sealed class ChatHistory
{
    private const string IndexFile = "index.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string? _folder;
    private readonly Dictionary<string, SavedChat> _whole = new(StringComparer.Ordinal);
    private List<SavedChat>? _index;

    public ChatHistory(string? folder) => _folder = folder;

    /// <summary>%LOCALAPPDATA%\LogicControl\chats - beside memory, accepted.json and the logs.</summary>
    public static string DefaultFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "LogicControl",
        "chats");

    /// <summary>Why the last save or delete did not reach the disk, or null.</summary>
    public string? LastError { get; private set; }

    /// <summary>Every chat, newest first, without transcripts.</summary>
    public IReadOnlyList<SavedChat> Recent() => [.. Index().OrderByDescending(c => c.Updated)];

    /// <summary>The chats <see cref="SavedChat.IsAbout"/> the scope, newest first.</summary>
    public IReadOnlyList<SavedChat> Recent(ChatScope scope, string? controller, string? program, string? compareController) =>
        [.. Recent().Where(c => c.IsAbout(scope, controller, program, compareController))];

    /// <summary>The chat whole - transcript and resume state - or null when it is gone or unreadable.</summary>
    public SavedChat? Load(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (_whole.TryGetValue(id, out SavedChat? kept))
        {
            return kept;
        }

        return _folder is null ? null : Read(PathFor(id));
    }

    /// <summary>Saves the chat whole and puts it at the top of the list.</summary>
    public void Save(SavedChat chat)
    {
        ArgumentNullException.ThrowIfNull(chat);
        LastError = null;
        _whole[chat.Id] = chat;
        List<SavedChat> index = Index();
        index.RemoveAll(c => c.Id == chat.Id);
        index.Add(chat with { Entries = [], Resume = null });

        if (_folder is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_folder);
            WriteAtomically(PathFor(chat.Id), JsonSerializer.Serialize(chat, Options));
            WriteIndex(index);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LastError = ex.Message;
        }
    }

    /// <summary>Removes a chat from the list and the disk. Asked for by the user, one chat at a time.</summary>
    public bool Delete(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        LastError = null;
        _whole.Remove(id);
        List<SavedChat> index = Index();
        bool removed = index.RemoveAll(c => c.Id == id) > 0;
        if (_folder is null)
        {
            return removed;
        }

        try
        {
            string path = PathFor(id);
            if (File.Exists(path))
            {
                File.Delete(path);
                removed = true;
            }

            WriteIndex(index);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LastError = ex.Message;
        }

        return removed;
    }

    /// <summary>A new chat id: sortable by time, safe as a file name.</summary>
    public static string NewId(DateTimeOffset now) =>
        now.UtcDateTime.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8];

    // ------------------------------------------------------------------ the files

    private List<SavedChat> Index()
    {
        if (_index is not null)
        {
            return _index;
        }

        _index = [];
        if (_folder is null || !Directory.Exists(_folder))
        {
            return _index;
        }

        try
        {
            string path = Path.Combine(_folder, IndexFile);
            if (File.Exists(path) && JsonSerializer.Deserialize<List<SavedChat>>(File.ReadAllText(path), Options) is { } read)
            {
                // Only chats whose file is still there; a file the index missed is added below.
                _index = [.. read.Where(c => c.Id is { Length: > 0 } && File.Exists(PathFor(c.Id)))];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            _index = [];
        }

        try
        {
            var known = new HashSet<string>(_index.Select(c => c.Id), StringComparer.Ordinal);
            foreach (string file in Directory.EnumerateFiles(_folder, "*.json"))
            {
                string id = Path.GetFileNameWithoutExtension(file);
                if (string.Equals(Path.GetFileName(file), IndexFile, StringComparison.OrdinalIgnoreCase) || known.Contains(id))
                {
                    continue;
                }

                if (Read(file) is { } chat)
                {
                    _index.Add(chat with { Entries = [], Resume = null });
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // What could be listed is listed.
        }

        return _index;
    }

    private static SavedChat? Read(string path)
    {
        try
        {
            return File.Exists(path) && JsonSerializer.Deserialize<SavedChat>(File.ReadAllText(path), Options) is { Id.Length: > 0 } chat
                ? chat
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private void WriteIndex(List<SavedChat> index)
    {
        Directory.CreateDirectory(_folder!);
        WriteAtomically(Path.Combine(_folder!, IndexFile), JsonSerializer.Serialize(index, Options));
    }

    private static void WriteAtomically(string path, string text)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, text, Encoding.UTF8);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Ids are made by <see cref="NewId"/>; anything else is made safe so it is always a file name in the folder.</summary>
    private string PathFor(string id)
    {
        var name = new StringBuilder(id.Length);
        foreach (char c in id)
        {
            name.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        }

        return Path.Combine(_folder!, name + ".json");
    }
}
