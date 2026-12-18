using AgentSharpLib.Context;
using AgentSharpLib.Llm;
using AgentSharpLib.Output;
using AgentSharpLib.Safety;
using AgentSharpLib.Tools;

namespace AgentSharpLib.Agent.MultiAgent;

/// <summary>
/// A sub-agent runs an independent agent loop with its own conversation history,
/// isolated from the parent agent's context. This mirrors Claude Code's "fork" model.
///
/// Key design decisions (from Claude Code's architecture):
/// - Sub-agents get their own conversation history (isolation)
/// - Sub-agents share the same LLM client and tools (efficiency)
/// - Sub-agents CANNOT spawn nested sub-agents (prevents recursion)
/// - Results are returned as a single string to the parent
/// - Sub-agents have their own system prompt (can be specialized)
/// </summary>
public class SubAgent
{
    public string Id => Identity.Id;
    public string Name => Identity.Name;
    public AgentIdentity Identity { get; }
    public SubAgentStatus Status { get; private set; }
    public string? Result { get; private set; }
    public string? Error { get; private set; }

    private readonly AgentLoop _loop;
    private readonly CancellationTokenSource _cts;

    public SubAgent(
        string name,
        string task,
        ILlmClient llm,
        ToolRegistry tools,
        ApprovalGate approval,
        string systemPrompt,
        int maxTokens = AgentLoop.DefaultMaxTokens,
        int maxIterations = AgentLoop.DefaultMaxIterations,
        IAgentOutput? output = null,
        SessionUsage? sessionUsage = null,
        string? id = null)
    {
        Identity = new AgentIdentity(id ?? NewId(), name);
        Status = SubAgentStatus.Pending;
        _cts = new CancellationTokenSource();

        // Build a specialized system prompt for the sub-agent
        var subAgentPrompt = $"""
            {systemPrompt}

            # Sub-Agent Context
            You are a sub-agent named "{name}" working on a specific task delegated by the parent agent.
            Focus exclusively on the assigned task. Be thorough but concise in your response.
            You do NOT have the ability to spawn additional sub-agents.

            Your assigned task:
            {task}
            """;

        // Create isolated agent loop -- no sub-agent tool available (prevents recursion)
        var isolatedTools = new ToolRegistry();
        foreach (var tool in tools.All)
        {
            // Filter out the sub-agent tool to prevent recursive spawning, and the handoff
            // tool because a sub-agent has no conversation of its own to hand over
            if (tool.Name is not ("sub_agent" or "handoff"))
                isolatedTools.Register(tool);
        }

        _loop = new AgentLoop(llm, isolatedTools, approval, subAgentPrompt, maxTokens: maxTokens, maxIterations: maxIterations, output: output, sessionUsage: sessionUsage?.ForSubAgent())
        { Identity = Identity };
    }

    internal static string NewId() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>
    /// Run the sub-agent's task. Returns the final text response.
    /// </summary>
    public async Task<string> RunAsync(string task, CancellationToken parentCt = default)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(parentCt, _cts.Token);

        try
        {
            Status = SubAgentStatus.Running;
            Result = AgentFlags.SyncMode
                ? await _loop.RunTurnNonStreamingAsync(task, linkedCts.Token)
                : await _loop.RunTurnStreamingAsync(task, linkedCts.Token);
            Status = SubAgentStatus.Completed;
            return Result;
        }
        // linkedCts fires for two different reasons that need different handling:
        // parentCt cancelled means the *whole parent turn* was interrupted (e.g.
        // Ctrl+C) and must propagate as a real exception so the parent agent loop
        // aborts the turn -- SubAgentTool.ExecuteAsync's own catch already assumes
        // this happens. _cts cancelled (via Cancel(), e.g. AgentOrchestrator.CancelAll
        // stopping siblings after one fails) is a deliberate, scoped cancellation and
        // should report gracefully instead, without disrupting the caller.
        catch (OperationCanceledException) when (parentCt.IsCancellationRequested)
        {
            Status = SubAgentStatus.Cancelled;
            throw;
        }
        catch (OperationCanceledException)
        {
            Status = SubAgentStatus.Cancelled;
            Error = "Sub-agent was cancelled.";
            return Error;
        }
        catch (Exception ex)
        {
            Status = SubAgentStatus.Failed;
            Error = $"Sub-agent failed: {ex.Message}";
            return Error;
        }
    }

    /// <summary>
    /// Cancel the sub-agent.
    /// </summary>
    public void Cancel()
    {
        _cts.Cancel();
    }
}

public enum SubAgentStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Cancelled
}
