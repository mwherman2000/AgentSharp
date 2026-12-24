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
    private IAgentOutput? _live;
    private Action<Action>? _run;
    private bool _started;

    /// <summary>Called once, from the thread that is writing, when the first event is kept (not while a lock is held). An <see cref="OutputBaton"/> uses it to queue for the screen.</summary>
    internal Action<RecordingAgentOutput>? Started { get; set; }

    /// <summary>True once the answer is over, so a baton knows it will not write any more.</summary>
    internal bool Completed { get; private set; }

    internal void Complete()
    {
        lock (_events) Completed = true;
    }

    /// <summary>
    /// Show what has been kept so far to <paramref name="target"/>, in order, and from then on pass everything straight to it as it happens.
    /// Every write goes through <paramref name="run"/> (the console lock), one at a time.
    /// </summary>
    internal void GoLive(IAgentOutput target, Action<Action> run)
    {
        lock (_events)
        {
            foreach (var e in _events) { var kept = e; run(() => kept(target)); }
            _live = target;
            _run = run;
        }
    }

    /// <summary>True once <see cref="GoLive"/> has been called: what it keeps now goes straight to the screen.</summary>
    internal bool IsLive { get { lock (_events) return _live is not null; } }

    /// <summary>True if anything at all has been kept (a header line counts).</summary>
    internal bool HasEvents { get { lock (_events) return _events.Count > 0; } }

    // content: something worth taking the screen for (text, a tool line, a message), not the header every answer starts with (its handoff line, its
    // prompt, its turn), which all of them record the moment they start.
    private void Record(Action<IAgentOutput> e, bool content = false)
    {
        var first = false;
        lock (_events)
        {
            if (_live is { } live)
            {
                _run!(() => e(live));
                return;
            }
            _events.Add(e);
            if (content && !_started) { _started = true; first = true; }
        }
        if (first) Started?.Invoke(this);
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
    public void Defer(Action action) => Record(_ => action(), content: true);

    public void Text(string text) => Record(o => o.Text(text), content: true);
    public void LineBreak() => Record(o => o.LineBreak());
    public void Trace(string text) => Record(o => o.Trace(text));
    public void Info(string message) => Record(o => o.Info(message), content: true);
    public void Warning(string message) => Record(o => o.Warning(message), content: true);
    public void Error(string message) => Record(o => o.Error(message), content: true);
    public void TransientError(Exception exception) => Record(o => o.TransientError(exception), content: true);
    public void SystemPrompt(PromptKind kind, int number, string text, string? speaker = null) => Record(o => o.SystemPrompt(kind, number, text, speaker));
    public void TurnStart(int turn) => Record(o => o.TurnStart(turn));
    public void Handoff(string message) => Record(o => o.Handoff(message));
    public void ModelWaitStarted(string? who = null) => Record(o => o.ModelWaitStarted(who));
    public void ModelWaitEnded() => Record(o => o.ModelWaitEnded());
    public void Heartbeat(bool isPing) { lock (_events) { if (_live is { } live) _run!(() => live.Heartbeat(isPing)); } } // a replay has nothing to keep alive; only a live one passes it on
    public void PromptTokens(long tokens) => Record(o => o.PromptTokens(tokens));
    public void ToolInputStarted(string toolName) => Record(o => o.ToolInputStarted(toolName), content: true);
    public void ToolInputReceived(int totalCharacters) { lock (_events) { if (_live is { } live) _run!(() => live.ToolInputReceived(totalCharacters)); } } // progress ticks mean nothing once the call is over; only a live one passes them on
    public void ToolInputEnded() => Record(o => o.ToolInputEnded());
    public void ToolAutoApproved(string toolName) => Record(o => o.ToolAutoApproved(toolName), content: true);
    public void ToolSkipped(string toolTypeName, string reason) => Record(o => o.ToolSkipped(toolTypeName, reason), content: true);
    public void SubAgentStarted(string name, string task, bool inBatch) => Record(o => o.SubAgentStarted(name, task, inBatch));
    public void SubAgentFinished(string name, SubAgentStatus status, bool inBatch) => Record(o => o.SubAgentFinished(name, status, inBatch));
    public void SubAgentBatchStarted(int count, int maxConcurrent) => Record(o => o.SubAgentBatchStarted(count, maxConcurrent));
    public void SubAgentBatchFinished(int count) => Record(o => o.SubAgentBatchFinished(count));
}
