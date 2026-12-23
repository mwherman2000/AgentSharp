using AgentSharpLib.Agent;
using AgentSharpLib.Context;
using AgentSharpLib.Llm;

namespace AgentSharpLib.Transcripts;

/// <summary>
/// Writes a clean Q&amp;A transcript of a conversation -- the user's typed prompts, the
/// assistant's full text replies, and any "think" tool calls (rendered as
/// blockquoted/indented thoughts). Other tool calls and their results are left out
/// unless <see cref="TranscriptOptions.IncludeToolCalls"/> is set, and memories are left
/// out unless <see cref="TranscriptOptions.IncludeMemory"/> is.
/// </summary>
public static class ConversationTranscript
{
    /// <summary>
    /// The path <see cref="Write"/> would use for <paramref name="name"/> in <paramref name="directory"/> -- so a caller can tell
    /// whether it would replace an existing file -- or null if the name has no usable file name.
    /// </summary>
    public static string? PathFor(string directory, string name)
    {
        // Path.GetFileName strips any directory portion, so a name like "/trump14020"
        // or "../elsewhere" can't Path.Combine its way outside the directory (a leading
        // '/' makes the second Path.Combine argument rooted, which silently discards
        // the directory and resolves to the drive root instead).
        var safeName = Path.GetFileName(name);
        if (string.IsNullOrEmpty(safeName)) return null;

        // Format is chosen by the requested file's own extension -- anything else
        // (no extension, or one we don't recognize) defaults to Markdown.
        var keepsName = safeName.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)
                        || safeName.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
        return Path.Combine(directory, keepsName ? safeName : $"{safeName}.md");
    }

    /// <summary>
    /// Write <paramref name="history"/> to <paramref name="name"/> inside
    /// <paramref name="directory"/> and return the full path. Written as Word (.docx)
    /// when the name ends in ".docx", otherwise Markdown (".md" is appended if missing).
    /// Any directory portion of <paramref name="name"/> is ignored, so it can't escape
    /// <paramref name="directory"/>.
    /// </summary>
    /// <param name="systemPrompt">Its first line is recorded so the transcript shows
    /// which persona produced the replies.</param>
    /// <param name="usage">When given, the session's elapsed wall-clock time and tokens
    /// consumed so far head the transcript.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> has no usable file name, or the
    /// conversation has no entry labelled <see cref="TranscriptOptions.StartAt"/>.</exception>
    /// <exception cref="IOException">The file couldn't be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file couldn't be written.</exception>
    /// <param name="options">What to include besides prompts and replies; defaults to
    /// thinking only (see <see cref="TranscriptOptions"/>).</param>
    public static string Write(ConversationHistory history, string systemPrompt, string directory, string name, SessionUsage? usage = null, TranscriptOptions? options = null, string? persona = null, TranscriptSummary? summary = null)
    {
        // Path.GetFileName strips any directory portion, so a name like "/trump14020"
        // or "../elsewhere" can't Path.Combine its way outside the directory (a leading
        // '/' makes the second Path.Combine argument rooted, which silently discards
        // the directory and resolves to the drive root instead).
        var path = PathFor(directory, name)
            ?? throw new ArgumentException($"'{name}' is not a valid file name.", nameof(name));
        var isDocx = path.EndsWith(".docx", StringComparison.OrdinalIgnoreCase);

        var askedAt = new List<DateTimeOffset?>();
        var kinds = new List<PromptKind>();
        var qaPairs = BuildQaPairs(history, options, askedAt, kinds, persona);
        var firstNumber = history.PromptOffset + 1;
        var start = 0;
        if (options?.StartAt is { } startAt)
        {
            start = TranscriptWriter.IndexOfLabel(kinds, startAt, firstNumber);
            if (start < 0)
                throw new ArgumentException($"There is no {startAt} in this conversation, whose prompts are numbered from {firstNumber} to {history.PromptOffset + history.QuestionCount}."
                    + (int.Parse(startAt.AsSpan(1)) < firstNumber && !options.Chain ? " Add --chain to include the turns /compact dropped." : ""));
        }
        var systemPromptIntro = GetFirstParagraph(systemPrompt);
        var recalledMemory = options?.IncludeMemory == true ? ExtractRecalledMemory(systemPrompt) : null;
        // Full paths on this device are cut to "./name" everywhere in the file.
        qaPairs = qaPairs.Select(p => (LocalPaths.Shorten(p.Question),
            p.Segments.Select(s => s with { Text = LocalPaths.Shorten(s.Text) }).ToList())).ToList();
        systemPromptIntro = LocalPaths.Shorten(systemPromptIntro);
        if (recalledMemory is not null) recalledMemory = LocalPaths.Shorten(recalledMemory);
        if (summary is not null)
            summary = summary with { Abstract = LocalPaths.Shorten(summary.Abstract), Summary = LocalPaths.Shorten(summary.Summary), KeyPoints = summary.KeyPoints.Select(LocalPaths.Shorten).ToList() };
        var generatedAt = DateTime.Now;
        var sessionStats = usage is null ? "" : FormatSessionStats(usage);
        // What /call and the call tool did, when they were used: one more clause on the same line (the .docx and the Markdown both carry it).
        if (sessionStats.Length > 0 && DescribeCalls(history) is var calls && calls != "(none)")
            sessionStats += $"; calls: {calls}";

        // Who called whom and who referred to whom, as a picture, when /call or the call tool was used (the .docx carries it; the Markdown links a .png beside it).
        var graph = ReferralGraph.Build(history)?.Render();
        if (isDocx)
            File.WriteAllBytes(path, TranscriptWriter.BuildDocx(name, systemPromptIntro, generatedAt, qaPairs, sessionStats, askedAt, kinds, firstNumber, recalledMemory, start, summary, graph));
        else
        {
            string? graphFile = null;
            if (graph?.Png is not null)
            {
                graphFile = Path.GetFileNameWithoutExtension(path) + "-referral-graph.png";
                File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(path)!, graphFile), graph.Png);
            }
            File.WriteAllText(path, TranscriptWriter.BuildMarkdown(name, systemPromptIntro, generatedAt, qaPairs, sessionStats, askedAt, kinds, firstNumber, recalledMemory, start, summary, graph, graphFile));
        }
        return path;
    }

    /// <summary>
    /// The memories recalled at the start of the conversation: the "# Memory" section
    /// SystemPromptBuilder appends last to the system prompt. Null if there is none.
    /// </summary>
    internal static string? ExtractRecalledMemory(string systemPrompt)
    {
        const string heading = "# Memory\n";
        var normalized = systemPrompt.Replace("\r\n", "\n");
        var index = normalized.LastIndexOf("\n" + heading, StringComparison.Ordinal);
        if (index < 0) return null;
        var memory = normalized[(index + 1 + heading.Length)..].Trim();
        return memory.Length > 0 ? memory : null;
    }

    /// <summary>
    /// One line for the top of the transcript: session wall-clock time and total
    /// tokens, with the input/output/cache breakdown that makes up the total.
    /// </summary>
    internal static string FormatSessionStats(SessionUsage usage) =>
        $"Session: {SessionUsage.FormatElapsed(usage.Elapsed)} elapsed, {usage.TotalTokens:N0} tokens " +
        $"({usage.InputTokens:N0} in / {usage.OutputTokens:N0} out / " +
        $"{usage.CacheCreationTokens:N0} cache written / {usage.CacheReadTokens:N0} cache read)";

    /// <summary>
    /// The personas that took part in <paramref name="history"/>, by display name, in the order they first appear, each with the number of
    /// responses it gave. The one the conversation started with is the first handoff record's "from" (else <paramref name="currentPersona"/>);
    /// each handoff, return or call record then names who is answering next; <paramref name="currentPersona"/> (a display name; null under a
    /// custom system prompt) is listed too, with none if it has not answered. A response is a prompt that got an answer, whoever sent the
    /// prompt (typed, queued by a handoff or call, checkpoint or loop nudge); an error answers nothing.
    /// </summary>
    internal static List<(string Name, int Responses)> Contributors(ConversationHistory history, string? currentPersona)
    {
        var counts = new List<(string Name, int Responses)>();
        void Seen(string? name, int add = 0)
        {
            name = name?.Trim();
            if (string.IsNullOrEmpty(name)) return;
            var at = counts.FindIndex(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            if (at < 0) counts.Add((name, add));
            else if (add > 0) counts[at] = (counts[at].Name, counts[at].Responses + add);
        }

        var records = history.Messages
            .Where(m => m.Role == MessageRole.Assistant && m.Kind == PromptKind.Hnd)
            .Select(m => HandoffRecordNames(string.Join("", m.Content.OfType<TextBlock>().Select(b => b.Text))))
            .FirstOrDefault(r => r is not null);
        var speaker = records?.From ?? currentPersona;
        Seen(speaker);

        var waiting = false;   // a prompt has been sent and not yet answered
        foreach (var message in history.Messages)
        {
            if (message.Role == MessageRole.Assistant && message.Kind == PromptKind.Hnd)
            {
                if (HandoffRecordNames(string.Join("", message.Content.OfType<TextBlock>().Select(b => b.Text))) is { } switched)
                {
                    speaker = switched.To;
                    Seen(speaker);
                }
                waiting = false;
            }
            else if (ConversationHistory.IsPrompt(message))
                waiting = true;
            else if (message.Role == MessageRole.Assistant && !message.Kind.IsLocalRecord() && message.Kind != PromptKind.Err && waiting)
            {
                Seen(speaker, 1);
                waiting = false;
            }
        }
        Seen(currentPersona);
        return counts;
    }

    /// <summary>
    /// What <paramref name="history"/> holds of /call and the call tool, for /status: "2 calls, 31 conversations (4 delegated, 3 followed), 7 referrals
    /// (redirect 5, pass 2)". A zero part is left out; "(none)" when there was no call. Read from the local records the calls leave: "Call:", the
    /// "called to answer one prompt" handoffs ("delegated by" or "referred by" when a referral caused them) and "Referral:".
    /// </summary>
    internal static string DescribeCalls(ConversationHistory history)
    {
        var records = history.Messages
            .Where(m => m.Role == MessageRole.Assistant && m.Kind == PromptKind.Hnd)
            .Select(m => string.Join("", m.Content.OfType<TextBlock>().Select(b => b.Text)))
            .ToList();
        var calls = records.Count(r => r.StartsWith("Call:", StringComparison.Ordinal));
        if (calls == 0) return "(none)";
        var called = records.Where(r => r.StartsWith("Handoff:", StringComparison.Ordinal) && r.Contains("called to answer one prompt", StringComparison.Ordinal)).ToList();
        var delegated = called.Count(r => r.Contains(", delegated by ", StringComparison.Ordinal));
        var followed = called.Count(r => r.Contains(", referred by ", StringComparison.Ordinal));
        var (followUsed, followAllowed, delegateUsed, delegateAllowed) = (0, 0, 0, 0);
        var mode = "";
        foreach (var r in records)
        {
            if (r.StartsWith("Call:", StringComparison.Ordinal))
            {
                var follow = System.Text.RegularExpressions.Regex.Match(r, @"follow referrals \(up to (\d+)\)");
                var deleg = System.Text.RegularExpressions.Regex.Match(r, @"delegate \(up to (\d+),");
                mode = follow.Success ? "follow" : deleg.Success ? "delegate" : r.Contains(", no referrals", StringComparison.Ordinal) ? "" : "delegate";
                if (follow.Success) followAllowed += int.Parse(follow.Groups[1].Value);
                else if (mode == "delegate") delegateAllowed += deleg.Success ? int.Parse(deleg.Groups[1].Value) : CallReferral.DefaultDelegateTotal;
            }
            else if (mode == "follow" && r.Contains(", referred by ", StringComparison.Ordinal) && r.StartsWith("Handoff:", StringComparison.Ordinal)) followUsed++;
            else if (mode == "delegate" && r.Contains(", delegated by ", StringComparison.Ordinal) && r.StartsWith("Handoff:", StringComparison.Ordinal)) delegateUsed++;
        }
        var notFollowed = records.Where(r => r.StartsWith("Not followed:", StringComparison.Ordinal))
            .Sum(r => int.TryParse(System.Text.RegularExpressions.Regex.Match(r, @"\d+").Value, out var n) ? n : 0);
        var kinds = records.Where(r => r.StartsWith("Referral:", StringComparison.Ordinal))
            .Select(r => System.Text.RegularExpressions.Regex.Match(r, @"\((deferral|redirect|pass|recusal)\)"))
            .Where(m => m.Success).GroupBy(m => m.Groups[1].Value).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();

        var parts = new List<string> { $"{calls} call{(calls == 1 ? "" : "s")}", $"{called.Count} conversation{(called.Count == 1 ? "" : "s")}" +
            (delegated + followed == 0 ? "" : $" ({string.Join(", ", new[] { delegated > 0 ? $"{delegated} delegated" : null, followed > 0 ? $"{followed} followed" : null }.OfType<string>())})") };
        if (kinds.Count > 0)
        {
            var total = kinds.Sum(g => g.Count());
            parts.Add($"{total} referral{(total == 1 ? "" : "s")} ({string.Join(", ", kinds.Select(g => $"{g.Key} {g.Count()}"))})");
        }
        if (followAllowed > 0 && followUsed + notFollowed > 0)
            parts.Add($"follow-ups {followUsed} of {followAllowed} used{(notFollowed > 0 ? $", {notFollowed} not followed" : "")}");
        if (delegateUsed > 0)
            parts.Add($"delegated calls {delegateUsed} of {delegateAllowed} allowed");
        return string.Join(", ", parts);
    }

    /// <summary>The two display names in a handoff or return record, or null if the text is not one.</summary>
    private static (string From, string To)? HandoffRecordNames(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, @"^(?:Handoff|Return): (.+?) -> (.+?)(?: \(|\. (?:PI|Handoff) stack:)");
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : null;
    }

    /// <summary>The personas, by key, in a "Handoff: Ray Pando -> Donald J. Pando (reason). ..." or "Return: ..." record.
    /// A side that is not a known persona (a custom system prompt) is null.</summary>
    private static (string? From, string? To)? ParseHandoffRecord(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, @"^(?:Handoff|Return): (.+?) -> (.+?)(?: \(|\. (?:PI|Handoff) stack:)");
        return m.Success
            ? (SystemPromptBuilder.KeyForName(m.Groups[1].Value), SystemPromptBuilder.KeyForName(m.Groups[2].Value))
            : null;
    }

    /// <summary>
    /// A single user turn can span several history entries (assistant text, tool
    /// calls, tool results, more assistant text), so consecutive assistant messages
    /// are merged into one answer, in original order, until the next real user
    /// prompt starts a new pair.
    /// </summary>
    /// <param name="askedAt">When given, receives one entry per returned pair: when the user
    /// asked that question (null for a session saved before timestamps were recorded).</param>
    /// <param name="kinds">When given, receives one entry per returned pair: which kind of prompt it was
    /// (typed, loop-generated, or a /save or /load checkpoint).</param>
    /// <param name="currentPersona">The persona in charge now ("ray"). When given, each typed prompt is
    /// shown as "ray> ..." with the persona it was typed to, found by replaying the handoff and return
    /// records. Prompts the application generated (/save, /load, retries) get no prefix.</param>
    internal static List<(string Question, List<AnswerSegment> Segments)> BuildQaPairs(ConversationHistory history, TranscriptOptions? options = null, List<DateTimeOffset?>? askedAt = null, List<PromptKind>? kinds = null, string? currentPersona = null)
    {
        // The persona at the start: whoever the first handoff record says it came from, else the one in charge now.
        var persona = currentPersona;
        if (currentPersona is not null)
        {
            // The first record that is a handoff or return: a "Call:" record names the command, not a change of who is in charge.
            var firstSwitch = history.Messages
                .Where(m => m.Role == MessageRole.Assistant && m.Kind == PromptKind.Hnd)
                .Select(m => ParseHandoffRecord(string.Join("", m.Content.OfType<TextBlock>().Select(b => b.Text))))
                .FirstOrDefault(r => r is not null);
            if (firstSwitch is not null)
                persona = firstSwitch.Value.From ?? persona;
        }

        DateTimeOffset? currentAskedAt = null;
        var currentKind = PromptKind.Std;
        options ??= new TranscriptOptions();
        var qaPairs = new List<(string Question, List<AnswerSegment> Segments)>();
        string? currentQuestion = null;
        var segments = new List<AnswerSegment>();
        // Tool results only carry the id of the call they answer, so remember each
        // call's name (and skip the results of "think" calls, which are never shown).
        var toolNames = new Dictionary<string, string>();

        foreach (var message in history.Messages)
        {
            if (message.Role == MessageRole.User)
            {
                if (options.IncludeToolCalls && currentQuestion is not null)
                {
                    foreach (var result in message.Content.OfType<ToolResultBlock>())
                    {
                        if (toolNames.TryGetValue(result.ToolUseId, out var toolName) && toolName is not ("think" or "remember"))
                            segments.Add(new AnswerSegment(false, FormatToolResult(toolName, result), IsTool: true));
                    }
                }

                // Tool-result messages are also role "user" but carry no TextBlock --
                // only messages with actual typed text are real prompts.
                var text = string.Join("\n\n", message.Content.OfType<TextBlock>().Select(b => b.Text));
                if (text.Length == 0) continue;

                if (currentQuestion is not null)
                {
                    qaPairs.Add((currentQuestion, segments));
                    askedAt?.Add(currentAskedAt);
                    kinds?.Add(currentKind);
                }

                currentAskedAt = message.Timestamp;
                currentKind = message.Kind;
                currentQuestion = text;   // exactly as entered or passed on: no tidying of the case, spacing or wording
                if (persona is not null && message.Kind is PromptKind.Std or PromptKind.Ini or PromptKind.Chk)
                    currentQuestion = $"{persona}> {currentQuestion}";
                segments = new List<AnswerSegment>();
            }
            else if (message.Role == MessageRole.Assistant && (message.Kind is PromptKind.Err || message.Kind.IsLocalRecord()))
            {
                // An API error that ended the turn (E21), a /compact record (M21), a handoff or return (H21) or a /status listing (T21): its own entry, no answer part.
                if (currentQuestion is not null)
                {
                    qaPairs.Add((currentQuestion, segments));
                    askedAt?.Add(currentAskedAt);
                    kinds?.Add(currentKind);
                }
                var recordText = string.Join("\n\n", message.Content.OfType<TextBlock>().Select(b => b.Text));
                if (message.Kind == PromptKind.Hnd && persona is not null && ParseHandoffRecord(recordText) is { To: { } switchedTo })
                    persona = switchedTo;
                // A /status listing is columns of "label: value" lines; keep its line breaks.
                qaPairs.Add((message.Kind == PromptKind.Sts ? Preformatted(recordText) : CapitalizeFirstLetter(recordText), new List<AnswerSegment>()));
                askedAt?.Add(message.Timestamp);
                kinds?.Add(message.Kind);
                currentQuestion = null;
                segments = new List<AnswerSegment>();
            }
            else if (message.Role == MessageRole.Assistant)
            {
                foreach (var block in message.Content)
                {
                    switch (block)
                    {
                        case TextBlock { Text.Length: > 0 } tb:
                            segments.Add(new AnswerSegment(false, tb.Text));
                            break;
                        case ToolUseBlock { Name: "think" } thinkBlock:
                            toolNames[thinkBlock.Id] = thinkBlock.Name;
                            if (options.IncludeThinking && ExtractThought(thinkBlock) is { } thought)
                                segments.Add(new AnswerSegment(true, thought));
                            break;
                        case ToolUseBlock { Name: "remember" } rememberBlock:
                            // A memory save is recorded only with IncludeMemory, with or without tool calls;
                            // its "Saved to memory." result is left out.
                            toolNames[rememberBlock.Id] = rememberBlock.Name;
                            if (options.IncludeMemory && ExtractMemoryEntry(rememberBlock) is { } entry)
                                segments.Add(new AnswerSegment(false, $"**Memory remembered:**\n\n{entry}", IsTool: true));
                            break;
                        case ToolUseBlock toolBlock:
                            toolNames[toolBlock.Id] = toolBlock.Name;
                            if (options.IncludeToolCalls)
                                segments.Add(new AnswerSegment(false, FormatToolCall(toolBlock), IsTool: true));
                            break;
                    }
                }
            }
        }
        if (currentQuestion is not null)
        {
            qaPairs.Add((currentQuestion, segments));
            askedAt?.Add(currentAskedAt);
            kinds?.Add(currentKind);
        }

        return qaPairs;
    }

    /// <summary>The text in a fenced block, whole (unlike <see cref="FencedBlock"/> it is never cut short), lengthening the fence if the text contains backticks.</summary>
    private static string Preformatted(string text)
    {
        var fence = "```";
        while (text.Contains(fence)) fence += "`";
        return $"{fence}\n{text}\n{fence}"; // no language: Word would print it as a line of its own
    }

    private const int MaxToolTextLength = 2000;

    private static string FormatToolCall(ToolUseBlock block) =>
        $"**Tool call:** `{block.Name}`\n\n" +
        FencedBlock(block.ParseError is { } err ? $"(invalid input: {err})" : block.Input.GetRawText(), "json");

    private static string FormatToolResult(string toolName, ToolResultBlock result) =>
        $"**Tool result:** `{toolName}`{(result.IsError ? " (error)" : "")}\n\n" +
        FencedBlock(result.Content.Length > 0 ? result.Content : "(empty)", "");

    /// <summary>
    /// A fenced code block of <paramref name="text"/>, capped at
    /// <see cref="MaxToolTextLength"/> characters so one huge file read can't swamp the
    /// transcript. The fence is lengthened if the text itself contains backtick runs.
    /// </summary>
    private static string FencedBlock(string text, string language)
    {
        if (text.Length > MaxToolTextLength)
            text = text[..MaxToolTextLength] + $"\n... (truncated, {text.Length:N0} characters total)";

        var fence = "```";
        while (text.Contains(fence)) fence += "`";
        return $"{fence}{language}\n{text}\n{fence}";
    }

    /// <summary>
    /// Pulls the raw reasoning text out of a "think" tool call, leaving the choice of
    /// how to render it (Markdown blockquote vs. docx paragraph) to TranscriptWriter.
    /// Returns null if the block isn't a well-formed think call -- e.g. the LLM sent
    /// malformed input that failed to parse into a "thought" string.
    /// </summary>
    private static string? ExtractMemoryEntry(ToolUseBlock block) =>
        block.Input.ValueKind == System.Text.Json.JsonValueKind.Object
        && block.Input.TryGetProperty("entry", out var entryProp)
        && entryProp.ValueKind == System.Text.Json.JsonValueKind.String
        && entryProp.GetString() is { Length: > 0 } entry
            ? entry
            : null;

    private static string? ExtractThought(ToolUseBlock block)
    {
        if (!block.Input.TryGetProperty("thought", out var thoughtProp) ||
            thoughtProp.GetString() is not { Length: > 0 } thought)
            return null;
        return thought;
    }

    /// <summary>
    /// Uppercases the first letter of a prompt for the transcript file -- users
    /// often type prompts lowercase, which reads oddly as the "Q" in a Q&amp;A
    /// document. Leaves the text untouched if it has no lowercase first letter
    /// (already capitalized, or starts with punctuation/a digit).
    /// </summary>
    private static string CapitalizeFirstLetter(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i])) continue;
            if (char.IsLower(text[i]))
                return text[..i] + char.ToUpper(text[i]) + text[(i + 1)..];
            return text;
        }
        return text;
    }

    /// <summary>
    /// Extracts just the first line of the system prompt, so the transcript records
    /// which persona/instructions produced the replies without dumping the entire --
    /// often very long -- prompt.
    /// </summary>
    private static string GetFirstParagraph(string text)
    {
        var trimmed = text.TrimStart();
        var newlineIndex = trimmed.IndexOf('\n');
        var firstLine = newlineIndex >= 0 ? trimmed[..newlineIndex] : trimmed;
        return firstLine.Trim();
    }
}
