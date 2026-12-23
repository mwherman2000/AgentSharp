namespace AgentSharpLib.Output;

/// <summary>
/// Gives the screen to one recorded answer at a time, in the order they first had something to show (the early bird gets the worm). The one
/// that holds it writes live; the others keep recording. When it finishes, the next waiting one is shown up to where it has got to and then
/// goes live itself (or, if it has finished already, is just shown whole). So nothing is ever printed in the middle of another answer, and no
/// answer waits for one that was asked before it but is slower.
/// </summary>
internal sealed class OutputBaton(IAgentOutput target, Action<Action> run)
{
    private readonly object _gate = new();
    private readonly List<RecordingAgentOutput> _waiting = [];
    private RecordingAgentOutput? _owner;

    /// <summary>Make <paramref name="recording"/> take its turn on the screen when it first has something to show.</summary>
    public void Attach(RecordingAgentOutput recording) => recording.Started = Arrived;

    /// <summary>The answer is over (finished or failed): its turn ends, and the next one waiting gets the screen.</summary>
    public void Finished(RecordingAgentOutput recording)
    {
        lock (_gate)
        {
            recording.Complete();
            if (_owner == recording) _owner = null;
            else if (!recording.IsLive && recording.HasEvents && !_waiting.Contains(recording)) _waiting.Add(recording);   // over before it had any text (only its header): still to be shown, in its turn
            Advance();
        }
    }

    private void Arrived(RecordingAgentOutput recording)
    {
        lock (_gate)
        {
            _waiting.Add(recording);
            Advance();
        }
    }

    private void Advance()
    {
        while (_owner is null && _waiting.Count > 0)
        {
            var next = _waiting[0];
            _waiting.RemoveAt(0);
            next.GoLive(target, run);
            if (!next.Completed) _owner = next;   // still writing: it keeps the screen until it ends
        }
    }
}
