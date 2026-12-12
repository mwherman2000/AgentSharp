using System.Text.Json;
using AgentSharpLib.Memory;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>
/// Lets the LLM record a fact, preference, or piece of context to persistent
/// memory: the one every persona shares, or the current persona's own. SystemPromptBuilder reads it back via
/// MemoryManager.GetForSystemPrompt() and injects it into the system prompt of
/// future sessions in this project -- this tool is the write side of that loop.
/// Requires a MemoryManager instance, so it's registered manually rather than
/// through ToolRegistry's parameterless auto-discovery.
/// </summary>
public class MemoryTool : ToolBase
{
    private readonly MemoryManager _memory;
    private readonly Func<string?> _persona;

    public override string Name => "remember";
    public override string Description =>
        "Record a fact, preference, or piece of context to persistent memory. " +
        "Saved entries are automatically included in the superprompt of future " +
        "sessions in this project: shared memory is seen by every Pando Intellectual, your own memory only by you " +
        "(the current Pando Intellectual). Use this for information worth remembering " +
        "across conversations (user preferences, project conventions, recurring " +
        "gotchas) -- not for details only relevant to the current task.";
    public override ToolRiskLevel RiskLevel => ToolRiskLevel.Write;

    /// <param name="persona">The persona in charge at the time of a call; none means everything is shared.</param>
    public MemoryTool(MemoryManager memory, Func<string?>? persona = null)
    {
        _memory = memory;
        _persona = persona ?? (() => null);
    }

    protected override JsonElement BuildInputSchema() => SchemaFrom(new
    {
        type = "object",
        properties = new
        {
            entry = new
            {
                type = "string",
                description = "The fact or context to remember, written so it still makes sense read out of context in a future session"
            },
            scope = new
            {
                type = "string",
                @enum = new[] { "shared", "persona" },
                description = "Who should see it. 'shared' (default): every Pando Intellectual, for facts about the user or the project. " +
                              "'persona': only you, for how you do your own work."
            }
        },
        required = new[] { "entry" }
    });

    public override async Task<ToolResult> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var entry = GetRequiredString(input, "entry");
        var scope = GetOptionalString(input, "scope") ?? "shared";
        if (scope is not ("persona" or "shared"))
            return ToolResult.Error($"Unknown scope: {scope}. Use 'shared' or 'persona'.");

        var target = scope == "shared" ? _memory : _memory.ForPersona(_persona());
        await target.AppendAsync(entry);
        return ToolResult.Success(target == _memory ? "Saved to shared memory." : "Saved to your own memory.");
    }
}
