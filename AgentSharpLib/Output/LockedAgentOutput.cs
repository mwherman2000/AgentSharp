using AgentSharpLib.Agent.MultiAgent;
using AgentSharpLib.Llm;

namespace AgentSharpLib.Output;

/// <summary>
/// Passes every event to <paramref name="inner"/> through <paramref name="run"/>, which runs a write one at a time (and may queue it for later),
/// so the lines it writes never land in the middle of another writer's that goes through the same <paramref name="run"/>. A call that runs
/// several Pando Intellectuals at once uses one for the first target's live output, for each recorded target's replay and for tool lines:
/// the console is written by one of them at a time, and not at all while the user is being asked to approve something.
/// </summary>
public sealed class LockedAgentOutput(IAgentOutput inner, Action<Action> run) : IAgentOutput
{
    /// <summary>Writes one at a time under a plain lock on <paramref name="gate"/>.</summary>
    public LockedAgentOutput(IAgentOutput inner, object gate) : this(inner, write => { lock (gate) write(); }) { }

    private void Locked(Action<IAgentOutput> write) => run(() => write(inner));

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
    public void ModelWaitStarted(string? who = null) => Locked(o => o.ModelWaitStarted(who));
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
