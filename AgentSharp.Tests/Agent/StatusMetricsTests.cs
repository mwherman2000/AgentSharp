using System.Text.Json;
using AgentSharpLib;
using AgentSharpLib.Agent;
using AgentSharpLib.Llm;
using AgentSharpLib.Memory;
using AgentSharpLib.Tools;

namespace AgentSharp.Tests.Agent;

/// <summary>The /status rows that say what is filling the context and what happened during the session.</summary>
public class StatusMetricsTests
{
    private static ChatMessage Call(string id, string tool, string input = "{}") => new()
    {
        Role = MessageRole.Assistant,
        Content = [new ToolUseBlock { Id = id, Name = tool, Input = JsonDocument.Parse(input).RootElement.Clone() }]
    };

    private static ChatMessage Result(string id, string content, bool error = false) =>
        ChatMessage.ToolResults([new ToolResultBlock { ToolUseId = id, Content = content, IsError = error }]);

    // ---- context breakdown

    [Fact]
    public void Breakdown_NamesTheToolThatFilledTheContext_AndTheLargestResults()
    {
        var messages = new List<ChatMessage>
        {
            ChatMessage.UserText("find the revenue"),
            Call("a", "grep"), Result("a", new string('x', 250_000)),
            Call("b", "read_file"), Result("b", new string('y', 5_000)),
            ChatMessage.AssistantText("done"),
        };

        var b = ContextBreakdown.Analyze(messages, superprompt: 1_000, toolDefinitions: 500);

        Assert.Equal("grep", b.ToolResultsByTool.First().Key);
        Assert.Equal(2, b.ToolResultsByTool.Count);
        var biggest = b.Largest[0];
        Assert.Equal(("grep", 3, 250_000L), (biggest.Tool, biggest.MessageNumber, biggest.Chars));
        Assert.Equal(b.Total, b.Superprompt + b.ToolDefinitions + b.Prompts + b.AssistantText + b.ToolCalls + b.ToolResults);
        Assert.Contains("grep 9", StatusReport.DescribeSources(b));
        Assert.Contains("grep, message 3: 250,000 chars", StatusReport.DescribeLargest(b));
    }

    [Fact]
    public void Breakdown_IgnoresRecordsThatAreNeverSent_AndKeepsOnlyThreeLargest()
    {
        var messages = new List<ChatMessage> { ChatMessage.AssistantStatus("Context: 5 of 1000") };
        for (var i = 0; i < 5; i++) { messages.Add(Call($"c{i}", "grep")); messages.Add(Result($"c{i}", new string('z', 1_000 * (i + 1)))); }

        var b = ContextBreakdown.Analyze(messages, 0, 0);

        Assert.Equal(0, b.Prompts + b.AssistantText);
        Assert.Equal(3, b.Largest.Count);
        Assert.Equal([5_000L, 4_000L, 3_000L], b.Largest.Select(i => i.Chars));
    }

    [Fact]
    public void Breakdown_OfAnEmptyConversation_IsReadable()
    {
        var b = ContextBreakdown.Analyze([], 0, 0);
        Assert.Equal("(empty)", StatusReport.DescribeSources(b));
        Assert.Equal("(no tool results)", StatusReport.DescribeLargest(b));
    }

    // ---- evidence gaps

    [Fact]
    public void EvidenceGaps_CountsWhatTheToolsSaidTheyMissed()
    {
        var page = "Body\n\n[NOT CAPTURED -- images or frames left out; flag these, do not drop them silently]\n" +
                   "- image: logo.png\n- image: team.jpg\n- iframe: https://x/frame\n" +
                   "- iframe omitted (ad/tracking): https://ads\n";
        var messages = new List<ChatMessage>
        {
            Call("g", "grep"), Result("g", "match\n[not fully searched: big.bin (binary)]\n[grep status: complete | not_fully_searched=1]"),
            Call("r", "read_file"), Result("r", page),
            Call("f", "web_fetch"), Result("f", "HTTP 503", error: true),
            Call("f2", "web_fetch"), Result("f2", "HTTP 503", error: true),
        };

        var g = EvidenceGaps.Scan(messages);

        Assert.Equal(1, g.GrepResultsNotFullySearched);
        Assert.Equal(2, g.ImagesNotCaptured);
        Assert.Equal(1, g.FramesNotCaptured);
        Assert.Equal(1, g.FramesOmitted);
        Assert.Equal(2, g.Errors["web_fetch"]);
        var text = StatusReport.DescribeGaps(g);
        Assert.Contains("2 failed tool calls (web_fetch 2)", text);
        Assert.Contains("2 images not captured", text);
    }

    [Fact]
    public void EvidenceGaps_ReportsNone_WhenTheToolsMissedNothing()
    {
        var g = EvidenceGaps.Scan([Call("g", "grep"), Result("g", "match\n[grep status: complete]")]);
        Assert.True(g.None);
        Assert.Equal("none recorded", StatusReport.DescribeGaps(g));
    }

    // ---- tool, wait and token statistics

    [Fact]
    public void ToolStats_CountCallsFailuresDenialsAndTime()
    {
        var stats = new SessionStats();
        stats.RecordTool("grep", TimeSpan.FromSeconds(2), failed: false);
        stats.RecordTool("grep", TimeSpan.FromSeconds(4), failed: true);
        stats.RecordTool("write_file", TimeSpan.Zero, failed: true, denied: true);

        var text = StatusReport.DescribeTools(stats);

        Assert.StartsWith("3 calls, ", text);
        Assert.Contains("grep 2 (1 failed, avg 3s, slowest 4s)", text);
        Assert.Contains("write_file 1 (1 failed, 1 denied)", text);
        Assert.Equal("(none yet)", StatusReport.DescribeTools(new SessionStats()));
    }

    [Fact]
    public void WaitStats_TrackLongestWaitRetriesAndPings()
    {
        var stats = new SessionStats();
        stats.RecordModelWait(TimeSpan.FromSeconds(30));
        stats.RecordModelWait(TimeSpan.FromSeconds(90));
        stats.RecordRetry();
        stats.RecordHeartbeat(isPing: true);
        stats.RecordHeartbeat(isPing: false);

        var w = stats.Waits();

        Assert.Equal((2, TimeSpan.FromSeconds(90), 1, 1L), (w.Requests, w.Longest, w.Retries, w.Pings));
        Assert.Contains("longest 1m 30s", StatusReport.DescribeWaits(w));
        Assert.Contains("1 retries", StatusReport.DescribeWaits(w));
    }

    [Fact]
    public void SubAgentUsage_CountsInTheSessionTotal_AndSeparately()
    {
        var usage = new SessionUsage();
        usage.Add(10, 20, 30, 40);
        var sub = usage.ForSubAgent();
        sub.Add(1, 2, 3, 4);

        Assert.Equal(110, usage.TotalTokens);
        Assert.Equal(10, usage.SubAgentTokens);
        Assert.Same(usage.Stats, sub.Stats);
        Assert.Contains("(10 of them in sub-agents)", StatusReport.DescribeSession(usage));
        Assert.DoesNotContain("sub-agents)", StatusReport.DescribeSession(new SessionUsage()));
    }

    // ---- end to end through the agent loop

    [Fact]
    public async Task Loop_RecordsToolCallsAndIterations_AndStatusShowsThem()
    {
        var llm = new FakeStreamingLlmClient();
        llm.Enqueue(new ToolUseStart("t1", "echo_tool"), new ToolInputDelta("{\"v\":\"hi\"}"), new ToolUseEnd(),
                    new UsageInfo(10, 5, 0, 0), new StreamDone("tool_use"));
        llm.Enqueue(new TextDelta("all done"), new UsageInfo(12, 3, 0, 0), new StreamDone("end_turn"));
        var session = await new AgentBuilder().WithLlmClient(llm).WithoutProjectScan().WithoutMemory().WithSuperPrompt("andy").WithTool(new EchoTool()).BuildAsync();

        await session.Loop.RunTurnStreamingAsync("go");
        var rows = await StatusReport.BuildAsync(session);

        Assert.Equal(2, session.Loop.LastTurnIterations);
        Assert.Equal(1, session.Usage.Stats.Tools().Single(t => t.Name == "echo_tool").Calls);
        Assert.Equal("last turn used 2 of 100", rows.Single(r => r.Label == "Iterations").Value);
        Assert.StartsWith("1 calls", rows.Single(r => r.Label == "Tool calls").Value);
        Assert.Contains("echo_tool", rows.Single(r => r.Label == "Largest in context").Value);
        Assert.Contains("uncached in", rows.Single(r => r.Label == "Tokens").Value);
    }

    private sealed class EchoTool : ITool
    {
        public string Name => "echo_tool";
        public string Description => "Echoes.";
        public JsonElement InputSchema { get; } = JsonDocument.Parse("""{"type":"object","properties":{"v":{"type":"string"}}}""").RootElement.Clone();
        public ToolRiskLevel RiskLevel => ToolRiskLevel.ReadOnly;
        public Task<ToolResult> ExecuteAsync(JsonElement input, CancellationToken ct = default) => Task.FromResult(ToolResult.Success("echoed"));
    }

    // ---- last save

    [Fact]
    public async Task LastSaved_SaysWhenAndHowExact_AndHowManyMessagesCameAfter()
    {
        var dir = Path.Combine(Path.GetTempPath(), "agentsharp_laststave_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var sessions = new SessionManager(dir);
            var history = new ConversationHistory();
            history.AddUserMessage("hello");
            history.AddAssistantMessage([new TextBlock { Text = "hi" }]);

            Assert.Null(sessions.LastSaved);
            var id = sessions.Save(history, "one")!;
            Assert.Equal((id, 2), (sessions.LastSaved!.Id, sessions.LastSaved.MessageCount));
            Assert.Equal("estimated from the text", sessions.LastSaved.TokenCount);

            Assert.True(sessions.RecordProviderTokens(id, 1234));
            Assert.Equal("exact", sessions.LastSaved.TokenCount);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void LastSaved_AfterALoad_NamesTheLoadedSession_NotTheAutosaveOfTheOneReplaced()
    {
        var dir = Path.Combine(Path.GetTempPath(), "agentsharp_lastload_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var sessions = new SessionManager(dir);
            var old = new ConversationHistory();
            old.AddUserMessage("one");
            var saved = new ConversationHistory();
            saved.AddUserMessage("a"); saved.AddAssistantMessage([new TextBlock { Text = "b" }]);
            var savedId = sessions.Save(saved, "the-saved-one")!;
            sessions.Save(old, "load-autosave");                 // the autosave of the conversation being replaced

            var loaded = sessions.Load(savedId)!;
            sessions.NoteLoaded(savedId, loaded);

            Assert.Equal((savedId, 2), (sessions.LastSaved!.Id, sessions.LastSaved.MessageCount));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void FormatSize_UsesTheRightUnit()
    {
        Assert.Equal("12 bytes", StatusReport.FormatSize(12));
        Assert.Equal("649 KB", StatusReport.FormatSize(649 * 1024));
        Assert.Equal("2.5 MB", StatusReport.FormatSize((long)(2.5 * 1_048_576)));
    }
}
