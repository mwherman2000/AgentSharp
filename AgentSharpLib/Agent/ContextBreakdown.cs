using AgentSharpLib.Llm;

namespace AgentSharpLib.Agent;

/// <summary>One tool result in the context: where it is, which tool, how big.</summary>
public sealed record ContextItem(int MessageNumber, string Tool, long Chars, long Tokens);

/// <summary>
/// Where a conversation's tokens are going, estimated from the text with the same rules as <see cref="HistoryCompactor"/>:
/// the superprompt, the tool definitions, the user's prompts, the assistant's text, the tool calls it made, and the tool
/// results (per tool). Also the largest single results, because one oversized result is the usual reason a context fills.
/// </summary>
public sealed record ContextBreakdown(
    long Superprompt, long ToolDefinitions, long Prompts, long AssistantText, long ToolCalls,
    IReadOnlyDictionary<string, long> ToolResultsByTool, IReadOnlyList<ContextItem> Largest)
{
    public long ToolResults => ToolResultsByTool.Values.Sum();
    public long Total => Superprompt + ToolDefinitions + Prompts + AssistantText + ToolCalls + ToolResults;

    /// <summary>How many of the biggest tool results <see cref="Largest"/> keeps.</summary>
    public const int KeepLargest = 3;

    /// <param name="superprompt">Estimated tokens of the system prompt.</param>
    /// <param name="toolDefinitions">Estimated tokens of the tool definitions.</param>
    public static ContextBreakdown Analyze(IReadOnlyList<ChatMessage> messages, long superprompt, long toolDefinitions)
    {
        double prompts = 0, assistant = 0, calls = 0;
        var byTool = new Dictionary<string, double>(StringComparer.Ordinal);
        var items = new List<ContextItem>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);   // tool_use id -> tool name

        for (var i = 0; i < messages.Count; i++)
        {
            var m = messages[i];
            if (m.Kind.IsLocalRecord()) continue;   // never sent, so worth no tokens

            foreach (var block in m.Content)
            {
                switch (block)
                {
                    case TextBlock t when m.Role == MessageRole.User:
                        prompts += t.Text.Length / HistoryCompactor.CharsPerProseToken;
                        break;
                    case TextBlock t:
                        assistant += t.Text.Length / HistoryCompactor.CharsPerProseToken;
                        break;
                    case ToolUseBlock u:
                        names[u.Id] = u.Name;
                        calls += (u.Name.Length + u.Input.GetRawText().Length) / HistoryCompactor.CharsPerStructuredToken;
                        break;
                    case ToolResultBlock r:
                        var tool = names.TryGetValue(r.ToolUseId, out var n) ? n : "(unknown tool)";
                        var tokens = r.Content.Length / HistoryCompactor.CharsPerStructuredToken;
                        byTool[tool] = byTool.GetValueOrDefault(tool) + tokens;
                        items.Add(new ContextItem(i + 1, tool, r.Content.Length, (long)Math.Round(tokens)));
                        break;
                }
            }
        }

        return new ContextBreakdown(superprompt, toolDefinitions, (long)Math.Round(prompts), (long)Math.Round(assistant), (long)Math.Round(calls),
            byTool.OrderByDescending(kv => kv.Value).ToDictionary(kv => kv.Key, kv => (long)Math.Round(kv.Value)),
            items.OrderByDescending(x => x.Chars).Take(KeepLargest).ToList());
    }
}

/// <summary>
/// What the tools said they could not cover, counted from the results still in the context: files grep did not fully
/// search, frames and images left out of a saved page, and tool calls that failed. The reader of a report built on
/// those results should know how much of the evidence had holes.
/// </summary>
public sealed record EvidenceGaps(int GrepResultsNotFullySearched, int FramesOmitted, int FramesNotCaptured, int ImagesNotCaptured,
    IReadOnlyDictionary<string, int> Errors)
{
    public bool None => GrepResultsNotFullySearched == 0 && FramesOmitted == 0 && FramesNotCaptured == 0 && ImagesNotCaptured == 0 && Errors.Count == 0;
    public int TotalErrors => Errors.Values.Sum();

    public static EvidenceGaps Scan(IReadOnlyList<ChatMessage> messages)
    {
        int notFully = 0, omitted = 0, frames = 0, images = 0;
        var errors = new Dictionary<string, int>(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var m in messages)
        {
            foreach (var block in m.Content)
            {
                if (block is ToolUseBlock u) names[u.Id] = u.Name;
                if (block is not ToolResultBlock r) continue;

                if (r.IsError)
                {
                    var tool = names.TryGetValue(r.ToolUseId, out var n) ? n : "(unknown tool)";
                    errors[tool] = errors.GetValueOrDefault(tool) + 1;
                    continue;
                }

                var text = r.Content;
                if (text.Contains("[not fully searched:", StringComparison.Ordinal)) notFully++;
                omitted += Count(text, "iframe omitted (");

                var marker = text.IndexOf("[NOT CAPTURED", StringComparison.Ordinal);
                if (marker < 0) continue;
                foreach (var line in text[marker..].Split('\n'))
                {
                    if (!line.StartsWith("- ", StringComparison.Ordinal)) continue;
                    if (line.StartsWith("- iframe omitted", StringComparison.Ordinal)) continue;   // counted above
                    if (line.StartsWith("- iframe:", StringComparison.Ordinal)) frames++; else images++;
                }
            }
        }
        return new EvidenceGaps(notFully, omitted, frames, images, errors);
    }

    private static int Count(string text, string needle)
    {
        var n = 0;
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal)) n++;
        return n;
    }
}
