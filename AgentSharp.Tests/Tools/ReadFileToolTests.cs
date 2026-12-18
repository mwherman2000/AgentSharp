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
    public void HasCorrectMetadata()
    {
        Assert.Equal("read_file", _tool.Name);
        Assert.Equal(AgentSharpLib.Tools.ToolRiskLevel.ReadOnly, _tool.RiskLevel);
    }
}
