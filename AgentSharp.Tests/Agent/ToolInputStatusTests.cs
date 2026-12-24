using AgentSharpLib.Agent;
using AgentSharpLib.Agent.MultiAgent;
using AgentSharpLib.Llm;
using AgentSharpLib.Output;
using AgentSharpLib.Safety;
using AgentSharpLib.Tools;

namespace AgentSharp.Tests.Agent;

/// <summary>The progress reports while waiting for the model and while it composes a tool call.</summary>
public class ToolInputStatusTests
{
    private sealed class Recorder : IAgentOutput
    {
        public List<string> Events { get; } = [];
        public void ModelWaitStarted(string? who = null) => Events.Add("wait");
        public void Heartbeat(bool isPing) => Events.Add(isPing ? "ping" : "data");
        public void PromptTokens(long tokens) => Events.Add($"tokens {tokens}");
        public void ModelWaitEnded() => Events.Add("answering");
        public void ToolInputStarted(string toolName) => Events.Add($"start {toolName}");
        public void ToolInputReceived(int totalCharacters) => Events.Add($"received {totalCharacters}");
        public void ToolInputEnded() => Events.Add("end");
        public void TransientError(Exception exception) => Events.Add("error");
        public void Text(string text) { }
        public void LineBreak() { }
        public void Trace(string text) { }
        public void Info(string message) { }
        public void Warning(string message) { }
        public void Error(string message) { }
        public void ToolAutoApproved(string toolName) { }
        public void ToolSkipped(string toolTypeName, string reason) { }
        public void SubAgentStarted(string name, string task, bool inBatch) { }
        public void SubAgentFinished(string name, SubAgentStatus status, bool inBatch) { }
        public void SubAgentBatchStarted(int count, int maxConcurrent) { }
        public void SubAgentBatchFinished(int count) { }
    }

    private static AgentLoop NewLoop(ILlmClient llm, Recorder output) =>
        new(llm, new ToolRegistry(), new ApprovalGate(), "system prompt", output: output);

    [Fact]
    public async Task AnyToolCall_ReportsStartRunningTotalAndEnd()
    {
        var llm = new FakeStreamingLlmClient();
        llm.Enqueue(new ToolUseStart("1", "some_tool"), new ToolInputDelta("{\"a\":"), new ToolInputDelta("1}"),
            new ToolUseEnd(), new StreamDone("tool_use"));
        llm.Enqueue(new TextDelta("Done."), new StreamDone("end_turn"));
        var output = new Recorder();

        await NewLoop(llm, output).RunTurnStreamingAsync("hi");

        Assert.Equal(["wait", "answering", "start some_tool", "received 5", "received 7", "end"], output.Events.Take(6));
    }

    [Fact]
    public async Task ResponseCutOffMidCall_StillEnds()
    {
        var llm = new FakeStreamingLlmClient();
        llm.Enqueue(new ToolUseStart("1", "write_file"), new StreamDone("max_tokens"));
        llm.Enqueue(new TextDelta("Done."), new StreamDone("end_turn"));
        var output = new Recorder();

        await NewLoop(llm, output).RunTurnStreamingAsync("hi");

        Assert.Equal(["wait", "answering", "start write_file", "end"], output.Events.Take(4));
    }

    [Fact]
    public async Task UsageAndEmptyText_DoNotEndTheWait_AndAFailedRequestDoes()
    {
        var llm = new FakeStreamingLlmClient();
        llm.EnqueueThrow(new InvalidOperationException("boom"));
        llm.Enqueue(new UsageInfo(1, 0), new TextDelta(""), new TextDelta("Done."), new StreamDone("end_turn"));
        var output = new Recorder();

        await NewLoop(llm, output).RunTurnStreamingAsync("hi");

        Assert.Equal(["wait", "answering"], output.Events.Take(2));
        Assert.Equal(2, output.Events.Count(e => e == "wait"));
        Assert.Equal(2, output.Events.Count(e => e == "answering"));
    }

    [Fact]
    public async Task Heartbeats_AreReported_WithoutEndingTheWait()
    {
        var llm = new FakeStreamingLlmClient();
        llm.Enqueue(new StreamHeartbeat(), new StreamHeartbeat(IsPing: true), new TextDelta("Done."), new StreamDone("end_turn"));
        var output = new Recorder();

        await NewLoop(llm, output).RunTurnStreamingAsync("hi");

        Assert.Equal(["wait", "data", "ping", "answering"], output.Events.Take(4));
    }

    [Fact]
    public async Task ThePromptTokenCount_IsReported_BeforeTheHeartbeatsThatFollowIt()
    {
        var llm = new FakeStreamingLlmClient();
        llm.Enqueue(new UsageInfo(1_000, 1, CacheCreationInputTokens: 200, CacheReadInputTokens: 5_000), new StreamHeartbeat(IsPing: true),
            new TextDelta("Done."), new StreamDone("end_turn"));
        var output = new Recorder();

        await NewLoop(llm, output).RunTurnStreamingAsync("hi");

        Assert.Equal(["wait", "tokens 6200", "ping", "answering"], output.Events.Take(4));   // input + cache written + cache read
    }

    [Theory]
    [InlineData(65, 2, 1_098_968, null, " (2 pings, 1m 05s; 1,098,968 tokens in)")]
    [InlineData(65, 2, 1_098_968, 1_200, " (2 pings, 1m 05s; 1,098,968 tokens in, ~1,200 out)")]
    [InlineData(3, 1, 0, 40, " (1 ping, 3s; ~40 out)")]
    [InlineData(3, 1, 0, null, " (1 ping, 3s)")]
    public void HeartbeatText_ShowsTheTokenCounts_WhenKnown(int seconds, int pings, long promptTokens, int? outputEstimate, string expected) =>
        Assert.Equal(expected, ToolInputStatusLine.FormatHeartbeat(TimeSpan.FromSeconds(seconds), pings, promptTokens, outputEstimate));

    [Theory]
    [InlineData(null, 0, " (nothing received yet)")]
    [InlineData(3, 1, " (1 ping, 3s)")]
    [InlineData(65, 2, " (2 pings, 1m 05s)")]
    public void HeartbeatText_ShowsTheLastDataAndPings(int? seconds, int pings, string expected) => Assert.Equal(expected,
        ToolInputStatusLine.FormatHeartbeat(seconds is { } s ? TimeSpan.FromSeconds(s) : null, pings));

    [Theory]
    [InlineData(8, "8s")]
    [InlineData(60, "1m 00s")]
    [InlineData(128, "2m 08s")]   // the answer engine's "Still waiting (2m 08s)..." rather than "(128s)"
    public void Time_IsSecondsUnderAMinute_ThenMinutesAndSeconds(int seconds, string expected) =>
        Assert.Equal(expected, ToolInputStatusLine.Time(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void WaitingText_ShowsElapsedTime() =>
        Assert.Equal("  Waiting for model... 2m 05s", ToolInputStatusLine.FormatWaiting(TimeSpan.FromSeconds(125)));

    [Fact]
    public void WaitingText_NamesWhoIsWaiting() =>
        Assert.Equal("  Ray Pando: Waiting for model... 2m 05s", ToolInputStatusLine.FormatWaiting(TimeSpan.FromSeconds(125), "Ray Pando"));

    [Fact]
    public async Task StatusLine_AppearsOnItsOwnLine_TicksWithNoInput_AndIsErased()
    {
        var written = new List<string>();
        var line = new ToolInputStatusLine(s => { lock (written) written.Add(s); }, () => 120, () => false,
            TimeSpan.FromMilliseconds(10));

        line.Start("write_file");
        for (var i = 0; i < 500; i++)
        {
            lock (written) if (written.Count >= 3) break;
            await Task.Delay(10);
        }
        line.Stop();
        int count;
        lock (written) count = written.Count;
        await Task.Delay(50);

        lock (written)
        {
            Assert.Equal(count, written.Count); // nothing is drawn after Stop
            Assert.Equal(Environment.NewLine, written[0]);
            Assert.StartsWith("\r  Preparing write_file... 0 characters received", written[1]);
            Assert.True(string.IsNullOrWhiteSpace(written[^1]));
        }
    }

    [Fact]
    public void StatusLine_StoppedBeforeTheDelay_WritesNothing()
    {
        var written = new List<string>();
        var line = new ToolInputStatusLine(written.Add, () => 120, () => true, TimeSpan.FromMinutes(1));

        line.Start("read_file");
        line.Stop();

        Assert.Empty(written);
    }

    [Theory]
    [InlineData(0, "  Check [------------------------------] 0s of 15s")]
    [InlineData(5, "  Check [##########--------------------] 5s of 15s")]
    [InlineData(20, "  Check [##############################] 20s of 15s")]
    public void TheTimeBar_FillsUpToTheLimit(int seconds, string expected) => Assert.Equal(expected,
        AgentSharpLib.Output.ToolInputStatusLine.FormatTimed("Check", TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(15)));
}
