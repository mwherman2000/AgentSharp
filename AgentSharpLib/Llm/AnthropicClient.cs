using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentSharpLib.Llm;

/// <summary>
/// Anthropic Messages API client with SSE streaming support.
/// Implements the raw HTTP+SSE approach for maximum learning value.
/// </summary>
public class AnthropicClient : ILlmClient
{
    private readonly HttpClient _http;
    private readonly string _model;
    private readonly TimeSpan _streamingTimeout;
    private const string ApiUrl = "https://api.anthropic.com/v1/messages";
    private static readonly TimeSpan CountTokensTimeout = TimeSpan.FromSeconds(60);
    private const string CountTokensUrl = "https://api.anthropic.com/v1/messages/count_tokens";
    private const string ApiVersion = "2023-06-01";

    /// <summary>Non-streaming requests block until the full response body has arrived,
    /// instead of returning as soon as headers do, so they need a much longer allowance
    /// than a streaming request for the same prompt -- otherwise long completions
    /// (large output, extended thinking) time out mid-flight in sync mode even though
    /// the identical request succeeds when streamed.</summary>
    private const int NonStreamingTimeoutMultiplier = 10;

    public string ProviderName => "Anthropic";
    public Uri? Endpoint { get; } = new(ApiUrl);
    public string ModelId => _model;
    public TimeSpan StreamingTimeout => _streamingTimeout;
    public TimeSpan NonStreamingTimeout => _streamingTimeout * NonStreamingTimeoutMultiplier;

    /// <summary>Default timeout when the caller doesn't configure one via
    /// --timeout/AGENT_TIMEOUT_MINUTES. In StreamAsync this is an *idle* timeout --
    /// the max gap between received chunks, reset on every one -- not a cap on total
    /// call duration, so a slow-but-still-streaming response (large output, extended
    /// thinking) is never killed just for taking a long time; only a stalled
    /// connection with no new data for this long is. In SendAsync (non-streaming,
    /// see NonStreamingTimeout) it's still a fixed total-duration cap, since there's
    /// no partial progress to observe there.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    public AnthropicClient(string apiKey, string model = "claude-sonnet-4-20250514", TimeSpan? timeout = null)
        // A bare HttpClient() defaults to DecompressionMethods.None -- no Accept-Encoding
        // is sent and every response arrives uncompressed, real bandwidth/latency cost
        // for this specifically: large JSON request bodies (a full conversation history
        // resent every turn, growing unboundedly -- this session saw single requests
        // over 200K tokens) and SSE streaming responses both compress well.
        : this(new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
            { Timeout = timeout ?? DefaultTimeout }, apiKey, model)
    {
    }

    /// <summary>
    /// Test seam: allows injecting an HttpClient wrapping a fake HttpMessageHandler
    /// so tests can verify request/response handling without calling the real API.
    /// </summary>
    internal AnthropicClient(HttpClient httpClient, string apiKey, string model = "claude-sonnet-4-20250514")
    {
        _model = model;
        _http = httpClient;

        // Capture the caller's configured timeout (DefaultTimeout, or --timeout/
        // AGENT_TIMEOUT_MINUTES) as the streaming budget, then disable HttpClient's own
        // single timeout -- streaming and non-streaming calls enforce their own
        // (different) timeouts per-request via a linked CancellationTokenSource below,
        // since HttpClient.Timeout is one value shared by every request made through
        // this client.
        _streamingTimeout = _http.Timeout;
        _http.Timeout = System.Threading.Timeout.InfiniteTimeSpan;

        _http.DefaultRequestHeaders.Add("x-api-key", apiKey);
        _http.DefaultRequestHeaders.Add("anthropic-version", ApiVersion);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        // Shares the same identifier web_fetch/crawl_web use (Tools.SafeHttpClientFactory) --
        // see its doc comment for why a bare HttpClient sending no User-Agent at all
        // is worth fixing even for an authenticated, purpose-built API endpoint like this one.
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(Tools.SafeHttpClientFactory.UserAgent);

        // HttpClient defaults to HTTP/1.1; RequestVersionOrLower lets it use HTTP/2
        // (connection multiplexing, HPACK header compression) against endpoints that
        // support it -- api.anthropic.com does -- while falling back cleanly to 1.1
        // for anything that doesn't, same works-with-modern-servers/degrades-gracefully
        // shape as AutomaticDecompression above.
        _http.DefaultRequestVersion = HttpVersion.Version20;
        _http.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
    }

    public async Task<LlmResponse> SendAsync(LlmRequest request, CancellationToken ct = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_streamingTimeout * NonStreamingTimeoutMultiplier);
        ct = timeoutCts.Token;

        var body = BuildRequestBody(request, stream: false);
        var content = new StringContent(body, Encoding.UTF8, "application/json");

        // Remove the Accept header for non-streaming
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, ApiUrl) { Content = content };
        httpRequest.Headers.Accept.Clear();
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        foreach (var header in _http.DefaultRequestHeaders)
            httpRequest.Headers.TryAddWithoutValidation(header.Key, header.Value);

        using var response = await _http.SendAsync(httpRequest, ct);
        NoteRequestId(response);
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
            $"Anthropic API error {(int)response.StatusCode} {response.ReasonPhrase}: {body}",
            null,
            response.StatusCode);
    }

    public async IAsyncEnumerable<StreamEvent> StreamAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        // Two layers, not one fixed deadline: idleCts bounds the GAP between received
        // chunks (reset on every line below), so a connection that's still actively
        // streaming -- however slowly (large output, extended thinking) -- is never
        // killed just for taking a long time. absoluteCts is a fixed backstop (reusing
        // the same overall per-call budget non-streaming gets) against a stream that
        // never finishes even though it keeps trickling data, e.g. a runaway/looping
        // response -- it's never reset, only idleCts is.
        using var absoluteCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        absoluteCts.CancelAfter(NonStreamingTimeout);
        using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(absoluteCts.Token);
        idleCts.CancelAfter(_streamingTimeout);
        ct = idleCts.Token;

        var body = BuildRequestBody(request, stream: true);
        var content = new StringContent(body, Encoding.UTF8, "application/json");

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, ApiUrl) { Content = content };
        foreach (var header in _http.DefaultRequestHeaders)
            httpRequest.Headers.TryAddWithoutValidation(header.Key, header.Value);

        using var response = await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        NoteRequestId(response);
        await EnsureSuccessAsync(response, ct);
        idleCts.CancelAfter(_streamingTimeout); // headers arrived -- restart the idle clock for the body

        using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        string? eventType = null;

        while (!reader.EndOfStream)
        {
            // Throw rather than silently stopping enumeration: the caller is mid
            // tool-call accumulation at an arbitrary point here, and a quiet "no more
            // events" reads as a clean end_turn instead of the timeout it actually is
            // -- dropping whatever tool call was in flight without a trace.
            ct.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(ct);
            if (line is null) break;
            idleCts.CancelAfter(_streamingTimeout); // data arrived -- push the idle deadline back out

            if (line.Length > 0)
                yield return new StreamHeartbeat(line == "event: ping" || line.StartsWith(':'));

            if (line.StartsWith("event: "))
            {
                eventType = line[7..];
                continue;
            }

            if (line.StartsWith("data: ") && eventType is not null)
            {
                var data = line[6..];
                var events = ParseSseEvent(eventType, data);
                foreach (var evt in events)
                    yield return evt;
                eventType = null;
            }
        }
    }

    /// <summary>
    /// Asks the count_tokens endpoint how many tokens this request would use (free, and it does not run the
    /// model). If the prompt is over the context limit the API answers 400 "prompt is too long: N tokens"; N is
    /// the count we want, so it is returned too. Any other failure returns null.
    /// </summary>
    public async Task<long?> CountPromptTokensAsync(LlmRequest request, CancellationToken ct = default)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(CountTokensTimeout); // a nicety, so never hold up the caller for long

            var content = new StringContent(BuildRequestBody(request, stream: false, countOnly: true), Encoding.UTF8, "application/json");
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, CountTokensUrl) { Content = content };
            httpRequest.Headers.Accept.Clear();
            httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            foreach (var header in _http.DefaultRequestHeaders)
                httpRequest.Headers.TryAddWithoutValidation(header.Key, header.Value);

            using var response = await _http.SendAsync(httpRequest, timeoutCts.Token); // not noted: /status counts tokens, which must not replace the last model request's id
            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token);
            if (response.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(body);
                return doc.RootElement.TryGetProperty("input_tokens", out var n) ? n.GetInt64() : null;
            }

            var tooLong = System.Text.RegularExpressions.Regex.Match(body, "prompt is too long: ([0-9]+) tokens");
            return tooLong.Success && long.TryParse(tooLong.Groups[1].Value, out var tokens) ? tokens : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or OperationCanceledException)
        {
            return null;
        }
    }

    private string? _lastRequestId;

    /// <summary>The id Anthropic gave the most recent request (its "request-id" header), for a support ticket.</summary>
    public string? LastRequestId => _lastRequestId;

    private void NoteRequestId(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("request-id", out var values) && values.FirstOrDefault() is { Length: > 0 } id)
            _lastRequestId = id;
    }

    /// <summary>The prompt's size in a usage object: input plus the cache-written and cache-read counts.</summary>
    private static long PromptTokensIn(JsonNode? usage) =>
        usage is JsonObject u
            ? ((long?)u["input_tokens"] ?? 0) + ((long?)u["cache_creation_input_tokens"] ?? 0) + ((long?)u["cache_read_input_tokens"] ?? 0)
            : 0;

    /// <summary>How many times a paused server-side turn is resumed before the partial answer is returned.</summary>
    private const int MaxPauseResumes = 5;
    private const int MaxWebSearches = 5;

    /// <summary>The newer search tool (it filters results before the model reads them) is accepted only by these
    /// models; every other model gets the basic one.</summary>
    internal static string WebSearchToolType(string model) =>
        new[] { "opus-4-6", "opus-4-7", "opus-4-8", "opus-5", "sonnet-4-6", "sonnet-5", "fable", "mythos" }
            .Any(model.Contains) ? "web_search_20260209" : "web_search_20250305";

    public async Task<WebSearchAnswer?> AskWithWebSearchAsync(
        string systemPrompt, string question, int maxTokens, CancellationToken ct = default,
        Action<SearchProgress>? onProgress = null)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(NonStreamingTimeout);

        var text = new StringBuilder();
        var queries = new List<string>();
        var cited = new Dictionary<string, WebSource>();
        var retrieved = new Dictionary<string, WebSource>();
        var errors = new List<string>();
        var pausedContent = new List<JsonElement>(); // sent back unchanged to resume a paused turn
        string? container = null;
        var stopReason = "";
        int input = 0, output = 0, cacheWrite = 0, cacheRead = 0;

        for (var attempt = 0; attempt <= MaxPauseResumes; attempt++)
        {
            var stream = onProgress is not null; // only worth streaming when someone is watching
            var body = BuildWebSearchBody(systemPrompt, question, maxTokens, pausedContent, container, stream);
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, ApiUrl)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            foreach (var header in _http.DefaultRequestHeaders)
                httpRequest.Headers.TryAddWithoutValidation(header.Key, header.Value);
            httpRequest.Headers.Accept.Clear();
            httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(stream ? "text/event-stream" : "application/json"));

            using var response = await _http.SendAsync(httpRequest,
                stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, timeoutCts.Token);
        NoteRequestId(response);
            await EnsureSuccessAsync(response, timeoutCts.Token);
            using var doc = JsonDocument.Parse(stream
                ? await ReadStreamedMessageAsync(response, onProgress!, timeoutCts.Token)
                : await response.Content.ReadAsStringAsync(timeoutCts.Token));
            var root = doc.RootElement;

            foreach (var block in root.GetProperty("content").EnumerateArray())
            {
                pausedContent.Add(block.Clone());
                switch (block.GetProperty("type").GetString())
                {
                    case "text":
                        text.Append(block.GetProperty("text").GetString());
                        if (block.TryGetProperty("citations", out var citations) && citations.ValueKind == JsonValueKind.Array)
                            foreach (var citation in citations.EnumerateArray())
                                AddSource(cited, citation);
                        break;

                    case "server_tool_use":
                        if (block.GetProperty("name").GetString() == "web_search"
                            && block.GetProperty("input").TryGetProperty("query", out var query))
                            queries.Add(query.GetString() ?? "");
                        break;

                    case "web_search_tool_result":
                        var content = block.GetProperty("content");
                        if (content.ValueKind == JsonValueKind.Array) // success: a list of results
                            foreach (var result in content.EnumerateArray())
                                AddSource(retrieved, result);
                        else if (content.TryGetProperty("error_code", out var code)) // failure: one error object
                            errors.Add(code.GetString() ?? "unknown");
                        break;
                }
            }

            if (root.TryGetProperty("usage", out var usage))
            {
                var u = ReadUsage(usage);
                input += u.InputTokens;
                output += u.OutputTokens;
                cacheWrite += u.CacheCreationInputTokens;
                cacheRead += u.CacheReadInputTokens;
            }
            if (root.TryGetProperty("container", out var c) && c.ValueKind == JsonValueKind.Object)
                container = c.GetProperty("id").GetString();

            stopReason = root.GetProperty("stop_reason").GetString() ?? "";
            if (stopReason != "pause_turn") break;
        }

        return new WebSearchAnswer
        {
            Text = text.ToString(),
            SearchQueries = queries,
            Cited = cited.Values.ToList(),
            Retrieved = retrieved.Values.ToList(),
            SearchErrors = errors,
            StopReason = stopReason,
            InputTokens = input,
            OutputTokens = output,
            CacheCreationInputTokens = cacheWrite,
            CacheReadInputTokens = cacheRead
        };
    }

    /// <summary>
    /// Reads a streamed reply, reporting progress as it arrives, and returns it as the JSON a non-streamed
    /// request would have given, so both are read the same way. Stalls are cut off after StreamingTimeout.
    /// </summary>
    private async Task<string> ReadStreamedMessageAsync(
        HttpResponseMessage response, Action<SearchProgress> onProgress, CancellationToken ct)
    {
        using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idleCts.CancelAfter(_streamingTimeout);
        using var stream = await response.Content.ReadAsStreamAsync(idleCts.Token);
        using var reader = new StreamReader(stream);

        var message = new JsonObject();
        var content = new JsonArray();
        var usage = new JsonObject();
        var partialInput = new StringBuilder();
        var complete = false;

        void Merge(JsonNode? from, JsonObject into)
        {
            if (from is JsonObject source)
                foreach (var (key, value) in source)
                    if (value is not null) into[key] = value.DeepClone();
        }

        void Append(JsonObject block, string property, JsonNode? more) =>
            block[property] = (string?)block[property] + (string?)more;

        while (!complete && await reader.ReadLineAsync(idleCts.Token) is { } line)
        {
            if (line.StartsWith(':') || line == "event: ping")
            {
                onProgress(new SearchHeartbeat(IsPing: true));
                continue;
            }
            if (!line.StartsWith("data: ") || JsonNode.Parse(line[6..]) is not JsonObject data) continue;

            // Only real events push the stall deadline back out. A ping proves the connection is open, not that the
            // answer is coming, so a server that sends nothing but pings (e.g. a search that never returns) times out
            // after StreamingTimeout instead of waiting forever.
            var isPing = (string?)data["type"] == "ping";
            onProgress(new SearchHeartbeat(isPing));
            if (!isPing) idleCts.CancelAfter(_streamingTimeout);

            switch ((string?)data["type"])
            {
                case "message_start":
                    Merge(data["message"]?["usage"], usage);
                    if (PromptTokensIn(data["message"]?["usage"]) is > 0 and var promptTokens)
                        onProgress(new SearchUsage(promptTokens));
                    Merge(data["message"]?["container"] is { } started ? new JsonObject { ["container"] = started.DeepClone() } : null, message);
                    break;

                case "content_block_start":
                    var opened = data["content_block"]!.DeepClone().AsObject();
                    content.Add(opened);
                    partialInput.Clear();
                    if ((string?)opened["type"] == "text" && (string?)opened["text"] is { Length: > 0 } initial)
                        onProgress(new AnswerDelta(initial));
                    if ((string?)opened["type"] == "web_search_tool_result")
                        onProgress(opened["content"] is JsonArray results
                            ? new SearchReturned(results.Select(r => new WebSource((string?)r?["url"] ?? "", (string?)r?["title"] ?? "")).ToList())
                            : new SearchFailed((string?)opened["content"]?["error_code"] ?? "unknown"));
                    break;

                case "content_block_delta":
                    var block = content[^1]!.AsObject();
                    var delta = data["delta"]!;
                    switch ((string?)delta["type"])
                    {
                        case "text_delta":
                            Append(block, "text", delta["text"]);
                            onProgress(new AnswerDelta((string)delta["text"]!));
                            break;
                        case "input_json_delta": partialInput.Append((string?)delta["partial_json"]); break;
                        case "thinking_delta": Append(block, "thinking", delta["thinking"]); break;
                        case "signature_delta": Append(block, "signature", delta["signature"]); break;
                        case "citations_delta":
                            if (block["citations"] is not JsonArray citations) block["citations"] = citations = new JsonArray();
                            citations.Add(delta["citation"]!.DeepClone());
                            break;
                    }
                    break;

                case "content_block_stop":
                    var closed = content[^1]!.AsObject();
                    if (partialInput.Length > 0) closed["input"] = JsonNode.Parse(partialInput.ToString());
                    partialInput.Clear();
                    if ((string?)closed["type"] == "server_tool_use" && (string?)closed["name"] == "web_search"
                        && (string?)closed["input"]?["query"] is { } searching)
                        onProgress(new SearchStarted(searching));
                    break;

                case "message_delta":
                    Merge(data["delta"], message);
                    Merge(data["usage"], usage);
                    break;

                case "message_stop":
                    complete = true;
                    break;

                case "error":
                    throw new HttpRequestException($"Anthropic API stream error: {data["error"]?.ToJsonString()}");
            }
        }

        // A cut-off stream must not pass for a finished answer.
        if (!complete)
            throw new HttpRequestException("Anthropic API stream ended before the answer was complete.");

        message["content"] = content;
        message["usage"] = usage;
        return message.ToJsonString();
    }

    private static void AddSource(Dictionary<string, WebSource> sources, JsonElement element)
    {
        if (element.TryGetProperty("url", out var url) && url.GetString() is { Length: > 0 } address)
            sources.TryAdd(address, new WebSource(address,
                element.TryGetProperty("title", out var title) ? title.GetString() ?? "" : ""));
    }

    private string BuildWebSearchBody(
        string systemPrompt, string question, int maxTokens, IReadOnlyList<JsonElement> pausedContent, string? container, bool stream)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms))
        {
            writer.WriteStartObject();
            writer.WriteString("model", _model);
            writer.WriteNumber("max_tokens", maxTokens);
            writer.WriteString("system", systemPrompt);
            if (stream)
                writer.WriteBoolean("stream", true);
            if (container is not null)
                writer.WriteString("container", container);

            writer.WriteStartArray("messages");
            writer.WriteStartObject();
            writer.WriteString("role", "user");
            writer.WriteString("content", question);
            writer.WriteEndObject();
            if (pausedContent.Count > 0)
            {
                writer.WriteStartObject();
                writer.WriteString("role", "assistant");
                writer.WriteStartArray("content");
                foreach (var block in pausedContent)
                    block.WriteTo(writer);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteStartArray("tools");
            writer.WriteStartObject();
            writer.WriteString("type", WebSearchToolType(_model));
            writer.WriteString("name", "web_search");
            writer.WriteNumber("max_uses", MaxWebSearches);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private string BuildRequestBody(LlmRequest request, bool stream, bool countOnly = false)
    {
        using var ms = new MemoryStream();
        using var writer = new Utf8JsonWriter(ms);

        writer.WriteStartObject();
        writer.WriteString("model", _model);
        if (!countOnly)
        {
            // count_tokens takes the same body minus the generation settings.
            writer.WriteNumber("max_tokens", request.MaxTokens);
            writer.WriteBoolean("stream", stream);
        }

        // System prompt -- written as a single cached text block. The system prompt
        // (project instructions, file tree, tool summaries) is large and stable across
        // a session, so this is the highest-value cache breakpoint.
        writer.WritePropertyName("system");
        writer.WriteStartArray();
        writer.WriteStartObject();
        writer.WriteString("type", "text");
        writer.WriteString("text", request.SystemPrompt);
        WriteCacheControl(writer);
        writer.WriteEndObject();
        writer.WriteEndArray();

        // Messages
        writer.WritePropertyName("messages");
        WriteMessages(writer, request.Messages);

        // Tools
        if (request.Tools is { Count: > 0 })
        {
            writer.WritePropertyName("tools");
            WriteTools(writer, request.Tools);
        }

        writer.WriteEndObject();
        writer.Flush();

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteMessages(Utf8JsonWriter writer, IReadOnlyList<ChatMessage> messages)
    {
        writer.WriteStartArray();
        for (var mi = 0; mi < messages.Count; mi++)
        {
            var msg = messages[mi];
            writer.WriteStartObject();
            writer.WriteString("role", msg.Role);

            writer.WritePropertyName("content");
            writer.WriteStartArray();
            for (var bi = 0; bi < msg.Content.Count; bi++)
            {
                var block = msg.Content[bi];
                writer.WriteStartObject();
                switch (block)
                {
                    case TextBlock tb:
                        writer.WriteString("type", "text");
                        writer.WriteString("text", tb.Text);
                        break;

                    case ToolUseBlock tub:
                        writer.WriteString("type", "tool_use");
                        writer.WriteString("id", tub.Id);
                        writer.WriteString("name", tub.Name);
                        writer.WritePropertyName("input");
                        tub.Input.WriteTo(writer);
                        break;

                    case ToolResultBlock trb:
                        writer.WriteString("type", "tool_result");
                        writer.WriteString("tool_use_id", trb.ToolUseId);
                        writer.WriteString("content", trb.Content);
                        if (trb.IsError)
                            writer.WriteBoolean("is_error", true);
                        break;
                }

                // Cache breakpoint at the tail of the conversation so far. History is
                // append-only (see ConversationHistory), so everything before this
                // point is byte-identical to the previous request and Anthropic can
                // serve it from cache; only the newly appended turn needs reprocessing.
                if (mi == messages.Count - 1 && bi == msg.Content.Count - 1)
                    WriteCacheControl(writer);

                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static void WriteCacheControl(Utf8JsonWriter writer)
    {
        writer.WritePropertyName("cache_control");
        writer.WriteStartObject();
        writer.WriteString("type", "ephemeral");
        writer.WriteEndObject();
    }

    private static void WriteTools(Utf8JsonWriter writer, IReadOnlyList<ToolDefinition> tools)
    {
        writer.WriteStartArray();
        for (var i = 0; i < tools.Count; i++)
        {
            var tool = tools[i];
            writer.WriteStartObject();
            writer.WriteString("name", tool.Name);
            writer.WriteString("description", tool.Description);
            writer.WritePropertyName("input_schema");
            tool.InputSchema.WriteTo(writer);

            // Tool definitions are identical on every request, so cache them too --
            // this is the most stable (and cheapest to keep cached) part of the prompt.
            if (i == tools.Count - 1)
                WriteCacheControl(writer);

            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static IEnumerable<StreamEvent> ParseSseEvent(string eventType, string data)
    {
        var json = JsonDocument.Parse(data).RootElement;

        switch (eventType)
        {
            case "content_block_start":
                var cb = json.GetProperty("content_block");
                var cbType = cb.GetProperty("type").GetString();
                if (cbType == "tool_use")
                {
                    yield return new ToolUseStart(
                        cb.GetProperty("id").GetString()!,
                        cb.GetProperty("name").GetString()!);
                }
                break;

            case "content_block_delta":
                var delta = json.GetProperty("delta");
                var deltaType = delta.GetProperty("type").GetString();
                if (deltaType == "text_delta")
                {
                    yield return new TextDelta(delta.GetProperty("text").GetString()!);
                }
                else if (deltaType == "input_json_delta")
                {
                    yield return new ToolInputDelta(delta.GetProperty("partial_json").GetString()!);
                }
                break;

            case "content_block_stop":
                yield return new ToolUseEnd();
                break;

            case "message_delta":
                var msgDelta = json.GetProperty("delta");
                if (msgDelta.TryGetProperty("stop_reason", out var sr))
                {
                    yield return new StreamDone(sr.GetString()!);
                }
                if (json.TryGetProperty("usage", out var usage))
                {
                    yield return ReadUsage(usage);
                }
                break;

            case "message_start":
                if (json.TryGetProperty("message", out var msg) &&
                    msg.TryGetProperty("usage", out var startUsage))
                {
                    yield return ReadUsage(startUsage);
                }
                break;
        }
    }

    /// <summary>
    /// Reads Anthropic's usage object, including the cache_creation_input_tokens
    /// and cache_read_input_tokens fields that only appear once cache_control
    /// breakpoints are in the request and the model actually hits the cache.
    /// </summary>
    private static UsageInfo ReadUsage(JsonElement usage)
    {
        return new UsageInfo(
            usage.TryGetProperty("input_tokens", out var it) ? GetIntFlexible(it) : 0,
            usage.TryGetProperty("output_tokens", out var ot) ? GetIntFlexible(ot) : 0,
            usage.TryGetProperty("cache_creation_input_tokens", out var cc) ? GetIntFlexible(cc) : 0,
            usage.TryGetProperty("cache_read_input_tokens", out var cr) ? GetIntFlexible(cr) : 0);
    }

    /// <summary>
    /// Reads a JSON numeric element as an int, tolerating providers/proxies that
    /// emit whole numbers with a decimal point (e.g. 12.0). JsonElement.GetInt32()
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

        var raw = element.GetRawText().Trim('"');
        return (int)double.Parse(raw, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static LlmResponse ParseResponse(string json)
    {
        var doc = JsonDocument.Parse(json).RootElement;
        var contentBlocks = new List<ContentBlock>();
        foreach (var block in doc.GetProperty("content").EnumerateArray())
        {
            var type = block.GetProperty("type").GetString();
            switch (type)
            {
                case "text":
                    contentBlocks.Add(new TextBlock { Text = block.GetProperty("text").GetString()! });
                    break;
                case "tool_use":
                    contentBlocks.Add(new ToolUseBlock
                    {
                        Id = block.GetProperty("id").GetString()!,
                        Name = block.GetProperty("name").GetString()!,
                        Input = block.GetProperty("input").Clone()
                    });
                    break;
            }
        }

        var stopReason = doc.GetProperty("stop_reason").GetString()!;
        var usage = doc.GetProperty("usage");

        return new LlmResponse
        {
            Message = new ChatMessage
            {
                Role = MessageRole.Assistant,
                Content = contentBlocks
            },
            StopReason = stopReason,
            InputTokens = GetIntFlexible(usage.GetProperty("input_tokens")),
            OutputTokens = GetIntFlexible(usage.GetProperty("output_tokens")),
            CacheCreationInputTokens = usage.TryGetProperty("cache_creation_input_tokens", out var cc) ? GetIntFlexible(cc) : 0,
            CacheReadInputTokens = usage.TryGetProperty("cache_read_input_tokens", out var cr) ? GetIntFlexible(cr) : 0
        };
    }
}
