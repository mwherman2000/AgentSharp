using AgentSharpLib.Context;
using AgentSharpLib.Memory;

namespace AgentSharp.Tests.Context;

public class SystemPromptBuilderTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ProjectContext _project;

    public SystemPromptBuilderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "agentsharp_test_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
        _project = new ProjectContext(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    [Fact]
    public void Build_CarriesTheDateButNotTheTimeOfDay_SoTheProviderCacheSurvivesARestart()
    {
        var prompt = new SystemPromptBuilder(_project).Build();

        var line = prompt.Split('\n').Single(l => l.StartsWith("- Current date:", StringComparison.Ordinal)).TrimEnd();
        Assert.Matches(@"^- Current date: \d{4}-\d{2}-\d{2} \S+$", line);   // a date and a zone, no HH:mm
    }

    [Fact]
    public void Build_OmitsMemorySection_WhenNoMemoryProvided()
    {
        var prompt = new SystemPromptBuilder(_project).Build();

        Assert.DoesNotContain("# Memory", prompt);
    }

    [Fact]
    public void Build_OmitsMemorySection_WhenMemoryFileDoesNotExist()
    {
        var memory = new MemoryManager(_tempDir);

        var prompt = new SystemPromptBuilder(_project, memory).Build();

        Assert.DoesNotContain("# Memory", prompt);
    }

    [Fact]
    public async Task Build_IncludesMemoryContent_WhenMemoryFileExists()
    {
        var memory = new MemoryManager(_tempDir);
        await memory.AppendAsync("User prefers concise commit messages.");

        var prompt = new SystemPromptBuilder(_project, memory).Build();

        Assert.Contains("# Memory", prompt);
        Assert.Contains("User prefers concise commit messages.", prompt);
    }

    [Fact]
    public async Task Build_ShowsSharedMemoryAndOnlyThisPersonasOwn()
    {
        var memory = new MemoryManager(_tempDir);
        await memory.AppendAsync("Shared fact.");
        await memory.ForPersona("andy").AppendAsync("Andy's note.");
        await memory.ForPersona("ray").AppendAsync("Ray's note.");

        var prompt = new SystemPromptBuilder(_project, memory, "andy").Build();

        Assert.Contains("Shared fact.", prompt);
        Assert.Contains("Andy's note.", prompt);
        Assert.Contains("your own memory overrides shared memory", prompt);
        Assert.True(prompt.IndexOf("Shared fact.", StringComparison.Ordinal) < prompt.IndexOf("Andy's note.", StringComparison.Ordinal));
        Assert.DoesNotContain("Ray's note.", prompt);
        Assert.DoesNotContain("Andy's note.",
            new SystemPromptBuilder(_project, memory, "andy", includePersonaMemory: false).Build());
    }

    [Fact]
    public void AvailableSuperPrompts_AllResolve()
    {
        foreach (var name in SystemPromptBuilder.AvailableSuperPrompts)
        {
            Assert.False(string.IsNullOrWhiteSpace(SystemPromptBuilder.ResolveSuperPrompt(name)));
            Assert.False(string.IsNullOrWhiteSpace(SystemPromptBuilder.ResolveAgentName(name)));
        }
    }

    [Fact]
    public void ResolveSuperPrompt_UnknownName_ListsAvailableSuperPrompts()
    {
        var ex = Assert.Throws<ArgumentException>(() => SystemPromptBuilder.ResolveSuperPrompt("bogus"));

        foreach (var name in SystemPromptBuilder.AvailableSuperPrompts)
            Assert.Contains(name, ex.Message);
        Assert.Contains("cody (code)", ex.Message);
    }
}
