using System.Text.Json;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>
/// The current date, clock time and zone of the machine the agent runs on. The system prompt carries the date only, because a clock time
/// there would change every minute and defeat the provider's prompt cache; this tool is how a persona gets the time when it is asked.
/// </summary>
public sealed class CurrentTimeTool : ToolBase
{
    private readonly Func<DateTimeOffset> _now;

    public CurrentTimeTool() : this(null) { }

    /// <summary>For tests: a fixed clock. Null takes the system clock.</summary>
    internal CurrentTimeTool(Func<DateTimeOffset>? now) => _now = now ?? (() => DateTimeOffset.Now);

    public override string Name => "current_time";
    public override string Description =>
        "Get the current date and time, with seconds, the zone and the UTC offset, as this machine's clock shows them. " +
        "Use it when the user asks what time it is or needs the time; the system prompt only gives the date. " +
        "To tell the time somewhere else, convert it from the zone returned.";
    public override ToolRiskLevel RiskLevel => ToolRiskLevel.ReadOnly;

    protected override JsonElement BuildInputSchema() => SchemaFrom(new { type = "object", properties = new { } });

    public override Task<ToolResult> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var now = _now();
        var offset = now.Offset;
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        return Task.FromResult(ToolResult.Success(
            $"{LocalTime.Format(now, LocalTime.Seconds)} (UTC{sign}{offset:hh\\:mm}), {now.LocalDateTime:dddd, MMMM d, yyyy}"));
    }
}
