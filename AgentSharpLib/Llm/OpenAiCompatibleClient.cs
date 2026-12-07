using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace AgentSharpLib.Llm;

/// <summary>
/// OpenAI-compatible API client. Works with OpenAI, Grok (xAI),
/// Gemini (via OpenAI-compatible endpoint), and any other compatible provider.
///
/// The OpenAI tool_use format differs from Anthropic:
/// - Tools are defined the same way (JSON schema)
/// - Tool calls come as "tool_calls" array in the assistant message
/// - Tool results use role "tool" with a "tool_call_id" field
/// - Streaming uses different SSE event format
///
/// We translate between OpenAI format and our internal domain types.
/// </summary>
public partial class OpenAiCompatibleClient : ILlmClient
{
    private readonly HttpClient _http;
    private readonly string _model;
    private readonly string _apiUrl;
    private readonly string _providerName;
    private readonly string _apiKey;
    private readonly string _baseUrl;
    private readonly TimeSpan _streamingTimeout;

    /// <summary>Non-streaming requests block until the full response body has arrived,
    /// instead of returning as soon as headers do, so they need a much longer allowance
    /// than a streaming request for the same prompt -- otherwise long completions
    /// (large output, extended thinking, slow local inference) time out mid-flight in
    /// sync mode even though the identical request succeeds when streamed.</summary>
    private const int NonStreamingTimeoutMultiplier = 10;

    public string ProviderName => _providerName;
    public Uri? Endpoint => Uri.TryCreate(_apiUrl, UriKind.Absolute, out var endpoint) ? endpoint : null;
    public string ModelId => _model;
    public TimeSpan StreamingTimeout => _streamingTimeout;
    public TimeSpan NonStreamingTimeout => _streamingTimeout * NonStreamingTimeoutMultiplier;

    /// <summary>Default timeout when the caller doesn't configure one via
    /// --timeout/AGENT_TIMEOUT_MINUTES. In StreamAsync this is an *idle* timeout --
    /// the max gap between received chunks, reset on every one -- not a cap on total
    /// call duration, so a slow-but-still-streaming response (large output, extended
    /// thinking, slow local inference) is never killed just for taking a long time;
    /// only a stalled connection with no new data for this long is. In SendAsync
    /// (non-streaming, see NonStreamingTimeout) it's still a fixed total-duration cap,
    /// since there's no partial progress to observe there.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    public OpenAiCompatibleClient(
        string apiKey,
        string model,
        string baseUrl = "https://api.openai.com/v1",
        string providerName = "OpenAI",
        TimeSpan? timeout = null)
        // A bare HttpClient() defaults to DecompressionMethods.None -- no Accept-Encoding
        // is sent and every response arrives uncompressed, real bandwidth/latency cost
        // for this specifically: large JSON request bodies (a full conversation history
        // resent every turn, growing unboundedly -- this session saw single requests
        // over 200K tokens) and SSE streaming responses both compress well.
        : this(new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
            { Timeout = timeout ?? DefaultTimeout }, apiKey, model, baseUrl, providerName)
    {
    }

    /// <summary>
    /// Test seam: allows injecting an HttpClient wrapping a fake HttpMessageHandler
    /// so tests can verify request/response handling without calling the real API.
    /// </summary>
    internal OpenAiCompatibleClient(
        HttpClient httpClient,
        string apiKey,
        string model,
        string baseUrl = "https://api.openai.com/v1",
        string providerName = "OpenAI")
    {
        _model = model;
        _apiKey = apiKey;
        _baseUrl = baseUrl.TrimEnd('/');
        _apiUrl = $"{_baseUrl}/chat/completions";
        _providerName = providerName;
        _http = httpClient;

        // Capture the caller's configured timeout (the 100s HttpClient default, or
        // DefaultOllamaTimeout/--timeout for Ollama) as the streaming budget, then
        // disable HttpClient's own single timeout -- streaming and non-streaming calls
        // enforce their own (different) timeouts per-request via a linked
        // CancellationTokenSource below, since HttpClient.Timeout is one value shared
        // by every request made through this client.
        _streamingTimeout = _http.Timeout;
        _http.Timeout = System.Threading.Timeout.InfiniteTimeSpan;

        // Authorization is set per request (see NewPost), not as a default header: web search can go to an
        // endpoint that authenticates differently (Gemini) or to another host with another key (Ollama).
        // Shares the same identifier web_fetch/crawl_web use (Tools.SafeHttpClientFactory) --
        // see its doc comment for why a bare HttpClient sending no User-Agent at all
        // is worth fixing even for an authenticated, purpose-built API endpoint like this one.
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(Tools.SafeHttpClientFactory.UserAgent);

        // HttpClient defaults to HTTP/1.1; RequestVersionOrLower lets it use HTTP/2
        // (connection multiplexing, HPACK header compression) against endpoints that
        // support it -- OpenAI/Grok/Gemini's APIs do -- while falling back cleanly to
        // 1.1 for anything that doesn't, same works-with-modern-servers/degrades-
        // gracefully shape as AutomaticDecompression above.
        _http.DefaultRequestVersion = HttpVersion.Version20;
        _http.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
    }

    /// <summary>
    /// Create a client for OpenAI.
    /// </summary>
    public static OpenAiCompatibleClient ForOpenAi(string apiKey, string model = "gpt-4o", TimeSpan? timeout = null)
        => new(apiKey, model, "https://api.openai.com/v1", "OpenAI", timeout);

    /// <summary>
    /// Create a client for xAI / Grok.
    /// </summary>
    public static OpenAiCompatibleClient ForGrok(string apiKey, string model = "grok-3", TimeSpan? timeout = null)
        => new(apiKey, model, "https://api.x.ai/v1", "Grok", timeout);

    /// <summary>
    /// Create a client for Google Gemini (OpenAI-compatible endpoint).
    /// </summary>
    public static OpenAiCompatibleClient ForGemini(string apiKey, string model = "gemini-2.5-pro", TimeSpan? timeout = null)
        => new(apiKey, model, "https://generativelanguage.googleapis.com/v1beta/openai", "Gemini", timeout);

    /// <summary>Default request timeout for a local Ollama server. Overridable via <see cref="ForOllama"/>'s
    /// <paramref name="timeout"/> parameter (wired to --timeout on the CLI) since local hardware and model
    /// size vary widely.</summary>
    public static readonly TimeSpan DefaultOllamaTimeout = TimeSpan.FromHours(1);

    /// <summary>
    /// Create a client for a local Ollama server (OpenAI-compatible endpoint).
    /// Ollama doesn't require an API key; a placeholder value is sent since
    /// the underlying HttpClient always attaches an Authorization header.
    ///
    /// Local models can take a long time to respond (cold model load, CPU-only
    /// inference, reasoning/"thinking" models that burn output tokens before the
    /// visible answer), so this uses a much longer timeout than HttpClient's 100s
    /// default -- otherwise long-running requests are silently cancelled mid-flight
    /// and surface as an unhelpful OperationCanceledException.
    /// </summary>
    public static OpenAiCompatibleClient ForOllama(
        string model, string baseUrl = "http://localhost:11434/v1", TimeSpan? timeout = null, string? searchApiKey = null)
    {
        // Less impactful over loopback than for a hosted provider, but no downside
        // either -- kept consistent with the other constructors.
        var httpClient = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
            { Timeout = timeout ?? DefaultOllamaTimeout };
        return new OpenAiCompatibleClient(httpClient, "ollama", model, baseUrl, "Ollama") { OllamaSearchApiKey = searchApiKey };
    }

    /// <summary>A POST carrying the provider's API key as a bearer token.</summary>
    private HttpRequestMessage NewPost(string url, HttpContent content)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        return request;
    }

    public async Task<LlmResponse> SendAsync(LlmRequest request, CancellationToken ct = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_streamingTimeout * NonStreamingTimeoutMultiplier);
        ct = timeoutCts.Token;

        var body = BuildRequestBody(request, stream: false);
        var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var httpRequest = NewPost(_apiUrl, content);
        using var response = await _http.SendAsync(httpRequest, ct);
        await EnsureSuccessAsync(response, ct);

        var json = await response.Content.ReadAsStringAsync(ct);
        return ParseResponse(json);
    }

    /// <summary>
    /// Throws with the API's actual error body on failure. EnsureSuccessStatusCode()
    /// alone discards the response content, so callers only ever see
    /// "400 (Bad Request)" with no indication of what was actually wrong.
    /// </summary>
    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;

        var body = await response.Content.ReadAsStringAsync(ct);
        throw new HttpRequestException(
            $"{response.RequestMessage?.RequestUri} error {(int)response.StatusCode} {response.ReasonPhrase}: {body}",
            null,
            response.StatusCode);
    }

    public async IAsyncEnumerable<StreamEvent> StreamAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        // Two layers, not one fixed deadline: idleCts bounds the GAP between received
        // chunks (reset on every line below), so a connection that's still actively
        // streaming -- however slowly (large output, extended thinking, slow local
        // inference) -- is never killed just for taking a long time. absoluteCts is a
        // fixed backstop (reusing the same overall per-call budget non-streaming gets)
        // against a stream that never finishes even though it keeps trickling data,
        // e.g. a runaway/looping response -- it's never reset, only idleCts is.
        using var absoluteCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        absoluteCts.CancelAfter(NonStreamingTimeout);
        using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(absoluteCts.Token);
        idleCts.CancelAfter(_streamingTimeout);
        ct = idleCts.Token;

        var body = BuildRequestBody(request, stream: true);
        var httpContent = new StringContent(body, Encoding.UTF8, "application/json");

        using var httpRequest = NewPost(_apiUrl, httpContent);
        foreach (var header in _http.DefaultRequestHeaders)
            httpRequest.Headers.TryAddWithoutValidation(header.Key, header.Value);

        using var response = await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        await EnsureSuccessAsync(response, ct);
        idleCts.CancelAfter(_streamingTimeout); // headers arrived -- restart the idle clock for the body

        using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        // Track tool calls being built across deltas
        var activeToolCalls = new Dictionary<int, (string id, string name, StringBuilder inputJson)>();

        while (!reader.EndOfStream)
        {
            // Throw rather than silently stopping enumeration: the caller is mid
            // tool-call accumulation at an arbitrary point here, and a quiet "no more
            // events" reads as a clean end_turn instead of the timeout it actually is
            // -- dropping whatever tool call was in flight without a trace.
            ct.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(ct);
            if (line is not null) idleCts.CancelAfter(_streamingTimeout); // data arrived (even a blank keep-alive line) -- push the idle deadline back out
            if (line is null || string.IsNullOrWhiteSpace(line)) continue;
            yield return new StreamHeartbeat(line.StartsWith(':'));
            if (!line.StartsWith("data: ")) continue;

            var data = line[6..];
            if (data == "[DONE]")
            {
                // Flush any remaining tool calls
                foreach (var tc in activeToolCalls.Values)
                {
                    yield return new ToolUseEnd();
                }
                yield return new StreamDone("end_turn");
                break;
            }

            var json = JsonDocument.Parse(data).RootElement;

            // The include_usage final chunk has an empty "choices" array and would
            // otherwise be skipped by the early-exit below (or never reached, since
            // the finish_reason chunk that precedes it already breaks the loop).
            if (json.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                yield return new UsageInfo(
                    usage.TryGetProperty("prompt_tokens", out var pt) ? GetIntFlexible(pt) : 0,
                    usage.TryGetProperty("completion_tokens", out var cpt) ? GetIntFlexible(cpt) : 0,
                    CacheReadInputTokens: GetCachedTokens(usage));
            }

            var choices = json.GetProperty("choices");
            if (choices.GetArrayLength() == 0) continue;

            var choice = choices[0];
            var delta = choice.GetProperty("delta");

            // Check finish_reason
            if (choice.TryGetProperty("finish_reason", out var fr) &&
                fr.ValueKind == JsonValueKind.String)
            {
                var reason = fr.GetString();
                if (reason == "tool_calls")
                {
                    foreach (var tc in activeToolCalls.Values)
                    {
                        yield return new ToolUseEnd();
                    }
                    yield return new StreamDone("tool_use");
                }
                else
                {
                    yield return new StreamDone(MapFinishReason(reason!));
                }
                break;
            }

            // Text content
            if (delta.TryGetProperty("content", out var contentProp) &&
                contentProp.ValueKind == JsonValueKind.String)
            {
                var text = contentProp.GetString();
                if (!string.IsNullOrEmpty(text))
                    yield return new TextDelta(text);
            }

            // Tool calls
            if (delta.TryGetProperty("tool_calls", out var toolCalls))
            {
                foreach (var tc in toolCalls.EnumerateArray())
                {
                    var index = GetIntFlexible(tc.GetProperty("index"));

                    // New tool call start
                    if (tc.TryGetProperty("id", out var idProp) &&
                        idProp.ValueKind == JsonValueKind.String)
                    {
                        var id = idProp.GetString()!;
                        var name = tc.GetProperty("function").GetProperty("name").GetString()!;
                        activeToolCalls[index] = (id, name, new StringBuilder());
                        yield return new ToolUseStart(id, name);
                    }

                    // Tool call argument delta
                    if (tc.TryGetProperty("function", out var fn) &&
                        fn.TryGetProperty("arguments", out var args) &&
                        args.ValueKind == JsonValueKind.String)
                    {
                        var partial = args.GetString()!;
                        if (activeToolCalls.TryGetValue(index, out var active))
                        {
                            active.inputJson.Append(partial);
                            yield return new ToolInputDelta(partial);
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Reads a JSON numeric element as an int, tolerating providers that emit
    /// whole numbers with a decimal point (e.g. "index": 0.0). JsonElement.GetInt32()
    /// uses a strict digit-only fast path and throws a FormatException
    /// ("Expected an ASCII digit") on such values, so we fall back to a
    /// double-based parse and truncate to int.
    /// </summary>
    private static int GetIntFlexible(JsonElement element)
    {
        if (element.TryGetInt32(out var i))
            return i;

        if (element.TryGetDouble(out var d))
            return (int)d;

        // Last resort: some providers send numbers as JSON strings
        var raw = element.GetRawText().Trim('"');
        return (int)double.Parse(raw, System.Globalization.CultureInfo.InvariantCulture);
    }

    private string BuildRequestBody(LlmRequest request, bool stream)
    {
        using var ms = new MemoryStream();
        using var writer = new Utf8JsonWriter(ms);

        writer.WriteStartObject();
        writer.WriteString("model", _model);
        writer.WriteNumber("max_tokens", request.MaxTokens);
        writer.WriteBoolean("stream", stream);
        writer.WriteNumber("temperature", request.Temperature);

        // Streamed chunks omit "usage" entirely unless explicitly requested --
        // without this, UsageInfo is never yielded during StreamAsync.
        if (stream)
        {
            writer.WritePropertyName("stream_options");
            writer.WriteStartObject();
            writer.WriteBoolean("include_usage", true);
            writer.WriteEndObject();
        }

        // Messages (system prompt is the first message with role "system" in OpenAI format)
        writer.WritePropertyName("messages");
        writer.WriteStartArray();

        // System message
        writer.WriteStartObject();
        writer.WriteString("role", "system");
        writer.WriteString("content", request.SystemPrompt);
        writer.WriteEndObject();

        // Conversation messages
        foreach (var msg in request.Messages)
        {
            WriteOpenAiMessage(writer, msg);
        }

        writer.WriteEndArray();

        // Tools
        if (request.Tools is { Count: > 0 })
        {
            writer.WritePropertyName("tools");
            writer.WriteStartArray();
            foreach (var tool in request.Tools)
            {
                writer.WriteStartObject();
                writer.WriteString("type", "function");
                writer.WritePropertyName("function");
                writer.WriteStartObject();
                writer.WriteString("name", tool.Name);
                writer.WriteString("description", tool.Description);
                writer.WritePropertyName("parameters");
                tool.InputSchema.WriteTo(writer);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        writer.WriteEndObject();
        writer.Flush();

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteOpenAiMessage(Utf8JsonWriter writer, ChatMessage msg)
    {
        // Handle tool result messages -- OpenAI uses role "tool"
        if (msg.Content.Any(b => b is ToolResultBlock))
        {
            foreach (var block in msg.Content.OfType<ToolResultBlock>())
            {
                writer.WriteStartObject();
                writer.WriteString("role", "tool");
                writer.WriteString("tool_call_id", block.ToolUseId);
                writer.WriteString("content", block.Content);
                writer.WriteEndObject();
            }
            return;
        }

        writer.WriteStartObject();
        writer.WriteString("role", msg.Role);

        // Handle assistant messages with tool calls
        var toolUses = msg.Content.OfType<ToolUseBlock>().ToList();
        if (toolUses.Count > 0)
        {
            // Text content (if any)
            var text = string.Join("", msg.Content.OfType<TextBlock>().Select(b => b.Text));
            if (!string.IsNullOrEmpty(text))
                writer.WriteString("content", text);
            else
                writer.WriteNull("content");

            // Tool calls
            writer.WritePropertyName("tool_calls");
            writer.WriteStartArray();
            foreach (var tu in toolUses)
            {
                writer.WriteStartObject();
                writer.WriteString("id", tu.Id);
                writer.WriteString("type", "function");
                writer.WritePropertyName("function");
                writer.WriteStartObject();
                writer.WriteString("name", tu.Name);
                writer.WriteString("arguments", tu.Input.GetRawText());
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        else
        {
            // Simple text message
            var text = string.Join("", msg.Content.OfType<TextBlock>().Select(b => b.Text));
            writer.WriteString("content", text);
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// Normalizes an OpenAI-style finish_reason to the internal (Anthropic-shaped)
    /// StopReason vocabulary AgentLoop checks against -- most importantly "length"
    /// to "max_tokens", since AgentLoop's continuation nudge only fires on that
    /// exact string. Without this, a response cut off by the token limit just ends
    /// the turn silently instead of automatically continuing. "tool_calls" is
    /// handled by each caller separately, since it needs extra bookkeeping
    /// (flushing pending tool-call state) that doesn't belong in a pure mapping.
    /// </summary>
    private static string MapFinishReason(string finishReason) => finishReason switch
    {
        "stop" => "end_turn",
        "length" => "max_tokens",
        _ => finishReason
    };

    private static LlmResponse ParseResponse(string json)
    {
        var doc = JsonDocument.Parse(json).RootElement;
        var choice = doc.GetProperty("choices")[0];
        var message = choice.GetProperty("message");
        var finishReason = choice.GetProperty("finish_reason").GetString();

        var contentBlocks = new List<ContentBlock>();

        // Text content
        if (message.TryGetProperty("content", out var contentProp) &&
            contentProp.ValueKind == JsonValueKind.String)
        {
            var text = contentProp.GetString();
            if (!string.IsNullOrEmpty(text))
                contentBlocks.Add(new TextBlock { Text = text });
        }

        // Tool calls
        if (message.TryGetProperty("tool_calls", out var toolCalls))
        {
            foreach (var tc in toolCalls.EnumerateArray())
            {
                var fn = tc.GetProperty("function");
                contentBlocks.Add(new ToolUseBlock
                {
                    Id = tc.GetProperty("id").GetString()!,
                    Name = fn.GetProperty("name").GetString()!,
                    Input = JsonDocument.Parse(fn.GetProperty("arguments").GetString()!).RootElement.Clone()
                });
            }
        }

        var stopReason = finishReason == "tool_calls" ? "tool_use" : MapFinishReason(finishReason!);

        int inputTokens = 0, outputTokens = 0, cacheReadTokens = 0;
        if (doc.TryGetProperty("usage", out var usage))
        {
            inputTokens = usage.TryGetProperty("prompt_tokens", out var pt) ? GetIntFlexible(pt) : 0;
            outputTokens = usage.TryGetProperty("completion_tokens", out var ct2) ? GetIntFlexible(ct2) : 0;
            cacheReadTokens = GetCachedTokens(usage);
        }

        return new LlmResponse
        {
            Message = new ChatMessage
            {
                Role = MessageRole.Assistant,
                Content = contentBlocks
            },
            StopReason = stopReason,
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            CacheReadInputTokens = cacheReadTokens
        };
    }

    /// <summary>
    /// OpenAI-compatible providers cache automatically (no cache_control needed) and
    /// report the hit count as usage.prompt_tokens_details.cached_tokens -- there's no
    /// separate "cache creation" concept/cost the way Anthropic has.
    /// </summary>
    private static int GetCachedTokens(JsonElement usage)
        => usage.TryGetProperty("prompt_tokens_details", out var details) &&
           details.TryGetProperty("cached_tokens", out var cached)
            ? GetIntFlexible(cached)
            : 0;
}
