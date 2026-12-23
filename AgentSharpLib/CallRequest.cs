using AgentSharpLib.Context;

namespace AgentSharpLib;

/// <summary>What a Pando Intellectual said when called.</summary>
public sealed record CallResult(string Persona, string Reply);

/// <summary>
/// What a call's targets are kept from. <see cref="NoHistory"/>: they start with no conversation history, only the prompt. <see cref="NoMemory"/>: their system
/// prompt carries no memory (shared or their own) and they cannot use the remember tool. The two are independent; <c>--blind</c> is both.
/// </summary>
public readonly record struct CallIsolation(bool NoHistory = false, bool NoMemory = false)
{
    public bool Blind => NoHistory && NoMemory;

    /// <summary>The command-line words for it ("--nohistory", "--nomemory"), each followed by a space, or empty.</summary>
    public string Options => (Blind ? CallRequest.Blind + " " : (NoHistory ? CallRequest.NoHistory + " " : "") + (NoMemory ? CallRequest.NoMemory + " " : ""));

    /// <summary>For the call record, for example ", no history, no memory", or empty.</summary>
    public string Describe() => (NoHistory ? ", no history" : "") + (NoMemory ? ", no memory" : "");
}

/// <summary>A parsed "/call &lt;persona list&gt; &lt;prompt&gt;".</summary>
public sealed record CallRequest(IReadOnlyList<string> Personas, string Prompt, bool Parallel = true, CallIsolation Isolation = default)
{
    /// <summary>The option that starts the targets with no history (only the prompt).</summary>
    public const string NoHistory = "--nohistory";

    /// <summary>The option that gives the targets no memory.</summary>
    public const string NoMemory = "--nomemory";

    /// <summary>Both of the above.</summary>
    public const string Blind = "--blind";

    /// <summary>The option that runs the targets one after another instead of at the same time (mostly for testing).</summary>
    public const string NoParallel = "--noparallel";

    /// <summary>
    /// The persona list is the run of leading words that are nicknames or aliases (a trailing comma is ignored); the prompt is the rest,
    /// untouched (a group name stays a name in <see cref="Personas"/>). <c>world</c>, <c>men</c>, <c>women</c>, <c>canada</c>, <c>usa</c>, <c>europe</c>, <c>asia</c>, <c>africa</c>, <c>central-america</c>, <c>south-america</c>, <c>eu</c> and <c>eastern-europe</c> (see <see cref="PersonaGroups"/>) stand for all of their personas and, like any list, run in parallel up to <see cref="AgentSession.MaxParallelCalls"/> at a time. <c>--noparallel</c>, <c>--nohistory</c>, <c>--nomemory</c> and <c>--blind</c> (both of the last two) may stand among those leading words. False when there is no persona or no prompt. A prompt that itself starts with a persona's name needs another
    /// word in front, since the list ends at the first word that is not a persona.
    /// </summary>
    public static bool TryParse(string? argument, PersonaCatalog catalog, out CallRequest? request)
    {
        request = null;
        var text = (argument ?? "").Trim();
        var keys = new List<string>();
        var parallel = true;
        var isolation = default(CallIsolation);
        while (text.Length > 0)
        {
            var end = text.IndexOfAny([' ', '\t', '\r', '\n']);
            var word = end < 0 ? text : text[..end];
            if (word.Equals(NoParallel, StringComparison.OrdinalIgnoreCase)) parallel = false;
            else if (word.Equals(NoHistory, StringComparison.OrdinalIgnoreCase)) isolation = isolation with { NoHistory = true };
            else if (word.Equals(NoMemory, StringComparison.OrdinalIgnoreCase)) isolation = isolation with { NoMemory = true };
            else if (word.Equals(Blind, StringComparison.OrdinalIgnoreCase)) isolation = new CallIsolation(true, true);
            else if (PersonaGroups.IsGroup(word.TrimEnd(',', ';')))
            {
                // world, men, women, canada, usa, europe, asia, africa, central-america, south-america, eu, eastern-europe: kept as the group name, which the call tool expands (leaving out the caller).
                var group = word.TrimEnd(',', ';').ToLowerInvariant();
                if (!keys.Contains(group)) keys.Add(group);
            }
            else if (catalog.Find(word.TrimEnd(',', ';')) is { } persona) { if (!keys.Contains(persona.Key)) keys.Add(persona.Key); }
            else break;
            text = end < 0 ? "" : text[end..].TrimStart();
        }
        if (keys.Count == 0 || text.Length == 0) return false;
        request = new CallRequest(keys, text, parallel, isolation);
        return true;
    }
}
