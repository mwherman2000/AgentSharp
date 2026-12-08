using System.Text.Json;
using AgentSharpLib.Tools.Implementations;

namespace AgentSharp.Tests.Tools;

public class ListFilesToolTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ListFilesTool _tool;

    public ListFilesToolTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "agentsharp_test_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
        Directory.CreateDirectory(Path.Combine(_tempDir, "subdir"));
        File.WriteAllText(Path.Combine(_tempDir, "file1.cs"), "");
        File.WriteAllText(Path.Combine(_tempDir, "file2.txt"), "");
        File.WriteAllText(Path.Combine(_tempDir, "subdir", "nested.cs"), "");
        _tool = new ListFilesTool();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    [Fact]
    public async Task ListsFilesInDirectory()
    {
        var input = JsonDocument.Parse($$$"""
            {"path": "{{{_tempDir.Replace("\\", "\\\\")}}}"}
            """).RootElement;

        var result = await _tool.ExecuteAsync(input);

        Assert.False(result.IsError);
        Assert.Contains("file1.cs", result.Output);
        Assert.Contains("file2.txt", result.Output);
        Assert.Contains("subdir", result.Output);
    }

    [Fact]
    public async Task FiltersWithPattern()
    {
        var input = JsonDocument.Parse($$$"""
            {"path": "{{{_tempDir.Replace("\\", "\\\\")}}}", "pattern": "*.cs"}
            """).RootElement;

        var result = await _tool.ExecuteAsync(input);

        Assert.False(result.IsError);
        Assert.Contains("file1.cs", result.Output);
        Assert.DoesNotContain("file2.txt", result.Output);
    }

    [Fact]
    public async Task ListsRecursively_WhenRecursiveIsTrue()
    {
        var input = JsonDocument.Parse($$$"""
            {"path": "{{{_tempDir.Replace("\\", "\\\\")}}}", "recursive": true}
            """).RootElement;

        var result = await _tool.ExecuteAsync(input);

        Assert.False(result.IsError);
        Assert.Contains("nested.cs", result.Output);
    }

    [Fact]
    public async Task DoesNotRecurse_ByDefault()
    {
        var input = JsonDocument.Parse($$$"""
            {"path": "{{{_tempDir.Replace("\\", "\\\\")}}}"}
            """).RootElement;

        var result = await _tool.ExecuteAsync(input);

        Assert.False(result.IsError);
        Assert.DoesNotContain("nested.cs", result.Output);
    }

    [Fact]
    public async Task ListsFiles_WhenTargetDirLivesUnderABinPath()
    {
        // Regression: AgentSharp normally runs from its own bin/Debug/netX.0, so the
        // agent's scratch files sit under a "bin" segment. list_files must not treat
        // that as build output to hide -- otherwise a file the agent just wrote is
        // invisible to it and it spins re-writing it.
        var work = Path.Combine(_tempDir, "bin", "Debug", "net8.0", "gtm_report_assets");
        Directory.CreateDirectory(work);
        File.WriteAllText(Path.Combine(work, "build_report.py"), "print('hi')");

        var input = JsonDocument.Parse($$$"""
            {"path": "{{{work.Replace("\\", "\\\\")}}}", "pattern": "build*"}
            """).RootElement;

        var result = await _tool.ExecuteAsync(input);

        Assert.False(result.IsError);
        Assert.Contains("build_report.py", result.Output);
    }

    [Fact]
    public async Task ReturnsError_SayingItIsAFile_WhenPathIsAFile()
    {
        var file = Path.GetTempFileName();
        try
        {
            var result = await _tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { path = file }));

            Assert.True(result.IsError);
            Assert.Contains("That is a file, not a directory", result.Output);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task ReturnsError_WhenDirNotFound()
    {
        var input = JsonDocument.Parse("""{"path": "/nonexistent/dir"}""").RootElement;

        var result = await _tool.ExecuteAsync(input);

        Assert.True(result.IsError);
        Assert.Contains("Directory not found", result.Output);
    }
}
