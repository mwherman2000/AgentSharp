using System.Diagnostics;

namespace AgentSharpLib.Agent;

/// <summary>
/// Session-wide usage: elapsed wall-clock time since the session started and the
/// tokens consumed by every LLM call made during it. Unlike <see cref="AgentLoop"/>'s
/// own totals, which start over whenever a conversation is replaced (/clear, /load),
/// this spans the whole session and also counts sub-agents' calls. Thread-safe, since
/// concurrent sub-agents report into the same instance.
/// </summary>
public sealed class SessionUsage
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _inputTokens;
    private long _outputTokens;
    private long _cacheCreationTokens;
    private long _cacheReadTokens;
    private long _subAgentTokens;
    private readonly SessionUsage? _parent;

    public SessionUsage() { Stats = new SessionStats(); }

    private SessionUsage(SessionUsage parent) { _parent = parent; Stats = parent.Stats; }

    /// <summary>Tool, wait and retry statistics for the whole session; shared with every sub-agent's view of this usage.</summary>
    public SessionStats Stats { get; }

    /// <summary>
    /// A view of this usage for one sub-agent: whatever it records is added here too, and counted separately as sub-agent
    /// tokens, so the session total stays complete and /status can say how much of it the sub-agents used.
    /// </summary>
    public SessionUsage ForSubAgent() => new(this);

    /// <summary>Tokens of every kind used by sub-agents (already part of <see cref="TotalTokens"/>).</summary>
    public long SubAgentTokens => Interlocked.Read(ref _subAgentTokens);

    /// <summary>When the session started (local time).</summary>
    public DateTime StartedAt { get; } = DateTime.Now;

    /// <summary>Wall-clock time since the session started.</summary>
    public TimeSpan Elapsed => _clock.Elapsed;

    public long InputTokens => Interlocked.Read(ref _inputTokens);
    public long OutputTokens => Interlocked.Read(ref _outputTokens);
    public long CacheCreationTokens => Interlocked.Read(ref _cacheCreationTokens);
    public long CacheReadTokens => Interlocked.Read(ref _cacheReadTokens);

    /// <summary>Every token billed: input, output, and cache writes and reads.</summary>
    public long TotalTokens => InputTokens + OutputTokens + CacheCreationTokens + CacheReadTokens;

    /// <summary>Record one LLM call's usage.</summary>
    public void Add(int inputTokens, int outputTokens, int cacheCreationTokens, int cacheReadTokens)
    {
        Interlocked.Add(ref _inputTokens, inputTokens);
        Interlocked.Add(ref _outputTokens, outputTokens);
        Interlocked.Add(ref _cacheCreationTokens, cacheCreationTokens);
        Interlocked.Add(ref _cacheReadTokens, cacheReadTokens);

        if (_parent is not null)
        {
            _parent.Add(inputTokens, outputTokens, cacheCreationTokens, cacheReadTokens);
            Interlocked.Add(ref _parent._subAgentTokens, (long)inputTokens + outputTokens + cacheCreationTokens + cacheReadTokens);
        }
    }

    /// <summary>Elapsed time as h:mm:ss (days folded into the hours).</summary>
    public static string FormatElapsed(TimeSpan elapsed) =>
        $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
}
