using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LogicControl.App.ViewModels;
using LogicControl.App.ViewModels.Assistant;
using LogicControl.Core.Assistant;
using Xunit;

namespace LogicControl.Tests;

/// <summary>
/// The Claude panel's chat history: chats are saved after each answer, listed by the comparison,
/// program or controller they were about, and picked up again - Claude Code by session id, the API
/// by its messages - after a restart, an update or a New chat.
/// </summary>
public class ChatHistoryTests
{
    private static string TempFolder() => Path.Combine(Path.GetTempPath(), $"lc-chats-{Guid.NewGuid():N}");

    private static SavedChat Chat(string id, string? controller, DateTimeOffset updated, string[]? programs = null, string? compare = null) => new()
    {
        Id = id,
        Title = "About " + id,
        Controller = controller,
        Programs = programs ?? [],
        CompareController = compare,
        Backend = "ClaudeCode",
        Started = updated,
        Updated = updated,
        Resume = "session-" + id,
        Entries = [new ChatEntry(ChatEntryKind.User, "hello " + id), new ChatEntry(ChatEntryKind.Assistant, "hi")],
    };

    // ------------------------------------------------------------------ the store

    [Fact]
    public void ChatsSurviveARestartAndTheListLeavesTheTranscriptsOnDisk()
    {
        string folder = TempFolder();
        var now = new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
        var history = new ChatHistory(folder);
        history.Save(Chat("a", "Line3_PLC", now.AddHours(-2)));
        history.Save(Chat("b", "Line3_PLC", now));
        Assert.Null(history.LastError);

        var reopened = new ChatHistory(folder);
        IReadOnlyList<SavedChat> recent = reopened.Recent();
        Assert.Equal(new[] { "b", "a" }, recent.Select(c => c.Id));
        Assert.Empty(recent[0].Entries);
        Assert.Null(recent[0].Resume);

        SavedChat whole = reopened.Load("a")!;
        Assert.Equal("session-a", whole.Resume);
        Assert.Equal(ChatEntryKind.User, whole.Entries[0].Kind);
        Assert.Equal("hello a", whole.Entries[0].Text);

        // Saving again moves it to the top; deleting takes it off the list and the disk.
        reopened.Save(whole with { Updated = now.AddMinutes(5) });
        Assert.Equal("a", reopened.Recent()[0].Id);
        Assert.True(reopened.Delete("a"));
        Assert.Equal(new[] { "b" }, new ChatHistory(folder).Recent().Select(c => c.Id));
        Assert.Null(new ChatHistory(folder).Load("a"));
    }

    [Fact]
    public void ADamagedIndexIsRebuiltFromTheChatFiles()
    {
        string folder = TempFolder();
        var history = new ChatHistory(folder);
        history.Save(Chat("a", "Line3_PLC", DateTimeOffset.Now));
        File.WriteAllText(Path.Combine(folder, "index.json"), "{ not json");
        File.WriteAllText(Path.Combine(folder, "broken.json"), "also not json");

        SavedChat only = Assert.Single(new ChatHistory(folder).Recent());
        Assert.Equal("a", only.Id);
    }

    [Fact]
    public void ScopesPickTheChatsAboutTheComparisonTheProgramOrTheController()
    {
        var now = DateTimeOffset.Now;
        var history = new ChatHistory(null);
        history.Save(Chat("line3", "Line3_PLC", now, ["MainProgram"]));
        history.Save(Chat("conveyor", "line3_plc", now, ["Conveyor"]));
        history.Save(Chat("compare", "Line3_PLC", now, compare: "RobotCell_PLC"));
        history.Save(Chat("robot", "RobotCell_PLC", now));
        history.Save(Chat("nothing", null, now));

        string[] Ids(ChatScope scope, string? program = null, string? other = null) =>
            [.. history.Recent(scope, "LINE3_PLC", program, other).Select(c => c.Id).Order()];

        Assert.Equal(new[] { "compare", "conveyor", "line3" }, Ids(ChatScope.Controller));
        Assert.Equal(new[] { "conveyor" }, Ids(ChatScope.Program, "conveyor"));
        Assert.Equal(new[] { "compare" }, Ids(ChatScope.Compare, other: "robotcell_plc"));
        Assert.Equal(5, Ids(ChatScope.All).Length);
        Assert.Empty(history.Recent(ChatScope.Controller, null, null, null));
    }

    [Fact]
    public void TitlesAreTheFirstQuestionCutShort()
    {
        Assert.Equal("Why does the jam timer never time out?", SavedChat.TitleFor("  Why does the jam\n timer never time out?  "));
        string title = SavedChat.TitleFor(new string('x', 200));
        Assert.Equal(80, title.Length);
        Assert.EndsWith("...", title, StringComparison.Ordinal);
    }

    [Fact]
    public void TheListSaysWhenTheWayAListOfChatsDoes()
    {
        var now = new DateTimeOffset(2026, 12, 17, 15, 0, 0, TimeSpan.Zero).ToLocalTime();
        Assert.Equal("just now", AssistantViewModel.When(now.AddSeconds(-20), now));
        Assert.Equal("25 min ago", AssistantViewModel.When(now.AddMinutes(-25), now));
        Assert.Equal("yesterday", AssistantViewModel.When(now.AddDays(-1), now));
        Assert.Equal("3 Nov", AssistantViewModel.When(new DateTimeOffset(2026, 11, 3, 12, 0, 0, now.Offset), now));
        Assert.Equal("3 Nov 2025", AssistantViewModel.When(new DateTimeOffset(2025, 11, 3, 12, 0, 0, now.Offset), now));
    }

    // ------------------------------------------------------------------ Claude Code

    /// <summary>A claude that answers every question with the same script, and remembers how it was started.</summary>
    private sealed class FakeClaude : IClaudeCodeLauncher
    {
        public List<IReadOnlyList<string>> Starts { get; } = [];

        public Func<string, IEnumerable<string>> Answer { get; set; } = _ => [];

        public string ErrorText { get; set; } = string.Empty;

        public IClaudeCodeProcess Start(string executable, IReadOnlyList<string> arguments, string workingDirectory)
        {
            Starts.Add(arguments);
            return new Proc(Answer, ErrorText);
        }

        private sealed class Proc : IClaudeCodeProcess
        {
            private readonly BlockingCollection<string?> _out = [];

            public Proc(Func<string, IEnumerable<string>> answer, string errors)
            {
                ErrorText = errors;
                Input = new LineWriter(line =>
                {
                    string q = (string)JsonNode.Parse(line)!["message"]!["content"]!;
                    foreach (string reply in answer(q))
                    {
                        _out.Add(reply);
                    }
                });
            }

            public TextWriter Input { get; }

            public TextReader Output => new LineReader(_out);

            public string ErrorText { get; }

            public bool HasExited { get; private set; }

            public int? ExitCode => HasExited ? 1 : null;

            public void Kill()
            {
                HasExited = true;
                _out.Add(null);
            }

            public void Dispose() => Kill();
        }

        private sealed class LineWriter(Action<string> onLine) : StringWriter
        {
            public override Task WriteLineAsync(string? value)
            {
                onLine(value ?? string.Empty);
                return Task.CompletedTask;
            }
        }

        private sealed class LineReader(BlockingCollection<string?> lines) : TextReader
        {
            public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) =>
                new(Task.Run(() => lines.Take(), CancellationToken.None));
        }
    }

    private static (MainViewModel Main, FakeClaude Claude) ClaudeCodePanel(ChatHistory chats)
    {
        var claude = new FakeClaude();
        var env = new ClaudeCodeEnvironment
        {
            Launcher = claude,
            Check = _ => Task.FromResult(new ClaudeCodeStatus(ClaudeCodeState.Ready, "/fake/claude", "your Claude plan")),
            DataFolder = Path.Combine(Path.GetTempPath(), $"lc-panel-{Guid.NewGuid():N}"),
            SelfExecutable = "/fake/LogicControl.exe",
        };
        return (new MainViewModel(claudeCode: env, chats: chats), claude);
    }

    private static IEnumerable<string> Turn(string session, string text, string? readProgram = null)
    {
        yield return $$"""{"type":"system","subtype":"init","session_id":"{{session}}","mcp_servers":[{"name":"logiccontrol","status":"connected"}]}""";
        if (readProgram is not null)
        {
            yield return $$$"""{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t1","name":"mcp__logiccontrol__list_routines","input":{"program":"{{{readProgram}}}"}}]}}""";
            yield return """{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"t1","content":"MainRoutine","is_error":false}]}}""";
        }

        yield return new JsonObject
        {
            ["type"] = "assistant",
            ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) },
        }.ToJsonString();
        yield return $$$"""{"type":"result","subtype":"success","is_error":false,"session_id":"{{{session}}}","usage":{"input_tokens":10,"output_tokens":5}}""";
    }

    [Fact]
    public async Task AClaudeCodeChatIsSavedAndPickedUpAfterARestart()
    {
        string folder = TempFolder();
        (MainViewModel main, FakeClaude claude) = ClaudeCodePanel(new ChatHistory(folder));
        await main.OpenAsync(Fixture.PathOf("Line3.L5X"));
        string controller = main.Analysis!.Project.Controller.Name;
        AssistantViewModel chat = main.Assistant;
        await chat.CheckClaudeCodeAsync();

        claude.Answer = _ => Turn("sess-42", "It runs the conveyors.", readProgram: "MainProgram");
        chat.Input = "What does MainProgram do?";
        await chat.SendAsync();
        chat.Shutdown();

        // After the restart (a new window over the same folder), the empty panel offers the chat.
        (MainViewModel again, FakeClaude claude2) = ClaudeCodePanel(new ChatHistory(folder));
        await again.OpenAsync(Fixture.PathOf("Line3.L5X"));
        AssistantViewModel panel = again.Assistant;
        await panel.CheckClaudeCodeAsync();
        Assert.True(panel.ShowLastChat);
        SavedChat last = panel.LastChat!;
        Assert.Equal("What does MainProgram do?", last.Title);
        Assert.Equal(controller, last.Controller);
        Assert.Contains("MainProgram", last.Programs);

        // The list, by controller, has it too.
        panel.IsHistoryOpen = true;
        ChatHistoryItemViewModel row = Assert.Single(panel.RecentChats);
        Assert.Contains(panel.HistoryScopes, s => s.Scope == ChatScope.Controller);

        // Picking it up puts the conversation back on screen and the next question resumes the session.
        panel.OpenChatCommand.Execute(row);
        Assert.False(panel.IsHistoryOpen);
        Assert.Equal("It runs the conveyors.", panel.Items.OfType<ChatMessageViewModel>().Last().Text);
        Assert.Equal("Listing routines in MainProgram", Assert.Single(panel.Items.OfType<ToolActivityViewModel>()).Summary);
        Assert.Contains("Picked up this chat", panel.Items.OfType<ChatNoticeViewModel>().Last().Text, StringComparison.Ordinal);

        claude2.Answer = _ => Turn("sess-42", "Yes, and the jam timer too.");
        panel.Input = "Anything else?";
        await panel.SendAsync();

        IReadOnlyList<string> args = Assert.Single(claude2.Starts);
        Assert.Equal("sess-42", args[args.ToList().IndexOf("--resume") + 1]);

        // It is still one chat in the history, now with both questions.
        SavedChat saved = Assert.Single(again.Chats.Recent());
        Assert.Equal(last.Id, saved.Id);
        Assert.Equal(2, again.Chats.Load(saved.Id)!.Entries.Count(e => e.Kind == ChatEntryKind.User));
        panel.Shutdown();
    }

    [Fact]
    public async Task AChatClaudeCodeHasLostStartsFreshInsteadOfFailingEveryTime()
    {
        var claude = new FakeClaude { ErrorText = "No conversation found with session ID: gone-1" };
        var session = new ClaudeCodeSession(new ClaudeCodeOptions
        {
            Executable = "claude",
            McpConfigFile = "mcp.json",
            SystemPromptFile = "prompt.txt",
            WorkingDirectory = Path.Combine(Path.GetTempPath(), "lc-claude-test"),
        }, claude);
        session.Resume("gone-1");
        Assert.Equal("gone-1", session.Snapshot());

        claude.Answer = _ => [null!]; // exits without a word, as claude does for an unknown session
        var error = await Assert.ThrowsAsync<ClaudeApiException>(() => session.RunTurnAsync("hello", null, new NullSink()));
        Assert.Equal(ClaudeCodeSession.ResumeLost, error.Message);
        Assert.Null(session.Snapshot());

        // The next question starts a new session: no --resume.
        claude.ErrorText = string.Empty;
        claude.Answer = _ => Turn("fresh-1", "Hello.");
        await session.RunTurnAsync("hello", null, new NullSink());
        Assert.DoesNotContain("--resume", claude.Starts[^1]);
        Assert.Equal("fresh-1", session.Snapshot());
        session.Dispose();
    }

    private sealed class NullSink : IAssistantSink
    {
        public void TextDelta(string text)
        {
        }

        public void ToolStarted(string id, string name, JsonElement input)
        {
        }

        public void ToolFinished(string id, string name, ToolResult result)
        {
        }

        public void UsageUpdated(Usage total)
        {
        }

        public void Notice(string text)
        {
        }
    }

    // ------------------------------------------------------------------ the API

    private sealed class ScriptedApi(params string[] answers) : HttpMessageHandler
    {
        private int _next;

        public List<JsonObject> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((JsonObject)JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!);
            string text = answers[Math.Min(_next++, answers.Length - 1)];
            string body = string.Concat(new object[]
            {
                new { type = "message_start", message = new { usage = new { input_tokens = 5, output_tokens = 1 } } },
                new { type = "content_block_start", index = 0, content_block = new { type = "text", text = "" } },
                new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text } },
                new { type = "content_block_stop", index = 0 },
                new { type = "message_delta", delta = new { stop_reason = "end_turn" }, usage = new { output_tokens = 3 } },
                new { type = "message_stop" },
            }.Select(e => $"event: x\ndata: {JsonSerializer.Serialize(e)}\n\n"));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };
        }
    }

    [Fact]
    public async Task AnApiChatGoesOnWithItsEarlierMessages()
    {
        var api = new ScriptedApi("First answer.", "Second answer.");
        var main = new MainViewModel(keys: new MemoryKeyStore("sk-ant-test-0123456789"), handler: () => api, backend: AssistantBackend.ApiKey);
        AssistantViewModel chat = main.Assistant;

        chat.Input = "First question";
        await chat.SendAsync();
        SavedChat saved = Assert.Single(main.Chats.Recent());
        Assert.Equal("ApiKey", saved.Backend);

        // A new chat, then back to the old one: the next request carries the earlier exchange.
        chat.NewChatCommand.Execute(null);
        Assert.True(chat.ShowLastChat);
        chat.OpenChatCommand.Execute(chat.LastChat);
        chat.Input = "Second question";
        await chat.SendAsync();

        JsonArray messages = api.Requests[^1]["messages"]!.AsArray();
        Assert.Equal(3, messages.Count);
        Assert.Equal("First answer.", (string?)messages[1]!["content"]![0]!["text"]);
    }

    [Fact]
    public async Task DeletingAChatTakesItOffTheList()
    {
        var api = new ScriptedApi("Answer.");
        var main = new MainViewModel(keys: new MemoryKeyStore("sk-ant-test-0123456789"), handler: () => api, backend: AssistantBackend.ApiKey);
        AssistantViewModel chat = main.Assistant;
        chat.Input = "A question";
        await chat.SendAsync();

        chat.IsHistoryOpen = true;
        ChatHistoryItemViewModel row = Assert.Single(chat.RecentChats);
        Assert.True(row.IsCurrent);
        chat.DeleteChatCommand.Execute(row);

        Assert.Empty(chat.RecentChats);
        Assert.True(chat.NoRecentChats);
        Assert.Empty(main.Chats.Recent());
    }
}
