namespace AgentSharpLib.Memory;

/// <summary>
/// The running environment when a session was saved: what /status lists that is not the conversation itself.
/// Saved with every session so /load can put the switches back and say what differs. Everything is optional in
/// the file, so sessions saved before this existed load as before.
/// </summary>
public sealed record SessionEnvironment
{
    // Fixed for the life of the process (a different one needs a restart): /load compares, never changes.
    public string? Provider { get; init; }
    public string? Model { get; init; }
    public int MaxTokens { get; init; }
    public int MaxIterations { get; init; }
    public double StreamingTimeoutSeconds { get; init; }
    public double NonStreamingTimeoutSeconds { get; init; }
    public string? Directory { get; init; }
    public List<string>? Tools { get; init; }

    // Switches the REPL can flip at any time: /load puts them back.
    public bool SyncMode { get; init; }
    public bool Heartbeat { get; init; }
    public bool HistoryTrace { get; init; }
    public bool ToolsTrace { get; init; }
    public bool RequestTrace { get; init; }
    public bool DebugAutosave { get; init; }
    /// <summary>Zero in a save made before the interval was recorded: the running interval is then left alone.</summary>
    public double DebugAutosaveMinutes { get; init; }

    /// <summary>Where /jaeger was sending traces; null if it was not used.</summary>
    public string? JaegerEndpoint { get; init; }

    public static SessionEnvironment Capture(AgentSession session) => new()
    {
        Provider = session.Llm.ProviderName,
        Model = session.Llm.ModelId,
        MaxTokens = session.MaxTokens,
        MaxIterations = session.MaxIterations,
        StreamingTimeoutSeconds = session.Llm.StreamingTimeout.TotalSeconds,
        NonStreamingTimeoutSeconds = session.Llm.NonStreamingTimeout.TotalSeconds,
        Directory = session.Project.WorkingDirectory,
        Tools = session.Tools.All.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToList(),
        SyncMode = AgentFlags.SyncMode,
        Heartbeat = AgentFlags.Heartbeat,
        HistoryTrace = AgentFlags.HistoryTrace,
        ToolsTrace = AgentFlags.ToolsTrace,
        RequestTrace = AgentFlags.RequestTrace,
        DebugAutosave = AgentFlags.DebugAutosave,
        DebugAutosaveMinutes = AgentFlags.DebugAutosaveMinutes,
        JaegerEndpoint = Telemetry.AgentTelemetry.JaegerEndpoint,
    };

    /// <summary>The provider/model difference, or null if they match (or the save did not record them).</summary>
    public string? ProviderModelDifference(SessionEnvironment current) =>
        Provider is null || Model is null || (Provider == current.Provider && Model == current.Model)
            ? null
            : $"saved with {Provider} / {Model}, running {current.Provider} / {current.Model}";

    /// <summary>The other fixed settings that differ from <paramref name="current"/>, one phrase each.</summary>
    public List<string> OtherDifferences(SessionEnvironment current)
    {
        var diffs = new List<string>();
        if (MaxTokens != 0 && MaxTokens != current.MaxTokens) diffs.Add($"max tokens {MaxTokens} (now {current.MaxTokens})");
        if (MaxIterations != 0 && MaxIterations != current.MaxIterations) diffs.Add($"max iterations {MaxIterations} (now {current.MaxIterations})");
        if (StreamingTimeoutSeconds != 0 && StreamingTimeoutSeconds != current.StreamingTimeoutSeconds)
            diffs.Add($"streaming timeout {StatusReport.FormatTimeout(TimeSpan.FromSeconds(StreamingTimeoutSeconds))} (now {StatusReport.FormatTimeout(TimeSpan.FromSeconds(current.StreamingTimeoutSeconds))})");
        if (NonStreamingTimeoutSeconds != 0 && NonStreamingTimeoutSeconds != current.NonStreamingTimeoutSeconds)
            diffs.Add($"non-streaming timeout {StatusReport.FormatTimeout(TimeSpan.FromSeconds(NonStreamingTimeoutSeconds))} (now {StatusReport.FormatTimeout(TimeSpan.FromSeconds(current.NonStreamingTimeoutSeconds))})");
        if (Directory is not null && !string.Equals(Directory, current.Directory, StringComparison.OrdinalIgnoreCase))
            diffs.Add($"directory {Directory} (now {current.Directory})");
        if (Tools is not null && current.Tools is not null && !Tools.SequenceEqual(current.Tools))
        {
            var missing = Tools.Except(current.Tools).ToList();
            var added = current.Tools.Except(Tools).ToList();
            if (missing.Count > 0) diffs.Add($"tools missing now: {string.Join(", ", missing)}");
            if (added.Count > 0) diffs.Add($"tools added since: {string.Join(", ", added)}");
        }
        return diffs;
    }

    /// <summary>Puts the REPL switches back as they were; returns what changed, as "Name: on/off" phrases.</summary>
    public List<string> RestoreFlags()
    {
        var changed = new List<string>();
        void Set(string name, bool saved, ref bool flag)
        {
            if (flag == saved) return;
            flag = saved;
            changed.Add($"{name} {(saved ? "on" : "off")}");
        }
        Set("sync mode", SyncMode, ref AgentFlags.SyncMode);
        Set("heartbeat", Heartbeat, ref AgentFlags.Heartbeat);
        Set("history trace", HistoryTrace, ref AgentFlags.HistoryTrace);
        Set("tools trace", ToolsTrace, ref AgentFlags.ToolsTrace);
        Set("request trace", RequestTrace, ref AgentFlags.RequestTrace);
        Set("debug autosave", DebugAutosave, ref AgentFlags.DebugAutosave);
        if (DebugAutosaveMinutes > 0 && DebugAutosaveMinutes != AgentFlags.DebugAutosaveMinutes)
        {
            AgentFlags.DebugAutosaveMinutes = DebugAutosaveMinutes;
            changed.Add($"debug autosave every {DebugAutosaveMinutes} min");
        }
        return changed;
    }
}
