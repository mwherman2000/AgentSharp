using System.Text;
using System.Text.Json;

namespace AgentSharpLib.Llm;

/// <summary>
/// Web search for the providers behind this client. "OpenAI-compatible" covers chat only; each provider searches its
/// own way, so the choice is made by the host the client points at. A custom endpoint has no search.
/// <list type="bullet">
/// <item>OpenAI and xAI: the <c>web_search</c> tool of their Responses API.</item>
/// <item>Gemini: Google Search grounding on the native generateContent API.</item>
/// <item>Ollama: ollama.com's hosted search (needs OLLAMA_API_KEY); the results are then given to the local model.</item>
/// </list>
/// </summary>
public partial class OpenAiCompatibleClient
{
    private const string OllamaSearchUrl = "https://ollama.com/api/web_search";
    private const int OllamaMaxResults = 5;
    /// <summary>Local models often run with a small context window, so each result is cut to this length.</summary>
    private const int OllamaMaxResultChars = 2000;

    /// <summary>API key for ollama.com's web search. Ollama only.</summary>
    public string? OllamaSearchApiKey { get; init; }

    public string WebSearchUnavailableReason => _providerName == "Ollama"
        ? "Ollama web search needs the OLLAMA_API_KEY environment variable"
        : "this provider's client has no web search";

    public async Task<WebSearchAnswer?> AskWithWebSearchAsync(
        string systemPrompt, string question, int maxTokens, CancellationToken ct = default,
        Action<SearchProgress>? onProgress = null) // not streamed here
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(NonStreamingTimeout);

        if (_providerName == "Ollama")
            return string.IsNullOrWhiteSpace(OllamaSearchApiKey)
                ? null
                : await AskOllamaAsync(systemPrompt, question, maxTokens, timeoutCts.Token);

        return Endpoint?.Host switch
        {
            "api.openai.com" => await AskResponsesApiAsync(systemPrompt, question, maxTokens, xai: false, timeoutCts.Token),
            "api.x.ai" => await AskResponsesApiAsync(systemPrompt, question, maxTokens, xai: true, timeoutCts.Token),
            "generativelanguage.googleapis.com" => await AskGeminiAsync(systemPrompt, question, maxTokens, timeoutCts.Token),
            _ => null
        };
    }

    // ---- OpenAI and xAI ----------------------------------------------------------------------------------------

    private async Task<WebSearchAnswer> AskResponsesApiAsync(
        string systemPrompt, string question, int maxTokens, bool xai, CancellationToken ct)
    {
        var body = new Dictionary<string, object>
        {
            ["model"] = _model,
            ["input"] = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = question }
            },
            ["max_output_tokens"] = maxTokens,
            ["tools"] = new object[] { new { type = "web_search" } }
        };
        // OpenAI lists the pages it consulted only when asked.
        if (!xai)
            body["include"] = new[] { "web_search_call.action.sources" };

        using var request = NewPost($"{_baseUrl}/responses", JsonBody(body));
        using var doc = await SendForJsonAsync(request, ct);
        var root = doc.RootElement;

        if (Text(root, "status") == "failed")
            throw new HttpRequestException($"{_providerName} web search response failed: " +
                (root.TryGetProperty("error", out var error) ? error.GetRawText() : "no reason given"));

        var answer = new SearchCollector();
        foreach (var item in Items(root, "output"))
        {
            if (Text(item, "type") == "web_search_call")
            {
                if (Text(item, "status") == "failed")
                    answer.Errors.Add("search call failed");
                if (!item.TryGetProperty("action", out var action)) continue;

                var queries = Items(action, "queries").Select(q => q.GetString() ?? "").ToList();
                if (queries.Count == 0 && Text(action, "query") is { } single)
                    queries.Add(single);
                answer.Queries.AddRange(queries.Where(q => q.Length > 0));
                foreach (var source in Items(action, "sources"))
                    answer.AddRetrieved(Text(source, "url"), null);
            }
            else if (Text(item, "type") == "message")
            {
                foreach (var part in Items(item, "content"))
                {
                    answer.Answer.Append(Text(part, "text"));
                    foreach (var note in Items(part, "annotations"))
                        if (Text(note, "type") == "url_citation")
                            // xAI puts the citation's number where the page title would be.
                            answer.AddCited(Text(note, "url"), xai ? null : Text(note, "title"));
                }
            }
        }

        // A top-level list of every source seen, which xAI documents.
        foreach (var citation in Items(root, "citations"))
            answer.AddRetrieved(citation.ValueKind == JsonValueKind.String ? citation.GetString() : Text(citation, "url"), null);

        var stopReason = "end_turn";
        if (Text(root, "status") == "incomplete")
        {
            var reason = root.TryGetProperty("incomplete_details", out var details) ? Text(details, "reason") : null;
            stopReason = reason is null or "max_output_tokens" ? "max_tokens" : reason;
        }

        int input = 0, output = 0, cached = 0;
        if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            input = Number(usage, "input_tokens");
            output = Number(usage, "output_tokens");
            if (usage.TryGetProperty("input_tokens_details", out var inputDetails))
                cached = Number(inputDetails, "cached_tokens");
        }
        // The cached tokens are part of input_tokens; SessionUsage counts them separately.
        return answer.ToAnswer(stopReason, input - cached, output, cached);
    }

    // ---- Gemini ------------------------------------------------------------------------------------------------

    private async Task<WebSearchAnswer> AskGeminiAsync(
        string systemPrompt, string question, int maxTokens, CancellationToken ct)
    {
        // Google Search is not available on the OpenAI-compatible endpoint, so this uses the native one.
        var nativeBase = _baseUrl.EndsWith("/openai", StringComparison.Ordinal) ? _baseUrl[..^"/openai".Length] : _baseUrl;
        var model = _model.StartsWith("models/", StringComparison.Ordinal) ? _model["models/".Length..] : _model;
        var body = new
        {
            systemInstruction = new { parts = new[] { new { text = systemPrompt } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = question } } } },
            tools = new[] { new { google_search = new { } } },
            generationConfig = new { maxOutputTokens = maxTokens }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{nativeBase}/models/{model}:generateContent")
        {
            Content = JsonBody(body)
        };
        request.Headers.Add("x-goog-api-key", _apiKey);
        using var doc = await SendForJsonAsync(request, ct);
        var root = doc.RootElement;

        var answer = new SearchCollector();
        var candidate = Items(root, "candidates").FirstOrDefault();
        var stopReason = "no candidates";
        if (candidate.ValueKind == JsonValueKind.Object)
        {
            stopReason = Text(candidate, "finishReason") switch
            {
                "MAX_TOKENS" => "max_tokens",
                null or "STOP" => "end_turn",
                var other => other
            };
            if (candidate.TryGetProperty("content", out var content))
                foreach (var part in Items(content, "parts"))
                    if (!(part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True))
                        answer.Answer.Append(Text(part, "text"));

            if (candidate.TryGetProperty("groundingMetadata", out var grounding))
            {
                answer.Queries.AddRange(Items(grounding, "webSearchQueries").Select(q => q.GetString() ?? ""));
                var chunks = Items(grounding, "groundingChunks").ToList();
                foreach (var chunk in chunks)
                    if (chunk.TryGetProperty("web", out var web))
                        answer.AddRetrieved(Text(web, "uri"), Text(web, "title"));
                foreach (var support in Items(grounding, "groundingSupports"))
                    foreach (var index in Items(support, "groundingChunkIndices"))
                        if (index.TryGetInt32(out var i) && i >= 0 && i < chunks.Count
                            && chunks[i].TryGetProperty("web", out var web))
                            answer.AddCited(Text(web, "uri"), Text(web, "title"));
            }
        }

        int input = 0, output = 0, cached = 0;
        if (root.TryGetProperty("usageMetadata", out var usage))
        {
            input = Number(usage, "promptTokenCount");
            output = Number(usage, "candidatesTokenCount") + Number(usage, "thoughtsTokenCount");
            cached = Number(usage, "cachedContentTokenCount");
        }
        return answer.ToAnswer(stopReason, input - cached, output, cached);
    }

    // ---- Ollama ------------------------------------------------------------------------------------------------

    /// <summary>The local model cannot search, so the question is searched as written on ollama.com and the model
    /// answers from the results. Note that this sends the question off the machine.</summary>
    private async Task<WebSearchAnswer> AskOllamaAsync(
        string systemPrompt, string question, int maxTokens, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, OllamaSearchUrl)
        {
            Content = JsonBody(new { query = question, max_results = OllamaMaxResults })
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", OllamaSearchApiKey);
        using var doc = await SendForJsonAsync(request, ct);

        var answer = new SearchCollector();
        answer.Queries.Add(question);
        var prompt = new StringBuilder("Web search results:\n");
        foreach (var result in Items(doc.RootElement, "results"))
        {
            var url = Text(result, "url");
            var title = Text(result, "title");
            var content = Text(result, "content") ?? "";
            if (content.Length > OllamaMaxResultChars)
                content = content[..OllamaMaxResultChars];
            answer.AddRetrieved(url, title);
            prompt.Append($"\n{title} <{url}>\n{content}\n");
        }
        prompt.Append($"\nUsing these results where they are relevant, answer this question:\n{question}");

        var response = await SendAsync(new LlmRequest
        {
            SystemPrompt = systemPrompt,
            Messages = [ChatMessage.UserText(answer.Retrieved.Count > 0 ? prompt.ToString() : question)],
            MaxTokens = maxTokens
        }, ct);
        answer.Answer.Append(response.Message.GetText());

        return answer.ToAnswer(response.StopReason, response.InputTokens, response.OutputTokens,
            response.CacheReadInputTokens) with
        {
            Method = "ollama.com search of the query as written, results given to the local model"
        };
    }

    // ---- Shared ------------------------------------------------------------------------------------------------

    private static StringContent JsonBody(object body) =>
        new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private async Task<JsonDocument> SendForJsonAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await _http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number ? (int)value.GetDouble() : 0;

    private static IEnumerable<JsonElement> Items(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : Enumerable.Empty<JsonElement>();

    private sealed class SearchCollector
    {
        public StringBuilder Answer { get; } = new();
        public List<string> Queries { get; } = [];
        public List<string> Errors { get; } = [];
        public Dictionary<string, WebSource> Cited { get; } = [];
        public Dictionary<string, WebSource> Retrieved { get; } = [];

        public void AddCited(string? url, string? title) => Add(Cited, url, title);
        public void AddRetrieved(string? url, string? title) => Add(Retrieved, url, title);

        private static void Add(Dictionary<string, WebSource> sources, string? url, string? title)
        {
            if (!string.IsNullOrEmpty(url))
                sources.TryAdd(url, new WebSource(url, title ?? ""));
        }

        public WebSearchAnswer ToAnswer(string stopReason, int input, int output, int cacheRead) => new()
        {
            Text = Answer.ToString(),
            SearchQueries = Queries,
            Cited = Cited.Values.ToList(),
            Retrieved = Retrieved.Values.ToList(),
            SearchErrors = Errors,
            StopReason = stopReason,
            InputTokens = input,
            OutputTokens = output,
            CacheReadInputTokens = cacheRead
        };
    }
}
