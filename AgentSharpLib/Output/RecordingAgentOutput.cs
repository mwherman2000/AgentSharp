using AgentSharpLib.Agent.MultiAgent;
using AgentSharpLib.Llm;

namespace AgentSharpLib.Output;

/// <summary>
/// Keeps everything a turn reports instead of showing it, so <see cref="Replay"/> can show it later, in order. A call that runs several
/// Pando Intellectuals at once uses it to print their answers one after another instead of interleaved.
/// </summary>
public sealed class RecordingAgentOutput : IAgentOutput
{
    private readonly List<Action<IAgentOutput>> _events = [];

    private void Record(Action<IAgentOutput> e)
    {
        lock (_events) _events.Add(e);
    }

    /// <summary>Send every recorded event to <paramref name="target"/>, in the order it happened.</summary>
    public void Replay(IAgentOutput target)
    {
        Action<IAgentOutput>[] events;
        lock (_events) events = [.. _events];
        foreach (var e in events) e(target);
    }

    /// <summary>Keep something other than an output event, such as a tool line a host prints on its own, to be done at this point of the
    /// replay: after the text before it and before the text after it.</summary>
    public void Defer(Action action) => Record(_ => action());

    public void Text(string text) => Record(o => o.Text(text));
    public void LineBreak() => Record(o => o.LineBreak());
    public void Trace(string text) => Record(o => o.Trace(text));
    public void Info(string message) => Record(o => o.Info(message));
    public void Warning(string message) => Record(o => o.Warning(message));
    public void Error(string message) => Record(o => o.Error(message));
    public void TransientError(Exception exception) => Record(o => o.TransientError(exception));
    public void SystemPrompt(PromptKind kind, int number, string text, string? speaker = null) => Record(o => o.SystemPrompt(kind, number, text, speaker));
    public void TurnStart(int turn) => Record(o => o.TurnStart(turn));
    public void Handoff(string message) => Record(o => o.Handoff(message));
    public void ModelWaitStarted() => Record(o => o.ModelWaitStarted());
    public void ModelWaitEnded() => Record(o => o.ModelWaitEnded());
    public void Heartbeat(bool isPing) { } // live-only: a replay has nothing to keep alive
    public void PromptTokens(long tokens) => Record(o => o.PromptTokens(tokens));
    public void ToolInputStarted(string toolName) => Record(o => o.ToolInputStarted(toolName));
    public void ToolInputReceived(int totalCharacters) { } // progress ticks mean nothing once the call is over
    public void ToolInputEnded() => Record(o => o.ToolInputEnded());
    public void ToolAutoApproved(string toolName) => Record(o => o.ToolAutoApproved(toolName));
    public void ToolSkipped(string toolTypeName, string reason) => Record(o => o.ToolSkipped(toolTypeName, reason));
    public void SubAgentStarted(string name, string task, bool inBatch) => Record(o => o.SubAgentStarted(name, task, inBatch));
    public void SubAgentFinished(string name, SubAgentStatus status, bool inBatch) => Record(o => o.SubAgentFinished(name, status, inBatch));
    public void SubAgentBatchStarted(int count, int maxConcurrent) => Record(o => o.SubAgentBatchStarted(count, maxConcurrent));
    public void SubAgentBatchFinished(int count) => Record(o => o.SubAgentBatchFinished(count));
}
