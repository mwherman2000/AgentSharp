using System.Text.Json;
using AgentSharpLib.Tools;
using AgentSharpLib.Tools.Implementations;

namespace AgentSharp.Tests.Tools;

public class ReadFileToolTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ReadFileTool _tool;

    public ReadFileToolTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "agentsharp_test_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
        _tool = new ReadFileTool();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    [Fact]
    public async Task ReadsFile_WithLineNumbers()
    {
        var filePath = Path.Combine(_tempDir, "test.txt");
        await File.WriteAllTextAsync(filePath, "line 1\nline 2\nline 3");

        var input = JsonDocument.Parse($$$"""{"path": "{{{filePath.Replace("\\", "\\\\")}}}"}""").RootElement;
        var result = await _tool.ExecuteAsync(input);

        Assert.False(result.IsError);
        Assert.Contains("1\tline 1", result.Output);
        Assert.Contains("2\tline 2", result.Output);
        Assert.Contains("3\tline 3", result.Output);
    }

    [Fact]
    public async Task ReturnsError_WhenFileNotFound()
    {
        var input = JsonDocument.Parse("""{"path": "/nonexistent/file.txt"}""").RootElement;
        var result = await _tool.ExecuteAsync(input);

        Assert.True(result.IsError);
        Assert.Contains("File not found", result.Output);
    }

    [Fact]
    public async Task NotFound_OnRelativePathWhoseParentExists_ListsContents_AndOmitsCdWarning()
    {
        // A relative miss whose directory *does* resolve is a wrong filename, not a
        // wrong working directory -- the "a shell command that cd's..." note would
        // just send the model chasing path prefixes it doesn't need to.
        var subName = "agentsharp_fnf_" + Guid.NewGuid().ToString("N")[..8];
        var subDir = Path.Combine(Directory.GetCurrentDirectory(), subName);
        Directory.CreateDirectory(subDir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(subDir, "sibling.txt"), "x");

            var input = JsonDocument.Parse($$"""{"path": "{{subName}}/missing.md"}""").RootElement;
            var result = await _tool.ExecuteAsync(input);

            Assert.True(result.IsError);
            Assert.Contains("File not found", result.Output);
            Assert.DoesNotContain("cd's into a subdirectory", result.Output);
            Assert.Contains("sibling.txt", result.Output);
            Assert.Contains("missing file", result.Output);
        }
        finally
        {
            Directory.Delete(subDir, true);
        }
    }

    [Fact]
    public async Task NotFound_OnRelativePathWhoseParentIsAlsoMissing_KeepsCdWarning()
    {
        var missing = "agentsharp_nope_" + Guid.NewGuid().ToString("N")[..8] + "/missing.md";
        var input = JsonDocument.Parse($$"""{"path": "{{missing}}"}""").RootElement;
        var result = await _tool.ExecuteAsync(input);

        Assert.True(result.IsError);
        Assert.Contains("cd's into a subdirectory", result.Output);
    }

    [Fact]
    public async Task NotFound_OnAbsolutePath_AddsNoResolutionNote()
    {
        var input = JsonDocument.Parse($$"""{"path": "{{Path.Combine(_tempDir, "missing.txt").Replace("\\", "\\\\")}}"}""").RootElement;
        var result = await _tool.ExecuteAsync(input);

        Assert.True(result.IsError);
        Assert.DoesNotContain("cd's into a subdirectory", result.Output);
        Assert.DoesNotContain("resolved to", result.Output);
    }

    [Fact]
    public async Task RespectsOffset_AndLimit()
    {
        var filePath = Path.Combine(_tempDir, "big.txt");
        var lines = Enumerable.Range(1, 100).Select(i => $"line {i}");
        await File.WriteAllLinesAsync(filePath, lines);

        var input = JsonDocument.Parse(
            $$$"""{"path": "{{{filePath.Replace("\\", "\\\\")}}}", "offset": 10, "limit": 5}""").RootElement;
        var result = await _tool.ExecuteAsync(input);

        Assert.False(result.IsError);
        Assert.Contains("11\tline 11", result.Output);
        Assert.Contains("15\tline 15", result.Output);
        Assert.DoesNotContain("16\t", result.Output);
    }

    private const string NoisyPage =
        "<html><head><script>var junk = 'SCRIPTNOISE';</script></head><body><h1>Real Heading</h1><p>Real content.</p></body></html>";

    private async Task<ToolResult> ReadAsync(string filePath, string extra = "")
    {
        var input = JsonDocument.Parse($$$"""{"path": "{{{filePath.Replace("\\", "\\\\")}}}"{{{extra}}}}""").RootElement;
        return await _tool.ExecuteAsync(input);
    }

    [Fact]
    public async Task Html_WithSavedFromUrlComment_IsConvertedToMarkdown()
    {
        var filePath = Path.Combine(_tempDir, "page.html");
        await File.WriteAllTextAsync(filePath, "<!DOCTYPE html>\n<!-- saved from url=(0027)https://example.com/profile -->\n" + NoisyPage);

        var result = await ReadAsync(filePath);

        Assert.False(result.IsError);
        Assert.Contains("Real Heading", result.Output);
        Assert.DoesNotContain("SCRIPTNOISE", result.Output);
        Assert.Contains("saved from url", result.Output);
        Assert.Contains("https://example.com/profile", result.Output);
    }

    [Fact]
    public async Task Html_WithRealChromeHeader_IsConverted()
    {
        // Verbatim from a Chrome "Save as" of a LinkedIn profile.
        var filePath = Path.Combine(_tempDir, "Danny Allen Fieldberg _ LinkedIn.html");
        await File.WriteAllTextAsync(filePath,
            "<!-- saved from url=(0058)https://www.linkedin.com/in/danny-allen-fieldberg-a7a3736/ -->\n" + NoisyPage);

        var result = await ReadAsync(filePath);

        Assert.DoesNotContain("SCRIPTNOISE", result.Output);
        Assert.Contains("https://www.linkedin.com/in/danny-allen-fieldberg-a7a3736/", result.Output);
    }

    [Fact]
    public async Task SavedHtml_DropsTemplateContents_WhereLinkedInKeepsItsStylesheets()
    {
        var filePath = Path.Combine(_tempDir, "profile.html");
        await File.WriteAllTextAsync(filePath,
            "<!-- saved from url=(0058)https://www.linkedin.com/in/danny-allen-fieldberg-a7a3736/ -->\n" +
            "<html><body><h1>Real Heading</h1><template><style>.TEMPLATECSS{color:red}</style><p>TEMPLATEBODY</p></template></body></html>");

        var result = await ReadAsync(filePath);

        Assert.Contains("Real Heading", result.Output);
        Assert.DoesNotContain("TEMPLATECSS", result.Output);
        Assert.DoesNotContain("TEMPLATEBODY", result.Output);
    }

    [Fact]
    public async Task Html_WithSingleFileBanner_IsConverted()
    {
        var filePath = Path.Combine(_tempDir, "sf.html");
        await File.WriteAllTextAsync(filePath, "<!DOCTYPE html><!--\n Page saved with SingleFile \n url: https://example.com/x \n-->" + NoisyPage);

        var result = await ReadAsync(filePath);

        Assert.DoesNotContain("SCRIPTNOISE", result.Output);
        Assert.Contains("SingleFile", result.Output);
    }

    [Theory]
    [InlineData("About Us_files")]
    [InlineData("About Us.files")]
    [InlineData("About Us_fichiers")]
    [InlineData("About Us")]
    public async Task Html_WithSiblingResourceFolder_IsConverted(string folder)
    {
        var filePath = Path.Combine(_tempDir, "About Us.html");
        await File.WriteAllTextAsync(filePath, NoisyPage);
        Directory.CreateDirectory(Path.Combine(_tempDir, folder));

        var result = await ReadAsync(filePath);

        Assert.DoesNotContain("SCRIPTNOISE", result.Output);
        Assert.Contains("Real Heading", result.Output);
        Assert.Contains("resource folder", result.Output);
    }

    [Fact]
    public async Task Html_WithoutAnySavedMarker_StaysRaw()
    {
        // An ordinary source page, even next to an unrelated folder.
        var filePath = Path.Combine(_tempDir, "index.html");
        await File.WriteAllTextAsync(filePath, NoisyPage);
        Directory.CreateDirectory(Path.Combine(_tempDir, "assets"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "index2_files"));

        var result = await ReadAsync(filePath);

        Assert.Contains("SCRIPTNOISE", result.Output);
        Assert.Contains("1\t<html>", result.Output);
    }

    [Fact]
    public async Task SavedHtml_WithRawTrue_StaysRaw()
    {
        var filePath = Path.Combine(_tempDir, "page.html");
        await File.WriteAllTextAsync(filePath, "<!-- saved from url=(0027)https://example.com/profile -->\n" + NoisyPage);

        var result = await ReadAsync(filePath, ", \"raw\": true");

        Assert.Contains("SCRIPTNOISE", result.Output);
    }

    [Fact]
    public async Task NonHtml_WithSavedFromUrlText_IsNotConverted()
    {
        var filePath = Path.Combine(_tempDir, "notes.txt");
        await File.WriteAllTextAsync(filePath, "<!-- saved from url=(0027)https://example.com/profile -->\n" + NoisyPage);

        var result = await ReadAsync(filePath);

        Assert.Contains("SCRIPTNOISE", result.Output);
    }

    [Fact]
    public async Task SavedHtml_ImageInFilesFolder_PointsAtTheLocalFile()
    {
        var filePath = Path.Combine(_tempDir, "My Page.html");
        var filesDir = Path.Combine(_tempDir, "My Page_files");
        Directory.CreateDirectory(filesDir);
        await File.WriteAllBytesAsync(Path.Combine(filesDir, "logo one.png"), [1, 2, 3]);
        await File.WriteAllTextAsync(filePath,
            "<!-- saved from url=(0027)https://example.com/profile -->\n" +
            "<p>Hi</p><img src=\"My%20Page_files/logo%20one.png\" alt=\"logo\">" +
            "<img src=\"My Page_files/missing.png\" alt=\"gone\">");

        var result = await ReadAsync(filePath);

        var expected = Path.Combine(filesDir, "logo one.png").Replace('\\', '/');
        Assert.Contains(expected, result.Output);
        Assert.DoesNotContain("example.com/My%20Page_files/logo", result.Output);
        // a relative src with no file on disk still falls back to the original site
        Assert.Contains("https://example.com/My Page_files/missing.png", result.Output);
    }

    private async Task<string> SavedPageWithFramesAsync(string body, params (string name, string html)[] frames)
    {
        var filePath = Path.Combine(_tempDir, "Page.html");
        var filesDir = Path.Combine(_tempDir, "Page_files");
        Directory.CreateDirectory(filesDir);
        foreach (var (name, html) in frames)
            await File.WriteAllTextAsync(Path.Combine(filesDir, name), html);
        await File.WriteAllTextAsync(filePath, "<!-- saved from url=(0027)https://example.com/profile -->\n" + body);
        return (await ReadAsync(filePath)).Output;
    }

    [Fact]
    public async Task SavedHtml_ContentFrame_IsSplicedIn_RecursivelyWithItsImages()
    {
        var output = await SavedPageWithFramesAsync(
            "<p>Parent text</p><iframe src=\"./Page_files/a.html\"></iframe>",
            ("a.html", "<html><body><h2>Frame A reviews</h2><iframe src=\"b.html\"></iframe></body></html>"),
            ("b.html", "<html><body><p>Nested frame B text</p><img src=\"pic.png\" alt=\"pic\"></body></html>"),
            ("pic.png", "x"));

        Assert.Contains("Parent text", output);
        Assert.Contains("Frame A reviews", output);
        Assert.Contains("Nested frame B text", output);
        Assert.Contains("Page_files/pic.png", output);
        Assert.DoesNotContain("not captured", output);
    }

    [Fact]
    public async Task SavedHtml_AdTrackingHiddenAndEmptyFrames_AreDropped_ButEachIsListedWithItsReason()
    {
        var output = await SavedPageWithFramesAsync(
            "<p>Main</p>" +
            "<iframe title=\"advertisement\" src=\"./Page_files/ad1.html\"></iframe>" +
            "<iframe src=\"./Page_files/ads.html\"></iframe>" +
            "<iframe width=\"0\" height=\"0\" src=\"./Page_files/q.html\"></iframe>" +
            "<iframe aria-hidden=\"true\" src=\"./Page_files/h.html\"></iframe>" +
            "<iframe style=\"opacity: 0; z-index: -1\" src=\"./Page_files/o.html\"></iframe>" +
            "<iframe src=\"//www.googletagmanager.com/ns.html?id=GTM-1\"></iframe>" +
            "<iframe src=\"./Page_files/empty.html\"></iframe>",
            ("ad1.html", "<body>BUY NOW promoted AD1</body>"),
            ("ads.html", "<body>Starlink AD2</body>"),
            ("q.html", "<body>QUIET PIXEL</body>"),
            ("h.html", "<body>HIDDEN FRAME</body>"),
            ("o.html", "<body>INVISIBLE OVERLAY</body>"),
            ("empty.html", "<html><body><script>x()</script></body></html>"));

        Assert.Contains("Main", output);
        foreach (var gone in new[] { "AD1", "AD2", "PIXEL", "HIDDEN FRAME", "INVISIBLE", "Embedded frame" })
            Assert.DoesNotContain(gone, output);

        // nothing leaves silently: every dropped frame is named, with why
        Assert.Contains("iframe omitted (ad/tracking): \"advertisement\" ./Page_files/ad1.html", output);
        Assert.Contains("iframe omitted (ad/tracking): ./Page_files/ads.html", output);
        Assert.Contains("iframe omitted (hidden or 1px): ./Page_files/q.html", output);
        Assert.Contains("iframe omitted (hidden or 1px): ./Page_files/h.html", output);
        Assert.Contains("iframe omitted (hidden or 1px): ./Page_files/o.html", output);
        Assert.Contains("iframe omitted (ad/tracking): //www.googletagmanager.com", output);
        Assert.Contains("iframe omitted (loaded, but no readable text): ./Page_files/empty.html", output);
    }

    [Fact]
    public async Task SavedHtml_FrameThatCannotBeLoaded_LeavesAStubAndANote()
    {
        var output = await SavedPageWithFramesAsync(
            "<p>Main</p><iframe src=\"./Page_files/gone.html\"></iframe><iframe src=\"https://widgets.example.org/reviews\"></iframe>");

        Assert.Contains("Embedded frame not captured: ./Page", output);
        Assert.Contains("Embedded frame not captured: https://widgets.example.org/reviews", output);
        Assert.Contains("file not found", output);
        Assert.Contains("external, not captured", output);
    }

    [Fact]
    public async Task SavedHtml_FrameWhoseTextIsAlreadyOnTheParent_IsNotDuplicated()
    {
        var output = await SavedPageWithFramesAsync(
            "<p>Skip to search</p><iframe src=\"./Page_files/dup.html\"></iframe>",
            ("dup.html", "<body>Skip to search</body>"));

        Assert.Single(System.Text.RegularExpressions.Regex.Matches(output, "Skip to search"));
    }

    [Fact]
    public async Task SavedHtml_CircularFrames_DoNotLoopForever()
    {
        var output = await SavedPageWithFramesAsync(
            "<iframe src=\"./Page_files/x.html\"></iframe>",
            ("x.html", "<body><p>X text</p><iframe src=\"y.html\"></iframe></body>"),
            ("y.html", "<body><p>Y text</p><iframe src=\"x.html\"></iframe></body>"));

        Assert.Contains("X text", output);
        Assert.Contains("Y text", output);
        Assert.Contains("circular", output);
    }

    [Fact]
    public async Task SavedHtml_UiMarkupIsBypassed_ButEveryWordIsKept()
    {
        var output = await SavedPageWithFramesAsync(
            "<div class=\"c1\" data-x=\"1\"><span class=\"n\">Brayden Gingrich</span><div class=\"d\"><time datetime=\"2025-04-08\">Apr 8, 2025</time></div></div>" +
            "<button class=\"b\" type=\"button\"><span>Show subratings</span></button>" +
            "<form action=\"/s\"><input name=\"q\" value=\"HIDDENVALUE\"><select><option>OPTIONTEXT</option></select><label>Search label</label></form>" +
            "<div hidden>HIDDENATTR</div><dotlottie-player src=\"x.lottie\"></dotlottie-player>" +
            "<p><a href=\"https://example.com/p\" class=\"lnk\" tabindex=\"0\">Profile</a></p>");

        Assert.Contains("Brayden Gingrich", output);
        Assert.Contains("Apr 8, 2025", output);
        Assert.DoesNotContain("GingrichApr", output);
        Assert.Contains("Show subratings", output);
        Assert.Contains("Search label", output);
        Assert.Contains("[Profile](https://example.com/p)", output);
        foreach (var gone in new[] { "<div", "<span", "<button", "<form", "class=", "data-x", "tabindex", "dotlottie", "HIDDENVALUE", "OPTIONTEXT", "HIDDENATTR" })
            Assert.DoesNotContain(gone, output);
    }

    [Fact]
    public async Task LiveFrameSource_SplicesContentFrame_DropsAds_AndNotesFailures()
    {
        var handler = new StubHandler(new Dictionary<string, (string type, string body, int status)>
        {
            ["https://example.com/reviews"] = ("text/html", "<body><h2>Live reviews</h2><img src=\"/s/star.png\" alt=\"star\"></body>", 200),
            ["https://example.com/broken"] = ("text/html", "x", 500),
            ["https://example.com/script-only"] = ("text/html", "<body><script>render()</script></body>", 200),
        });
        using var http = new HttpClient(handler);
        var html = "<p>Parent</p>" +
                   "<iframe src=\"/reviews\"></iframe>" +
                   "<iframe src=\"https://doubleclick.net/ad\"></iframe>" +
                   "<iframe src=\"/broken\"></iframe>" +
                   "<iframe src=\"/script-only\"></iframe>";

        var (markdown, notes) = await CrawlWebTool.ConvertToMarkdownAsync(
            html, new Uri("https://example.com/page"), default,
            liveFrames: new LiveFrameSource(http, new Uri("https://example.com/page")));

        Assert.Contains("Live reviews", markdown);
        Assert.Contains("https://example.com/s/star.png", markdown);
        Assert.DoesNotContain("doubleclick", markdown);
        Assert.Equal(["https://example.com/reviews", "https://example.com/broken", "https://example.com/script-only"], handler.Requested);
        Assert.Contains(notes, n => n.Contains("/broken") && n.Contains("HTTP 500"));
        Assert.Contains(notes, n => n.Contains("/script-only") && n.Contains("no readable text"));
        Assert.Contains("Embedded frame not captured: /broken", markdown);
    }

    private sealed class StubHandler(Dictionary<string, (string type, string body, int status)> map) : HttpMessageHandler
    {
        public List<string> Requested { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requested.Add(request.RequestUri!.AbsoluteUri);
            if (!map.TryGetValue(request.RequestUri.AbsoluteUri, out var r))
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
            var resp = new HttpResponseMessage((System.Net.HttpStatusCode)r.status)
            {
                Content = new StringContent(r.body, System.Text.Encoding.UTF8, r.type)
            };
            return Task.FromResult(resp);
        }
    }

    [Fact]
    public async Task SavedHtml_KeepsThePageTitle_AndSvgTextLabels_ButNotIconDrawings()
    {
        var filePath = Path.Combine(_tempDir, "Chart.html");
        await File.WriteAllTextAsync(filePath,
            "<!-- saved from url=(0027)https://example.com/profile -->\n<html><head><title>Acme &amp; Co | Reviews</title></head><body>" +
            "<p>Body</p><svg width=\"10\"><path d=\"M0 0\"/></svg>" +
            "<svg><g><text>Q3 revenue</text><text>$4.2M</text></g></svg></body></html>");

        var output = (await ReadAsync(filePath)).Output;

        Assert.Contains("Title: Acme & Co | Reviews", output);
        Assert.Contains("Q3 revenue $4.2M", output);
        Assert.DoesNotContain("<path", output);
    }

    [Fact]
    public void HasCorrectMetadata()
    {
        Assert.Equal("read_file", _tool.Name);
        Assert.Equal(AgentSharpLib.Tools.ToolRiskLevel.ReadOnly, _tool.RiskLevel);
    }
}
