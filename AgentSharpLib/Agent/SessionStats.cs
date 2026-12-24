namespace AgentSharpLib.Agent;

/// <summary>
/// What happened during a session beyond tokens: how often each tool ran, failed and how long it took, how long the model
/// kept us waiting, how many retries and pings. Shared with sub-agents through <see cref="SessionUsage"/>, so it spans the
/// whole session and survives /clear and /load. Thread-safe.
/// </summary>
public sealed class SessionStats
{
    private readonly object _lock = new();
    private readonly Dictionary<string, MutableTool> _tools = new(StringComparer.Ordinal);
    private int _waits, _retries;
    private long _pings;
    private TimeSpan _waitTotal, _waitLongest;

    private sealed class MutableTool { public int Calls, Failed, Denied; public TimeSpan Total, Slowest; }

    public void RecordTool(string name, TimeSpan elapsed, bool failed, bool denied = false)
    {
        lock (_lock)
        {
            if (!_tools.TryGetValue(name, out var t)) _tools[name] = t = new MutableTool();
            t.Calls++;
            if (failed) t.Failed++;
            if (denied) t.Denied++;
            t.Total += elapsed;
            if (elapsed > t.Slowest) t.Slowest = elapsed;
        }
    }

    /// <summary>Replaces every figure with those of a saved session.</summary>
    public void Restore(IReadOnlyList<ToolStat> tools, WaitStats waits)
    {
        lock (_lock)
        {
            _tools.Clear();
            foreach (var t in tools)
                _tools[t.Name] = new MutableTool { Calls = t.Calls, Failed = t.Failed, Denied = t.Denied, Total = t.Total, Slowest = t.Slowest };
            (_waits, _waitTotal, _waitLongest, _retries, _pings) = (waits.Requests, waits.Total, waits.Longest, waits.Retries, waits.Pings);
        }
    }

    /// <summary>One request's wait for the model to start answering.</summary>
    public void RecordModelWait(TimeSpan elapsed)
    {
        lock (_lock)
        {
            _waits++;
            _waitTotal += elapsed;
            if (elapsed > _waitLongest) _waitLongest = elapsed;
        }
    }

    public void RecordRetry() { lock (_lock) _retries++; }

    public void RecordHeartbeat(bool isPing) { if (isPing) lock (_lock) _pings++; }

    public IReadOnlyList<ToolStat> Tools()
    {
        lock (_lock)
            return _tools.Select(kv => new ToolStat(kv.Key, kv.Value.Calls, kv.Value.Failed, kv.Value.Denied, kv.Value.Total, kv.Value.Slowest))
                .OrderByDescending(t => t.Calls).ThenBy(t => t.Name, StringComparer.Ordinal).ToList();
    }

    public WaitStats Waits()
    {
        lock (_lock) return new WaitStats(_waits, _waitTotal, _waitLongest, _retries, _pings);
    }

    /// <summary>"0.4s" under a second, otherwise "8s" or "2m 08s".</summary>
    public static string Duration(TimeSpan elapsed) =>
        elapsed < TimeSpan.FromSeconds(1)
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{elapsed.TotalSeconds:0.0}s")
            : Output.ToolInputStatusLine.Time(elapsed);
}

public sealed record ToolStat(string Name, int Calls, int Failed, int Denied, TimeSpan Total, TimeSpan Slowest);

public sealed record WaitStats(int Requests, TimeSpan Total, TimeSpan Longest, int Retries, long Pings);
