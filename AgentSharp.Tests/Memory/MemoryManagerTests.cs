using AgentSharpLib.Memory;

namespace AgentSharp.Tests.Memory;

public class MemoryManagerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly MemoryManager _manager;

    public MemoryManagerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "agentsharp_test_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
        _manager = new MemoryManager(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    [Fact]
    public async Task Clear_DeletesMemory_AndReportsWhetherThereWasAny()
    {
        await _manager.AppendAsync("Remember me");

        Assert.True(_manager.Clear());
        Assert.Null(_manager.Read());
        Assert.False(File.Exists(_manager.FilePath));
        Assert.False(_manager.Clear());
    }

    [Fact]
    public async Task GetForSystemPrompt_KeepsTheNewestEntriesWhole()
    {
        foreach (var n in Enumerable.Range(1, 6))
            await _manager.AppendAsync($"fact{n} {new string('x', 6000)}\n## a heading inside fact{n}\nend{n}");

        var forPrompt = _manager.GetForSystemPrompt()!;

        Assert.DoesNotContain("fact3 ", forPrompt);
        Assert.DoesNotContain("end3", forPrompt);
        foreach (var n in new[] { 4, 5, 6 })
        {
            Assert.Contains($"fact{n} ", forPrompt);
            Assert.Contains($"end{n}", forPrompt);
        }
        Assert.Contains("Older memory is not shown", forPrompt);
        Assert.DoesNotContain("[Memory truncated...]", forPrompt);
    }

    [Fact]
    public async Task ForPersona_KeepsItsOwnFile()
    {
        await _manager.ForPersona("ray").AppendAsync("Ray's note.");

        Assert.Null(_manager.Read());
        Assert.Null(_manager.ForPersona("andy").Read());
        Assert.EndsWith(Path.Combine("ray", "memory", "MEMORY.md"), _manager.ForPersona("Ray").FilePath);
        Assert.Same(_manager, _manager.ForPersona(""));
    }

    [Fact]
    public void Read_ReturnsNull_WhenNoMemoryFileExists()
    {
        Assert.Null(_manager.Read());
    }

    [Fact]
    public async Task AppendAsync_CreatesFile_AndIncludesEntry()
    {
        await _manager.AppendAsync("User prefers terse commit messages.");

        var content = _manager.Read();
        Assert.NotNull(content);
        Assert.Contains("User prefers terse commit messages.", content);
    }

    [Fact]
    public async Task AppendAsync_Twice_AppendsBothEntries()
    {
        await _manager.AppendAsync("First fact.");
        await _manager.AppendAsync("Second fact.");

        var content = _manager.Read();
        Assert.Contains("First fact.", content);
        Assert.Contains("Second fact.", content);
    }

    [Fact]
    public void GetForSystemPrompt_ReturnsNull_WhenNoMemoryFileExists()
    {
        Assert.Null(_manager.GetForSystemPrompt());
    }

    [Fact]
    public async Task GetForSystemPrompt_ReturnsContent_WhenUnderLimit()
    {
        await _manager.AppendAsync("A short fact.");

        var forPrompt = _manager.GetForSystemPrompt();
        Assert.NotNull(forPrompt);
        Assert.Contains("A short fact.", forPrompt);
    }

    [Fact]
    public async Task GetForSystemPrompt_Truncates_WhenOverLimit()
    {
        await _manager.AppendAsync(new string('x', MemoryManager.PromptBudget + 1000));

        var forPrompt = _manager.GetForSystemPrompt();
        Assert.NotNull(forPrompt);
        Assert.Contains("[Memory truncated...]", forPrompt);
    }
}
