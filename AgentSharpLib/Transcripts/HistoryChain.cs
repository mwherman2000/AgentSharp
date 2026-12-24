using AgentSharpLib.Agent;
using AgentSharpLib.Memory;

namespace AgentSharpLib.Transcripts;

/// <summary>A conversation with the turns /compact dropped put back, for /transcribe --chain.</summary>
/// <param name="History">A new history: the recovered turns followed by the current ones.</param>
/// <param name="SessionsFollowed">How many earlier saved sessions turns were taken from.</param>
/// <param name="Gap">Why some earlier prompts are still missing, or null if the conversation is whole.</param>
/// <param name="SessionIds">The earlier saved sessions that were followed, newest first.</param>
public sealed record ChainedHistory(ConversationHistory History, int SessionsFollowed, string? Gap, IReadOnlyList<string>? SessionIds = null)
{
    /// <summary>One line for the console.</summary>
    public string Describe() => (SessionsFollowed, Gap) switch
    {
        (0, null) => "Chain: this conversation has not been compacted, so there is nothing earlier to add.",
        (_, null) => $"Chain: added the earlier turns from {SessionsFollowed} saved session(s).",
        _ => $"Chain: added turns from {SessionsFollowed} saved session(s). {Gap}",
    };
}

/// <summary>
/// Follows <see cref="ConversationHistory.PreviousSessionId"/> back through the sessions saved before each /compact.
/// Each of those holds what the next one dropped, followed by turns the next one kept; only the dropped part is
/// taken, so nothing appears twice.
/// </summary>
public static class HistoryChain
{
    /// <summary>The whole conversation behind <paramref name="history"/>, which is not changed.</summary>
    public static ChainedHistory Expand(ConversationHistory history, SessionManager? sessions)
    {
        var messages = history.Messages.ToList();
        var oldest = history;
        var followed = 0;
        var ids = new List<string>();
        string? problem = null;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (oldest.PreviousSessionId is { } link)
        {
            var id = SessionManager.IdOf(link);
            if (!visited.Add(id)) { problem = $"session {id} appears twice in the chain"; break; }
            if (sessions?.Load(link) is not { } earlier) { problem = $"session {id} was not found or could not be read"; break; }

            // The prompt of the earlier session that the newer one starts with. It must be the same prompt, or the
            // file has since been saved over with a different conversation.
            var dropped = oldest.PromptOffset - earlier.PromptOffset;
            var prompts = earlier.Messages.Select((m, i) => (Message: m, Index: i))
                .Where(p => ConversationHistory.IsPrompt(p.Message)).ToList();
            var first = oldest.Messages.FirstOrDefault(ConversationHistory.IsPrompt);
            if (dropped <= 0 || dropped >= prompts.Count || first is null
                || prompts[dropped].Message.Timestamp != first.Timestamp
                || prompts[dropped].Message.GetText() != first.GetText())
            {
                problem = $"session {id} does not match the conversation that followed it";
                break;
            }

            messages.InsertRange(0, earlier.Messages.Take(prompts[dropped].Index));
            oldest = earlier;
            followed++;
            ids.Add(id);
        }

        // Compacted before sessions were chained, or the chain is broken: say which prompts are not here.
        string? gap = null;
        if (problem is not null || oldest.PromptOffset > 0)
        {
            problem ??= "the conversation was compacted without recording the session saved before";
            gap = oldest.PromptOffset > 0
                ? $"Prompts 1-{oldest.PromptOffset} are missing: {problem}."
                : $"Earlier turns may be missing: {problem}.";
        }

        var whole = new ConversationHistory();
        if (gap is not null)
            whole.AddCompactionNote(gap);
        foreach (var message in messages)
            whole.AddRestored(message);
        whole.RestoreOffsets(oldest.PromptOffset, oldest.TurnOffset);
        return new ChainedHistory(whole, followed, gap, ids);
    }
}
