using System.Net;
using System.Text;
using System.Text.Json;
using AgentSharpLib.Agent;
using AgentSharpLib.Llm;
using AgentSharpLib.Output;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>
/// Puts one prompt to the session's own AI provider as a stranger would: no persona, no conversation, no project
/// context. Any prompt will do; one use is Andy's test of whether a company surfaces when a buyer asks an answer
/// engine. Access is opened to personas case by case (see <see cref="OnlyPersonas"/>). It uses the
/// provider's live web search where the client has one; otherwise the answer is the model's knowledge only, and the
/// result says which it was.
/// </summary>
public class AnswerEngineTool : ToolBase
{
    private const string NeutralSystemPrompt = "Respond to the user's prompt as well as you can.";
    private const int MaxAnswerTokens = 8192;

    private readonly ILlmClient _llm;
    private readonly SessionUsage? _usage;

    private readonly IAgentOutput? _output;

    /// <summary>How long a silence lasts before a "still waiting" line is shown.</summary>
    private static readonly TimeSpan QuietInterval = TimeSpan.FromSeconds(20);

    /// <param name="output">Where progress is shown while the engine works; it is not part of the result.</param>
    public AnswerEngineTool(ILlmClient llm, SessionUsage? usage = null, IAgentOutput? output = null)
    {
        _llm = llm;
        _usage = usage;
        _output = output;
    }

    public override string Name => "ask_answer_engine";

    public override string Description =>
        "Send the configured AI provider any prompt in a fresh context that knows nothing about this conversation, " +
        "so include whatever it needs to know. Returns the answer with the provider, model, date, mode " +
        "(live web search, or model knowledge only) and sources.";

    /// <summary>Destructive so that the user is asked; ApprovalGate also asks before every use, never "always".</summary>
    public override ToolRiskLevel RiskLevel => ToolRiskLevel.Destructive;

    public override IReadOnlyList<string>? OnlyPersonas { get; } = ["andy", "claudai", "connie", "fed", "fr-chow"];

    protected override JsonElement BuildInputSchema() => SchemaFrom(new
    {
        type = "object",
        properties = new
        {
            query = new { type = "string", description = "The question or prompt to answer." }
        },
        required = new[] { "query" }
    });

    public override async Task<ToolResult> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var query = GetRequiredString(input, "query");
        if (string.IsNullOrWhiteSpace(query))
            return ToolResult.Error("'query' must not be empty.");

        if (_output is null)
            return await AskAsync(query, null, ct);

        using var progress = new Progress(_output, QuietInterval);
        progress.Say($"Asking the {_llm.ProviderName} API ({_llm.ModelId})...");
        var result = await AskAsync(query, progress, ct);
        progress.Finish();
        return result;
    }

    private async Task<ToolResult> AskAsync(string query, Progress? progress, CancellationToken ct)
    {
        WebSearchAnswer? searched = null;
        var noSearchReason = _llm.WebSearchUnavailableReason;
        try
        {
            searched = await _llm.AskWithWebSearchAsync(NeutralSystemPrompt, query, MaxAnswerTokens, ct,
                progress is null ? null : progress.Report);
        }
        // Only a refusal of the request itself (search not enabled, or not supported by the model) falls back;
        // rate limits, server errors and lost connections are reported as failures.
        // Not the user's Ctrl+C: the stream went quiet for longer than the timeout (--timeout / AGENT_TIMEOUT_MINUTES).
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return ToolResult.Error("The answer engine stopped responding: no answer data arrived before the timeout, " +
                "so the request was abandoned. Try again, or ask a narrower question.");
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.BadRequest
            or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            noSearchReason = $"the web search request was refused: {ex.Message}";
        }

        if (searched is not null)
        {
            _usage?.Add(searched.InputTokens, searched.OutputTokens,
                searched.CacheCreationInputTokens, searched.CacheReadInputTokens);
            var mode = searched.Retrieved.Count > 0 || searched.Cited.Count > 0
                ? searched.Method is null ? "live web search" : $"live web search ({searched.Method})"
                : searched.SearchErrors.Count > 0
                    ? $"model knowledge only (web search failed: {string.Join(", ", searched.SearchErrors.Distinct())})"
                    : "model knowledge only (web search was available but returned nothing or was not used)";
            return Report(query, mode, searched.Text, searched.StopReason, searched);
        }

        progress?.Say($"Answering from model knowledge only: {noSearchReason}");
        var response = await _llm.SendAsync(new LlmRequest
        {
            SystemPrompt = NeutralSystemPrompt,
            Messages = [ChatMessage.UserText(query)],
            MaxTokens = MaxAnswerTokens
        }, ct);
        progress?.Report(new AnswerDelta(response.Message.GetText()));
        _usage?.Add(response.InputTokens, response.OutputTokens,
            response.CacheCreationInputTokens, response.CacheReadInputTokens);
        return Report(query, $"model knowledge only ({noSearchReason})", response.Message.GetText(), response.StopReason, null);
    }

    /// <summary>
    /// Shows the search as it happens. The answer is printed a line at a time behind a "|" bar, so it cannot be
    /// taken for the persona's own reply.
    /// </summary>
    private sealed class Progress : IDisposable
    {
        private const int WrapAt = 100;
        private readonly IAgentOutput _output;
        private readonly StringBuilder _line = new();
        private readonly System.Diagnostics.Stopwatch _elapsed = System.Diagnostics.Stopwatch.StartNew();
        private readonly Timer _quiet;
        private readonly TimeSpan _interval;
        private readonly object _lock = new();
        private int _searches, _results;

        public Progress(IAgentOutput output, TimeSpan interval)
        {
            _output = output;
            _interval = interval;
            _quiet = new Timer(_ => Say($"Still waiting ({ToolInputStatusLine.Time(_elapsed.Elapsed)}){HeartbeatSuffix()}..."), null, interval, interval);
        }

        // Same feedback as the chat stream's waiting line (/heartbeat toggles it): pings so far and time since any data.
        private int _pings;
        private long _promptTokens, _answerChars;
        private readonly System.Diagnostics.Stopwatch _sinceData = new();

        private string HeartbeatSuffix()
        {
            lock (_lock)
                return AgentFlags.Heartbeat
                    ? ToolInputStatusLine.FormatHeartbeat(_sinceData.IsRunning ? _sinceData.Elapsed : null, _pings, _promptTokens,
                        _answerChars > 0 ? (long)(_answerChars / AgentSharpLib.Agent.HistoryCompactor.CharsPerProseToken) : null)
                    : "";
        }

        public void Say(string message)
        {
            lock (_lock)
            {
                _quiet.Change(_interval, _interval);
                _output.Info(Printable(message));
            }
        }

        public void Report(SearchProgress step)
        {
            switch (step)
            {
                case SearchHeartbeat h:
                    lock (_lock)
                    {
                        _sinceData.Restart();
                        if (h.IsPing) _pings++;
                    }
                    break;
                case SearchUsage u:
                    lock (_lock) _promptTokens = u.PromptTokens;
                    break;
                case SearchStarted s:
                    Flush();
                    _searches++;
                    Say($"Searching: {s.Query}");
                    break;
                case SearchReturned r:
                    _results += r.Results.Count;
                    Say($"  {r.Results.Count} results");
                    foreach (var source in r.Results)
                        Say($"    - {Describe(source)}");
                    break;
                case SearchFailed f:
                    Say($"  search failed: {f.ErrorCode}");
                    break;
                case AnswerDelta d:
                    lock (_lock) _answerChars += d.Text.Length;
                    foreach (var c in d.Text)
                    {
                        if (c == '\n') Flush(keepBlank: true);
                        else _line.Append(c);
                        if (_line.Length > WrapAt && c == ' ') Flush();
                    }
                    break;
            }
        }

        private void Flush(bool keepBlank = false)
        {
            if (_line.Length > 0 || keepBlank) Say($"| {_line}".TrimEnd());
            _line.Clear();
        }

        public void Finish()
        {
            Flush();
            var searched = _searches > 0 ? $": {_searches} searches, {_results} results" : "";
            Say($"Answer engine finished in {ToolInputStatusLine.Time(_elapsed.Elapsed)}{searched}.");
        }

        // Web text goes to a terminal: control characters (escape sequences) are dropped.
        private static string Printable(string text) => new(text.Where(c => !char.IsControl(c)).ToArray());

        public void Dispose() => _quiet.Dispose();
    }

    private ToolResult Report(string query, string mode, string answer, string stopReason, WebSearchAnswer? search)
    {
        if (string.IsNullOrWhiteSpace(answer))
            return ToolResult.Error($"The answer engine returned no text (stop reason: {stopReason}).");

        var report = new StringBuilder()
            .AppendLine($"Test date: {DateTime.Now:MMMM d, yyyy}")
            .AppendLine($"Provider: {_llm.ProviderName} API")
            .AppendLine($"Model: {_llm.ModelId}")
            .AppendLine($"Mode: {mode}")
            .AppendLine($"Query: {query}");
        if (stopReason is "max_tokens" or "length" or "pause_turn")
            report.AppendLine($"Note: the answer is incomplete (stop reason: {stopReason}).");

        report.AppendLine().AppendLine("Answer:").AppendLine(answer.Trim());

        if (search is not null)
        {
            AppendList(report, "Searches run", search.SearchQueries);
            AppendList(report, "Sources cited", search.Cited.Select(Describe));
            AppendList(report, "Search results retrieved", search.Retrieved.Select(Describe));
        }
        return ToolResult.Success(report.ToString());
    }

    private static string Describe(WebSource source) => $"{source.Title} <{source.Url}>";

    private static void AppendList(StringBuilder report, string heading, IEnumerable<string> items)
    {
        var list = items.ToList();
        if (list.Count == 0) return;
        report.AppendLine().AppendLine($"{heading}:");
        foreach (var item in list)
            report.AppendLine($"- {item}");
    }
}
