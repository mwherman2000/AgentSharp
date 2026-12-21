using System.Net;
using System.Text.Json;
using AgentSharp.Tests.Llm;
using AgentSharpLib.Agent;
using AgentSharpLib.Agent.MultiAgent;
using AgentSharpLib.Llm;
using AgentSharpLib.Output;
using AgentSharpLib.Safety;
using AgentSharpLib.Tools.Implementations;

namespace AgentSharp.Tests.Tools;

public class AnswerEngineToolTests
{
    private static AnswerEngineTool Tool(string body, SessionUsage? usage = null, HttpStatusCode status = HttpStatusCode.OK) =>
        new(new AnthropicClient(new HttpClient(new StubHttpMessageHandler(body, status)), "fake-api-key", "claude-sonnet-5"), usage);

    private static JsonElement Query(string query) => JsonSerializer.SerializeToElement(new { query });

    [Fact]
    public async Task LiveSearch_ReportsEngineModeAnswerAndSources()
    {
        const string body = """
            {
              "content": [
                { "type": "server_tool_use", "id": "s1", "name": "web_search", "input": { "query": "best widget vendors" } },
                { "type": "web_search_tool_result", "tool_use_id": "s1",
                  "content": [{ "type": "web_search_result", "url": "https://example.com/a", "title": "Widget guide" }] },
                { "type": "text", "text": "Acme is " },
                { "type": "text", "text": "often named.",
                  "citations": [{ "type": "web_search_result_location", "url": "https://example.com/a", "title": "Widget guide" }] }
              ],
              "stop_reason": "end_turn",
              "usage": { "input_tokens": 30, "output_tokens": 12 }
            }
            """;
        var usage = new SessionUsage();

        var result = await Tool(body, usage).ExecuteAsync(Query("Who sells widgets?"));

        Assert.False(result.IsError);
        Assert.Contains("Provider: Anthropic API", result.Output);
        Assert.Contains("Model: claude-sonnet-5", result.Output);
        Assert.Contains("Mode: live web search", result.Output);
        Assert.Contains("Acme is often named.", result.Output);
        Assert.Contains("best widget vendors", result.Output);
        Assert.Contains("Widget guide <https://example.com/a>", result.Output);
        Assert.Equal(42, usage.TotalTokens);
    }

    private sealed class Lines : IAgentOutput
    {
        public List<string> Shown { get; } = [];
        public void Info(string message) => Shown.Add(message);
        public void Text(string text) { }
        public void LineBreak() { }
        public void Trace(string text) { }
        public void Warning(string message) { }
        public void Error(string message) { }
        public void TransientError(Exception exception) { }
        public void ToolAutoApproved(string toolName) { }
        public void ToolSkipped(string toolTypeName, string reason) { }
        public void SubAgentStarted(string name, string task, bool inBatch) { }
        public void SubAgentFinished(string name, SubAgentStatus status, bool inBatch) { }
        public void SubAgentBatchStarted(int count, int maxConcurrent) { }
        public void SubAgentBatchFinished(int count) { }
    }

    [Fact]
    public async Task StreamedSearch_ShowsProgress_AndReportsTheSameAnswer()
    {
        string[] events =
        [
            """{"type":"message_start","message":{"usage":{"input_tokens":30,"output_tokens":1}}}""",
            """{"type":"content_block_start","index":0,"content_block":{"type":"server_tool_use","id":"s1","name":"web_search","input":{}}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"input_json_delta","partial_json":"{\"query\":\"widget "}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"input_json_delta","partial_json":"vendors\"}"}}""",
            """{"type":"content_block_stop","index":0}""",
            """{"type":"content_block_start","index":1,"content_block":{"type":"web_search_tool_result","tool_use_id":"s1","content":[{"type":"web_search_result","url":"https://example.com/a","title":"Widget guide"}]}}""",
            """{"type":"content_block_stop","index":1}""",
            """{"type":"content_block_start","index":2,"content_block":{"type":"text","text":""}}""",
            """{"type":"content_block_delta","index":2,"delta":{"type":"citations_delta","citation":{"url":"https://example.com/a","title":"Widget guide"}}}""",
            """{"type":"content_block_delta","index":2,"delta":{"type":"text_delta","text":"Acme is\noften "}}""",
            """{"type":"content_block_delta","index":2,"delta":{"type":"text_delta","text":"named."}}""",
            """{"type":"content_block_stop","index":2}""",
            """{"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":12}}""",
            """{"type":"message_stop"}""",
        ];
        var handler = new StubHttpMessageHandler(string.Concat(events.Select(e => $"data: {e}\n\n")));
        var usage = new SessionUsage();
        var output = new Lines();
        var client = new AnthropicClient(new HttpClient(handler), "fake-api-key", "claude-sonnet-5");

        var result = await new AnswerEngineTool(client, usage, output).ExecuteAsync(Query("Who sells widgets?"));

        Assert.False(result.IsError);
        Assert.Contains("Mode: live web search", result.Output);
        Assert.Contains("often named.", result.Output);
        Assert.Contains("Widget guide <https://example.com/a>", result.Output);
        Assert.Equal(42, usage.TotalTokens);
        Assert.Equal(["Searching: widget vendors", "  1 results", "    - Widget guide <https://example.com/a>", "| Acme is", "| often named."], output.Shown[1..^1]);
    }

    [Fact]
    public async Task CutOffStream_IsAnError()
    {
        var client = new AnthropicClient(new HttpClient(new StubHttpMessageHandler(
            "data: {\"type\":\"message_start\",\"message\":{}}\n\n")), "fake-api-key", "claude-sonnet-5");

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new AnswerEngineTool(client, output: new Lines()).ExecuteAsync(Query("Who sells widgets?")));
    }

    [Fact]
    public async Task FailedSearch_IsLabelledModelKnowledgeOnly()
    {
        const string body = """
            {
              "content": [
                { "type": "web_search_tool_result", "tool_use_id": "s1",
                  "content": { "type": "web_search_tool_result_error", "error_code": "unavailable" } },
                { "type": "text", "text": "From memory: Acme." }
              ],
              "stop_reason": "end_turn",
              "usage": { "input_tokens": 1, "output_tokens": 1 }
            }
            """;

        var result = await Tool(body).ExecuteAsync(Query("Who sells widgets?"));

        Assert.Contains("Mode: model knowledge only (web search failed: unavailable)", result.Output);
    }

    private static (AnswerEngineTool Tool, StubHttpMessageHandler Handler) Compatible(
        string body, string baseUrl, string provider, SessionUsage? usage = null)
    {
        var handler = new StubHttpMessageHandler(body);
        var client = new OpenAiCompatibleClient(new HttpClient(handler), "fake-api-key", "some-model", baseUrl, provider);
        return (new AnswerEngineTool(client, usage), handler);
    }

    private const string ChatReply = """
        { "choices": [{ "message": { "role": "assistant", "content": "Acme." }, "finish_reason": "stop" }],
          "usage": { "prompt_tokens": 3, "completion_tokens": 2 } }
        """;

    [Theory]
    [InlineData("https://api.openai.com/v1", "OpenAI")]
    [InlineData("https://api.x.ai/v1", "Grok")]
    public async Task OpenAiAndXai_SearchThroughTheResponsesApi(string baseUrl, string provider)
    {
        var usage = new SessionUsage();
        var (tool, handler) = Compatible("""
            {
              "status": "completed",
              "output": [
                { "type": "web_search_call", "status": "completed",
                  "action": { "type": "search", "query": "widget vendors",
                              "sources": [{ "type": "url", "url": "https://example.com/b" }] } },
                { "type": "message", "content": [{ "type": "output_text", "text": "Acme leads.",
                  "annotations": [{ "type": "url_citation", "url": "https://example.com/a", "title": "1" }] }] }
              ],
              "usage": { "input_tokens": 20, "output_tokens": 5, "input_tokens_details": { "cached_tokens": 8 } }
            }
            """, baseUrl, provider, usage);

        var result = await tool.ExecuteAsync(Query("Who sells widgets?"));

        Assert.Equal($"{baseUrl}/responses", handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal("fake-api-key", handler.LastRequest.Headers.Authorization!.Parameter);
        Assert.Contains($"Provider: {provider} API", result.Output);
        Assert.Contains("Mode: live web search", result.Output);
        Assert.Contains("Acme leads.", result.Output);
        Assert.Contains("widget vendors", result.Output);
        Assert.Contains("<https://example.com/a>", result.Output);
        Assert.Contains("<https://example.com/b>", result.Output);
        Assert.Equal(25, usage.TotalTokens);
    }

    [Fact]
    public async Task Gemini_UsesGoogleSearchOnTheNativeEndpoint_WithItsOwnKeyHeader()
    {
        var (tool, handler) = Compatible("""
            {
              "candidates": [{
                "content": { "parts": [{ "text": "Acme leads." }] }, "finishReason": "STOP",
                "groundingMetadata": {
                  "webSearchQueries": ["widget vendors"],
                  "groundingChunks": [{ "web": { "uri": "https://example.com/a", "title": "example.com" } }],
                  "groundingSupports": [{ "groundingChunkIndices": [0] }]
                }
              }],
              "usageMetadata": { "promptTokenCount": 4, "candidatesTokenCount": 3 }
            }
            """, "https://generativelanguage.googleapis.com/v1beta/openai", "Gemini");

        var result = await tool.ExecuteAsync(Query("Who sells widgets?"));

        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/some-model:generateContent",
            handler.LastRequest!.RequestUri!.ToString());
        Assert.Null(handler.LastRequest.Headers.Authorization);
        Assert.Equal("fake-api-key", handler.LastRequest.Headers.GetValues("x-goog-api-key").Single());
        Assert.Contains("Mode: live web search", result.Output);
        Assert.Contains("Sources cited", result.Output);
        Assert.Contains("example.com <https://example.com/a>", result.Output);
    }

    [Fact]
    public async Task Ollama_WithASearchKey_SearchesThenAsksTheLocalModel()
    {
        // One stub serves both calls: the search reads "results", the chat reads "choices".
        var handler = new StubHttpMessageHandler("""
            { "results": [{ "title": "Widget guide", "url": "https://example.com/a", "content": "Acme." }],
              "choices": [{ "message": { "role": "assistant", "content": "Acme." }, "finish_reason": "stop" }],
              "usage": { "prompt_tokens": 3, "completion_tokens": 2 } }
            """);
        var client = new OpenAiCompatibleClient(new HttpClient(handler), "ollama", "local", "http://localhost:11434/v1", "Ollama")
        {
            OllamaSearchApiKey = "search-key"
        };

        var result = await new AnswerEngineTool(client).ExecuteAsync(Query("Who sells widgets?"));

        Assert.Contains("Mode: live web search (ollama.com search", result.Output);
        Assert.Contains("Widget guide <https://example.com/a>", result.Output);
        Assert.Equal("localhost", handler.LastRequest!.RequestUri!.Host);
        Assert.Equal("ollama", handler.LastRequest.Headers.Authorization!.Parameter); // the search key stays at ollama.com
    }

    [Theory]
    [InlineData("http://localhost:11434/v1", "Ollama", "OLLAMA_API_KEY")]
    [InlineData("https://llm.example.com/v1", "custom", "this provider's client has no web search")]
    public async Task WithoutWebSearch_AnswersFromModelKnowledge_AndSaysWhy(string baseUrl, string provider, string reason)
    {
        var (tool, handler) = Compatible(ChatReply, baseUrl, provider);

        var result = await tool.ExecuteAsync(Query("Who sells widgets?"));

        Assert.False(result.IsError);
        Assert.EndsWith("/chat/completions", handler.LastRequest!.RequestUri!.AbsolutePath);
        Assert.Contains("Mode: model knowledge only (", result.Output);
        Assert.Contains(reason, result.Output);
        Assert.Contains("Acme.", result.Output);
    }

    [Fact]
    public async Task ServerError_IsNotHiddenByAFallback()
    {
        var tool = Tool("overloaded", status: HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<HttpRequestException>(() => tool.ExecuteAsync(Query("Who sells widgets?")));
    }

    [Theory]
    [InlineData("claude-sonnet-5", "web_search_20260209")]
    [InlineData("claude-opus-5-5", "web_search_20260209")]
    [InlineData("claude-sonnet-4-20250514", "web_search_20250305")]
    [InlineData("claude-haiku-4-5", "web_search_20250305")]
    public void SearchToolType_DependsOnTheModel(string model, string expected) =>
        Assert.Equal(expected, AnthropicClient.WebSearchToolType(model));

    private sealed class CountingPrompt : IApprovalPrompt
    {
        public List<ApprovalRequest> Requests { get; } = [];
        public Task<ApprovalResult> PromptAsync(ApprovalRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(ApprovalResult.AlwaysAllow);
        }
    }

    [Fact]
    public async Task EveryUseIsApproved_EvenAfterAnAlwaysAnswer()
    {
        var prompt = new CountingPrompt();
        var gate = new ApprovalGate(prompt);
        var tool = Tool("{}");

        Assert.True(await gate.CheckApprovalAsync(tool, "first"));
        Assert.True(await gate.CheckApprovalAsync(tool, "second"));

        Assert.Equal(2, prompt.Requests.Count);
        Assert.All(prompt.Requests, r => Assert.False(r.OfferAlways));
    }

    [Fact]
    public async Task WithNoOneToAsk_ItIsDenied() =>
        Assert.False(await new ApprovalGate().CheckApprovalAsync(Tool("{}"), "query"));

    [Fact]
    public void OnlyAndyClaudaiConnieFedAndFrChowMayUseIt() => Assert.Equal(["andy", "claudai", "connie", "fed", "fr-chow"], Tool("{}").OnlyPersonas);
}
