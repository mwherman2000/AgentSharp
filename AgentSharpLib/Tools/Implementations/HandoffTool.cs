using System.Text.Json;
using AgentSharpLib.Context;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>
/// Where <see cref="HandoffTool"/> leaves a handoff request until the turn that made it is
/// over. The tool runs inside the agent loop, so swapping the persona there would orphan the
/// tool call in the history; <see cref="AgentSession"/> takes the request after the turn and
/// applies it before the next prompt.
/// </summary>
public sealed class HandoffQueue
{
    /// <summary>Canonical name of the persona now in charge; set by the session.</summary>
    public string CurrentPersona { get; set; } = "";

    /// <summary>The persona that handed the conversation over, which <c>return</c> goes back
    /// to; null when nothing has been handed over. Set by the session.</summary>
    public string? ReturnTo { get; set; }

    /// <summary>True while a call is running the Pando Intellectuals it was put to. They answer one prompt and control returns by itself,
    /// so the handoff and call tools refuse them (their own checks look at the caller, whose state this queue holds). Set by the session.</summary>
    public volatile bool CallInProgress;

    internal const string CalledMessage =
        "You were called to answer one prompt, and control goes back to the Pando Intellectual that called you by itself when you finish. " +
        "Do not hand off, return or call anyone: answer the prompt yourself.";

    /// <summary>The persona, and the prompt to run as its first turn (null for none), waiting to be applied, or null.</summary>
    public (string Persona, string? Prompt)? Pending { get; private set; }

    /// <summary>The Pando Intellectuals to call and the prompt to put to each, waiting for the turn to end, or null.</summary>
    public (IReadOnlyList<string> Personas, string Prompt, bool Parallel, CallIsolation Isolation, CallReferral Referral, bool Ordered)? PendingCall { get; private set; }

    internal void RequestCall(IReadOnlyList<string> personas, string prompt, bool parallel = true, CallIsolation isolation = default, CallReferral? referral = null, bool ordered = false) => PendingCall = (personas, prompt, parallel, isolation, referral ?? CallReferral.Default, ordered);

    internal (IReadOnlyList<string> Personas, string Prompt, bool Parallel, CallIsolation Isolation, CallReferral Referral, bool Ordered)? TakeCall()
    {
        var pending = PendingCall;
        PendingCall = null;
        return pending;
    }

    /// <summary>Forget everything queued: a new or loaded conversation does not inherit it.</summary>
    internal void Discard()
    {
        Pending = null;
        PendingCall = null;
    }

    internal void Request(string persona, string? prompt) => Pending = (persona, string.IsNullOrWhiteSpace(prompt) ? null : prompt.Trim());

    internal (string Persona, string? Prompt)? Take()
    {
        var pending = Pending;
        Pending = null;
        return pending;
    }
}

/// <summary>
/// Lets the model hand the conversation, with its full history, to another persona when
/// that persona would do the job better. Takes effect on the user's next prompt.
/// Built by <see cref="AgentBuilder"/> with the session's <see cref="HandoffQueue"/>, so it
/// has no parameterless constructor and is not auto-discovered.
/// </summary>
public sealed class HandoffTool : ToolBase
{
    private readonly HandoffQueue _queue;

    private readonly Func<PersonaCatalog> _catalog;

    public HandoffTool(HandoffQueue queue) : this(queue, null) { }

    /// <summary>For tests: read the personas from another catalog. Null takes the live registry.</summary>
    internal HandoffTool(HandoffQueue queue, Func<PersonaCatalog>? catalog)
    {
        _queue = queue;
        _catalog = catalog ?? (() => PersonaRegistry.Current);
    }

    public override string Name => "handoff";
    public override string Description =>
        "Hand this conversation, with its full history, to another Pando Intellectual, or return it to the Pando Intellectual that " +
        "handed it to you. The switch takes effect when the current turn ends, so answer the current prompt " +
        "first and tell the user you are handing over; call this at most once per turn. " +
        "Pass prompt, written as if the user had asked it, to have the new Pando Intellectual act on it right away as its first turn " +
        "(without it the new Pando Intellectual waits for the user's next prompt). When the user's message is \"handoff <persona> <text>\" " +
        "or otherwise addresses another Pando Intellectual, the <text> is meant for that Pando Intellectual: pass it as prompt, word for word, " +
        "and do not answer it yourself; just say briefly that you are handing over. " +
        "Use it when the user asks for a Pando Intellectual by name, or when another Pando Intellectual would clearly serve the " +
        "request better than you; otherwise just answer. " +
        "Do not hand off work your own instructions define as your job unless the user asks for it: instructions " +
        "being written in Consort Markdown is no reason to pass them to a Pando Intellectual who knows that language. " +
        $"The Pando Intellectual argument is one of {string.Join(", ", _catalog().HandoffKeys)}, or \"{SystemPromptBuilder.ReturnTarget}\" " +
        "(who they are: " + string.Join("; ", _catalog().Personas.Where(p => p.IsHandoffTarget).Select(p => $"{p.Key}: {p.Role}")) + "). " +
        "(only after the conversation was handed to you) to give it back when your part is done or you cannot help.";
    public override ToolRiskLevel RiskLevel => ToolRiskLevel.ReadOnly;

    // The persona names are part of the schema (an enum), and personas can be created while the app runs, so the
    // schema is rebuilt whenever the list of handoff targets changes. It is read for every request to the model.
    private string? _schemaFor;
    private JsonElement _schema;

    public override JsonElement InputSchema
    {
        get
        {
            var key = string.Join('|', _catalog().HandoffKeys);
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
            persona = new
            {
                type = "string",
                @enum = _catalog().HandoffKeys.Append(SystemPromptBuilder.ReturnTarget).ToArray(),
                description = "The Pando Intellectual to hand the conversation to, or \"return\" to give it back to the Pando Intellectual that handed it to you"
            },
            prompt = new { type = "string", description = "Optional. A prompt, written as if the user had asked it, that the new Pando Intellectual answers immediately as its first turn: what the user needs and any context it must have. When the user wrote \"handoff <persona> <text>\", this is <text> word for word. Omit it to leave the new Pando Intellectual waiting for the user" }
        },
        required = new[] { "persona" }
    });

    public override Task<ToolResult> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var persona = GetRequiredString(input, "persona");
        var prompt = GetOptionalString(input, "prompt");

        if (_queue.CallInProgress)
            return Task.FromResult(ToolResult.Error(HandoffQueue.CalledMessage));
        if (_queue.PendingCall is not null)
            return Task.FromResult(ToolResult.Error("A call is already queued for the end of this turn; do not hand off as well."));
        if (_queue.Pending is { } queued)
            return Task.FromResult(ToolResult.Error($"A handoff to {queued.Persona} is already queued for the next prompt."));

        if (persona.Trim().Equals(SystemPromptBuilder.ReturnTarget, StringComparison.OrdinalIgnoreCase))
        {
            if (_queue.ReturnTo is null)
                return Task.FromResult(ToolResult.Error("Nothing to return to: this conversation was not handed to you by another Pando Intellectual."));
            _queue.Request(SystemPromptBuilder.ReturnTarget, prompt);
            return Task.FromResult(ToolResult.Success(
                $"Return to {_queue.ReturnTo} queued; it takes effect when this turn ends{(_queue.Pending?.Prompt is null ? ", and the next prompt goes to them" : ", and they act on your prompt at once")}. " +
                (_queue.Pending?.Prompt is null
                    ? "Finish answering the current prompt and tell the user you are handing back. Do not call handoff again."
                    : "Do not answer the prompt you passed yourself: tell the user briefly that you are handing back. Do not call handoff again.")));
        }

        string key;
        try
        {
            key = _catalog().Find(persona)?.Key ?? throw new ArgumentException(persona);
        }
        catch (ArgumentException)
        {
            return Task.FromResult(ToolResult.Error(Unavailable(persona)));
        }

        if (!_catalog().HandoffKeys.Contains(key))
            return Task.FromResult(ToolResult.Error(Unavailable(persona)));
        if (key == _queue.CurrentPersona)
            return Task.FromResult(ToolResult.Error($"You already are {key}. Pick a different Pando Intellectual, or just answer."));

        _queue.Request(key, prompt);
        return Task.FromResult(ToolResult.Success(
            $"Handoff to {key} queued; it takes effect when this turn ends{(_queue.Pending?.Prompt is null ? ", and the next prompt goes to them" : ", and they act on your prompt at once")}. " +
            (_queue.Pending?.Prompt is null
                ? "Finish answering the current prompt and tell the user you are handing over. Do not call handoff again."
                : "Do not answer the prompt you passed yourself: tell the user briefly that you are handing over. Do not call handoff again.")));
    }

    private string Unavailable(string persona) =>
        $"Cannot hand off to '{persona}'. Valid Pando Intellectuals: {string.Join(", ", _catalog().HandoffKeys)}.";
}
