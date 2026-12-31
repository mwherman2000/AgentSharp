using AgentSharpLib.Context;
using AgentSharpLib.Llm;
using AgentSharpLib.Network;
using AgentSharpLib.Output;
using AgentSharpLib.Safety;
using AgentSharpLib.Telemetry;
using AgentSharpLib.Tools;
using System;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AgentSharpLib.Agent;

/// <summary>
/// The core agent loop -- the #1 pattern from Claude Code.
///
/// Think -> Decide -> Execute -> Observe -> Repeat
///
/// The loop continues until the LLM stops requesting tool calls
/// (stop_reason: "end_turn") or the user cancels.
///
/// This is intentionally kept simple: ~100 lines of core logic.
/// The loop is the heart of the agent, everything else is plumbing.
/// </summary>
public class AgentLoop
{
    private readonly ILlmClient _llm;
    private readonly ToolRegistry _tools;
    private readonly ApprovalGate _approval;
    private readonly ConversationHistory _history;
    private readonly string _systemPrompt;
    private readonly int _maxTokens;
    private readonly IAgentOutput _output;
    private int _totalInputTokens;
    private int _totalOutputTokens;
    private int _totalCacheCreationTokens;
    private int _totalCacheReadTokens;

    /// <summary>Turn counter for OTel turn.number tags and the RequestTrace/ToolsTrace/
    /// HistoryTrace console prefixes. Instance state, not static -- each concurrent
    /// sub-agent owns its own AgentLoop, so a shared static counter would let them
    /// stomp on each other's turn numbers in telemetry.</summary>
    private int _turnNumber;

    /// <summary>Which agent this loop is. Sub-agents set their own; everything else is the top-level agent.</summary>
    public AgentIdentity Identity { get; init; } = AgentIdentity.Main;

    /// <summary>Starts a telemetry span that says which agent it belongs to.</summary>
    private Activity? StartSpan(string name)
    {
        var activity = AgentTelemetry.Source.StartActivity(name);
        activity?.SetTag("agent.id", Identity.Id);
        activity?.SetTag("agent.name", Identity.Name);
        return activity;
    }

    /// <summary>The model's context window in tokens. The default matches the 1,000,000-token
    /// limit the API reports for the models this app targets.</summary>
    public int ContextWindowTokens { get; init; } = 1_000_000;

    /// <summary>
    /// <see cref="ConversationHistory.ContextTokens"/> plus, when it is only an estimate or a scaled count, nothing extra
    /// (a real count already includes the system prompt and tools); an estimate gets them added.
    /// </summary>
    public (long Tokens, TokenCountKind Kind) EstimateContextTokens()
    {
        var (tokens, kind) = _history.ContextTokens();
        return kind == TokenCountKind.Estimated ? (tokens + RequestOverheadTokens(), kind) : (tokens, kind);
    }

    /// <summary>The system prompt and tool definitions: sent with every request but not part of the history.</summary>
    private long RequestOverheadTokens()
    {
        var request = BuildRequest();
        var system = (request.SystemPrompt?.Length ?? 0) / HistoryCompactor.CharsPerProseToken;
        var tools = System.Text.Json.JsonSerializer.Serialize(request.Tools).Length / HistoryCompactor.CharsPerStructuredToken;
        return (long)(system + tools);
    }

    /// <summary>A short phrase for /load: "1,004,382 tokens (provider count)" or "~996,000 tokens (estimated)".</summary>
    public string DescribeTokenCount()
    {
        (long Tokens, TokenCountKind Kind) count;
        try { count = EstimateContextTokens(); }
        catch (Exception) { count = _history.ContextTokens(); } // never let a report line break a save or load
        var (tokens, kind) = count;
        return kind switch
        {
            TokenCountKind.Actual => $"{tokens:N0} tokens (provider count)",
            TokenCountKind.Calibrated => $"~{tokens:N0} tokens (scaled from the provider's count)",
            _ => $"~{tokens:N0} tokens (estimated)",
        };
    }

    /// <summary>
    /// Asks the provider how big the conversation is now and records the answer, so <see cref="DescribeContextUsage"/> and
    /// /trim report a real count. Does nothing if the provider can't or won't say. It is only ever a nicety on
    /// top of /save and /load, so it never throws: whatever goes wrong here must not stop them finishing.
    /// </summary>
    public async Task RefreshTokenCountAsync(CancellationToken ct = default)
    {
        try
        {
            var tokens = await _llm.CountPromptTokensAsync(BuildRequest(), ct);
            if (tokens is > 0) _history.RecordPromptUsage(tokens.Value, RequestOverheadTokens());
        }
        catch (Exception)
        {
            // Keep whatever count we had; the caller falls back to an estimate.
        }
    }

    /// <summary>One line for /status: the conversation's size in tokens against the context window, and how it was arrived at.</summary>
    public string DescribeContextUsage()
    {
        (long Tokens, TokenCountKind Kind) count;
        try { count = EstimateContextTokens(); }
        catch (Exception) { count = _history.ContextTokens(); } // never let a report line break /status
        var (tokens, kind) = count;
        var percent = tokens * 100 / Math.Max(ContextWindowTokens, 1);
        return kind switch
        {
            TokenCountKind.Actual => $"{tokens:N0} tokens, {percent}% of {ContextWindowTokens:N0} (actual: the provider's count for the last request)",
            TokenCountKind.Calibrated => $"~{tokens:N0} tokens, {percent}% of {ContextWindowTokens:N0} (estimated, scaled by the provider's last count)",
            _ => $"~{tokens:N0} tokens, {percent}% of {ContextWindowTokens:N0} (estimated from message text; no provider count yet, so the real figure is likely higher)",
        };
    }

    /// <summary>The highest context-usage threshold (80, 90 or 95) already warned about, so each is
    /// reported once. A replaced conversation (/clear, /load) gets a new loop, which starts at 0.</summary>
    private int _contextWarnedAt;

    /// <summary>
    /// Warns once when the prompt just sent used 80% of the context window, once at 90%, and again at 95%
    /// (from which <see cref="ContextWarningForPrompt"/> repeats it before every prompt).
    /// There is no compaction, so past the limit every request fails and /clear is the only way out.
    /// </summary>
    private void WarnIfContextNearlyFull(int inputTokens, int cacheCreationTokens, int cacheReadTokens)
    {
        var used = (long)inputTokens + cacheCreationTokens + cacheReadTokens;
        _history.RecordPromptUsage(used, RequestOverheadTokens()); // lets /trim and the context warning use real token figures
        var percent = (int)(used * 100 / Math.Max(ContextWindowTokens, 1));
        var threshold = percent >= 95 ? 95 : percent >= 90 ? 90 : percent >= 80 ? 80 : 0;
        if (threshold <= _contextWarnedAt) return;
        _contextWarnedAt = threshold;
        _pendingContextWarning = ContextWarningText(percent, used);
    }

    private string ContextWarningText(long percent, long used) =>
        $"Context is {percent}% full ({used:N0} of {ContextWindowTokens:N0} tokens). " +
        "Use /trim 50 to keep the most recent 50% of turns (or /save then /clear) soon -- once the limit is reached every request fails.";

    private string? _pendingContextWarning;

    /// <summary>True once the turn's own warning has been shown, so the prompt that follows doesn't repeat it.</summary>
    private bool _contextWarningJustShown;

    /// <summary>Shows the context warning once the turn has finished, just above the next prompt, where it isn't scrolled away by the reply or tool output.</summary>
    private void FlushContextWarning()
    {
        if (_pendingContextWarning is not { } warning) return;
        _pendingContextWarning = null;
        _contextWarningJustShown = true;
        _output.Warning(Environment.NewLine + warning);
    }

    /// <summary>
    /// The warning to show before a command prompt: once the context is 95% full it is repeated before
    /// every prompt, with the current figures (so /trim is reflected). Null below 95%, or when
    /// the turn that just ended already showed it.
    /// </summary>
    public string? ContextWarningForPrompt()
    {
        if (_contextWarningJustShown)
        {
            _contextWarningJustShown = false;
            return null;
        }
        long tokens;
        try { tokens = EstimateContextTokens().Tokens; }
        catch (Exception) { return null; } // never let a warning line break the prompt
        var percent = tokens * 100 / Math.Max(ContextWindowTokens, 1);
        return percent >= 95 ? ContextWarningText(percent, tokens) : null;
    }

    /// <summary>Running count of tool executions within the current turn only, reset
    /// to 0 at the start of each RunTurn*Async call. Tagged on every tool.* telemetry
    /// span alongside <see cref="_totalToolExecutions"/> so a trace shows both "how
    /// far into this turn" and "how far into the whole conversation."</summary>
    private int _turnToolExecutions;

    /// <summary>Grand total tool executions across every turn this AgentLoop has run
    /// (never reset). Instance state for the same reason as <see cref="_turnNumber"/> --
    /// each sub-agent's own AgentLoop tracks its own total independently.</summary>
    private int _totalToolExecutions;

    /// <summary>Grand total tool executions across every turn this AgentLoop has run.</summary>
    public int TotalToolExecutions => _totalToolExecutions;

    public ConversationHistory History => _history;

    /// <summary>How many iterations (model requests, each followed by its tool calls) the last turn used; 0 before any turn.</summary>
    public int LastTurnIterations { get; private set; }

    /// <summary>The most iterations one turn may use.</summary>
    public int MaxIterations => _maxIterations;

    /// <summary>Real tokens per estimated token, once the provider has given a count for this conversation; null before.</summary>
    public double? TokenScale => _history.TokenScale;

    /// <summary>Where this conversation's tokens are going: estimated shares by source, and the largest tool results.</summary>
    public ContextBreakdown AnalyzeContext()
    {
        var request = BuildRequest();
        var system = (long)((request.SystemPrompt?.Length ?? 0) / HistoryCompactor.CharsPerProseToken);
        var tools = (long)(System.Text.Json.JsonSerializer.Serialize(request.Tools).Length / HistoryCompactor.CharsPerStructuredToken);
        return ContextBreakdown.Analyze(_history.Messages, system, tools);
    }

    /// <summary>The system prompt this AgentLoop was built with.</summary>
    public string SystemPrompt => _systemPrompt;

    /// <summary>Cumulative input tokens billed across every LLM call this AgentLoop has made.</summary>
    public int TotalInputTokens => _totalInputTokens;

    /// <summary>Cumulative output tokens billed across every LLM call this AgentLoop has made.</summary>
    public int TotalOutputTokens => _totalOutputTokens;

    /// <summary>Cumulative tokens written to the prompt cache (0 if the provider doesn't support it).</summary>
    public int TotalCacheCreationTokens => _totalCacheCreationTokens;

    /// <summary>Cumulative tokens served from the prompt cache instead of being reprocessed.</summary>
    public int TotalCacheReadTokens => _totalCacheReadTokens;

    /// <summary>
    /// Event raised when tool execution starts, for UI rendering.
    /// </summary>
    public event Action<string, string>? OnToolStart; // (toolName, inputSummary)

    /// <summary>
    /// Event raised when tool execution completes.
    /// </summary>
    public event Action<string, ToolResult>? OnToolEnd; // (toolName, result)

    /// <summary>Default max_tokens for requests built by this loop. Overridable per
    /// instance via the <c>maxTokens</c> constructor parameter (wired to
    /// <c>--max-tokens</c>/<c>AGENT_MAX_TOKENS</c> on the CLI). Claude models support up
    /// to 128K output tokens; large content-generation turns (e.g. drafting a whole book
    /// chapter in one tool call) need real headroom here, not a small default.</summary>
    public const int DefaultMaxTokens = 128_000;

    /// <summary>Default cap on LLM&lt;-&gt;tool round-trips within a single turn, overridable
    /// per instance via the <c>maxIterations</c> constructor parameter (wired to
    /// <c>--max-iterations</c>/<c>AGENT_MAX_ITERATIONS</c> on the CLI). Guards against a
    /// runaway loop, but a single iteration typically only fetches/verifies a handful of
    /// sources -- a deep multi-phase deliverable (e.g. a 20-40-source sourced report,
    /// each fetched and verified individually, then synthesized and rendered to a file)
    /// can legitimately need several times the old 25-iteration default before it ever
    /// reaches a final answer.</summary>
    public const int DefaultMaxIterations = 100;

    /// <summary>Timeout budget for a retry attempt (the 2nd/3rd try after a failure
    /// within the same turn iteration's retry loop), overriding the LLM client's own
    /// much longer per-request timeout for that attempt only. The first attempt always
    /// gets the client's full configured timeout (10 min default, or --timeout/
    /// AGENT_TIMEOUT_MINUTES) -- this only shortens *retries*, so a persistently dead
    /// connection is discovered in well under maxStreamRetries/maxRetries full
    /// timeouts rather than that many multiplied together.</summary>
    private static readonly TimeSpan RetryAttemptTimeout = TimeSpan.FromMinutes(2);

    private readonly int _maxIterations;

    /// <summary>Signature (tool names + raw input JSON) of the previous loop
    /// iteration's tool-call batch, and how many iterations in a row an identical
    /// batch has repeated. A model that keeps re-issuing the same failing call --
    /// re-writing a file it can't see, then re-running the same failing command --
    /// would otherwise spin until <see cref="_maxIterations"/> with no new
    /// information. Reset at the start of every turn.</summary>
    private string? _lastToolBatchSignature;
    private int _repeatedToolBatchCount;

    /// <summary>Whether this turn has already spent its one "you're repeating
    /// yourself" nudge. The first stall queues a corrective hint and lets the model
    /// try again; a second stall ends the turn.</summary>
    private bool _stallNudged;

    /// <summary>Identical consecutive tool-call batches tolerated before the loop
    /// intervenes (nudge, then stop). The batch that trips this is still executed,
    /// so every tool_use still gets its matching tool_result per the API contract.</summary>
    private const int MaxRepeatedToolBatches = 3;

    /// <summary>How many times one file path may be handed to write_file within a
    /// single turn before the loop intervenes. Catches the "wrote a file, a later
    /// search/script can't see it, so it must not have persisted -- rewrite it"
    /// spin, which <see cref="_lastToolBatchSignature"/> misses because the
    /// interleaved list_files/grep/read_file calls keep the batch from being
    /// byte-identical two iterations running. write_file only -- it writes whole
    /// files idempotently, so a 3rd rewrite of one path in a turn is almost always
    /// the spin; edit_file legitimately touches one file many times per turn and
    /// has its own no-op / not-found guards. Per resolved absolute path, reset each
    /// turn.</summary>
    private const int MaxRepeatedFileWrites = 3;
    private readonly Dictionary<string, int> _fileWriteCounts = new(StringComparer.OrdinalIgnoreCase);
    private bool _fileWriteNudged;

    /// <summary>Says so when a turn ran out of iterations. The count passes the limit only then: a turn that
    /// finished on its last allowed iteration ends with it equal to the limit.</summary>
    private void WarnIfOutOfIterations(int iterations)
    {
        LastTurnIterations = Math.Min(iterations, _maxIterations);
        if (iterations <= _maxIterations) return;
        _output.Warning($"Warning: Agent loop reached maximum iterations ({_maxIterations}). Stopping. " +
            "Send \"continue\" to carry on, or raise the limit with --max-iterations <n> or the AGENT_MAX_ITERATIONS environment variable.");
    }

    public AgentLoop(
        ILlmClient llm,
        ToolRegistry tools,
        ApprovalGate approval,
        string systemPrompt,
        ConversationHistory? history = null,
        int maxTokens = DefaultMaxTokens,
        int maxIterations = DefaultMaxIterations,
        IAgentOutput? output = null,
        SessionUsage? sessionUsage = null,
        IConnectivityProbe? connectivity = null,
        TimeSpan? networkWait = null,
        TimeSpan? networkPoll = null,
        ToolScope? toolScope = null,
        string? identityReminder = null)
    {
        _identityReminder = identityReminder;
        _toolScope = toolScope;
        _connectivity = connectivity;
        _networkWait = networkWait ?? DefaultNetworkWait;
        _networkPoll = networkPoll ?? DefaultNetworkPoll;
        _llm = llm;
        _tools = tools;
        _approval = approval;
        _systemPrompt = systemPrompt;
        _history = history ?? new ConversationHistory();
        _maxTokens = maxTokens;
        _maxIterations = maxIterations;
        _output = output ?? NullAgentOutput.Instance;
        _sessionUsage = sessionUsage;
    }

    /// <summary>Who the assistant is now, set once the conversation has passed between personas. Added to a copy of the latest
    /// prompt in each request, because earlier assistant turns written by other personas outweigh the system prompt otherwise.</summary>
    private readonly string? _identityReminder;

    /// <summary>Which tools the persona in charge may use; null means all of them.</summary>
    private readonly ToolScope? _toolScope;

    /// <summary>How long to wait for a lost network connection to come back before giving up on the turn, and how often to check.</summary>
    private static readonly TimeSpan DefaultNetworkWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DefaultNetworkPoll = TimeSpan.FromSeconds(2);
    private IConnectivityProbe? _connectivity;
    private readonly TimeSpan _networkWait;
    private readonly TimeSpan _networkPoll;

    private enum Outage { None, Recovered, GaveUp }

    /// <summary>
    /// After a request got no response at all, find out why. Checks that the LLM's host can be reached and
    /// prints what it found on one line. If it can, the failure was a blip and the caller's ordinary retry
    /// follows (<see cref="Outage.None"/>). If it cannot, waits for the connection to come back, checking
    /// every couple of seconds for up to 30: <see cref="Outage.Recovered"/> means resend now, and
    /// <see cref="Outage.GaveUp"/> means it never came back. The wait is not a retry -- three wifi drops in
    /// a row would otherwise use up the retry budget in under four seconds. Ctrl+C ends the wait, because
    /// the delays honour <paramref name="ct"/>. Does nothing for a client with no <see cref="ILlmClient.Endpoint"/>
    /// or one on this machine.
    /// </summary>
    private async Task<Outage> RideOutNetworkOutageAsync(CancellationToken ct)
    {
        if (_llm.Endpoint is not { IsLoopback: false } endpoint)
            return Outage.None;

        var probe = _connectivity ??= new ConnectivityProbe();
        var status = await probe.CheckAsync(endpoint.Host, endpoint.Port, ct);
        _output.Info($"Network: {status.Describe()}");
        if (status.Reachable)
            return Outage.None;

        _output.Warning($"Lost the connection to {endpoint.Host}. Waiting up to {_networkWait.TotalSeconds:0}s for it to come back (Ctrl+C to cancel)...");
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (waited.Elapsed < _networkWait)
        {
            await Task.Delay(_networkPoll, ct);
            status = await probe.CheckAsync(endpoint.Host, endpoint.Port, ct);
            if (status.Reachable)
            {
                _output.Info($"Network is back after {waited.Elapsed.TotalSeconds:0}s ({status.Describe()}). Resending the request.");
                return Outage.Recovered;
            }
        }
        _output.Warning($"Still unreachable after {waited.Elapsed.TotalSeconds:0}s: {status.Describe()}.");
        return Outage.GaveUp;
    }

    /// <summary>Session-wide meter that every LLM call's usage is also reported to,
    /// or null when this loop isn't part of a metered session.</summary>
    private readonly SessionUsage? _sessionUsage;

    /// <summary>
    /// Run one turn of the agent loop: process a user message through
    /// as many LLM calls and tool executions as needed until the model
    /// produces a final text response (stop_reason: "end_turn").
    /// </summary>
    /// <summary>
    /// Adds a user-role prompt to the history. A prompt the user didn't type (a loop nudge or
    /// a /save or /load checkpoint) is also echoed to the console, numbered like a typed one.
    /// </summary>
    private void AddUserPrompt(string text, PromptKind kind = PromptKind.Std)
    {
        _history.AddUserMessage(text, kind);
        // An Ini prompt is echoed by the session before the turn header, where a typed prompt appears.
        if (kind is not (PromptKind.Std or PromptKind.Ini))
        {
            // A checkpoint is shown under the name of the persona it was made with, as a typed prompt is ("19 Andy Pando> ...").
            var speaker = kind == PromptKind.Chk && _toolScope?.Persona is { Length: > 0 } persona ? SystemPromptBuilder.ResolveAgentName(persona) : null;
            _output.SystemPrompt(kind, _history.QuestionCount, text, speaker);
        }
    }

    public async Task<string> RunTurnStreamingAsync(string userMessage, CancellationToken ct = default, PromptKind kind = PromptKind.Std)
    {
        try { return await RunTurnStreamingCoreAsync(userMessage, ct, kind); }
        finally { FlushContextWarning(); }
    }

    private async Task<string> RunTurnStreamingCoreAsync(string userMessage, CancellationToken ct = default, PromptKind kind = PromptKind.Std)
    {
        _turnNumber++;
        _turnToolExecutions = 0;
        ResetStallTracking();
        _unreadFailures = [];
        using var turnActivity = StartSpan("agent.turn");
        turnActivity?.SetTag("turn.number", _turnNumber);
        turnActivity?.SetTag("turn.mode", "streaming");
        AddUserPrompt(userMessage, kind);

        var fullResponseText = new StringBuilder();
        int iterations = 0;
        int consecutiveStreamErrors = 0;
        var rateLimitWaits = 0;
        const int maxStreamRetries = 3; // Max consecutive streaming failures before giving up

        while (iterations++ < _maxIterations)
        {
            ct.ThrowIfCancellationRequested();

            // --- THINK: Call the LLM with full history ---
            var request = BuildRequest();
            using var llmActivity = StartSpan("llm.request");
            llmActivity?.SetTag("llm.messages.count", request.Messages.Count);
            llmActivity?.SetTag("llm.tools.count", request.Tools?.Count ?? 0);
            if (AgentFlags.RequestTrace) _output.Trace($"\n{_turnNumber}>>>request: {TraceJson(request)}");
            if (AgentFlags.ToolsTrace)   _output.Trace($"\n >>request.Tools: {System.Text.Json.JsonSerializer.Serialize(request.Tools)}");
            if (AgentFlags.HistoryTrace) _output.Trace($"\n >>request.Messages: {System.Text.Json.JsonSerializer.Serialize(TraceMessages(request.Messages))}");

            // Accumulate the streamed response
            var contentBlocks = new List<ContentBlock>();
            var currentText = new StringBuilder();
            string? currentToolId = null;
            string? currentToolName = null;
            var currentToolInput = new StringBuilder();
            string stopReason = "end_turn";
            bool streamError = false;
            // Providers report usage as a running snapshot (not a per-event delta),
            // so we overwrite rather than accumulate as UsageInfo events arrive.
            int lastInputTokens = 0;
            int lastOutputTokens = 0;
            int lastCacheCreationTokens = 0;
            int lastCacheReadTokens = 0;

            // The client's own per-request timeout (10 min default, or --timeout/
            // AGENT_TIMEOUT_MINUTES) is sized to give a first attempt every chance to
            // complete. A retry after a failure (including that same timeout firing on
            // a stalled connection) doesn't need that long to reveal whether this
            // attempt is going to work either -- capping it at RetryAttemptTimeout
            // means a persistently dead connection fails in well under
            // maxStreamRetries full timeouts instead of multiplying them out.
            using var attemptCts = consecutiveStreamErrors > 0
                ? CancellationTokenSource.CreateLinkedTokenSource(ct)
                : null;
            attemptCts?.CancelAfter(RetryAttemptTimeout);
            var attemptCt = attemptCts?.Token ?? ct;

            var waiting = false;
            var waitClock = new System.Diagnostics.Stopwatch();
            void EndModelWait()
            {
                if (!waiting) return;
                waiting = false;
                _sessionUsage?.Stats.RecordModelWait(waitClock.Elapsed);
                _output.ModelWaitEnded();
            }

            try
            {
                try
                {
                    waiting = true;
                    waitClock.Restart();
                    _output.ModelWaitStarted(Identity.Persona ?? (Identity.IsMain ? null : Identity.Label));
                    await foreach (var evt in _llm.StreamAsync(request, attemptCt))
                    {
                        // Usage and the like arrive before the answer does, so they don't end the wait.
                        if (evt is ToolUseStart or StreamDone || evt is TextDelta { Text.Length: > 0 })
                            EndModelWait();

                        switch (evt)
                        {
                            case StreamHeartbeat hb:
                                _sessionUsage?.Stats.RecordHeartbeat(hb.IsPing);
                                _output.Heartbeat(hb.IsPing);
                                break;

                            case TextDelta td:
                                currentText.Append(td.Text);
                                _output.Text(td.Text);
                                llmActivity?.AddEvent(new ActivityEvent("text_delta",
                                    tags: new ActivityTagsCollection { { "text.length", td.Text.Length }, { "text.content", td.Text } }));
                                break;

                            case ToolUseStart tus:
                                // Flush any accumulated text
                                if (currentText.Length > 0)
                                {
                                    contentBlocks.Add(new TextBlock { Text = currentText.ToString() });
                                    AppendResponseSegment(fullResponseText, currentText.ToString());
                                    currentText.Clear();
                                }
                                currentToolId = tus.Id;
                                currentToolName = tus.Name;
                                currentToolInput.Clear();
                                _output.ToolInputStarted(tus.Name);
                                llmActivity?.AddEvent(new ActivityEvent("tool_use_start",
                                    tags: new ActivityTagsCollection { { "tool.id", tus.Id }, { "tool.name", tus.Name } }));
                                break;

                            case ToolInputDelta tid:
                                currentToolInput.Append(tid.PartialJson);
                                _output.ToolInputReceived(currentToolInput.Length);
                                break;

                            case ToolUseEnd:
                                _output.ToolInputEnded();
                                if (currentToolId is not null && currentToolName is not null)
                                {
                                    JsonElement inputJson;
                                    try
                                    {
                                        inputJson = currentToolInput.Length > 0
                                            ? JsonDocument.Parse(currentToolInput.ToString()).RootElement.Clone()
                                            : JsonDocument.Parse("{}").RootElement;
                                    }
                                    catch (JsonException ex)
                                    {
                                        // LLM sent malformed tool input — record a failing tool use
                                        // so the error feeds back into the loop for self-correction
                                        inputJson = JsonDocument.Parse("{}").RootElement;
                                        contentBlocks.Add(new ToolUseBlock
                                        {
                                            Id = currentToolId,
                                            Name = currentToolName,
                                            Input = inputJson,
                                            ParseError = $"Invalid JSON in tool input: {ex.Message}"
                                        });
                                        currentToolId = null;
                                        currentToolName = null;
                                        currentToolInput.Clear();
                                        break;
                                    }

                                    contentBlocks.Add(new ToolUseBlock
                                    {
                                        Id = currentToolId,
                                        Name = currentToolName,
                                        Input = inputJson
                                    });
                                    // ExecuteToolCallsAsync hasn't run yet for this iteration's tool
                                    // calls -- _turnToolExecutions/_totalToolExecutions still reflect
                                    // only prior iterations of this turn. Project what count this
                                    // block will get once executed: prior count plus how many
                                    // ToolUseBlocks this streamed response has produced so far
                                    // (including this one, just added above).
                                    var toolUseOrdinal = contentBlocks.Count(cb => cb is ToolUseBlock);
                                    llmActivity?.AddEvent(new ActivityEvent("tool_use_end",
                                        tags: new ActivityTagsCollection
                                        {
                                            { "tool.id", currentToolId },
                                            { "tool.name", currentToolName },
                                            { "tool.input", inputJson.GetRawText() },
                                            { "tool.execution.turn_count", _turnToolExecutions + toolUseOrdinal },
                                            { "tool.execution.total_count", _totalToolExecutions + toolUseOrdinal }
                                        }));
                                }
                                currentToolId = null;
                                currentToolName = null;
                                currentToolInput.Clear();
                                break;

                            case StreamDone sd:
                                stopReason = sd.StopReason;
                                llmActivity?.SetTag("llm.stop_reason", stopReason);
                                break;

                            case UsageInfo ui:
                                lastInputTokens = ui.InputTokens;
                                lastOutputTokens = ui.OutputTokens;
                                lastCacheCreationTokens = ui.CacheCreationInputTokens;
                                lastCacheReadTokens = ui.CacheReadInputTokens;
                                if ((long)ui.InputTokens + ui.CacheCreationInputTokens + ui.CacheReadInputTokens is > 0 and var promptTokens)
                                    _output.PromptTokens(promptTokens);
                                llmActivity?.SetTag("llm.usage.input_tokens", ui.InputTokens);
                                llmActivity?.SetTag("llm.usage.output_tokens", ui.OutputTokens);
                                llmActivity?.SetTag("llm.usage.cache_creation_tokens", ui.CacheCreationInputTokens);
                                llmActivity?.SetTag("llm.usage.cache_read_tokens", ui.CacheReadInputTokens);
                                break;
                        }
                    }
                }
                finally
                {
                    EndModelWait();
                    _output.ToolInputEnded();
                }
            }
            // Both AnthropicClient.SendAsync/StreamAsync enforce their own per-request
            // timeout via a CancellationTokenSource linked to (but distinct from) this
            // ct -- a stalled/hung connection throws the exact same
            // OperationCanceledException type as a real user Ctrl+C. Only rethrow (and
            // so abort the whole turn) when ct itself -- the turn's own token -- was
            // what got cancelled; a request-level timeout with ct still live is a
            // transient failure and must fall through to the retry-with-backoff catch
            // below, same as any other failed request.
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (HttpRequestException ex) when (ex.StatusCode is
                System.Net.HttpStatusCode.Unauthorized or
                System.Net.HttpStatusCode.Forbidden or
                System.Net.HttpStatusCode.BadRequest)
            {
                // Non-retryable auth/client errors — don't loop, just report
                llmActivity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                ReportRejectedRequest(ex);
                break;
            }
            catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.TooManyRequests
                                                  && contentBlocks.Count == 0 && currentText.Length == 0)
            {
                streamError = true;
                llmActivity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                if (await WaitOutRateLimitAsync(ex, ++rateLimitWaits, ct))
                    continue;
                break;
            }
            catch (Exception ex)
            {
                // Transient API or streaming error — retry with exponential backoff
                consecutiveStreamErrors++;
                streamError = true;
                llmActivity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                _sessionUsage?.Stats.RecordRetry();
                _output.TransientError(ex);

                // A dropped connection with nothing received yet: is the network down? If so, wait for it.
                if (contentBlocks.Count == 0 && currentText.Length == 0 && IsTransportFailure(ex))
                {
                    var outage = await RideOutNetworkOutageAsync(ct);
                    if (outage == Outage.Recovered)
                    {
                        consecutiveStreamErrors--; // waiting out an outage is not a failed retry
                        continue;
                    }
                    if (outage == Outage.GaveUp)
                    {
                        _output.Warning("The network did not come back. Stopping this turn; try again when it is up.");
                        break;
                    }
                }

                if (consecutiveStreamErrors >= maxStreamRetries)
                {
                    _output.Warning($"Failed after {maxStreamRetries} consecutive errors. Stopping.");
                    break;
                }

                // Exponential backoff: 500ms, 1s, 2s, ...
                var delay = ComputeBackoffDelay(consecutiveStreamErrors);
                _output.Info($"Retrying in {delay.TotalSeconds:F1}s...");
                await Task.Delay(delay, ct);

                // If we have no content at all, add the error as text so the
                // LLM sees what happened and can adjust -- unless the request never got a
                // response (a dropped connection, a timeout): the model has nothing to adjust to,
                // so just send the same request again.
                if (contentBlocks.Count == 0 && currentText.Length == 0)
                {
                    if (IsTransportFailure(ex))
                        continue;

                    _history.AddAssistantMessage(new List<ContentBlock>
                    {
                        new TextBlock { Text = $"[Error during response: {ex.Message}]" }
                    });
                    AddUserPrompt(
                        "The previous request failed with an error. Please try a different approach.",
                        kind: PromptKind.Sys);
                    continue;
                }
            }

            // Reset error counter on successful stream completion
            if (!streamError)
                consecutiveStreamErrors = rateLimitWaits = 0;

            WarnIfContextNearlyFull(lastInputTokens, lastCacheCreationTokens, lastCacheReadTokens);
            _totalInputTokens += lastInputTokens;
            _totalOutputTokens += lastOutputTokens;
            _totalCacheCreationTokens += lastCacheCreationTokens;
            _totalCacheReadTokens += lastCacheReadTokens;
            _sessionUsage?.Add(lastInputTokens, lastOutputTokens, lastCacheCreationTokens, lastCacheReadTokens);
            turnActivity?.SetTag("turn.total_input_tokens", _totalInputTokens);
            turnActivity?.SetTag("turn.total_output_tokens", _totalOutputTokens);
            turnActivity?.SetTag("turn.total_cache_creation_tokens", _totalCacheCreationTokens);
            turnActivity?.SetTag("turn.total_cache_read_tokens", _totalCacheReadTokens);

            // Flush any remaining text
            if (currentText.Length > 0)
            {
                contentBlocks.Add(new TextBlock { Text = currentText.ToString() });
                AppendResponseSegment(fullResponseText, currentText.ToString());
            }

            // --- DECIDE: Append assistant message to history ---
            _unreadFailures = [];
            _history.AddAssistantMessage(contentBlocks);

            // If no tool calls, we're done. Every tool_use block requires a matching
            // tool_result in the next message per the Anthropic API contract, so we must
            // execute pending tool calls even if stopReason claims "end_turn" (providers
            // can report stop_reason inconsistently when a tool_use block is present).
            var toolUses = contentBlocks.OfType<ToolUseBlock>().ToList();
            if (toolUses.Count == 0)
            {
                _output.LineBreak();
                turnActivity?.SetTag("turn.stop_reason", stopReason);
                turnActivity?.SetTag("turn.tool_executions", _turnToolExecutions);

                if (stopReason == "max_tokens")
                {
                    // The response (or a tool call the model was mid-way through
                    // starting, e.g. a ToolUseStart with no matching ToolUseEnd) got
                    // cut off by the output token limit before any tool_use block
                    // could be completed, so there's nothing here to execute or
                    // report a tool_result for. Nudge the model to pick up where it
                    // left off instead of silently ending the turn.
                    AddMaxTokensNudge();
                    continue;
                }

                break;
            }

            // --- EXECUTE: Run each tool call ---
            var toolResults = await ExecuteToolCallsAsync(toolUses, ct);

            // --- OBSERVE: Feed results back to the LLM ---
            _history.AddToolResults(toolResults);
            _unreadFailures = FailedCalls(toolUses, toolResults);

            if (ShouldBreakForRepeatedToolCalls(toolUses, turnActivity))
                break;

            // Loop continues -- the LLM will see the tool results and decide next steps
        }

        WarnIfOutOfIterations(iterations);

        return fullResponseText.ToString();
    }

    /// <summary>
    /// Non-streaming counterpart to RunTurnAsync: calls ILlmClient.SendAsync instead
    /// of StreamAsync, so each LLM call arrives as one complete LlmResponse instead of
    /// incremental StreamEvents. Shares request building, the tool-execution loop, the
    /// max_tokens-continuation nudge, and retry/backoff with the streaming path -- only
    /// "how do we get a response out of the LLM, and how do we render it" differs.
    /// </summary>
    public async Task<string> RunTurnNonStreamingAsync(string userMessage, CancellationToken ct = default, PromptKind kind = PromptKind.Std)
    {
        try { return await RunTurnNonStreamingCoreAsync(userMessage, ct, kind); }
        finally { FlushContextWarning(); }
    }

    private async Task<string> RunTurnNonStreamingCoreAsync(string userMessage, CancellationToken ct = default, PromptKind kind = PromptKind.Std)
    {
        _turnNumber++;
        _turnToolExecutions = 0;
        ResetStallTracking();
        _unreadFailures = [];
        using var turnActivity = StartSpan("agent.turn");
        turnActivity?.SetTag("turn.number", _turnNumber);
        turnActivity?.SetTag("turn.mode", "non-streaming");
        AddUserPrompt(userMessage, kind);

        var fullResponseText = new StringBuilder();
        int iterations = 0;
        int consecutiveErrors = 0;
        var rateLimitWaits = 0;
        const int maxRetries = 3; // Max consecutive call failures before giving up

        while (iterations++ < _maxIterations)
        {
            ct.ThrowIfCancellationRequested();

            // --- THINK: Call the LLM with full history ---
            var request = BuildRequest();
            using var llmActivity = StartSpan("llm.request");
            llmActivity?.SetTag("llm.messages.count", request.Messages.Count);
            llmActivity?.SetTag("llm.tools.count", request.Tools?.Count ?? 0);
            if (AgentFlags.RequestTrace) _output.Trace($"\n{_turnNumber}>>>request: {TraceJson(request)}");
            if (AgentFlags.ToolsTrace)   _output.Trace($"\n >>request.Tools: {System.Text.Json.JsonSerializer.Serialize(request.Tools)}");
            if (AgentFlags.HistoryTrace) _output.Trace($"\n >>request.Messages: {System.Text.Json.JsonSerializer.Serialize(TraceMessages(request.Messages))}");

            // See the matching comment in RunTurnStreamingAsync: only the first
            // attempt gets the client's full configured timeout; retries after a
            // failure (including that same timeout firing on a stalled connection)
            // are capped much shorter so a persistently dead connection fails fast
            // instead of multiplying the full timeout by maxRetries.
            using var attemptCts = consecutiveErrors > 0
                ? CancellationTokenSource.CreateLinkedTokenSource(ct)
                : null;
            attemptCts?.CancelAfter(RetryAttemptTimeout);
            var attemptCt = attemptCts?.Token ?? ct;

            LlmResponse response;
            try
            {
                response = await _llm.SendAsync(request, attemptCt);
            }
            // Both AnthropicClient.SendAsync/StreamAsync enforce their own per-request
            // timeout via a CancellationTokenSource linked to (but distinct from) this
            // ct -- a stalled/hung connection throws the exact same
            // OperationCanceledException type as a real user Ctrl+C. Only rethrow (and
            // so abort the whole turn) when ct itself -- the turn's own token -- was
            // what got cancelled; a request-level timeout with ct still live is a
            // transient failure and must fall through to the retry-with-backoff catch
            // below, same as any other failed request.
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (HttpRequestException ex) when (ex.StatusCode is
                System.Net.HttpStatusCode.Unauthorized or
                System.Net.HttpStatusCode.Forbidden or
                System.Net.HttpStatusCode.BadRequest)
            {
                // Non-retryable auth/client errors — don't loop, just report
                llmActivity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                ReportRejectedRequest(ex);
                break;
            }
            catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.TooManyRequests)
            {
                llmActivity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                if (await WaitOutRateLimitAsync(ex, ++rateLimitWaits, ct))
                    continue;
                break;
            }
            catch (Exception ex)
            {
                // Transient API error — retry with exponential backoff. Unlike the
                // streaming path, a failed SendAsync never has partial content to
                // preserve, so every retryable failure gets the same error+nudge
                // treatment as streaming's "no content at all" case.
                consecutiveErrors++;
                llmActivity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                _sessionUsage?.Stats.RecordRetry();
                _output.TransientError(ex);

                // A dropped connection: is the network down? If so, wait for it (see the streaming path).
                if (IsTransportFailure(ex))
                {
                    var outage = await RideOutNetworkOutageAsync(ct);
                    if (outage == Outage.Recovered)
                    {
                        consecutiveErrors--; // waiting out an outage is not a failed retry
                        continue;
                    }
                    if (outage == Outage.GaveUp)
                    {
                        _output.Warning("The network did not come back. Stopping this turn; try again when it is up.");
                        break;
                    }
                }

                if (consecutiveErrors >= maxRetries)
                {
                    _output.Warning($"Failed after {maxRetries} consecutive errors. Stopping.");
                    break;
                }

                var delay = ComputeBackoffDelay(consecutiveErrors);
                _output.Info($"Retrying in {delay.TotalSeconds:F1}s...");
                await Task.Delay(delay, ct);

                // The request never got a response: send the same one again, without telling the
                // model that its approach failed (see IsTransportFailure).
                if (IsTransportFailure(ex))
                    continue;

                _history.AddAssistantMessage(new List<ContentBlock>
                {
                    new TextBlock { Text = $"[Error during response: {ex.Message}]" }
                });
                AddUserPrompt(
                    "The previous request failed with an error. Please try a different approach.",
                        kind: PromptKind.Sys);
                continue;
            }

            consecutiveErrors = rateLimitWaits = 0;

            llmActivity?.SetTag("llm.stop_reason", response.StopReason);
            llmActivity?.SetTag("llm.usage.input_tokens", response.InputTokens);
            llmActivity?.SetTag("llm.usage.output_tokens", response.OutputTokens);
            llmActivity?.SetTag("llm.usage.cache_creation_tokens", response.CacheCreationInputTokens);
            llmActivity?.SetTag("llm.usage.cache_read_tokens", response.CacheReadInputTokens);

            WarnIfContextNearlyFull(response.InputTokens, response.CacheCreationInputTokens, response.CacheReadInputTokens);
            _totalInputTokens += response.InputTokens;
            _totalOutputTokens += response.OutputTokens;
            _totalCacheCreationTokens += response.CacheCreationInputTokens;
            _totalCacheReadTokens += response.CacheReadInputTokens;
            _sessionUsage?.Add(response.InputTokens, response.OutputTokens, response.CacheCreationInputTokens, response.CacheReadInputTokens);
            turnActivity?.SetTag("turn.total_input_tokens", _totalInputTokens);
            turnActivity?.SetTag("turn.total_output_tokens", _totalOutputTokens);
            turnActivity?.SetTag("turn.total_cache_creation_tokens", _totalCacheCreationTokens);
            turnActivity?.SetTag("turn.total_cache_read_tokens", _totalCacheReadTokens);

            // SendAsync returns the whole message already assembled (unlike streaming,
            // there's no live rendering as it arrives), so render it here in one shot.
            var text = response.Message.GetText();
            if (text.Length > 0)
            {
                _output.Text(text);
                AppendResponseSegment(fullResponseText, text);
            }

            // --- DECIDE: Append assistant message to history ---
            _unreadFailures = [];
            _history.AddAssistantMessage(response.Message);

            var toolUses = response.Message.GetToolUses().ToList();
            if (toolUses.Count == 0)
            {
                _output.LineBreak();
                turnActivity?.SetTag("turn.stop_reason", response.StopReason);
                turnActivity?.SetTag("turn.tool_executions", _turnToolExecutions);

                if (response.StopReason == "max_tokens")
                {
                    AddMaxTokensNudge();
                    continue;
                }

                break;
            }

            // --- EXECUTE: Run each tool call ---
            var toolResults = await ExecuteToolCallsAsync(toolUses, ct);

            // --- OBSERVE: Feed results back to the LLM ---
            _history.AddToolResults(toolResults);
            _unreadFailures = FailedCalls(toolUses, toolResults);

            if (ShouldBreakForRepeatedToolCalls(toolUses, turnActivity))
                break;

            // Loop continues -- the LLM will see the tool results and decide next steps
        }

        WarnIfOutOfIterations(iterations);

        return fullResponseText.ToString();
    }

    /// <summary>
    /// A user prompt that nothing answered (the /call command line, whose answers are the called personas' own turns) can be followed by another
    /// user prompt once the local records between them are left out. Providers differ on two user turns in a row, so they are sent as one:
    /// both are plain text, so the texts are joined in a single message. A copy; the history is not changed.
    /// </summary>
    internal static List<ChatMessage> MergeConsecutiveUserText(List<ChatMessage> messages)
    {
        static bool PlainUserText(ChatMessage m) => m.Role == MessageRole.User && m.Content.Count > 0 && m.Content.All(b => b is TextBlock);
        var merged = new List<ChatMessage>(messages.Count);
        foreach (var message in messages)
        {
            if (merged.Count > 0 && PlainUserText(message) && PlainUserText(merged[^1]))
                merged[^1] = merged[^1] with { Content = [.. merged[^1].Content, .. message.Content] };
            else
                merged.Add(message);
        }
        return merged;
    }

    /// <summary>
    /// Builds the request sent to the LLM: system prompt, full history, and tool
    /// definitions. Shared by both the streaming and non-streaming turn loops.
    /// </summary>
    private LlmRequest BuildRequest() => new()
    {
        SystemPrompt = _systemPrompt,
        // A /trim, handoff or /status record is local bookkeeping for saves and transcripts, not part of the conversation.
        Messages = WithIdentityReminder(WithCompactionNote(MergeConsecutiveUserText(_history.Messages.Where(m => m.IsSent).ToList()))),
        Tools = _toolScope is null ? _tools.GetDefinitions() : _tools.GetDefinitions(_toolScope.Permits),
        MaxTokens = _maxTokens
    };

    /// <summary>
    /// After a /trim the conversation starts mid-way. Tell the model so inside the first message of this request (a copy;
    /// the history is untouched), instead of letting it guess from what it can see that work may have been lost. Inside an
    /// existing message because a separate one would put two messages of the same role in a row.
    /// </summary>
    /// <summary>Tell the model, inside a copy of the latest typed prompt, which persona it is (see <see cref="_identityReminder"/>).</summary>
    private List<ChatMessage> WithIdentityReminder(List<ChatMessage> messages)
    {
        if (_identityReminder is null) return messages;
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            if (messages[i].Role != MessageRole.User) continue;
            var blocks = messages[i].Content.ToList();
            var textAt = blocks.FindIndex(b => b is TextBlock);
            if (textAt < 0) continue; // a tool result: keep looking back for the typed prompt
            blocks[textAt] = new TextBlock { Text = _identityReminder + "\n\n" + ((TextBlock)blocks[textAt]).Text };
            messages[i] = messages[i] with { Content = blocks };
            break;
        }
        return messages;
    }

    private List<ChatMessage> WithCompactionNote(List<ChatMessage> messages)
    {
        if (_history.PromptOffset == 0 || messages.Count == 0 || messages[0].Role != MessageRole.User) return messages;
        var first = messages[0];
        var blocks = first.Content.ToList();
        var textAt = blocks.FindIndex(b => b is TextBlock);
        if (textAt < 0) return messages;

        var note = $"[Note from the application: this conversation was shortened with /trim. Its oldest {_history.PromptOffset} prompts and their replies were removed to save space, " +
                   "so what follows starts part-way through. Nothing else was lost; if you need detail from the removed part, re-read the relevant files or ask the user.]";
        blocks[textAt] = new TextBlock { Text = note + "\n\n" + ((TextBlock)blocks[textAt]).Text };
        messages[0] = first with { Content = blocks };
        return messages;
    }

    /// <summary>
    /// The request as JSON for the /request, /tools and /history traces. Serializing the content blocks through their base
    /// type drops every field but "type", so each block goes in as an object to be written by its real type.
    /// </summary>
    internal static string TraceJson(LlmRequest request) => System.Text.Json.JsonSerializer.Serialize(new
    {
        request.SystemPrompt,
        Messages = TraceMessages(request.Messages),
        request.Tools,
        request.MaxTokens,
        request.Temperature,
    });

    private static List<object> TraceMessages(IReadOnlyList<ChatMessage> messages) =>
        messages.Select(m => (object)new { m.Role, Content = m.Content.Cast<object>().ToList() }).ToList();

    /// <summary>
    /// Exponential backoff schedule for retrying a failed LLM call: 500ms, 1s, 2s, ...
    /// </summary>
    /// <summary>
    /// True if the request never produced a response: the connection was refused, reset or dropped
    /// ("An existing connection was forcibly closed by the remote host"), or it timed out. Resending
    /// the same request is the right retry. Telling the model "the previous request failed, try a
    /// different approach" is not: it never saw the request, and it will do something else, such as
    /// the long unrelated memory entry a dropped /save checkpoint once produced. An error the API
    /// answered with (a status code: 429, 5xx, ...) is not a transport failure, and neither is a
    /// user's Ctrl+C, which the callers rethrow before this is asked.
    /// </summary>
    private static bool IsTransportFailure(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: null } => true,
        IOException => true,
        System.Net.Sockets.SocketException => true,
        TimeoutException => true,
        OperationCanceledException => true,
        _ => false
    };

    private static TimeSpan ComputeBackoffDelay(int attempt) =>
        TimeSpan.FromMilliseconds(500 * Math.Pow(2, attempt - 1));

    private void ResetStallTracking()
    {
        _lastToolBatchSignature = null;
        _repeatedToolBatchCount = 0;
        _stallNudged = false;
        _fileWriteCounts.Clear();
        _fileWriteNudged = false;
    }

    /// <summary>
    /// Order-sensitive fingerprint of a tool-call batch: each block's name plus its
    /// raw input JSON. Two consecutive iterations with the same fingerprint mean the
    /// model asked for exactly the same thing again and got the same result.
    /// The separators are ASCII unit/record-separator control chars, which cannot
    /// occur in a tool name and are escaped inside JSON string values.
    /// </summary>
    private static string ToolBatchSignature(IEnumerable<ToolUseBlock> toolUses)
        => string.Join("\u001E", toolUses.Select(t => t.Name + "\u001F" + t.Input.GetRawText()));

    /// <summary>
    /// Detects the model re-issuing an identical tool-call batch over and over -- a
    /// file it can't see, re-written; the same failing command, re-run -- and stops
    /// the runaway long before it burns the whole <see cref="_maxIterations"/>
    /// budget. The first stall queues one corrective hint and lets the model try
    /// again (returns false); a second stall ends the turn (returns true). A batch
    /// that merely repeats a legitimate poll a few times is tolerated -- the
    /// threshold plus the one-nudge grace period keep a real poll loop working
    /// while still catching a genuine dead spin within a handful of iterations.
    /// Called after the batch has executed and its results are in history, so the
    /// caller only needs to honor the return value.
    /// </summary>
    private bool ShouldBreakForRepeatedToolCalls(IReadOnlyList<ToolUseBlock> toolUses, Activity? turnActivity)
    {
        // Checked first and independently of the batch signature: the file-rewrite
        // spin is usually interleaved with varying list_files/grep/read_file calls,
        // so no two consecutive batches are identical and the signature guard below
        // never trips.
        if (ShouldBreakForRepeatedFileWrites(toolUses, turnActivity))
            return true;

        var signature = ToolBatchSignature(toolUses);
        if (signature != _lastToolBatchSignature)
        {
            _lastToolBatchSignature = signature;
            _repeatedToolBatchCount = 0;
            return false;
        }

        if (++_repeatedToolBatchCount < MaxRepeatedToolBatches)
            return false;

        var timesInARow = _repeatedToolBatchCount + 1;

        if (!_stallNudged)
        {
            _stallNudged = true;
            _repeatedToolBatchCount = 0;
            _output.Warning($"The model has issued the same tool call {timesInARow} times in a row -- nudging it to change approach.");
            AddUserPrompt(
                "You have issued the same tool call several times in a row and gotten the same result " +
                "each time. Stop repeating it. Re-check the actual paths and the working directory: " +
                "write_file, read_file and edit_file resolve a relative path against the process working " +
                "directory, and a `cd` inside a run_shell command does not change that. Take a genuinely " +
                "different approach, or explain what is blocking you.",
                kind: PromptKind.Sys);
            return false;
        }

        turnActivity?.SetTag("turn.stop_reason", "repeated_tool_calls");
        _output.Warning("Stopping the turn: the model kept repeating the same tool call and the earlier nudge didn't help.");
        return true;
    }

    /// <summary>
    /// Detects the model calling write_file for the same path over and over within
    /// one turn -- the "write_file X -> a later search or cd'd script can't see X ->
    /// it must not have persisted -> write_file X again" spin. Unlike
    /// <see cref="ShouldBreakForRepeatedToolCalls"/> this does not require the batches
    /// to be identical: the rewrites are typically separated by varying list_files /
    /// grep / read_file probes. Counts per resolved absolute path; the first path to
    /// hit <see cref="MaxRepeatedFileWrites"/> gets one corrective nudge carrying the
    /// file's real on-disk state and the working directory, and a second offence
    /// (this turn, any path) ends the turn. Called after the batch has executed, so
    /// the caller only needs to honor the return value.
    /// </summary>
    private bool ShouldBreakForRepeatedFileWrites(IReadOnlyList<ToolUseBlock> toolUses, Activity? turnActivity)
    {
        string? tripped = null;
        foreach (var t in toolUses)
        {
            if (t.Name != "write_file")
                continue;
            if (t.Input.ValueKind != JsonValueKind.Object ||
                !t.Input.TryGetProperty("path", out var pathProp) ||
                pathProp.ValueKind != JsonValueKind.String)
                continue;

            string abs;
            try { abs = ToolWorkingDirectory.ResolveForWrite(pathProp.GetString()!); }
            catch { continue; }

            var n = (_fileWriteCounts.TryGetValue(abs, out var c) ? c : 0) + 1;
            _fileWriteCounts[abs] = n;
            if (n >= MaxRepeatedFileWrites)
                tripped = abs;
        }

        if (tripped is null)
            return false;

        var count = _fileWriteCounts[tripped];

        if (!_fileWriteNudged)
        {
            _fileWriteNudged = true;
            _fileWriteCounts[tripped] = 0;

            string diskState;
            try
            {
                diskState = File.Exists(tripped)
                    ? $"It is on disk right now ({new FileInfo(tripped).Length} bytes), so the write is working."
                    : "It is not on disk -- if the write itself were failing the tool result would have said so, not \"Successfully wrote\"; re-read that result.";
            }
            catch
            {
                diskState = "Its on-disk state could not be checked.";
            }

            _output.Warning($"The model has written the same file {count} times this turn -- nudging it to stop and verify.");
            AddUserPrompt(
                $"You have called write_file for \"{tripped}\" {count} times this turn. {diskState} " +
                $"The file tools resolve a relative path against the working directory {ToolWorkingDirectory.Current}; " +
                "a `cd` inside a run_shell command does not move them, so a cd'd script can look somewhere other than " +
                "where the file actually is. Stop rewriting this file. Confirm it with read_file or list_files on the " +
                "absolute path above; if a script cannot see it, fix the path the script uses.",
                kind: PromptKind.Sys);
            return false;
        }

        turnActivity?.SetTag("turn.stop_reason", "repeated_file_write");
        _output.Warning("Stopping the turn: the model kept rewriting the same file after being told it had already persisted.");
        return true;
    }

    private const string DeniedMessage = "User denied this tool execution.";

    // Failed tool calls whose results the model has not answered yet: if the next request is rejected, only the
    // user knows to ask for them again.
    private List<string> _unreadFailures = [];

    private static List<string> FailedCalls(IReadOnlyList<ToolUseBlock> calls, IEnumerable<ToolResultBlock> results)
    {
        var failed = results.Where(r => r.IsError && r.Content != DeniedMessage).Select(r => r.ToolUseId).ToHashSet();
        return calls.Where(c => failed.Contains(c.Id)).Select(c =>
        {
            var summary = SummarizeInput(c.Name, c.Input).ReplaceLineEndings(" ");
            return $"{c.Name} failed and has not been run again: {(summary.Length > 120 ? summary[..120] + "..." : summary)}";
        }).ToList();
    }

    /// <summary>The most times in a row one request waits for a rate limit before the turn stops.</summary>
    internal const int MaxRateLimitWaits = 8;

    /// <summary>How a rate-limit wait is slept; tests replace it.</summary>
    internal Func<TimeSpan, CancellationToken, Task> RateLimitDelay { get; set; } = Task.Delay;

    /// <summary>
    /// A rate limit (429) is not the model's mistake and passes with time: wait as long as the provider asks (or longer each time, up
    /// to a minute) and send the same request again, without telling the model anything. A few seconds are added at random so that
    /// conversations of a /call do not all come back together. Returns false once <see cref="MaxRateLimitWaits"/> waits have not
    /// been enough, having said so and recorded the provider's full error.
    /// </summary>
    private async Task<bool> WaitOutRateLimitAsync(HttpRequestException ex, int attempt, CancellationToken ct)
    {
        _sessionUsage?.Stats.RecordRetry();
        if (attempt > MaxRateLimitWaits)
        {
            var headline = $"Turn stopped: still over the provider's rate limit after {MaxRateLimitWaits} waits.";
            var advice = string.Join("\n", _unreadFailures.Append("Your work so far is kept. Wait a few minutes, then type: resume"));
            _output.Error(headline);
            _output.Info(advice);
            _history.AddAssistantError($"Error: {ex.Message}\n{headline}\n{advice}");
            return false;
        }
        var asked = ApiErrors.RetryAfter(ex) ?? TimeSpan.FromSeconds(Math.Min(60, 5 * Math.Pow(2, attempt - 1)));
        var wait = asked + TimeSpan.FromSeconds(Random.Shared.NextDouble() * 5);
        _output.Warning($"Rate limit reached (HTTP 429). Waiting {wait.TotalSeconds:0}s, then sending the request again ({attempt} of {MaxRateLimitWaits}; Ctrl+C to cancel).");
        await RateLimitDelay(wait, ct);
        return true;
    }

    /// <summary>
    /// Reports a request the provider rejected outright (400, 401, 403), which ends the turn. When the user can fix
    /// the cause, it says what failed and how to carry on; the history keeps the provider's full error.
    /// </summary>
    private void ReportRejectedRequest(HttpRequestException ex)
    {
        RecordTooLongPrompt(ex.Message);

        string headline, next;
        if (IsInsufficientCreditError(ex.Message))
        {
            headline = "Turn stopped: your account is out of API credit.";
            var billing = _llm.ProviderName == "Anthropic"
                ? "console.anthropic.com -> Plans & Billing"
                : "your provider's billing page";
            next = $"Your work so far is kept. Add credit ({billing}), then type: resume";
        }
        else if (ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            headline = $"Turn stopped: the provider refused your API key or its access (HTTP {(int)ex.StatusCode}).";
            // The key is read at startup, so a changed one needs a restart.
            next = "Your work so far is kept. If you change the key: /save, restart, /load, then type: resume\n" +
                   "If you fix access on the provider's side, just type: resume";
        }
        else
        {
            // Resuming would send the same rejected request again, so don't suggest it.
            var hint = AuthOrConfigHint(ex.Message);
            _output.Error(ex.Message);
            _output.Info(hint);
            if (ex.Message.Contains("prompt is too long", StringComparison.OrdinalIgnoreCase))
            {
                var breakdown = DescribeRequestBreakdown();
                _output.Info(breakdown);
                hint += "\n" + breakdown;
            }
            _history.AddAssistantError($"Error: {ex.Message}\n{hint}");
            return;
        }

        var advice = string.Join("\n", _unreadFailures.Append(next));
        _output.Error(headline);
        _output.Info(advice);
        _history.AddAssistantError($"Error: {ex.Message}\n{headline}\n{advice}");
    }

    /// <summary>
    /// Anthropic and OpenAI both report a too-long conversation as a plain 400 --
    /// the same status this catch already treats as "non-retryable client error" --
    /// so without this check a context-length overflow prints the generic
    /// "check your API key" hint, actively pointing the user at the wrong fix.
    /// There's no dedicated status code for it, only wording in the error body, so
    /// this matches on the phrasing providers actually use rather than a status.
    /// </summary>
    private static bool IsContextLengthError(string exceptionMessage) =>
        exceptionMessage.Contains("too long", StringComparison.OrdinalIgnoreCase) ||
        exceptionMessage.Contains("context_length_exceeded", StringComparison.OrdinalIgnoreCase) ||
        exceptionMessage.Contains("context length", StringComparison.OrdinalIgnoreCase) ||
        exceptionMessage.Contains("maximum context", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Anthropic reports an empty/insufficient account balance as a plain 400 too --
    /// same non-dedicated-status-code situation as context length, and the API key
    /// itself may be perfectly valid -- without this check it gets the same
    /// misleading "check your API key" hint as a real auth failure, when the actual
    /// fix is adding credits/checking the plan, not touching the key or config at
    /// all. Also matches OpenAI's equivalent wording for the same underlying case.
    /// </summary>
    /// <summary>
    /// Where the tokens of the request that was just rejected are going, estimated at 4 characters per
    /// token: the system prompt, the tool definitions and the messages. Set beside the provider's own count it
    /// shows whether the messages account for it (they should, once /trim has run) or something else does.
    /// </summary>
    private string DescribeRequestBreakdown()
    {
        var request = BuildRequest();
        var system = (long)((request.SystemPrompt?.Length ?? 0) / HistoryCompactor.CharsPerProseToken);
        var tools = (long)(System.Text.Json.JsonSerializer.Serialize(request.Tools).Length / HistoryCompactor.CharsPerStructuredToken);
        var messages = HistoryCompactor.EstimateTokens(request.Messages);
        return $"Request sent: ~{system:N0} tokens of superprompt, ~{tools:N0} of tool definitions, ~{messages:N0} of messages ({request.Messages.Count} messages), estimated from the text by content type.";
    }

    /// <summary>A "prompt is too long: N tokens" error carries the provider's real count for this history.</summary>
    private void RecordTooLongPrompt(string exceptionMessage)
    {
        var match = System.Text.RegularExpressions.Regex.Match(exceptionMessage, "prompt is too long: ([0-9]+) tokens");
        if (match.Success && long.TryParse(match.Groups[1].Value, out var tokens))
            _history.RecordPromptUsage(tokens, RequestOverheadTokens());
    }

    private static bool IsInsufficientCreditError(string exceptionMessage) =>
        exceptionMessage.Contains("credit balance", StringComparison.OrdinalIgnoreCase) ||
        exceptionMessage.Contains("insufficient_quota", StringComparison.OrdinalIgnoreCase) ||
        exceptionMessage.Contains("exceeded your current quota", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Follow-up hint for a non-retryable 4xx from the LLM: a context-length overflow
    /// gets specific recovery guidance instead of the
    /// generic "check your API key" hint, which is actively wrong for it. (There's no compaction for the context-length
    /// case -- ConversationHistory is a flat append-only list, so /clear or a fresh
    /// session are the only ways out.)
    /// </summary>
    private static string AuthOrConfigHint(string exceptionMessage)
    {
        if (IsContextLengthError(exceptionMessage))
        {
            return "This conversation has grown too large for the model's context window -- " +
                "not an API key or config problem. Use /clear to start fresh (this discards history), or continue " +
                "the remaining work in a new session.";
        }
        return "Check your API key and provider configuration.";
    }

    /// <summary>
    /// The response (or a tool call the model was mid-way through starting) got cut
    /// off by the output token limit before any tool_use block could be completed, so
    /// there's nothing to execute or report a tool_result for. Nudge the model to pick
    /// up where it left off instead of silently ending the turn.
    /// </summary>
    private void AddMaxTokensNudge()
    {
        _output.Warning("Response was cut off by the output token limit. Asking the model to continue...");
        AddUserPrompt("Your previous response was cut off because it reached the output token limit. Please continue where you left off.", kind: PromptKind.Sys);
    }

    /// <summary>
    /// Each flushed text segment (split from the next by an intervening tool call,
    /// or from a prior LLM iteration) is a fresh piece of model output that assumes
    /// nothing about what preceded it -- it won't start with a leading space or
    /// newline even when continuing a sentence-in-progress across a tool call. Plain
    /// concatenation therefore glues unrelated segments together (e.g. "this one.Alright"),
    /// so insert a newline at the boundary unless one side already provides whitespace.
    /// </summary>
    private static void AppendResponseSegment(StringBuilder fullResponseText, string segment)
    {
        if (segment.Length == 0) return;
        if (fullResponseText.Length > 0 &&
            !char.IsWhiteSpace(fullResponseText[fullResponseText.Length - 1]) &&
            !char.IsWhiteSpace(segment[0]))
        {
            fullResponseText.Append('\n');
        }
        fullResponseText.Append(segment);
    }

    /// <summary>
    /// Runs every pending tool call (with approval-gate checks) and collects the
    /// results to feed back to the LLM. Shared by both the streaming and
    /// non-streaming turn loops -- tool execution doesn't depend on how the
    /// triggering LLM response was received.
    /// </summary>
    private async Task<List<ToolResultBlock>> ExecuteToolCallsAsync(
        IReadOnlyList<ToolUseBlock> toolUses, CancellationToken ct)
    {
        _output.LineBreak(); // Separator before tool execution output
        var toolResults = new List<ToolResultBlock>();

        foreach (var toolUse in toolUses)
        {
            // Counted here -- the single place shared by both the streaming and
            // non-streaming turn loops -- rather than at each call site, which
            // previously counted inconsistently: streaming incremented as soon as
            // the model started emitting a tool call (ToolUseStart), before it was
            // even validated, while non-streaming added the whole batch up front.
            // Counting every toolUse processed here (including a parse error or a
            // denied approval below) matches that prior "tool_use blocks issued"
            // semantic, now counted exactly once and in one place for both paths.
            _turnToolExecutions++;
            _totalToolExecutions++;

            // One place that reports a call's end: the host's callback, and the session's per-tool statistics.
            void EndTool(ToolResult result, TimeSpan elapsed = default, bool denied = false)
            {
                _sessionUsage?.Stats.RecordTool(toolUse.Name, elapsed, result.IsError, denied);
                OnToolEnd?.Invoke(toolUse.Name, result);
            }

            using var toolActivity = StartSpan($"tool.{toolUse.Name}");
            toolActivity?.SetTag("tool.id", toolUse.Id);
            toolActivity?.SetTag("tool.name", toolUse.Name);
            toolActivity?.SetTag("tool.execution.turn_count", _turnToolExecutions);
            toolActivity?.SetTag("tool.execution.total_count", _totalToolExecutions);

            // If the LLM sent malformed JSON, return the parse error
            // so the model can self-correct on the next iteration
            if (toolUse.ParseError is not null)
            {
                var parseErrorResult = ToolResult.Error(toolUse.ParseError);
                toolActivity?.SetStatus(ActivityStatusCode.Error, toolUse.ParseError);
                toolResults.Add(new ToolResultBlock
                {
                    ToolUseId = toolUse.Id,
                    Content = parseErrorResult.Output,
                    IsError = true
                });
                EndTool(parseErrorResult);
                continue;
            }

            var tool = _tools.Get(toolUse.Name);

            // The model may call a tool it was not offered (it remembers one from earlier in the conversation, or from
            // another persona): the persona's tool limits are enforced here, not only in the list it was sent.
            if (tool is not null && _toolScope?.Denial(tool) is { } notAllowed)
            {
                var notAllowedResult = ToolResult.Error(notAllowed);
                toolActivity?.SetStatus(ActivityStatusCode.Error, notAllowed);
                toolResults.Add(new ToolResultBlock
                {
                    ToolUseId = toolUse.Id,
                    Content = notAllowedResult.Output,
                    IsError = true
                });
                EndTool(notAllowedResult);
                continue;
            }

            var inputSummary = SummarizeInput(toolUse.Name, toolUse.Input);
            toolActivity?.SetTag("tool.input", toolUse.Input.GetRawText());

            OnToolStart?.Invoke(toolUse.Name, inputSummary);

            // Safety gate: check approval
            if (tool is not null)
            {
                var approved = await _approval.CheckApprovalAsync(tool, inputSummary, toolUse.Input, ct, Identity);
                if (!approved)
                {
                    var deniedResult = ToolResult.Error(DeniedMessage);
                    toolActivity?.SetStatus(ActivityStatusCode.Error, DeniedMessage);
                    toolResults.Add(new ToolResultBlock
                    {
                        ToolUseId = toolUse.Id,
                        Content = deniedResult.Output,
                        IsError = true
                    });
                    EndTool(deniedResult, denied: true);
                    continue;
                }
            }

            // Execute the tool
            var runClock = System.Diagnostics.Stopwatch.StartNew();
            var result = await _tools.ExecuteAsync(toolUse.Name, toolUse.Input, ct);
            runClock.Stop();

            toolActivity?.SetTag("tool.is_error", result.IsError);
            toolActivity?.SetTag("tool.output.length", result.Output.Length);
            if (result.IsError)
                toolActivity?.SetStatus(ActivityStatusCode.Error, result.Output);

            toolResults.Add(new ToolResultBlock
            {
                ToolUseId = toolUse.Id,
                Content = result.Output,
                IsError = result.IsError
            });

            EndTool(result, runClock.Elapsed);
        }

        return toolResults;
    }

    /// <summary>The whole persona, readable, so the user approves what will actually be written (not escaped JSON).</summary>
    private static string SummarizeCreateDigital(JsonElement input)
    {
        string Field(string name) => input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        var aliases = input.TryGetProperty("aliases", out var a) && a.ValueKind == JsonValueKind.Array
            ? string.Join(", ", a.EnumerateArray().Select(x => x.ToString())) : "";
        var scope = Field("scope");
        IEnumerable<string> Names(string name) => input.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array
            ? arr.EnumerateArray().Select(x => x.ToString()) : [];
        var hasAllow = input.TryGetProperty("tools", out var t) && t.ValueKind == JsonValueKind.Array;
        var toolLimit = (hasAllow ? $"only {string.Join(", ", Names("tools"))}" : "all tools")
            + (Names("deny").Any() ? $"; not {string.Join(", ", Names("deny"))}" : "");
        return $"Create Pando Intellectual '{Field("nickname")}' in the {(scope.Length == 0 ? "user" : scope)} folder\n" +
               $"  Name:    {Field("name")}\n  Role:    {Field("role")}\n  Aliases: {(aliases.Length == 0 ? "(none)" : aliases)}\n" +
               $"  Handoff target: {(!input.TryGetProperty("handoff", out var h) || h.ValueKind != JsonValueKind.False ? "yes" : "no")}\n  Tools: {toolLimit}\n  Prompt:\n" +
               string.Join("\n", Field("prompt").Replace("\r\n", "\n").Split('\n').Select(l => "    | " + l));
    }

    /// <summary>
    /// Create a human-readable summary of tool input for approval prompts.
    /// </summary>
    private static string SummarizeInput(string toolName, JsonElement input)
    {
        try
        {
            return toolName switch
            {
                "read_file" => $"Read file: {input.GetProperty("path").GetString()}",
                "write_file" => $"Write to: {input.GetProperty("path").GetString()}",
                "edit_file" => $"Edit file: {input.GetProperty("path").GetString()}",
                "list_files" => $"List files in: {(input.TryGetProperty("path", out var p) ? p.GetString() : ".")}",
                "grep" => $"Search for: {input.GetProperty("pattern").GetString()}",
                "run_shell" => $"{(AgentSharpLib.Tools.Implementations.RunShellTool.WantsPowerShell(input.TryGetProperty("shell", out var shellName) && shellName.ValueKind == JsonValueKind.String ? shellName.GetString() : null) ? AgentSharpLib.Tools.Implementations.RunShellTool.PowerShellSummaryPrefix : "Run:")} {input.GetProperty("command").GetString()}",
                "think" => input.GetProperty("thought").GetString() ?? "Thinking...",
                "create_digital" => SummarizeCreateDigital(input),
                "github_post_issue" => AgentSharpLib.Tools.Implementations.GitHubPostIssueTool.Summarize(input),
                "ask_answer_engine" => $"Ask the answer engine: {input.GetProperty("query").GetString()}",
                _ => input.GetRawText()
            };
        }
        catch
        {
            return input.GetRawText();
        }
    }
}
