using System.Reflection;
using System.Text.Json;
using AgentSharpLib.Agent;
using AgentSharpLib.Llm;
using AgentSharpLib.Output;
using AgentSharpLib.Safety;
using AgentSharpLib.Tools;

namespace AgentSharp.Tests.Agent;

public class MaxIterationsWarningTests
{
    private class Warnings : DispatchProxy
    {
        public List<string> All { get; } = [];

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IAgentOutput.Warning)) All.Add((string)args![0]!);
            return null;
        }
    }

    private static async Task<List<string>> Run(int maxIterations)
    {
        var tools = new ToolRegistry();
        tools.Register(new FakeTool("look", ToolRiskLevel.ReadOnly, _ => ToolResult.Success("ok")));
        var llm = new FakeLlmClient()
            .Enqueue(new LlmResponse
            {
                Message = new ChatMessage
                {
                    Role = MessageRole.Assistant,
                    Content = [new ToolUseBlock { Id = "call_1", Name = "look", Input = JsonSerializer.SerializeToElement(new { }) }]
                },
                StopReason = "tool_use"
            })
            .Enqueue(new LlmResponse { Message = ChatMessage.AssistantText("Done"), StopReason = "end_turn" });
        var output = DispatchProxy.Create<IAgentOutput, Warnings>();

        await new AgentLoop(llm, tools, new ApprovalGate(), "sys", maxIterations: maxIterations, output: output)
            .RunTurnNonStreamingAsync("go");

        return ((Warnings)(object)output).All;
    }

    [Fact]
    public async Task RunningOut_SaysTheLimitAndHowToRaiseIt()
    {
        var warning = Assert.Single(await Run(maxIterations: 1));

        Assert.Contains("maximum iterations (1)", warning);
        Assert.Contains("--max-iterations", warning);
        Assert.Contains("AGENT_MAX_ITERATIONS", warning);
    }

    [Fact]
    public async Task FinishingOnTheLastIteration_DoesNotWarn() => Assert.Empty(await Run(maxIterations: 2));
}
