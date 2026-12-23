using AgentSharpLib.Context;

namespace AgentSharpLib;

/// <summary>What a Pando Intellectual said when called.</summary>
public sealed record CallResult(string Persona, string Reply);

/// <summary>A parsed "/call &lt;persona list&gt; &lt;prompt&gt;".</summary>
public sealed record CallRequest(IReadOnlyList<string> Personas, string Prompt, bool Parallel = true)
{
    /// <summary>The option that runs the targets one after another instead of at the same time (mostly for testing).</summary>
    public const string NoParallel = "--noparallel";

    /// <summary>
    /// The persona list is the run of leading words that are nicknames or aliases (a trailing comma is ignored); the prompt is the rest,
    /// untouched (a group name stays a name in <see cref="Personas"/>). <c>world</c>, <c>men</c>, <c>women</c>, <c>canada</c>, <c>usa</c>, <c>europe</c>, <c>asia</c>, <c>africa</c>, <c>central-america</c>, <c>south-america</c>, <c>eu</c> and <c>eastern-europe</c> (see <see cref="PersonaGroups"/>) stand for all of their personas and, like any list, run in parallel up to <see cref="AgentSession.MaxParallelCalls"/> at a time. <c>--noparallel</c> may stand among those leading words. False when there is no persona or no prompt. A prompt that itself starts with a persona's name needs another
    /// word in front, since the list ends at the first word that is not a persona.
    /// </summary>
    public static bool TryParse(string? argument, PersonaCatalog catalog, out CallRequest? request)
    {
        request = null;
        var text = (argument ?? "").Trim();
        var keys = new List<string>();
        var parallel = true;
        while (text.Length > 0)
        {
            var end = text.IndexOfAny([' ', '\t', '\r', '\n']);
            var word = end < 0 ? text : text[..end];
            if (word.Equals(NoParallel, StringComparison.OrdinalIgnoreCase)) parallel = false;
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
        request = new CallRequest(keys, text, parallel);
        return true;
    }
}
