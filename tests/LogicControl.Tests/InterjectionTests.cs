using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LogicControl.Core.Analysis;
using LogicControl.Core.Assistant;
using LogicControl.Core.Authoring;
using Xunit;

namespace LogicControl.Tests;

/// <summary>
/// Typing while Claude works: what the user sends mid-turn reaches Claude at its next step,
/// without stopping the turn.
/// </summary>
public class InterjectionTests
{
    private sealed class Host : IToolHost
    {
        public ProjectAnalysis? Analysis => Fixture.Line3Analysed;

        public DevelopmentSet Drafts { get; } = new();

        public bool CanOpenProjects => false;

        public string? OpenProject(string path) => "no";

        public void DraftsChanged(string summary)
        {
        }
    }

    private sealed class ScriptedApi(params string[] streams) : HttpMessageHandler
    {
        private int _next;

        public List<JsonObject> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((JsonObject)JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(streams[Math.Min(_next++, streams.Length - 1)], Encoding.UTF8, "text/event-stream") };
        }
    }

    /// <summary>A sink the user "types into" while the first tool runs.</summary>
    private sealed class TypingSink(string? typed) : IAssistantSink
    {
        private string? _typed = typed;

        public StringBuilder Text { get; } = new();

        public int Taken { get; private set; }

        public void TextDelta(string text) => Text.Append(text);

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

        public string? TakeInterjection()
        {
            Taken++;
            string? t = _typed;
            _typed = null;
            return t;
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

    [Fact]
    public async Task WhatIsTypedMidTurnGoesWithTheNextToolResultsAndTheTurnCarriesOn()
    {
        var api = new ScriptedApi(ToolCall("toolu_1", "project_overview"), Answer("Done, and only the Fast program."));
        using var client = new ClaudeClient("sk-ant-test", api);
        var session = new ConversationSession(client, new LogicTools(new Host()), new AssistantOptions());
        var sink = new TypingSink("only look at the Fast program");

        await session.RunTurnAsync("Review the project", null, sink);

        Assert.Equal(2, api.Requests.Count);
        var last = (JsonArray)api.Requests[1]["messages"]!;
        var content = (JsonArray)last[^1]!["content"]!;
        Assert.Equal("tool_result", (string?)content[0]!["type"]);
        Assert.Equal("text", (string?)content[1]!["type"]);
        Assert.Contains("only look at the Fast program", (string)content[1]!["text"]!);
        Assert.Contains("Done, and only the Fast program.", sink.Text.ToString());
    }

    [Fact]
    public async Task NothingTypedSendsOnlyTheToolResults()
    {
        var api = new ScriptedApi(ToolCall("toolu_1", "project_overview"), Answer("Done."));
        using var client = new ClaudeClient("sk-ant-test", api);
        var session = new ConversationSession(client, new LogicTools(new Host()), new AssistantOptions());
        var sink = new TypingSink(null);

        await session.RunTurnAsync("Review the project", null, sink);

        var content = (JsonArray)((JsonArray)api.Requests[1]["messages"]!)[^1]!["content"]!;
        Assert.Single(content);
        Assert.Equal(1, sink.Taken);
    }

    [Fact]
    public void TheWrappedTextSaysItCameMidTurn()
    {
        string wrapped = AssistantPrompt.Interjection("stop at rung 5");
        Assert.Contains("stop at rung 5", wrapped);
        Assert.Contains("while you were working", wrapped);
    }
}
