using System.Text.Json;
using AgentSharpLib.Memory;
using AgentSharpLib.Tools;
using AgentSharpLib.Tools.Implementations;

namespace AgentSharp.Tests.Tools;

public class MemoryToolTests : IDisposable
{
    private readonly string _tempDir;
    private readonly MemoryManager _memory;
    private readonly MemoryTool _tool;

    public MemoryToolTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "agentsharp_test_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
        _memory = new MemoryManager(_tempDir);
        _tool = new MemoryTool(_memory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    [Fact]
    public async Task ExecuteAsync_SavesEntryToMemory()
    {
        var input = JsonDocument.Parse("""{"entry": "User prefers dark mode."}""").RootElement;

        var result = await _tool.ExecuteAsync(input);

        Assert.False(result.IsError);
        var saved = _memory.Read();
        Assert.NotNull(saved);
        Assert.Contains("User prefers dark mode.", saved);
    }

    [Fact]
    public async Task ExecuteAsync_SharesByDefault_AndSavesPersonaScopeToThePersonaInCharge()
    {
        var persona = "ray";
        var tool = new MemoryTool(_memory, () => persona);

        await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { entry = "Ray's habit.", scope = "persona" }));
        persona = "andy";
        await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { entry = "Andy's habit.", scope = "persona" }));
        await tool.ExecuteAsync(JsonSerializer.SerializeToElement(new { entry = "User fact." }));

        Assert.Contains("Ray's habit.", _memory.ForPersona("ray").Read());
        Assert.Contains("Andy's habit.", _memory.ForPersona("andy").Read());
        Assert.Contains("User fact.", _memory.Read());
        Assert.DoesNotContain("habit", _memory.Read());
    }

    [Fact]
    public void IsWrite()
    {
        Assert.Equal(ToolRiskLevel.Write, _tool.RiskLevel);
    }
}
