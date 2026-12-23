using System.Text.Json;
using AgentSharpLib.Context;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>
/// Lets the model put one prompt to several Pando Intellectuals, one at a time. Like <see cref="HandoffTool"/> it only queues the
/// request: the session runs it when the current turn ends, handing the conversation to each Pando Intellectual in turn with the
/// prompt as its question, and takes control back to the one that asked. Every prompt and answer is in the conversation history.
/// </summary>
public sealed class CallTool : ToolBase
{
    private readonly HandoffQueue _queue;
    private readonly Func<PersonaCatalog> _catalog;

    public CallTool(HandoffQueue queue) : this(queue, null) { }

    /// <summary>For tests: read the personas from another catalog. Null takes the live registry.</summary>
    internal CallTool(HandoffQueue queue, Func<PersonaCatalog>? catalog)
    {
        _queue = queue;
        _catalog = catalog ?? (() => PersonaRegistry.Current);
    }

    public override string Name => "call";
    public override string Description =>
        "Put one prompt to several Pando Intellectuals, one after the other, and keep control of the conversation. " +
        "Each of them gets the same prompt and starts from the conversation as it is now, completely independent of the others: " +
        "none sees another's answer. Every prompt and answer is then recorded in the conversation history, and control comes back to you automatically. " +
        "It takes effect when the current turn ends, so tell the user briefly who you are " +
        "calling and do not answer the prompt yourself; call this at most once per turn, and not together with handoff. " +
        "Their answers are in the history on the next prompt, where you can summarise or compare them. " +
        "Use it when the user writes \"call <personas> <prompt>\" or asks several Pando Intellectuals the same thing. " +
        "Pass the prompt word for word, as if the user had asked it of each. " +
        $"Valid Pando Intellectuals: {string.Join(", ", _catalog().Keys)}. " +
        $"Group names stand for many at once (at most {AgentSession.MaxParallelCalls} answer at a time): " +
        "\"world\" is every Pando Intellectual, \"men\" and \"women\" those whose superprompt says they are male or female, and " +
        "\"canada\", \"usa\", \"europe\", \"asia\", \"africa\", \"central-america\" and \"south-america\" those whose superprompt puts them in a time zone there, and " +
        "\"eu\" (European Union member states) and \"eastern-europe\" those in a time zone there.";
    public override ToolRiskLevel RiskLevel => ToolRiskLevel.ReadOnly;

    /// <summary>For now only Connie may use it; the /call command is open to the user whatever the persona.</summary>
    public override IReadOnlyList<string>? OnlyPersonas { get; } = ["connie"];

    private string? _schemaFor;
    private JsonElement _schema;

    public override JsonElement InputSchema
    {
        get
        {
            var key = string.Join('|', _catalog().Keys);
            if (_schemaFor != key)
            {
                _schema = BuildInputSchema();
                _schemaFor = key;
            }
            return _schema;
        }
    }

    protected override JsonElement BuildInputSchema() => SchemaFrom(new
    {
        type = "object",
        properties = new
        {
            personas = new
            {
                type = "array",
                items = new { type = "string", @enum = _catalog().Keys.Concat(PersonaGroups.Names).ToArray() },
                description = "One Pando Intellectual or several (any of them), in the order they are to answer"
            },
            prompt = new { type = "string", description = "The prompt every one of them is asked, written as if the user had asked it" },
            parallel = new { type = "boolean", description = "Optional, default true: they answer at the same time. false runs them one after another (each still independent); for testing" },
            ordered = new { type = "boolean", description = "Optional, default false: show their answers on the screen in the order given, instead of whoever has something to show first" },
            nohistory = new { type = "boolean", description = "Optional, default false: true gives each of them no conversation history, only the prompt" },
            nomemory = new { type = "boolean", description = "Optional, default false: true gives each of them no memory (neither the shared memory nor their own, and no remember tool)" },
            referral = new { type = "string", @enum = new[] { "delegate", "follow", "none" }, description = "Optional, default delegate: what happens when one of them says the prompt is not theirs and names another. delegate: they call that one themselves; follow: you call it after they have all answered; none: nothing is called" },
            limit = new { type = "integer", description = "Optional: the most calls referrals may cause in the whole call (default 16)" },
            depth = new { type = "integer", description = "Optional, delegate only, default 2, at most 5: the longest chain of delegations" },
            handback = new { type = "boolean", description = "Optional, delegate only: a delegating persona hands the answer it gets back as it is, instead of assessing it and answering" },
            nofiles = new { type = "boolean", description = "Optional, default false: true leaves the listing of the local files in the working folder out of each one's system prompt" },
            blind = new { type = "boolean", description = "Optional, default false: true is nohistory, nomemory and nofiles together; use it for a poll where nobody should know what the others or earlier rounds said" }
        },
        required = new[] { "personas", "prompt" }
    });

    public override Task<ToolResult> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        if (_queue.CallInProgress)
            return Task.FromResult(ToolResult.Error(HandoffQueue.CalledMessage));
        var prompt = GetRequiredString(input, "prompt");
        // One name or several: an array is the schema, but a single string (or a "ray, donald" list) is understood too.
        var names = new List<string>();
        if (input.TryGetProperty("personas", out var list))
        {
            if (list.ValueKind == JsonValueKind.Array)
                names.AddRange(list.EnumerateArray().Select(i => i.ValueKind == JsonValueKind.String ? i.GetString() ?? "" : ""));
            else if (list.ValueKind == JsonValueKind.String)
                names.AddRange((list.GetString() ?? "").Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries));
        }
        if (names.Count == 0)
            return Task.FromResult(ToolResult.Error("personas must be one Pando Intellectual name or a non-empty array of them."));
        if (_queue.PendingCall is not null || _queue.Pending is not null)
            return Task.FromResult(ToolResult.Error("A call or handoff is already queued for the end of this turn."));

        var keys = new List<string>();
        var parallelOk = !input.TryGetProperty("parallel", out var p) || p.ValueKind != JsonValueKind.False;
        foreach (var name in names)
        {
            if (PersonaGroups.Expand(name, _catalog()) is { } group)
            {
                foreach (var member in group.Where(k => k != _queue.CurrentPersona && !keys.Contains(k))) keys.Add(member);
                continue;
            }
            var key = _catalog().Find(name)?.Key;
            if (key is null || !_catalog().Keys.Contains(key))
                return Task.FromResult(ToolResult.Error($"Cannot call '{name}'. Valid Pando Intellectuals: {string.Join(", ", _catalog().Keys)}."));
            if (key == _queue.CurrentPersona)
                return Task.FromResult(ToolResult.Error($"You already are {key}; do not call yourself."));
            if (!keys.Contains(key)) keys.Add(key);
        }

        var parallel = parallelOk;
        bool Flag(string name) => input.TryGetProperty(name, out var f) && f.ValueKind == JsonValueKind.True;
        var isolation = new CallIsolation(Flag("nohistory") || Flag("blind"), Flag("nomemory") || Flag("blind"), Flag("nofiles") || Flag("blind"));
        if (keys.Count == 0)
            return Task.FromResult(ToolResult.Error("That group has no Pando Intellectual to call."));
        int? Int(string name) => input.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number ? (int)n.GetDouble() : null;
        var referral = CallReferral.FromParts(GetOptionalString(input, "referral"), Int("limit"), Int("depth"), Flag("handback"), assess: false, out var referralError);
        if (referral is null)
            return Task.FromResult(ToolResult.Error(referralError!));
        _queue.RequestCall(keys, prompt, parallel, isolation, referral == CallReferral.Default ? null : referral, Flag("ordered"));
        return Task.FromResult(ToolResult.Success(
            $"Call to {string.Join(", ", keys)} queued; it runs{(parallel ? "" : " one at a time")}{isolation.Describe()}{referral.Describe()} when this turn ends, one at a time, and control then returns to you. " +
            "Tell the user briefly whom you are calling; do not answer the prompt yourself and do not call again."));
    }
}
