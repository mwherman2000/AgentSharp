using System.Text.Json;
using AgentSharpLib.Agent;
using AgentSharpLib.Agent.MultiAgent;
using AgentSharpLib.Llm;
using AgentSharpLib.Safety;
using AgentSharpLib.Tools;
using AgentSharpLib.Tools.Implementations;

namespace AgentSharp.Tests.Agent.MultiAgent;

public class AgentIdentityTests
{
    private sealed class Prompt : IApprovalPrompt
    {
        public List<ApprovalRequest> Requests { get; } = [];
        public Task<ApprovalResult> PromptAsync(ApprovalRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(ApprovalResult.Deny);
        }
    }

    [Fact]
    public async Task ASubAgent_GetsAFolderBeneathItsCallers()
    {
        var root = Directory.CreateTempSubdirectory("subagent-").FullName;
        try
        {
            var llm = new FakeStreamingLlmClient();
            llm.Enqueue(new TextDelta("Done."), new StreamDone("end_turn"));
            llm.Enqueue(new TextDelta("Done."), new StreamDone("end_turn"));
            var tool = new SubAgentTool(new AgentOrchestrator(llm, new ToolRegistry(), new ApprovalGate(), "sys"));
            using var caller = ToolWorkingDirectory.Use(root);

            await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { name = "../fart coder", task = "look" }));
            await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { name = "../fart coder", task = "look" }));

            Assert.True(Directory.Exists(Path.Combine(root, "fart-coder")));
            Assert.True(Directory.Exists(Path.Combine(root, "fart-coder-2")));
            Assert.Equal(root, ToolWorkingDirectory.Current);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Label_ShowsTheIdOnlyForSubAgents()
    {
        Assert.Equal("main", AgentIdentity.Main.Label);
        Assert.Equal("researcher #ab12cd34", new AgentIdentity("ab12cd34", "researcher").Label);
    }

    [Fact]
    public async Task ApprovalRequest_SaysWhichAgentIsAsking()
    {
        var prompt = new Prompt();
        var tools = new ToolRegistry();
        tools.Register(new FakeTool("risky", ToolRiskLevel.Destructive, _ => ToolResult.Success("ok")));
        var llm = new FakeLlmClient()
            .Enqueue(new LlmResponse
            {
                Message = new ChatMessage
                {
                    Role = MessageRole.Assistant,
                    Content = [new ToolUseBlock { Id = "call_1", Name = "risky", Input = JsonSerializer.SerializeToElement(new { }) }]
                },
                StopReason = "tool_use"
            })
            .Enqueue(new LlmResponse { Message = ChatMessage.AssistantText("Done"), StopReason = "end_turn" });
        var identity = new AgentIdentity("ab12cd34", "researcher");

        await new AgentLoop(llm, tools, new ApprovalGate(prompt), "sys") { Identity = identity }.RunTurnNonStreamingAsync("go");

        Assert.Equal(identity, Assert.Single(prompt.Requests).Agent);
    }

    [Fact]
    public async Task SubAgentResult_NamesTheAgentById()
    {
        var llm = new FakeStreamingLlmClient();
        llm.Enqueue(new TextDelta("Found it."), new StreamDone("end_turn"));
        var orchestrator = new AgentOrchestrator(llm, new ToolRegistry(), new ApprovalGate(), "sys");

        var result = await new SubAgentTool(orchestrator)
            .ExecuteAsync(JsonSerializer.SerializeToElement(new { name = "researcher", task = "look" }));

        var agent = Assert.Single(orchestrator.ActiveAgents);
        Assert.Contains($"Sub-agent 'researcher' #{agent.Id} result:", result.Output);
    }
}
