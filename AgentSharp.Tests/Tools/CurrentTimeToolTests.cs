using System.Text.Json;
using AgentSharpLib.Context;
using AgentSharpLib.Tools.Implementations;

namespace AgentSharp.Tests.Tools;

public class CurrentTimeToolTests
{
    [Fact]
    public async Task ItReportsTheClockWithSecondsZoneAndOffset()
    {
        var tool = new CurrentTimeTool(() => new DateTimeOffset(2026, 12, 22, 14, 5, 33, TimeSpan.FromHours(-3)));

        var result = await tool.ExecuteAsync(JsonDocument.Parse("{}").RootElement);

        Assert.False(result.IsError);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} \S+ \(UTC[+-]\d{2}:\d{2}\), \w+, \w+ \d+, \d{4}$", result.Output);
        Assert.Contains("(UTC-03:00)", result.Output);
    }

    [Fact]
    public void ItIsAlwaysAvailable_ToARestrictedPersona()
    {
        var narrow = new ToolPolicy(["read_file"], []);

        Assert.True(narrow.Permits("current_time"));
        Assert.True(narrow.Permits("handoff"));
        Assert.False(narrow.Permits("grep"));
    }
}
