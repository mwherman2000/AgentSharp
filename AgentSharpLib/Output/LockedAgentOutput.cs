using AgentSharpLib.Agent.MultiAgent;
using AgentSharpLib.Llm;

namespace AgentSharpLib.Output;

/// <summary>
/// Passes every event to <paramref name="inner"/> while holding <paramref name="gate"/>, so the lines it writes never land in the middle
/// of another writer's that takes the same gate. A call that runs several Pando Intellectuals at once uses one gate for the first target's
/// live output, for each recorded target's replay and for the other targets' tool lines: the console is written by one of them at a time.
/// </summary>
public sealed class LockedAgentOutput(IAgentOutput inner, object gate) : IAgentOutput
{
    private void Locked(Action<IAgentOutput> write)
    {
        lock (gate) write(inner);
    }

    public void Text(string text) => Locked(o => o.Text(text));
    public void LineBreak() => Locked(o => o.LineBreak());
    public void Trace(string text) => Locked(o => o.Trace(text));
    public void Info(string message) => Locked(o => o.Info(message));
    public void Warning(string message) => Locked(o => o.Warning(message));
    public void Error(string message) => Locked(o => o.Error(message));
    public void TransientError(Exception exception) => Locked(o => o.TransientError(exception));
    public void SystemPrompt(PromptKind kind, int number, string text, string? speaker = null) => Locked(o => o.SystemPrompt(kind, number, text, speaker));
    public void TurnStart(int turn) => Locked(o => o.TurnStart(turn));
    public void Handoff(string message) => Locked(o => o.Handoff(message));
    public void ModelWaitStarted() => Locked(o => o.ModelWaitStarted());
    public void ModelWaitEnded() => Locked(o => o.ModelWaitEnded());
    public void Heartbeat(bool isPing) => Locked(o => o.Heartbeat(isPing));
    public void PromptTokens(long tokens) => Locked(o => o.PromptTokens(tokens));
    public void ToolInputStarted(string toolName) => Locked(o => o.ToolInputStarted(toolName));
    public void ToolInputReceived(int totalCharacters) => Locked(o => o.ToolInputReceived(totalCharacters));
    public void ToolInputEnded() => Locked(o => o.ToolInputEnded());
    public void ToolAutoApproved(string toolName) => Locked(o => o.ToolAutoApproved(toolName));
    public void ToolSkipped(string toolTypeName, string reason) => Locked(o => o.ToolSkipped(toolTypeName, reason));
    public void SubAgentStarted(string name, string task, bool inBatch) => Locked(o => o.SubAgentStarted(name, task, inBatch));
    public void SubAgentFinished(string name, SubAgentStatus status, bool inBatch) => Locked(o => o.SubAgentFinished(name, status, inBatch));
    public void SubAgentBatchStarted(int count, int maxConcurrent) => Locked(o => o.SubAgentBatchStarted(count, maxConcurrent));
    public void SubAgentBatchFinished(int count) => Locked(o => o.SubAgentBatchFinished(count));
}
