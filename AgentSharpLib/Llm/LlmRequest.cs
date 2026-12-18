namespace AgentSharpLib.Llm;

/// <summary>
/// Request to send to an LLM provider.
/// Provider-agnostic -- each provider translates this to its own API format.
/// </summary>
public record LlmRequest
{
    public required string SystemPrompt { get; init; }
    public required IReadOnlyList<ChatMessage> Messages { get; init; }
    public IReadOnlyList<ToolDefinition>? Tools { get; init; }
    public int MaxTokens { get; init; } = 8192;
    public double Temperature { get; init; } = 0.7;
}

/// <summary>
/// Non-streaming response from the LLM.
/// </summary>
public record LlmResponse
{
    public required ChatMessage Message { get; init; }
    public required string StopReason { get; init; }
    public int InputTokens { get; init; }
    public int OutputTokens { get; init; }
    public int CacheCreationInputTokens { get; init; }
    public int CacheReadInputTokens { get; init; }
}

/// <summary>A web page a search returned or an answer cited.</summary>
public record WebSource(string Url, string Title);

/// <summary>One step of a web search answer while it is still being produced.</summary>
public abstract record SearchProgress;
/// <summary>The provider started a search.</summary>
public sealed record SearchStarted(string Query) : SearchProgress;
/// <summary>A search came back with these results.</summary>
public sealed record SearchReturned(IReadOnlyList<WebSource> Results) : SearchProgress;
/// <summary>A search failed.</summary>
public sealed record SearchFailed(string ErrorCode) : SearchProgress;
/// <summary>The next piece of the answer's text.</summary>
public sealed record AnswerDelta(string Text) : SearchProgress;

/// <summary>Something arrived on the stream. <paramref name="IsPing"/> is a keep-alive that carries no answer data, and does not
/// count as progress: a stream that only pings is stalled.</summary>
public sealed record SearchHeartbeat(bool IsPing) : SearchProgress;
/// <summary>The provider said how many tokens the request's prompt has (input plus cache), at the start of the reply: known long before the answer.</summary>
public sealed record SearchUsage(long PromptTokens) : SearchProgress;

/// <summary>An answer given with the provider's server-side web search (see ILlmClient.AskWithWebSearchAsync).</summary>
public record WebSearchAnswer
{
    public required string Text { get; init; }
    /// <summary>Set when the search did not work the usual way (the model searching for itself); says how it did.</summary>
    public string? Method { get; init; }
    /// <summary>The searches the model ran. Empty when it answered without searching.</summary>
    public required IReadOnlyList<string> SearchQueries { get; init; }
    /// <summary>Pages the answer cites.</summary>
    public required IReadOnlyList<WebSource> Cited { get; init; }
    /// <summary>Pages the searches returned, cited or not.</summary>
    public required IReadOnlyList<WebSource> Retrieved { get; init; }
    /// <summary>Error codes from searches that failed (the request itself still succeeds).</summary>
    public required IReadOnlyList<string> SearchErrors { get; init; }
    public required string StopReason { get; init; }
    public int InputTokens { get; init; }
    public int OutputTokens { get; init; }
    public int CacheCreationInputTokens { get; init; }
    public int CacheReadInputTokens { get; init; }
}
