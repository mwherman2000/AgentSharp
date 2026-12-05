using System.Net;
using System.Text.Json;
using AgentSharpLib.Agent;
using AgentSharpLib.Agent.MultiAgent;
using AgentSharpLib.Llm;
using AgentSharpLib.Output;
using AgentSharpLib.Safety;
using AgentSharpLib.Tools;

namespace AgentSharp.Tests.Agent;

/// <summary>What the user is told when the provider rejects a request and the turn ends.</summary>
public class RejectedRequestTests
{
    private sealed class Recorder : IAgentOutput
    {
        public List<string> Infos { get; } = [];
        public List<string> Errors { get; } = [];
        public void Text(string text) { }
        public void LineBreak() { }
        public void Trace(string text) { }
        public void Info(string message) => Infos.Add(message);
        public void Warning(string message) { }
        public void Error(string message) => Errors.Add(message);
        public void TransientError(Exception exception) { }
        public void ToolAutoApproved(string toolName) { }
        public void ToolSkipped(string toolTypeName, string reason) { }
        public void SubAgentStarted(string name, string task, bool inBatch) { }
        public void SubAgentFinished(string name, SubAgentStatus status, bool inBatch) { }
        public void SubAgentBatchStarted(int count, int maxConcurrent) { }
        public void SubAgentBatchFinished(int count) { }
    }

    private static (AgentLoop Loop, Recorder Output) NewLoop(ILlmClient llm)
    {
        var output = new Recorder();
        return (new AgentLoop(llm, new ToolRegistry(), new ApprovalGate(), "system prompt", output: output), output);
    }

    private static HttpRequestException Rejected(string message, HttpStatusCode status) => new(message, null, status);

    [Fact]
    public async Task OutOfCredit_NamesTheFailedCall_AndSaysToResume()
    {
        var llm = new FakeStreamingLlmClient();
        llm.Enqueue(new ToolUseStart("t1", "no_such_tool"), new ToolInputDelta("{\"query\":\"Prague\"}"),
            new ToolUseEnd(), new StreamDone("tool_use"));
        llm.EnqueueThrow(Rejected("Your credit balance is too low. request_id req_1", HttpStatusCode.BadRequest));
        var (loop, output) = NewLoop(llm);

        await loop.RunTurnStreamingAsync("hi");

        Assert.Equal("Turn stopped: your account is out of API credit.", Assert.Single(output.Errors));
        var advice = Assert.Single(output.Infos);
        Assert.Contains("no_such_tool failed and has not been run again", advice);
        Assert.Contains("Prague", advice);
        Assert.Contains("then type: resume", advice);
        Assert.Contains("req_1", loop.History.GetLastAssistantText());
    }

    [Fact]
    public async Task RefusedKey_SaysARestartIsNeededForANewKey()
    {
        var llm = new FakeLlmClient();
        llm.EnqueueThrow(Rejected("invalid x-api-key", HttpStatusCode.Unauthorized));
        var (loop, output) = NewLoop(llm);

        await loop.RunTurnNonStreamingAsync("hi");

        Assert.Contains("HTTP 401", Assert.Single(output.Errors));
        Assert.Contains("/save, restart, /load", Assert.Single(output.Infos));
    }

    [Fact]
    public async Task OtherBadRequest_ShowsTheProviderError_AndDoesNotSuggestResume()
    {
        var llm = new FakeLlmClient();
        llm.EnqueueThrow(Rejected("messages: something is malformed", HttpStatusCode.BadRequest));
        var (loop, output) = NewLoop(llm);

        await loop.RunTurnNonStreamingAsync("hi");

        Assert.Equal("messages: something is malformed", Assert.Single(output.Errors));
        Assert.DoesNotContain(output.Infos, i => i.Contains("resume"));
    }
}
