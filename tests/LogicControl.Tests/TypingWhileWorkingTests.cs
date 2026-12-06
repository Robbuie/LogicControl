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
/// The panel while Claude works: Send stays on, what is sent reaches Claude at its next step, and
/// nothing is stopped or lost.
/// </summary>
public class TypingWhileWorkingTests
{
    /// <summary>Answers requests in order; each waits until the test lets it go, so the test can type meanwhile.</summary>
    private sealed class GatedApi(params string[] streams) : HttpMessageHandler
    {
        private readonly List<TaskCompletionSource> _gates = streams.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToList();
        private readonly List<TaskCompletionSource> _arrived = streams.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToList();
        private int _next;

        public List<JsonObject> Requests { get; } = [];

        public Task Arrived(int i) => _arrived[i].Task;

        public void Release(int i) => _gates[i].TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int i = _next++;
            Requests.Add((JsonObject)JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!);
            _arrived[i].TrySetResult();
            await _gates[i].Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(streams[i], Encoding.UTF8, "text/event-stream") };
        }
    }

    private static string Sse(params object[] events) =>
        string.Concat(events.Select(e => $"event: x\ndata: {JsonSerializer.Serialize(e)}\n\n"));

    private static string ToolCall(string id, string name) => Sse(
        new { type = "message_start", message = new { usage = new { input_tokens = 10, output_tokens = 1 } } },
        new { type = "content_block_start", index = 0, content_block = new { type = "tool_use", id, name, input = new { } } },
        new { type = "content_block_delta", index = 0, delta = new { type = "input_json_delta", partial_json = "{}" } },
        new { type = "content_block_stop", index = 0 },
        new { type = "message_delta", delta = new { stop_reason = "tool_use" }, usage = new { output_tokens = 5 } },
        new { type = "message_stop" });

    private static string Answer(string text) => Sse(
        new { type = "message_start", message = new { usage = new { input_tokens = 10, output_tokens = 1 } } },
        new { type = "content_block_start", index = 0, content_block = new { type = "text", text = "" } },
        new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text } },
        new { type = "content_block_stop", index = 0 },
        new { type = "message_delta", delta = new { stop_reason = "end_turn" }, usage = new { output_tokens = 5 } },
        new { type = "message_stop" });

    private static string AllText(JsonObject request) => request["messages"]!.ToJsonString();

    [Fact]
    public async Task AMessageSentDuringAToolStepRidesWithItsResults()
    {
        var api = new GatedApi(ToolCall("toolu_1", "list_drafts"), Answer("Done."));
        var main = new MainViewModel(new MemoryKeyStore("sk-ant-test-0000000000"), () => api, backend: AssistantBackend.ApiKey);
        AssistantViewModel chat = main.Assistant;

        chat.Input = "Review the drafts";
        Task turn = chat.SendAsync();
        await api.Arrived(0);
        Assert.True(chat.IsBusy);

        chat.Input = "and check the tag names too";
        Assert.True(chat.SendCommand.CanExecute(null));
        await chat.SendAsync();
        Assert.Equal(string.Empty, chat.Input);
        Assert.True(chat.IsBusy);

        api.Release(0);
        await api.Arrived(1);
        api.Release(1);
        await turn;

        Assert.Equal(2, api.Requests.Count);
        Assert.Contains("and check the tag names too", AllText(api.Requests[1]));
        Assert.Equal(2, chat.Items.OfType<ChatMessageViewModel>().Count(m => m.Role == ChatRole.User));
        Assert.False(chat.IsBusy);
    }

    [Fact]
    public async Task AMessageSentDuringTheFinalAnswerIsAskedNextWithoutAStop()
    {
        var api = new GatedApi(Answer("Line 3."), Answer("Fast is the reject gate."));
        var main = new MainViewModel(new MemoryKeyStore("sk-ant-test-0000000000"), () => api, backend: AssistantBackend.ApiKey);
        AssistantViewModel chat = main.Assistant;

        chat.Input = "What line is this?";
        Task turn = chat.SendAsync();
        await api.Arrived(0);
        chat.Input = "what is the Fast program for?";
        await chat.SendAsync();

        api.Release(0);
        await api.Arrived(1);
        Assert.True(chat.IsBusy);
        api.Release(1);
        await turn;

        Assert.Contains("what is the Fast program for?", AllText(api.Requests[1]));
        Assert.DoesNotContain("Stopped.", string.Join("|", chat.Items.OfType<ChatNoticeViewModel>().Select(n => n.Text)));
    }

    [Fact]
    public async Task StoppingPutsWhatClaudeNeverGotBackInTheBox()
    {
        var api = new GatedApi(Answer("never"));
        var main = new MainViewModel(new MemoryKeyStore("sk-ant-test-0000000000"), () => api, backend: AssistantBackend.ApiKey);
        AssistantViewModel chat = main.Assistant;

        chat.Input = "Review everything";
        Task turn = chat.SendAsync();
        await api.Arrived(0);
        chat.Input = "only MainProgram";
        await chat.SendAsync();

        chat.StopCommand.Execute(null);
        await turn;

        Assert.Equal("only MainProgram", chat.Input);
        Assert.False(chat.IsBusy);
    }
}
