using System.Text.Json;
using AgentSharpLib.Tools.Implementations;

namespace AgentSharp.Tests.Tools;

public class GrepToolTests : IDisposable
{
    private readonly string _tempDir;
    private readonly GrepTool _tool;

    public GrepToolTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "agentsharp_test_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
        _tool = new GrepTool();

        // Create test files
        File.WriteAllText(Path.Combine(_tempDir, "hello.cs"), "public class Hello\n{\n    void World() { }\n}");
        File.WriteAllText(Path.Combine(_tempDir, "test.cs"), "public class Test\n{\n    void Hello() { }\n}");
        File.WriteAllText(Path.Combine(_tempDir, "readme.md"), "# Hello World\nThis is a test.");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    private Task<AgentSharpLib.Tools.ToolResult> Grep(string path, string pattern = "Hello") =>
        _tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { pattern, path }));

    [Fact]
    public async Task SearchesJustTheFile_WhenPathIsAFile()
    {
        var result = await Grep(Path.Combine(_tempDir, "hello.cs"));

        Assert.False(result.IsError);
        Assert.Contains("hello.cs:", result.Output);
        Assert.Contains("searched 1 files", result.Output);
        Assert.DoesNotContain("test.cs", result.Output);
    }

    [Fact]
    public async Task ReturnsError_WhenPathIsABinaryFile()
    {
        var file = Path.Combine(_tempDir, "report.docx");
        File.WriteAllText(file, "Hello");

        var result = await Grep(file);

        Assert.True(result.IsError);
        Assert.Contains("binary file", result.Output);
    }

    [Fact]
    public async Task ReturnsError_WhenPathDoesNotExist()
    {
        var result = await Grep(Path.Combine(_tempDir, "missing.py"));

        Assert.True(result.IsError);
        Assert.Contains("File or directory not found", result.Output);
    }

    [Fact]
    public async Task FindsMatchesAcrossFiles()
    {
        var input = JsonDocument.Parse($$$"""
            {"pattern": "Hello", "path": "{{{_tempDir.Replace("\\", "\\\\")}}}"}
            """).RootElement;

        var result = await _tool.ExecuteAsync(input);

        Assert.False(result.IsError);
        Assert.Contains("Hello", result.Output);
        Assert.Contains("hello.cs", result.Output);
    }

    [Fact]
    public async Task SupportsRegex()
    {
        var input = JsonDocument.Parse($$$"""
            {"pattern": "void \\w+\\(\\)", "path": "{{{_tempDir.Replace("\\", "\\\\")}}}"}
            """).RootElement;

        var result = await _tool.ExecuteAsync(input);

        Assert.False(result.IsError);
        Assert.Contains("World", result.Output);
    }

    [Fact]
    public async Task FiltersFilesByPattern()
    {
        var input = JsonDocument.Parse($$$"""
            {"pattern": "Hello", "path": "{{{_tempDir.Replace("\\", "\\\\")}}}", "file_pattern": "*.md"}
            """).RootElement;

        var result = await _tool.ExecuteAsync(input);

        Assert.False(result.IsError);
        Assert.Contains("readme.md", result.Output);
        Assert.DoesNotContain("hello.cs", result.Output);
    }

    [Fact]
    public async Task ReturnsNoResults_WhenNoMatch()
    {
        var input = JsonDocument.Parse($$$"""
            {"pattern": "ZZZZNOTFOUND", "path": "{{{_tempDir.Replace("\\", "\\\\")}}}"}
            """).RootElement;

        var result = await _tool.ExecuteAsync(input);

        Assert.False(result.IsError);
        Assert.Contains("No matches", result.Output);
    }

    [Fact]
    public async Task SearchesRecursively_IntoSubdirectories()
    {
        var nested = Path.Combine(_tempDir, "deep", "deeper");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "buried.cs"), "// UNIQUE_NEEDLE here");

        var input = JsonDocument.Parse($$$"""
            {"pattern": "UNIQUE_NEEDLE", "path": "{{{_tempDir.Replace("\\", "\\\\")}}}"}
            """).RootElement;

        var result = await _tool.ExecuteAsync(input);

        Assert.False(result.IsError);
        Assert.Contains("buried.cs", result.Output);
    }

    [Fact]
    public async Task SearchesFiles_WhenTargetDirLivesUnderABinPath()
    {
        // Same regression as ListFilesTool: a search rooted inside bin/obj (where
        // AgentSharp runs from) must still see the files there.
        var work = Path.Combine(_tempDir, "bin", "Debug", "net8.0", "assets");
        Directory.CreateDirectory(work);
        File.WriteAllText(Path.Combine(work, "gen.py"), "TOKEN_MARKER = 1");

        var input = JsonDocument.Parse($$$"""
            {"pattern": "TOKEN_MARKER", "path": "{{{work.Replace("\\", "\\\\")}}}"}
            """).RootElement;

        var result = await _tool.ExecuteAsync(input);

        Assert.False(result.IsError);
        Assert.Contains("gen.py", result.Output);
    }

    [Fact]
    public async Task ReturnsError_ForInvalidRegex()
    {
        var input = JsonDocument.Parse($$$"""
            {"pattern": "[invalid(", "path": "{{{_tempDir.Replace("\\", "\\\\")}}}"}
            """).RootElement;

        var result = await _tool.ExecuteAsync(input);

        Assert.True(result.IsError);
        Assert.Contains("Invalid regex", result.Output);
    }

    private async Task<string> GrepWith(object args)
    {
        var r = await _tool.ExecuteAsync(JsonSerializer.SerializeToElement(args));
        Assert.False(r.IsError, r.Output);
        return r.Output;
    }

    [Theory]
    [InlineData(250, 200)]
    [InlineData(1, 200)]
    [InlineData(5000, 200)]
    [InlineData(100_000, 1000)]
    [InlineData(100_000, 4000)]
    public void LongLineBreaker_Segments_TileTheLineExactly(int length, int max)
    {
        // minified-CSS-like text, a long unbroken token, and a surrogate pair on a likely cut
        var text = string.Concat(Enumerable.Range(0, length / 20 + 1).Select(n => $".c{n}{{a:b;c:d}}"))
            + new string('x', 700) + string.Concat(Enumerable.Repeat("\U0001F600", 400));
        text = text[..Math.Min(text.Length, length + 1500)];

        var segments = LongLineBreaker.Break(text, max);

        Assert.Equal(text, string.Concat(segments.Select(sg => text.Substring(sg.Start, sg.End - sg.Start))));
        Assert.All(segments, sg => Assert.InRange(sg.End - sg.Start, 1, max));
        Assert.Equal(0, segments[0].Start);
        for (var k = 1; k < segments.Count; k++) Assert.Equal(segments[k - 1].End, segments[k].Start);
        Assert.All(segments, sg => Assert.False(sg.End < text.Length && char.IsLowSurrogate(text[sg.End])));
    }

    [Fact]
    public async Task LongLine_ShowsOnlyMatchingSegments_LabelledWithTheirPlace()
    {
        var css = string.Concat(Enumerable.Range(0, 3000).Select(n => $".c{n}{{color:red}}")) + ".needle{color:blue}" +
                  string.Concat(Enumerable.Range(0, 3000).Select(n => $".d{n}{{color:red}}"));
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "min.css"), "a{}\n" + css + "\nb{}");

        var output = await GrepWith(new { pattern = "needle", path = _tempDir, file_pattern = "*.css" });

        Assert.Contains($"/{css.Length}]: ", output);
        Assert.Contains(".needle{color:blue}", output);
        Assert.True(output.Length < 6000, $"result was {output.Length} chars");
        Assert.DoesNotContain(".c100{", output);
        Assert.DoesNotContain(".d2900{", output);
    }

    [Fact]
    public async Task Paging_ReachesEveryMatch_OfOneHugeLineAndOfManyLines_ExactlyOnce()
    {
        var huge = string.Concat(Enumerable.Range(0, 400).Select(n => $"filler text number {n}; zzz{n:D4} and more filler to pad it out. "));
        var many = string.Join("\n", Enumerable.Range(0, 150).Select(n => $"line {n} has zzz{1000 + n:D4} in it"));
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "paged.txt"), huge + "\n" + many);

        var found = new List<string>();
        string? cursor = null;
        var pages = 0;
        for (; pages < 500; pages++)
        {
            var output = await GrepWith(new { pattern = "zzz\\d{4}", path = Path.Combine(_tempDir, "paged.txt"), cursor, max_chars = 1000, max_line_chars = 400 });
            found.AddRange(System.Text.RegularExpressions.Regex.Matches(output, "zzz\\d{4}").Select(m => m.Value));
            var next = System.Text.RegularExpressions.Regex.Match(output, @"\[grep status: more \| cursor=([^\s\]|]+)");
            if (!next.Success)
            {
                Assert.Contains("[grep status: complete", output);
                break;
            }
            Assert.NotEqual(cursor, next.Groups[1].Value);
            cursor = next.Groups[1].Value;
        }

        Assert.True(pages > 3, "the budget should have forced several pages");
        var expected = Enumerable.Range(0, 400).Select(n => $"zzz{n:D4}").Concat(Enumerable.Range(0, 150).Select(n => $"zzz{1000 + n:D4}")).ToHashSet();
        Assert.Equal(expected.Count, found.Count);                 // none twice
        Assert.True(expected.SetEquals(found), "some matches were never returned");
    }

    [Fact]
    public async Task Cursor_FromADifferentSearch_IsRefused_NotQuietlyMisapplied()
    {
        var path = Path.Combine(_tempDir, "c.txt");
        await File.WriteAllTextAsync(path, string.Join("\n", Enumerable.Range(0, 300).Select(n => $"hit {n}")));
        var first = await GrepWith(new { pattern = "hit", path, max_chars = 1000 });
        var cursor = System.Text.RegularExpressions.Regex.Match(first, @"cursor=([^\s\]|]+)").Groups[1].Value;

        var r = await _tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { pattern = "other", path, cursor }));
        var garbage = await _tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { pattern = "hit", path, cursor = "nonsense" }));

        Assert.True(r.IsError);
        Assert.Contains("different search", r.Output);
        Assert.True(garbage.IsError);
        Assert.Contains("Invalid cursor", garbage.Output);
    }

    [Fact]
    public async Task EveryResult_EndsWithAStatusLine()
    {
        var hit = await GrepWith(new { pattern = "Hello", path = _tempDir });
        var none = await GrepWith(new { pattern = "no-such-text-anywhere", path = _tempDir });

        Assert.EndsWith("[grep status: complete]", hit.TrimEnd());
        Assert.EndsWith("[grep status: complete]", none.TrimEnd());
    }

    [Fact]
    public async Task Context_IsNeverPrintedTwice_AndSeparateGroupsGetADashDashLine()
    {
        var lines = Enumerable.Range(1, 40).Select(n => $"line {n}").ToArray();
        lines[9] = "line 10 HIT";   // 10 and 12 overlap their context; 30 is far away
        lines[11] = "line 12 HIT";
        lines[29] = "line 30 HIT";
        var path = Path.Combine(_tempDir, "ctx.txt");
        await File.WriteAllLinesAsync(path, lines);

        var output = await GrepWith(new { pattern = "HIT", path, context_lines = 2 });

        var printed = System.Text.RegularExpressions.Regex.Matches(output, @"^\s+(\d+)[: ] ", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(m => int.Parse(m.Groups[1].Value)).ToList();
        Assert.Equal(printed.Distinct().Count(), printed.Count);                       // no line twice
        Assert.Equal(new[] { 8, 9, 10, 11, 12, 13, 14, 28, 29, 30, 31, 32 }, printed);  // 8-14 as one group, 28-32 as another
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(output, @"^--$", System.Text.RegularExpressions.RegexOptions.Multiline));
    }

    [Fact]
    public async Task BinaryByContent_IsReportedOnce_NotPrintedAsGarbage_AndTheModesWork()
    {
        var path = Path.Combine(_tempDir, "blob.dat");
        await File.WriteAllBytesAsync(path, [.. "header\0\0needle one\n"u8.ToArray(), 1, 2, 3, .. "\nneedle two\n"u8.ToArray()]);

        var asBinary = await GrepWith(new { pattern = "needle", path });
        var asText = await GrepWith(new { pattern = "needle", path, binary_files = "text" });
        var skipped = await GrepWith(new { pattern = "needle", path, binary_files = "skip" });

        Assert.Contains("binary file matches (2 matching lines, first at line 1", asBinary);
        Assert.DoesNotContain("needle one", asBinary);
        Assert.Contains("needle two", asText);
        Assert.Contains("No matches found", skipped);
        Assert.Contains("binary files (NUL byte) skipped by binary_files=skip: blob.dat", skipped);
        Assert.Contains("not_fully_searched=1", skipped);
    }

    [Fact]
    public async Task AFileWithAUtf16Bom_IsText_NotBinary()
    {
        var path = Path.Combine(_tempDir, "utf16.txt");
        await File.WriteAllTextAsync(path, "alpha\nneedle here\n", System.Text.Encoding.Unicode);

        var output = await GrepWith(new { pattern = "needle", path });

        Assert.Contains("needle here", output);
        Assert.DoesNotContain("binary file", output);
    }

    [Fact]
    public async Task ALargeFile_IsStreamed_AndEveryMatchIsFound()
    {
        var path = Path.Combine(_tempDir, "big.log");
        await using (var w = new StreamWriter(path))
            for (var n = 0; n < 300_000; n++)
                await w.WriteLineAsync(n % 50_000 == 0 ? $"row {n} MARK{n / 50_000}" : $"row {n} ordinary filler text");

        var output = await GrepWith(new { pattern = "MARK\\d", path });

        for (var m = 0; m < 6; m++) Assert.Contains($"MARK{m}", output);
        Assert.Contains("[grep status: complete]", output);
    }

    [Fact]
    public async Task AMatchAcrossASegmentCut_IsWholeInTheSegmentsItTouches()
    {
        var line = new string('a', 390) + "SPLITME" + new string('b', 800);
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "cut.txt"), line);

        var output = await GrepWith(new { pattern = "SPLITME", path = Path.Combine(_tempDir, "cut.txt"), max_line_chars = 400 });

        Assert.Contains("SPLITME", output.Replace("\n", "").Replace("  1[", " 1["), StringComparison.Ordinal);
        Assert.Contains("1[0-", output);
    }

    [Fact]
    public async Task SavedWebPage_IsSearchedAsMarkdown_NotItsCss_UnlessRaw()
    {
        var page = Path.Combine(_tempDir, "Saved.html");
        await File.WriteAllTextAsync(page,
            "<!-- saved from url=(0027)https://example.com/profile -->\n<style>.CEOCLASS{color:red}</style><p>Real CEO text</p>");

        var markdown = await GrepWith(new { pattern = "CEO", path = page });
        var raw = await GrepWith(new { pattern = "CEO", path = page, raw = true });

        Assert.Contains("saved web page, searched as Markdown", markdown);
        Assert.Contains("Real CEO text", markdown);
        Assert.DoesNotContain("CEOCLASS", markdown);
        Assert.Contains("CEOCLASS", raw);
    }

    [Fact]
    public async Task NoMatches_StillSaysWhatWasNotSearched()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "sub", "bin"));
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "sub", "bin", "hidden.txt"), "NEEDLE");
        await File.WriteAllBytesAsync(Path.Combine(_tempDir, "sub", "pic.png"), [1, 2, 3]);

        var output = await GrepWith(new { pattern = "NEEDLE", path = Path.Combine(_tempDir) });

        Assert.Contains("No matches found", output);
        Assert.Contains("[not fully searched:", output);
        Assert.Contains("1 files in skipped folders", output);
        Assert.Contains("1 binary files skipped by extension", output);
    }

    [Fact]
    public async Task InvalidUtf8_IsReportedOnTheFile_SoANonAsciiMissIsNotSilent()
    {
        var path = Path.Combine(_tempDir, "latin1.txt");
        await File.WriteAllBytesAsync(path, [.. "caf"u8.ToArray(), 0xE9, .. " au lait\nneedle"u8.ToArray()]);

        var output = await GrepWith(new { pattern = "needle", path });

        Assert.Contains("needle", output);
        Assert.Contains("not valid UTF-8", output);
    }
}
