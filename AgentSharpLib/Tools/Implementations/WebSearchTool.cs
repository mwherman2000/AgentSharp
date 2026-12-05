using System.Net;
using System.Text.Json;
using AngleSharp;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>
/// Searches the web via DuckDuckGo's HTML endpoint (no API key required) and
/// returns a list of (title, url, snippet) results. Exists so the model has a
/// way to discover a real URL before calling web_fetch -- without this, a
/// research task that needs a citation (e.g. "the FDA's approval notice for
/// X") has no option but to type a URL from memory, pattern-matching the
/// target site's typical slug conventions. That reliably produces plausible-
/// looking but wrong URLs (right domain, right style, wrong/nonexistent
/// path), which show up as a wall of 404s rather than a usable citation.
/// </summary>
public class WebSearchTool : ToolBase
{
    private static readonly HttpClient SharedHttp = SafeHttpClientFactory.Create(TimeSpan.FromSeconds(15));

    internal const int MaxConcurrentSearches = 3;

    // Static, so the limit covers every agent: parallel sub-agents searching all at once get throttled.
    private static readonly SemaphoreSlim Searches = new(MaxConcurrentSearches);

    private readonly HttpClient _http;
    private readonly Func<TimeSpan> _retryDelay;

    // Random, so agents whose searches timed out together do not retry together.
    public WebSearchTool() : this(SharedHttp, () => TimeSpan.FromMilliseconds(Random.Shared.Next(1000, 3001))) { }

    /// <summary>For tests: another transport and delay.</summary>
    internal WebSearchTool(HttpClient http, Func<TimeSpan> retryDelay)
    {
        _http = http;
        _retryDelay = retryDelay;
    }

    /// <summary>
    /// A quick test that DuckDuckGo searches, for the apps to run when a conversation starts. It runs a real query,
    /// because a page that loads does not show that queries execute. Null if results came back; otherwise what went wrong.
    /// </summary>
    public static Task<string?> CheckSearchAsync(CancellationToken ct = default) =>
        CheckSearchAsync(SharedHttp, CheckTimeout, ct);

    /// <summary>How long <see cref="CheckSearchAsync(CancellationToken)"/> waits before giving up.</summary>
    public static TimeSpan CheckTimeout { get; } = TimeSpan.FromSeconds(15);

    internal static async Task<string?> CheckSearchAsync(HttpClient http, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            using var response = await http.GetAsync("https://html.duckduckgo.com/html/?q=what+time+is+it", limit.Token);
            // 202, 403 and 429 are how it turns away automated traffic.
            var status = (int)response.StatusCode;
            if (status is not 200) return $"it answered with HTTP {status}";
            var results = await ParseResultsAsync(await response.Content.ReadAsStringAsync(limit.Token), limit.Token);
            return results.Count == 0 ? "the test query returned no results" : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return $"no answer in {timeout.TotalSeconds:0.#}s";
        }
        catch (HttpRequestException ex)
        {
            return ex.Message;
        }
    }

    public override string Name => "web_search";
    public override string Description =>
        "Search the web and return a list of results (title, url, snippet). " +
        "Use this to find a real, current URL before calling web_fetch -- " +
        "never type a URL from memory/pattern-guessing (e.g. a plausible-" +
        "looking FDA or news-site slug), since that reliably produces " +
        "404s or the wrong page. Follow up on a promising result with " +
        "web_fetch to read its actual content.";
    public override ToolRiskLevel RiskLevel => ToolRiskLevel.ReadOnly;

    protected override JsonElement BuildInputSchema() => SchemaFrom(new
    {
        type = "object",
        properties = new
        {
            query = new { type = "string",
                description = "The search query" },
            max_results = new { type = "integer",
                description = "Max number of results to return. Default: 10, max: 20." }
        },
        required = new[] { "query" }
    });

    public override async Task<ToolResult> ExecuteAsync(
        JsonElement input, CancellationToken ct = default)
    {
        var query = GetRequiredString(input, "query");
        var maxResults = Math.Clamp(GetOptionalInt(input, "max_results", 10), 1, 20);

        var searchUrl = $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(query)}";

        string html;
        try
        {
            try
            {
                html = await FetchAsync(searchUrl, ct);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                await Task.Delay(_retryDelay(), ct); // outside the limit, so others can search meanwhile
                html = await FetchAsync(searchUrl, ct);
            }
        }
        catch (HttpRequestException ex)
        {
            return ToolResult.Error($"HTTP error: {ex.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return ToolResult.Error("Request timed out (15s), twice.");
        }

        var results = await ParseResultsAsync(html, ct);

        if (results.Count == 0)
            return ToolResult.Success(
                $"No results found for query: '{query}'. Try a different phrasing, or the " +
                "search provider may be rate-limiting -- do not fall back to a guessed URL.");

        var lines = new List<string> { $"Results for '{query}':", "" };
        var i = 0;
        foreach (var (title, url, snippet) in results.Take(maxResults))
        {
            i++;
            lines.Add($"{i}. {title}");
            lines.Add($"   {url}");
            if (!string.IsNullOrWhiteSpace(snippet))
                lines.Add($"   {snippet}");
            lines.Add("");
        }

        return ToolResult.Success(string.Join('\n', lines).TrimEnd());
    }

    // Waiting for a turn does not count against the request's 15s timeout.
    private async Task<string> FetchAsync(string url, CancellationToken ct)
    {
        await Searches.WaitAsync(ct);
        try
        {
            using var response = await _http.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(ct);
        }
        finally
        {
            Searches.Release();
        }
    }

    internal static async Task<List<(string Title, string Url, string Snippet)>> ParseResultsAsync(
        string html, CancellationToken ct)
    {
        var browsingContext = BrowsingContext.New(AngleSharp.Configuration.Default);
        var document = await browsingContext.OpenAsync(req => req.Content(html), ct);

        var results = new List<(string, string, string)>();
        foreach (var body in document.QuerySelectorAll(".result__body"))
        {
            var titleAnchor = body.QuerySelector("a.result__a");
            var href = titleAnchor?.GetAttribute("href");
            if (titleAnchor is null || string.IsNullOrWhiteSpace(href))
                continue;

            var url = ResolveRealUrl(href);
            if (url is null)
                continue;

            var title = WebUtility.HtmlDecode(titleAnchor.TextContent?.Trim() ?? "");
            var snippet = WebUtility.HtmlDecode(body.QuerySelector(".result__snippet")?.TextContent?.Trim() ?? "");
            results.Add((title, url, snippet));
        }

        return results;
    }

    /// <summary>
    /// DuckDuckGo's HTML endpoint wraps every result link in its own redirect
    /// (`//duckduckgo.com/l/?uddg=&lt;encoded target&gt;&amp;rut=...`) rather than
    /// linking directly to the target -- this unwraps that so callers get the
    /// real destination URL, not a duckduckgo.com link.
    /// </summary>
    internal static string? ResolveRealUrl(string href)
    {
        var uddgIndex = href.IndexOf("uddg=", StringComparison.Ordinal);
        if (uddgIndex >= 0)
        {
            var start = uddgIndex + "uddg=".Length;
            var end = href.IndexOf('&', start);
            var encoded = end >= 0 ? href[start..end] : href[start..];
            var decoded = WebUtility.UrlDecode(encoded);
            return Uri.TryCreate(decoded, UriKind.Absolute, out var u) && u.Scheme is "http" or "https"
                ? decoded
                : null;
        }

        var normalized = href.StartsWith("//", StringComparison.Ordinal) ? "https:" + href : href;
        return Uri.TryCreate(normalized, UriKind.Absolute, out var direct) && direct.Scheme is "http" or "https"
            ? normalized
            : null;
    }
}
