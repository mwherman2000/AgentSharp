namespace AgentSharpLib.Agent;

/// <summary>
/// The usage figures of one app run, as written into a saved session so /status --chain can add them up. They are the
/// run's totals so far (see <see cref="SessionUsage"/>), so a later save from the same run supersedes an earlier one;
/// <see cref="RunId"/> says which run a snapshot belongs to.
/// </summary>
public sealed class UsageSnapshot
{
    public string RunId { get; init; } = "";
    public double ElapsedSeconds { get; init; }
    public long InputTokens { get; init; }
    public long OutputTokens { get; init; }
    public long CacheCreationTokens { get; init; }
    public long CacheReadTokens { get; init; }
    public long SubAgentTokens { get; init; }
    public List<ToolUsage> Tools { get; init; } = [];
    public WaitUsage Waits { get; init; } = new();

    public long TotalTokens => InputTokens + OutputTokens + CacheCreationTokens + CacheReadTokens;

    public IReadOnlyList<ToolStat> ToolStats() => Tools
        .Select(t => new ToolStat(t.Name, t.Calls, t.Failed, t.Denied, TimeSpan.FromSeconds(t.TotalSeconds), TimeSpan.FromSeconds(t.SlowestSeconds)))
        .OrderByDescending(t => t.Calls).ThenBy(t => t.Name, StringComparer.Ordinal).ToList();

    public WaitStats WaitStats() =>
        new(Waits.Requests, TimeSpan.FromSeconds(Waits.TotalSeconds), TimeSpan.FromSeconds(Waits.LongestSeconds), Waits.Retries, Waits.Pings);

    /// <summary>One run's figures: the latest snapshot of each run in <paramref name="snapshots"/> is kept and the runs added up.</summary>
    public static UsageSnapshot Sum(IEnumerable<UsageSnapshot> snapshots)
    {
        var runs = snapshots.GroupBy(s => s.RunId).Select(g => g.MaxBy(s => s.ElapsedSeconds)!).ToList();
        var tools = runs.SelectMany(r => r.Tools).GroupBy(t => t.Name, StringComparer.Ordinal).Select(g => new ToolUsage
        {
            Name = g.Key,
            Calls = g.Sum(t => t.Calls),
            Failed = g.Sum(t => t.Failed),
            Denied = g.Sum(t => t.Denied),
            TotalSeconds = g.Sum(t => t.TotalSeconds),
            SlowestSeconds = g.Max(t => t.SlowestSeconds),
        }).ToList();
        return new UsageSnapshot
        {
            ElapsedSeconds = runs.Sum(r => r.ElapsedSeconds),
            InputTokens = runs.Sum(r => r.InputTokens),
            OutputTokens = runs.Sum(r => r.OutputTokens),
            CacheCreationTokens = runs.Sum(r => r.CacheCreationTokens),
            CacheReadTokens = runs.Sum(r => r.CacheReadTokens),
            SubAgentTokens = runs.Sum(r => r.SubAgentTokens),
            Tools = tools,
            Waits = new WaitUsage
            {
                Requests = runs.Sum(r => r.Waits.Requests),
                TotalSeconds = runs.Sum(r => r.Waits.TotalSeconds),
                LongestSeconds = runs.Count == 0 ? 0 : runs.Max(r => r.Waits.LongestSeconds),
                Retries = runs.Sum(r => r.Waits.Retries),
                Pings = runs.Sum(r => r.Waits.Pings),
            },
        };
    }
}

public sealed class ToolUsage
{
    public string Name { get; init; } = "";
    public int Calls { get; init; }
    public int Failed { get; init; }
    public int Denied { get; init; }
    public double TotalSeconds { get; init; }
    public double SlowestSeconds { get; init; }
}

public sealed class WaitUsage
{
    public int Requests { get; init; }
    public double TotalSeconds { get; init; }
    public double LongestSeconds { get; init; }
    public int Retries { get; init; }
    public long Pings { get; init; }
}
