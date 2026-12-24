using AgentSharpLib.Agent;
using AgentSharpLib.Context;
using AgentSharpLib.Llm;
using AgentSharpLib.Memory;
using AgentSharpLib.Transcripts;

namespace AgentSharpLib;

/// <summary>One line of the /status listing: "Label: value (note)".</summary>
public sealed record StatusRow(string Label, string Value, string? Note = null)
{
    /// <summary>The plain-text form, as recorded in the history and shown in transcripts.</summary>
    public override string ToString() => $"{Label}: {Value}{(Note is null ? "" : " " + Note)}";
}

/// <summary>
/// What /status lists, built in one place so every host application shows the same rows in the same order.
/// A host only decides how a row is drawn.
/// </summary>
public static class StatusReport
{
    /// <summary>
    /// The rows for <paramref name="session"/>. When the context size is only estimated, asks the provider for
    /// its exact count first (bounded to a few seconds; it cannot throw).
    /// </summary>
    /// <param name="chain">Adds, on the same line, the figures for the whole chain: this conversation and the earlier
    /// sessions /compact saved. The counts come from the messages; the usage figures from what each save recorded.</param>
    public static async Task<IReadOnlyList<StatusRow>> BuildAsync(AgentSession session, CancellationToken ct = default, bool chain = false)
    {
        var loop = session.Loop;
        var breakdown = loop.AnalyzeContext();
        var toolNames = string.Join(", ", session.Tools.All.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal));
        if (loop.EstimateContextTokens().Kind != TokenCountKind.Actual)
            await loop.RefreshTokenCountAsync(ct);

        // The session saved before the latest /compact. Say so if its file has since been deleted or renamed.
        var link = session.History.PreviousSessionId;
        var previous = link is null ? null : SessionManager.IdOf(link);
        var previousNote = link is not null && session.Sessions?.Exists(link) == false ? "(not found)" : null;

        var whole = chain ? Chain.Build(session) : null;

        return
        [
            new("Provider", session.Llm.ProviderName),
            new("Model", session.Llm.ModelId),
            new("Superprompt", SystemPromptBuilder.ResolveAgentName(session.SuperPrompt)),
            new("Superprompts", PersonaRegistry.Current.DescribeList(), "(/personas for roles)"),
            new("PI stack", session.DescribeHandoffStack()),
            new("Contributors", WithChain(DescribeContributors(session, session.History), whole is null ? null : DescribeContributors(session, whole.History))),
            new("Calls", WithChain(ConversationTranscript.DescribeCalls(session.History), whole is null ? null : ConversationTranscript.DescribeCalls(whole.History)), "(/call and the call tool)"),
            new("Call referrals", DescribeReferralSettings(), "(/call options; --max-referral-calls)"),
            new("Sync mode", AgentFlags.SyncMode ? "on (SendAsync, non-streaming)" : "off (StreamAsync, default)"),
            new("Debug autosave", !AgentFlags.DebugAutosave ? "off" : System.Diagnostics.Debugger.IsAttached ? $"on (debugger attached, saving every {AgentFlags.DebugAutosaveMinutes} min)" : $"on (every {AgentFlags.DebugAutosaveMinutes} min; idle: no debugger attached)", "(/debug --autosave)"),
            new("Timeout (streaming)", FormatTimeout(session.Llm.StreamingTimeout)),
            new("Timeout (non-streaming)", FormatTimeout(session.Llm.NonStreamingTimeout)),
            new("Max tokens", session.MaxTokens.ToString()),
            new("Max iterations", session.MaxIterations.ToString()),
            new("Tools", session.Tools.All.Count.ToString(), $"({toolNames})"),
            new("Turns", WithChain(session.History.TurnCount.ToString(), whole?.History.TurnCount.ToString())),
            new("Messages", WithChain(session.History.Count.ToString(), whole?.History.Count.ToString())),
            new("Pre-compact session", previous ?? "(none)", previousNote),
            ChainLengthRow(session, whole),
            .. whole is null ? Array.Empty<StatusRow>() : [new StatusRow("Chain", whole.Describe())],
            new("Context", loop.DescribeContextUsage()),
            new("Context by source", DescribeSources(breakdown), "(estimated from the text; shares of the whole)"),
            new("Largest in context", DescribeLargest(breakdown)),
            new("Estimator", loop.TokenScale is { } scale
                ? $"real tokens are {scale:0.00}x the character estimate (as of the provider's last count)"
                : "(no provider count yet, so no comparison)"),
            new("Tokens", WithChain(DescribeTokens(loop), whole is null ? null : DescribeTokens(whole.Usage))),
            new("Cache", WithChain(FormatCacheHitRate(loop), whole is null ? null : FormatCacheHitRate(whole.Usage))),
            new("Session", WithChain(DescribeSession(session.Usage), whole is null ? null : DescribeSession(whole.Usage)), "(all conversations and sub-agents)"),
            new("Tool calls", WithChain(DescribeTools(session.Usage.Stats), whole is null ? null : DescribeTools(whole.Usage.ToolStats()))),
            new("Model waits", WithChain(DescribeWaits(session.Usage.Stats.Waits()), whole is null ? null : DescribeWaits(whole.Usage.WaitStats()))),
            new("Iterations", loop.LastTurnIterations == 0 ? "(no turn yet)" : $"last turn used {loop.LastTurnIterations} of {loop.MaxIterations}"),
            new("Evidence gaps", WithChain(DescribeGaps(EvidenceGaps.Scan(session.History.Messages)), whole is null ? null : DescribeGaps(EvidenceGaps.Scan(whole.History.Messages))), "(in the context now)"),
            new("Last saved", DescribeLastSave(session)),
            new("Last request id", session.Llm.LastRequestId ?? "(none yet)"),
            new("Directory", session.Project.WorkingDirectory),
            new("Git branch", session.Project.GitBranch ?? "N/A"),
            // Under a custom system prompt there is no persona, so its "own" memory is the shared one.
            MemoryRow("Pando Intellectual memory", session.PersonaMemory == session.Memory ? null : session.PersonaMemory, session.Memory is null),
            MemoryRow("Shared memory", session.Memory, session.Memory is null),
        ];
    }

    /// <summary>What a plain /call does when a called persona says the prompt is not its own, and the limits on it: "delegate (up to 16 calls, depth 2, assess);
    /// --follow up to 16; hard maximum for N 1000". A total above the hard maximum is shown lowered to it.</summary>
    internal static string DescribeReferralSettings()
    {
        var max = CallReferral.MaxTotal;
        var standard = CallReferral.Default;
        return $"delegate (up to {Math.Min(standard.Total, max)} calls, depth {standard.Depth} of at most {CallReferral.MaxDepth}, {(standard.Assess ? "assess" : "handback")}); " +
               $"--follow up to {Math.Min(CallReferral.DefaultFollowTotal, max)}; hard maximum for N {max}{(max == CallReferral.DefaultMaxTotal ? "" : " (set with --max-referral-calls)")}";
    }

    /// <summary>The personas present in the conversation history, in the order they first appear: "Andy Pando (12), Angie Pando (3), Ray Pando (1)", each with the number of responses it gave. With --chain the
    /// history is the whole chain, so personas in turns /compact dropped are included.</summary>
    internal static string DescribeContributors(AgentSession session, ConversationHistory history)
    {
        var current = session.UsesCustomSystemPrompt ? null : SystemPromptBuilder.ResolveAgentName(session.SuperPrompt);
        var names = ConversationTranscript.Contributors(history, current);
        return names.Count == 0 ? "(none: a custom system prompt)" : string.Join(", ", names.Select(n => $"{n.Name} ({n.Responses})"));
    }

    /// <summary>How many saved sessions the chain has: this one, then each earlier one /compact saved, found by following the links back.</summary>
    private static StatusRow ChainLengthRow(AgentSession session, Chain? whole)
    {
        if (whole is not null) return Describe(whole.Chained.SessionsFollowed + 1, null);

        var length = 1;
        string? missing = null;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var id = session.History.PreviousSessionId; id is not null;)
        {
            if (!visited.Add(SessionManager.IdOf(id))) { missing = $"session {SessionManager.IdOf(id)} appears twice"; break; }
            var (found, previous) = session.Sessions?.PreviousOf(id) ?? (false, null);
            if (!found) { missing = $"session {SessionManager.IdOf(id)} not found"; break; }
            length++;
            id = previous;
        }
        return Describe(length, missing);

        static StatusRow Describe(int length, string? note) => new("Chain length",
            length == 1 ? "1 session (not compacted)" : $"{length} sessions (this one and {length - 1} earlier)",
            note is null ? null : $"({note}; the chain may be longer)");
    }

    /// <summary>"12 (chain: 48)": the figure for this session, then, when asked for, the same figure for the whole chain.</summary>
    internal static string WithChain(string value, string? chain) => chain is null ? value : $"{value} (chain: {chain})";

    /// <summary>The conversation with the turns /compact dropped put back, and the usage of every run that wrote it.</summary>
    private sealed record Chain(ChainedHistory Chained, UsageSnapshot Usage, int SessionsWithUsage, int Runs)
    {
        public ConversationHistory History => Chained.History;

        public string Describe()
        {
            var sessions = Chained.SessionsFollowed + 1;
            var text = Chained.SessionsFollowed == 0
                ? "this conversation has not been compacted, so the chain is this session alone"
                : $"this session and {Chained.SessionsFollowed} earlier saved session(s)";
            text += $"; usage recorded for {SessionsWithUsage} of {sessions} ({Runs} app run(s), each counted whole, with every conversation in it)";
            return Chained.Gap is null ? text : $"{text}. {Chained.Gap}";
        }

        public static Chain Build(AgentSession session)
        {
            var chained = HistoryChain.Expand(session.History, session.Sessions);
            // The live totals stand in for this run's saves; each earlier save adds its own run (the latest save of a run wins).
            var snapshots = new List<UsageSnapshot> { session.Usage.Snapshot() };
            var known = 1;
            foreach (var id in chained.SessionIds ?? [])
                if (session.Sessions?.LoadUsage(id) is { } saved) { snapshots.Add(saved); known++; }
            return new Chain(chained, UsageSnapshot.Sum(snapshots), known, snapshots.Select(s => s.RunId).Distinct().Count());
        }
    }

    private static StatusRow MemoryRow(string label, MemoryManager? memory, bool off)
    {
        if (memory is null) return new(label, off ? "off" : "(none)");
        var file = new FileInfo(memory.FilePath);
        return new(label, memory.FilePath, file.Exists ? $"({FormatSize(file.Length)})" : "(not created yet)");
    }

    internal static string FormatSize(long bytes) =>
        bytes >= 1_048_576 ? $"{bytes / 1_048_576.0:0.0} MB" : bytes >= 1024 ? $"{bytes / 1024.0:0} KB" : $"{bytes} bytes";

    private static string Percent(long part, long whole) => whole <= 0 ? "0%" : $"{100.0 * part / whole:0}%";

    /// <summary>"tool results 94% (grep 78%, read_file 15%), assistant text 4%, your prompts 1%, superprompt 2%, tool definitions 1%".</summary>
    internal static string DescribeSources(ContextBreakdown b)
    {
        var total = b.Total;
        if (total <= 0) return "(empty)";
        var tools = b.ToolResultsByTool.Take(4).Select(kv => $"{kv.Key} {Percent(kv.Value, total)}").ToList();
        if (b.ToolResultsByTool.Count > 4) tools.Add($"{b.ToolResultsByTool.Count - 4} more");
        var parts = new List<string>();
        if (b.ToolResults > 0) parts.Add($"tool results {Percent(b.ToolResults, total)} ({string.Join(", ", tools)})");
        if (b.AssistantText > 0) parts.Add($"assistant text {Percent(b.AssistantText, total)}");
        if (b.ToolCalls > 0) parts.Add($"tool calls {Percent(b.ToolCalls, total)}");
        parts.Add($"your prompts {Percent(b.Prompts, total)}");
        parts.Add($"superprompt {Percent(b.Superprompt, total)}");
        parts.Add($"tool definitions {Percent(b.ToolDefinitions, total)}");
        return string.Join(", ", parts);
    }

    /// <summary>The biggest tool results: "grep, message 44: 1,701,654 chars (~680,662 tokens, 78%)".</summary>
    internal static string DescribeLargest(ContextBreakdown b) =>
        b.Largest.Count == 0
            ? "(no tool results)"
            : string.Join("; ", b.Largest.Select(i => $"{i.Tool}, message {i.MessageNumber}: {i.Chars:N0} chars (~{i.Tokens:N0} tokens, {Percent(i.Tokens, b.Total)})"));

    /// <summary>Every kind of input spelled out, adding up: "66 uncached in + 1,029,860 cache written + 4,874,047 cache read = 5,903,973 in; 137,672 out".</summary>
    internal static string DescribeTokens(AgentLoop loop) =>
        DescribeTokens(loop.TotalInputTokens, loop.TotalCacheCreationTokens, loop.TotalCacheReadTokens, loop.TotalOutputTokens);

    internal static string DescribeTokens(UsageSnapshot u) =>
        DescribeTokens(u.InputTokens, u.CacheCreationTokens, u.CacheReadTokens, u.OutputTokens);

    private static string DescribeTokens(long uncached, long written, long read, long output) =>
        $"{uncached:N0} uncached in + {written:N0} cache written + {read:N0} cache read = {uncached + written + read:N0} in; {output:N0} out";

    internal static string DescribeSession(SessionUsage usage) => DescribeSession(usage.Elapsed, usage.TotalTokens, usage.SubAgentTokens);

    internal static string DescribeSession(UsageSnapshot u) => DescribeSession(TimeSpan.FromSeconds(u.ElapsedSeconds), u.TotalTokens, u.SubAgentTokens);

    private static string DescribeSession(TimeSpan elapsed, long tokens, long subAgentTokens)
    {
        var text = $"{SessionUsage.FormatElapsed(elapsed)} elapsed, {tokens:N0} tokens";
        return subAgentTokens > 0 ? text + $" ({subAgentTokens:N0} of them in sub-agents)" : text;
    }

    /// <summary>"27 calls, 6m 20s in tools: read_file 12 (avg 0.4s), grep 6 (1 failed, slowest 2.1s), ...".</summary>
    internal static string DescribeTools(SessionStats stats) => DescribeTools(stats.Tools());

    internal static string DescribeTools(IReadOnlyList<ToolStat> tools)
    {
        if (tools.Count == 0) return "(none yet)";
        var shown = tools.Take(6).Select(t =>
        {
            var notes = new List<string>();
            if (t.Failed > 0) notes.Add($"{t.Failed} failed");
            if (t.Denied > 0) notes.Add($"{t.Denied} denied");
            if (t.Total > TimeSpan.Zero) notes.Add(t.Calls > 1 ? $"avg {SessionStats.Duration(t.Total / t.Calls)}, slowest {SessionStats.Duration(t.Slowest)}" : $"{SessionStats.Duration(t.Total)}");
            return $"{t.Name} {t.Calls}" + (notes.Count > 0 ? $" ({string.Join(", ", notes)})" : "");
        }).ToList();
        if (tools.Count > 6) shown.Add($"{tools.Count - 6} more tools");
        return $"{tools.Sum(t => t.Calls)} calls, {SessionStats.Duration(TimeSpan.FromTicks(tools.Sum(t => t.Total.Ticks)))} in tools: {string.Join(", ", shown)}";
    }

    internal static string DescribeWaits(WaitStats w) => w.Requests == 0 && w.Retries == 0
        ? "(none yet)"
        : $"{w.Requests} streamed requests, longest {SessionStats.Duration(w.Longest)}, total {SessionStats.Duration(w.Total)}; {w.Retries} retries; {w.Pings:N0} pings";

    internal static string DescribeGaps(EvidenceGaps g)
    {
        if (g.None) return "none recorded";
        var parts = new List<string>();
        if (g.GrepResultsNotFullySearched > 0) parts.Add($"{g.GrepResultsNotFullySearched} grep results not fully searched");
        if (g.FramesNotCaptured > 0) parts.Add($"{g.FramesNotCaptured} content frames not captured");
        if (g.ImagesNotCaptured > 0) parts.Add($"{g.ImagesNotCaptured} images not captured");
        if (g.FramesOmitted > 0) parts.Add($"{g.FramesOmitted} frames omitted (ads, tracking, hidden)");
        if (g.Errors.Count > 0) parts.Add($"{g.TotalErrors} failed tool calls ({string.Join(", ", g.Errors.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}"))})");
        return string.Join("; ", parts);
    }

    internal static string DescribeLastSave(AgentSession session)
    {
        if (session.Sessions?.LastSaved is not { } last) return "(not saved yet)";
        var unsaved = session.History.Count - last.MessageCount;
        var state = unsaved > 0 ? $"{unsaved} messages added since" : unsaved == 0 ? "nothing added since" : "a different conversation is open now";
        return $"{last.Id} at {last.At:HH:mm:ss} ({state}; its token count is {last.TokenCount})";
    }

    private static string FormatCacheHitRate(AgentLoop loop) =>
        FormatCacheHitRate(loop.TotalInputTokens, loop.TotalCacheCreationTokens, loop.TotalCacheReadTokens);

    private static string FormatCacheHitRate(UsageSnapshot u) => FormatCacheHitRate(u.InputTokens, u.CacheCreationTokens, u.CacheReadTokens);

    private static string FormatCacheHitRate(long uncached, long written, long read)
    {
        var effectiveInput = uncached + written + read;
        return effectiveInput == 0 ? "(nothing sent yet)" : $"{100.0 * read / effectiveInput:F0}% of input tokens were read from the cache";
    }

    /// <summary>A timeout as a compact duration ("1m 40s", "1h", "10h") rather than TimeSpan's default text.</summary>
    internal static string FormatTimeout(TimeSpan timeout)
    {
        if (timeout.TotalHours >= 1)
            return timeout.Minutes == 0 ? $"{timeout.TotalHours:F0}h" : $"{(int)timeout.TotalHours}h {timeout.Minutes}m";
        if (timeout.TotalMinutes >= 1)
            return timeout.Seconds == 0 ? $"{timeout.Minutes}m" : $"{timeout.Minutes}m {timeout.Seconds}s";
        return $"{timeout.TotalSeconds:F0}s";
    }
}
