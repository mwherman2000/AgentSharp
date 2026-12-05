namespace AgentSharpLib.Output;

/// <summary>
/// Keeps parallel sub-agents' output off the screen while the user is being asked something. Writes made through
/// <see cref="Write"/> run one at a time; between <see cref="Begin"/> and <see cref="End"/> they are queued, and
/// <see cref="End"/> writes them in order. The agents themselves keep working.
/// </summary>
internal sealed class OutputHold
{
    private readonly object _gate = new();
    private readonly Queue<Action> _held = new();
    private bool _holding;

    public void Write(Action write)
    {
        lock (_gate)
        {
            if (_holding) _held.Enqueue(write);
            else write();
        }
    }

    public void Begin()
    {
        lock (_gate) _holding = true;
    }

    public void End()
    {
        lock (_gate)
        {
            _holding = false;
            while (_held.TryDequeue(out var write)) write();
        }
    }
}
