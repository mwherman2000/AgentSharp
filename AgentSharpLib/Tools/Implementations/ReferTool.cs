using System.Text.Json;
using AgentSharpLib.Context;

namespace AgentSharpLib.Tools.Implementations;

/// <summary>A called persona's statement that a prompt is not its own: who said it, to whom it points (null for none), what kind, and why.</summary>
public sealed record Referral(string From, string? To, string Kind, string Reason, bool ToCaller = false)
{
    /// <summary>The kinds a persona gives. A deferral or a redirect names someone; a pass or a recusal does not.</summary>
    public static readonly string[] Kinds = ["deferral", "redirect", "pass", "recusal"];

    /// <summary>True for the kinds that name a persona to put the prompt to.</summary>
    public bool Names => To is not null && Kind is "deferral" or "redirect";
}

/// <summary>
/// The tool a persona called by <c>/call</c> uses to say "this prompt is not mine": it may name another persona (a deferral: the other is
/// better placed; a redirect: it was put to the wrong persona) or name none (a pass: it sits this one out; a recusal: it should not answer).
/// What follows is up to the call and its referral mode, which supplies <c>handle</c>: it may call the named persona there and then and
/// return the answer, or only note the referral for the caller to follow up. One instance serves one called persona in one call.
/// </summary>
public sealed class ReferTool : ToolBase
{
    private readonly Func<PersonaCatalog> _catalog;
    private readonly string _self;
    private readonly string _caller;
    private readonly Func<Referral, CancellationToken, Task<string>> _handle;

    public ReferTool(Func<PersonaCatalog> catalog, string self, string caller, Func<Referral, CancellationToken, Task<string>> handle)
    {
        _catalog = catalog;
        _self = self;
        _caller = caller;
        _handle = handle;
    }

    public override string Name => "refer";
    public override string Description =>
        "Say that the prompt you were called to answer is not yours, instead of answering it. Give a kind: " +
        "\"deferral\" (another Pando Intellectual is better placed and you name them), \"redirect\" (it was put to the wrong one and you name the right one), " +
        "\"pass\" (you sit this one out; name no one) or \"recusal\" (you should not answer it; name no one), and a short reason. " +
        "Use it only when the prompt really is not yours, not to avoid an answer you can give. " +
        $"Valid Pando Intellectuals: {string.Join(", ", _catalog().Keys)}.";
    public override ToolRiskLevel RiskLevel => ToolRiskLevel.ReadOnly;

    protected override JsonElement BuildInputSchema() => SchemaFrom(new
    {
        type = "object",
        properties = new
        {
            kind = new { type = "string", @enum = Referral.Kinds, description = "deferral, redirect, pass or recusal" },
            persona = new { type = "string", description = "The Pando Intellectual the prompt belongs with (deferral and redirect only)" },
            reason = new { type = "string", description = "Why, in a sentence" }
        },
        required = new[] { "kind", "reason" }
    });

    public override async Task<ToolResult> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var kind = (GetRequiredString(input, "kind")).Trim().ToLowerInvariant();
        if (!Referral.Kinds.Contains(kind))
            return ToolResult.Error($"kind must be one of: {string.Join(", ", Referral.Kinds)}.");
        var reason = GetOptionalString(input, "reason")?.Trim() ?? "";
        string? to = null;
        if (GetOptionalString(input, "persona") is { Length: > 0 } name)
        {
            var key = _catalog().Find(name)?.Key;
            if (key is null || !_catalog().Keys.Contains(key))
                return ToolResult.Error($"Cannot refer to '{name}'. Valid Pando Intellectuals: {string.Join(", ", _catalog().Keys)}.");
            if (key == _self)
                return ToolResult.Error("You cannot refer the prompt to yourself.");
            if (kind is "deferral" or "redirect") to = key;
        }
        if (kind is "deferral" or "redirect" && to is null)
            return ToolResult.Error($"A {kind} names the Pando Intellectual the prompt belongs with: give persona.");
        // The one that called is already in charge of the conversation: a referral to it is only shown.
        var referral = new Referral(_self, to == _caller ? null : to, kind, reason, ToCaller: to is not null && to == _caller);
        return ToolResult.Success(await _handle(referral, ct));
    }
}
