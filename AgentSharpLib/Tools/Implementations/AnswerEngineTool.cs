using System.Net;
using System.Text;
using System.Text.Json;
using AgentSharpLib.Agent;
using AgentSharpLib.Llm;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>
/// Puts one question to the session's own AI provider as a stranger would: no persona, no conversation, no project
/// context. Andy uses it to test whether a company surfaces when a buyer asks an answer engine; access is opened
/// to other personas case by case (see <see cref="OnlyPersonas"/>). It uses the
/// provider's live web search where the client has one; otherwise the answer is the model's knowledge only, and the
/// result says which it was.
/// </summary>
public class AnswerEngineTool : ToolBase
{
    private const string NeutralSystemPrompt = "Answer the user's question.";
    private const int MaxAnswerTokens = 8192;

    private readonly ILlmClient _llm;
    private readonly SessionUsage? _usage;

    public AnswerEngineTool(ILlmClient llm, SessionUsage? usage = null)
    {
        _llm = llm;
        _usage = usage;
    }

    public override string Name => "ask_answer_engine";

    public override string Description =>
        "Ask the configured AI provider one question in a fresh context that knows nothing about this conversation, " +
        "to test what an answer engine tells a buyer. Returns the answer with the provider, model, date, mode " +
        "(live web search, or model knowledge only) and sources. Write the query as a buyer would; do not name the " +
        "company whose discoverability is being tested.";

    /// <summary>Destructive so that the user is asked; ApprovalGate also asks before every use, never "always".</summary>
    public override ToolRiskLevel RiskLevel => ToolRiskLevel.Destructive;

    public override IReadOnlyList<string>? OnlyPersonas { get; } = ["andy", "connie", "fr-chow"];

    protected override JsonElement BuildInputSchema() => SchemaFrom(new
    {
        type = "object",
        properties = new
        {
            query = new { type = "string", description = "The question, exactly as a buyer would ask it." }
        },
        required = new[] { "query" }
    });

    public override async Task<ToolResult> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var query = GetRequiredString(input, "query");
        if (string.IsNullOrWhiteSpace(query))
            return ToolResult.Error("'query' must not be empty.");

        WebSearchAnswer? searched = null;
        var noSearchReason = _llm.WebSearchUnavailableReason;
        try
        {
            searched = await _llm.AskWithWebSearchAsync(NeutralSystemPrompt, query, MaxAnswerTokens, ct);
        }
        // Only a refusal of the request itself (search not enabled, or not supported by the model) falls back;
        // rate limits, server errors and lost connections are reported as failures.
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

        var response = await _llm.SendAsync(new LlmRequest
        {
            SystemPrompt = NeutralSystemPrompt,
            Messages = [ChatMessage.UserText(query)],
            MaxTokens = MaxAnswerTokens
        }, ct);
        _usage?.Add(response.InputTokens, response.OutputTokens,
            response.CacheCreationInputTokens, response.CacheReadInputTokens);
        return Report(query, $"model knowledge only ({noSearchReason})", response.Message.GetText(), response.StopReason, null);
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
