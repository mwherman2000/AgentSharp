using AgentSharpLib.Tools.Implementations;

namespace AgentSharp.Tests.Tools;

public class WebSearchToolTests
{
    private sealed class Handler(int timeouts) : HttpMessageHandler
    {
        private int _calls, _running;
        public int Calls => _calls;
        public int MostAtOnce { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var running = Interlocked.Increment(ref _running);
            lock (this) MostAtOnce = Math.Max(MostAtOnce, running);
            try
            {
                if (Interlocked.Increment(ref _calls) <= timeouts) throw new TaskCanceledException();
                await Task.Delay(30, ct);
                return new HttpResponseMessage { Content = new StringContent("<html></html>") };
            }
            finally { Interlocked.Decrement(ref _running); }
        }
    }

    private static WebSearchTool Tool(Handler handler) => new(new HttpClient(handler), () => TimeSpan.Zero);

    private static System.Text.Json.JsonElement Query() =>
        System.Text.Json.JsonSerializer.SerializeToElement(new { query = "widgets" });

    [Theory]
    [InlineData(1, true, 2)]
    [InlineData(2, false, 2)]
    public async Task ATimedOutSearch_IsRetriedOnce(int timeouts, bool succeeds, int calls)
    {
        var handler = new Handler(timeouts);

        var result = await Tool(handler).ExecuteAsync(Query());

        Assert.Equal(succeeds, !result.IsError);
        Assert.Equal(calls, handler.Calls);
    }

    private sealed class Answers(System.Net.HttpStatusCode? status, string body) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (status is null) await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(status!.Value) { Content = new StringContent(body) };
        }
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.OK, "<div class=\"result__body\"><a class=\"result__a\" href=\"https://example.com\">Time</a></div>", null)]
    [InlineData(System.Net.HttpStatusCode.OK, "<html>home page</html>", "the test query returned no results")]
    [InlineData(System.Net.HttpStatusCode.Forbidden, "", "it answered with HTTP 403")]
    [InlineData(null, "", "no answer in 0.1s")]
    public async Task TheStartupCheck_ReportsOnlyAProblem(System.Net.HttpStatusCode? status, string body, string? problem)
    {
        var http = new HttpClient(new Answers(status, body));

        var result = await WebSearchTool.CheckSearchAsync(http, TimeSpan.FromSeconds(status is null ? 0.1 : 30), CancellationToken.None);

        Assert.Equal(problem, result?.Replace(',', '.'));
    }

    [Fact]
    public async Task OnlyAFewSearchesRunAtOnce()
    {
        var handler = new Handler(0);
        var tool = Tool(handler);

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => tool.ExecuteAsync(Query())));

        Assert.Equal(10, handler.Calls);
        Assert.True(handler.MostAtOnce <= WebSearchTool.MaxConcurrentSearches);
    }

    [Fact]
    public void ResolveRealUrl_UnwrapsDuckDuckGoRedirect()
    {
        var href = "//duckduckgo.com/l/?uddg=https%3A%2F%2Fwww.example.com%2Fpage&rut=abc123";

        var url = WebSearchTool.ResolveRealUrl(href);

        Assert.Equal("https://www.example.com/page", url);
    }

    [Fact]
    public void ResolveRealUrl_HandlesRedirectWithNoTrailingParams()
    {
        var href = "//duckduckgo.com/l/?uddg=https%3A%2F%2Fwww.example.com%2Fpage";

        var url = WebSearchTool.ResolveRealUrl(href);

        Assert.Equal("https://www.example.com/page", url);
    }

    [Fact]
    public void ResolveRealUrl_PassesThroughAlreadyDirectUrl()
    {
        var url = WebSearchTool.ResolveRealUrl("https://www.example.com/direct");

        Assert.Equal("https://www.example.com/direct", url);
    }

    [Fact]
    public void ResolveRealUrl_AddsSchemeToProtocolRelativeUrl()
    {
        var url = WebSearchTool.ResolveRealUrl("//www.example.com/direct");

        Assert.Equal("https://www.example.com/direct", url);
    }

    [Fact]
    public void ResolveRealUrl_RejectsNonHttpScheme()
    {
        var url = WebSearchTool.ResolveRealUrl("javascript:alert(1)");

        Assert.Null(url);
    }

    [Fact]
    public async Task ParseResultsAsync_ExtractsTitleUrlAndSnippet()
    {
        const string html = """
            <div class="results">
              <div class="result results_links results_links_deep web-result">
                <div class="links_main links_deep result__body">
                  <h2 class="result__title">
                    <a rel="nofollow" class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fwww.fda.gov%2Fsome-real-page&amp;rut=x">FDA: Some Real Page</a>
                  </h2>
                  <a class="result__snippet" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fwww.fda.gov%2Fsome-real-page">A snippet describing the page.</a>
                </div>
              </div>
            </div>
            """;

        var results = await WebSearchTool.ParseResultsAsync(html, default);

        var result = Assert.Single(results);
        Assert.Equal("FDA: Some Real Page", result.Title);
        Assert.Equal("https://www.fda.gov/some-real-page", result.Url);
        Assert.Equal("A snippet describing the page.", result.Snippet);
    }

    [Fact]
    public async Task ParseResultsAsync_ReturnsEmptyListWhenNoResults()
    {
        const string html = "<div class=\"results\"><div class=\"no-results\">No results.</div></div>";

        var results = await WebSearchTool.ParseResultsAsync(html, default);

        Assert.Empty(results);
    }

    [Fact]
    public async Task ParseResultsAsync_SkipsResultWithNoHref()
    {
        const string html = """
            <div class="result__body">
              <h2 class="result__title"><a class="result__a">Title With No Link</a></h2>
            </div>
            """;

        var results = await WebSearchTool.ParseResultsAsync(html, default);

        Assert.Empty(results);
    }
}
