using System.Net;
using System.Text.Json;
using AgentSharp.Tests.Llm;
using AgentSharpLib.Agent;
using AgentSharpLib.Llm;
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

    [Fact]
    public async Task ClientWithoutWebSearch_AnswersFromModelKnowledge_InAFreshContext()
    {
        var client = new OpenAiCompatibleClient(new HttpClient(new StubHttpMessageHandler("""
            { "choices": [{ "message": { "role": "assistant", "content": "Acme." }, "finish_reason": "stop" }],
              "usage": { "prompt_tokens": 3, "completion_tokens": 2 } }
            """)), "fake-api-key", "gpt-4o");

        var result = await new AnswerEngineTool(client).ExecuteAsync(Query("Who sells widgets?"));

        Assert.False(result.IsError);
        Assert.Contains("Mode: model knowledge only (this provider's client has no web search)", result.Output);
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

    [Fact]
    public void OnlyAndyMayUseIt() => Assert.Equal(["andy"], Tool("{}").OnlyPersonas);
}
