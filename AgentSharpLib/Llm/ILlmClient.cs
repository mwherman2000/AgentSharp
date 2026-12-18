namespace AgentSharpLib.Llm;

/// <summary>
/// Abstraction over LLM providers (Anthropic, OpenAI, etc.).
/// Each provider implements this interface to translate between
/// our domain types and the provider's API format.
/// </summary>
public interface ILlmClient
{
    /// <summary>
    /// Provider name for display purposes.
    /// </summary>
    string ProviderName { get; }

    /// <summary>
    /// Model identifier being used.
    /// </summary>
    string ModelId { get; }

    /// <summary>
    /// Timeout applied to a single <see cref="StreamAsync"/> request.
    /// </summary>
    TimeSpan StreamingTimeout { get; }

    /// <summary>
    /// Timeout applied to a single <see cref="SendAsync"/> request. Longer than
    /// <see cref="StreamingTimeout"/> because a non-streaming call blocks until the
    /// entire response body has arrived, instead of returning once headers do.
    /// </summary>
    TimeSpan NonStreamingTimeout { get; }

    /// <summary>
    /// Send a request and get a complete response (non-streaming).
    /// </summary>
    Task<LlmResponse> SendAsync(LlmRequest request, CancellationToken ct = default);

    /// <summary>
    /// Send a request and stream the response as events.
    /// This is the primary method used by the agent loop for real-time rendering.
    /// </summary>
    IAsyncEnumerable<StreamEvent> StreamAsync(LlmRequest request, CancellationToken ct = default);

    /// <summary>
    /// The provider's own token count for <paramref name="request"/> without running it, or null when the
    /// provider can't say (the default) or the call fails. Callers fall back to an estimate.
    /// </summary>
    Task<long?> CountPromptTokensAsync(LlmRequest request, CancellationToken ct = default)
        => Task.FromResult<long?>(null);

    /// <summary>
    /// Ask one question, with no history and no tools but the provider's own live web search, which runs on the
    /// provider's side. Returns null when this client has no such search (the default).
    /// A client that can stream the answer reports to <paramref name="onProgress"/> as it goes; the rest ignore it.
    /// </summary>
    Task<WebSearchAnswer?> AskWithWebSearchAsync(string systemPrompt, string question, int maxTokens,
        CancellationToken ct = default, Action<SearchProgress>? onProgress = null)
        => Task.FromResult<WebSearchAnswer?>(null);

    /// <summary>The provider's id for the most recent request (for a support ticket), or null when the client does not keep one.</summary>
    string? LastRequestId => null;

    /// <summary>Why <see cref="AskWithWebSearchAsync"/> returns null, in words fit for a report.</summary>
    string WebSearchUnavailableReason => "this provider's client has no web search";

    /// <summary>
    /// The address requests go to, or null when there is none to check (the default: a fake or in-process
    /// client). When a request fails to get any response, the agent loop checks that this host is reachable
    /// and, if it is not, waits for the network to come back before retrying. A loopback address (a local
    /// Ollama) is not checked.
    /// </summary>
    Uri? Endpoint => null;
}
