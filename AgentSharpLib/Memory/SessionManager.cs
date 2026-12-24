using System.Text.Json;
using System.Text.Json.Serialization;
using AgentSharpLib.Agent;
using AgentSharpLib.Llm;

namespace AgentSharpLib.Memory;

/// <summary>
/// Manages conversation sessions -- save, load, list, and resume.
/// Each save is a JSON file, "{id}.json", in the history folder of a session folder beneath <see cref="Root"/>.
/// </summary>
public class SessionManager
{
    private const string HistoryFolder = "history";

    /// <summary>The folder holding the session folders.</summary>
    public string Root { get; }

    /// <summary>Supplies the running environment to write into every save (set by the session that owns this manager).</summary>
    public Func<SessionEnvironment?>? EnvironmentProvider { get; set; }

    /// <summary>The session folder new saves go in (set by the session that owns this manager). Without one, each save has a folder of its own.</summary>
    public Func<string?>? FolderProvider { get; set; }

    /// <summary>What a save records of the run's usage (tokens, time, tool and wait stats); see <see cref="UsageSnapshot"/>.</summary>
    public Func<UsageSnapshot?>? UsageProvider { get; set; }

    /// <summary>Supplies what a save records for a /load to carry on from (set by the session that owns this manager).</summary>
    public Func<SessionState?>? StateProvider { get; set; }

    /// <summary>How many of the most recent console commands/prompts a save keeps (in the session file only, never in a transcript).</summary>
    public const int CommandHistoryLimit = 10;

    /// <summary>Supplies the console's command history (oldest first); a save keeps the last <see cref="CommandHistoryLimit"/>.</summary>
    public Func<IReadOnlyList<string>?>? CommandHistoryProvider { get; set; }

    /// <summary>The console command history saved with <paramref name="sessionId"/>, oldest first; empty if none was saved or the file cannot be read.</summary>
    public IReadOnlyList<string> LoadCommandHistory(string sessionId)
    {
        if (PathOf(sessionId) is not { } path) return [];
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (!document.RootElement.TryGetProperty("command_history", out var list) || list.ValueKind != JsonValueKind.Array) return [];
            return list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    /// <summary>Whether the saved session <paramref name="sessionId"/> can be read, and the session it continues (null if none). Does not read its messages.</summary>
    public (bool Found, string? Previous) PreviousOf(string sessionId)
    {
        try
        {
            if (PathOf(sessionId) is not { } path) return (false, null);
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return (true, document.RootElement.TryGetProperty("previous_session_id", out var previous) && previous.ValueKind == JsonValueKind.String ? previous.GetString() : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return (false, null);
        }
    }

    /// <summary>The usage recorded in the saved session <paramref name="sessionId"/>; null if it has none (saved before usage was recorded) or cannot be read.</summary>
    public UsageSnapshot? LoadUsage(string sessionId)
    {
        try
        {
            if (PathOf(sessionId) is not { } path) return null;
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object
                ? usage.Deserialize<UsageSnapshot>(JsonOptions)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>What was saved with <paramref name="sessionId"/> for a /load to carry on from; null if it cannot be read.</summary>
    public SessionState? LoadState(string sessionId)
    {
        if (PathOf(sessionId) is not { } path) return null;
        try
        {
            if (JsonSerializer.Deserialize<SessionData>(File.ReadAllText(path), JsonOptions) is not { } session) return null;
            return new SessionState
            {
                // {session folder}/history/{id}.json
                SessionFolder = Path.GetDirectoryName(Path.GetDirectoryName(path)),
                HandoffContext = session.HandoffContext,
                PersonaFolders = session.PersonaFolders ?? [],
                Approvals = session.Approvals,
                Usage = session.Usage,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes the usage as it now stands into a session already saved, so it counts what was spent after the file was written
    /// (the transcript's abstract and summary). Never throws: false if it could not be done.
    /// </summary>
    public bool RecordUsage(string sessionId) =>
        UsageProvider?.Invoke() is { } usage
        && Rewrite(sessionId, node => node["usage"] = JsonSerializer.SerializeToNode(usage, JsonOptions));

    /// <summary>Raised after a conversation has been written, by /save or an automatic save.</summary>
    public event Action? Saved;

    /// <summary>The most recent save made through this manager: which, when, how many messages it held, and how exact its token count is.</summary>
    public LastSave? LastSaved { get; private set; }

    public SessionManager(string? root = null)
    {
        Root = Path.GetFullPath(root ?? AgentOptions.DefaultOutputRoot);
        Directory.CreateDirectory(Root);
    }

    /// <summary>The session id in <paramref name="link"/>, which is an id or the full path of a history file.</summary>
    public static string IdOf(string link)
    {
        var name = Path.GetFileName(link);
        return name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? name[..^5] : name;
    }

    /// <summary>
    /// The full path of the history file for <paramref name="link"/>, an id or a full path (as <see cref="ConversationHistory.PreviousSessionId"/>
    /// holds); null if there is none. Only history files beneath <see cref="Root"/> are found: a path that is no longer there, or is
    /// anywhere else, is looked up by its file name.
    /// </summary>
    public string? PathOf(string link)
    {
        var id = IdOf(link);
        if (string.IsNullOrEmpty(id) || !Directory.Exists(Root)) return null;
        if (Path.IsPathFullyQualified(link))
        {
            var full = Path.GetFullPath(link);
            var folder = Path.GetDirectoryName(full);
            if (folder is not null && Path.GetFileName(folder).Equals(HistoryFolder, StringComparison.OrdinalIgnoreCase)
                && full.StartsWith(Path.TrimEndingDirectorySeparator(Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && File.Exists(full))
                return full;
        }
        return Directory.EnumerateDirectories(Root)
            .Select(session => Path.Combine(session, HistoryFolder, $"{id}.json"))
            .Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    /// <summary>True if a session saved under <paramref name="sessionId"/> exists (the id is cleaned the same way as when saving).</summary>
    public bool Exists(string sessionId)
    {
        return PathOf(sessionId) is not null;
    }

    /// <summary>
    /// Save a conversation to disk. Returns null (instead of throwing) if
    /// <paramref name="sessionId"/> isn't a usable file name or the write fails
    /// (e.g. permission denied) -- a bad /save shouldn't crash the REPL.
    /// </summary>
    public async Task<string?> SaveAsync(ConversationHistory history, string? sessionId = null, HandoffState? handoff = null)
    {
        if (Prepare(history, sessionId, handoff) is not { } prepared)
            return null;

        // Write to a unique temp file and rename into place so a concurrent Load,
        // or a crash mid-write, never sees a partially-written session file.
        var tempPath = $"{prepared.Path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(prepared.Path)!);
            await File.WriteAllTextAsync(tempPath, prepared.Json);
            File.Move(tempPath, prepared.Path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        NoteSaved(prepared.SafeId, history);
        Saved?.Invoke();
        return prepared.SafeId;
    }

    /// <summary>
    /// Records that <paramref name="history"/> was just loaded from the saved session <paramref name="id"/>, so "last saved"
    /// names that session (its file already holds this conversation) rather than the autosave of the one it replaced.
    /// </summary>
    public void NoteLoaded(string id, ConversationHistory history) => NoteSaved(Path.GetFileName(id), history);

    private void NoteSaved(string id, ConversationHistory history) =>
        LastSaved = new LastSave(id, DateTimeOffset.Now, history.Count, history.ContextTokens().Kind switch
        {
            TokenCountKind.Actual => "exact",
            TokenCountKind.Calibrated => "scaled from the last provider count",
            _ => "estimated from the text",
        });

    /// <summary>
    /// Writes the provider's exact token count into a session already saved. A save is written first so it can never be
    /// held up by the provider; the count arrives a moment later and is added to the same file here. Never throws:
    /// returns false if the file is missing, unreadable or cannot be rewritten.
    /// </summary>
    public bool RecordProviderTokens(string sessionId, long tokens)
    {
        if (tokens <= 0 || !Rewrite(sessionId, node =>
            {
                node.Remove("calibrated_tokens");
                node["provider_tokens"] = tokens;
            }))
            return false;
        if (LastSaved is { } last && last.Id == Path.GetFileName(sessionId))
            LastSaved = last with { TokenCount = "exact" };
        return true;
    }

    private bool Rewrite(string sessionId, Action<System.Text.Json.Nodes.JsonObject> change)
    {
        if (PathOf(sessionId) is not { } path) return false;
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path)) is not System.Text.Json.Nodes.JsonObject node) return false;
            change(node);
            File.WriteAllText(tempPath, node.ToJsonString(JsonOptions));
            File.Move(tempPath, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            try { File.Delete(tempPath); } catch (Exception) { /* nothing left to clean */ }
            return false;
        }
    }

    /// <summary>
    /// <see cref="SaveAsync"/> for callers that cannot await -- the automatic saves taken in the
    /// middle of a handoff or a /compact. Same file, same rules; returns null on the same failures.
    /// </summary>
    public string? Save(ConversationHistory history, string? sessionId = null, HandoffState? handoff = null)
    {
        if (Prepare(history, sessionId, handoff) is not { } prepared)
            return null;

        var tempPath = $"{prepared.Path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(prepared.Path)!);
            File.WriteAllText(tempPath, prepared.Json);
            File.Move(tempPath, prepared.Path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        NoteSaved(prepared.SafeId, history);
        Saved?.Invoke();
        return prepared.SafeId;
    }

    /// <summary>The id, file path and JSON for a save, or null if <paramref name="sessionId"/> isn't usable.</summary>
    private (string SafeId, string Path, string Json)? Prepare(ConversationHistory history, string? sessionId, HandoffState? handoff)
    {
        sessionId ??= Guid.NewGuid().ToString("N")[..8];

        // Path.GetFileName strips any directory portion, so an id like
        // "../../etc/passwd" or an absolutely-rooted path can't Path.Combine its
        // way outside the history folder (a leading '/' makes the second
        // Path.Combine argument rooted, silently discarding what is before it).
        var safeId = Path.GetFileName(sessionId);
        if (string.IsNullOrEmpty(safeId))
            return null;

        var state = StateProvider?.Invoke();
        var session = new SessionData
        {
            HandoffContext = state?.HandoffContext,
            PersonaFolders = state?.PersonaFolders is { Count: > 0 } folders ? folders.ToList() : null,
            Approvals = state?.Approvals,
            Id = safeId,
            CreatedAt = DateTime.UtcNow,
            MessageCount = history.Count,
            PromptOffset = history.PromptOffset,
            TurnOffset = history.TurnOffset,
            PreviousSessionId = history.PreviousSessionId,
            HandoffStack = handoff?.Stack.ToList(),
            HandoffPersona = handoff?.Persona,
            Environment = EnvironmentProvider?.Invoke(),
            Usage = UsageProvider?.Invoke(),
            CommandHistory = CommandHistoryProvider?.Invoke() is { Count: > 0 } typed ? typed.TakeLast(CommandHistoryLimit).ToList() : null,
            // The provider's exact count when there is one; else the last exact count scaled for what was added since
            // (an autosave or shutdown save cannot ask the provider); else nothing, and an estimate is made when listed.
            ProviderTokens = history.ContextTokens() is (var tokens, TokenCountKind.Actual) ? tokens : null,
            CalibratedTokens = history.ContextTokens() is (var scaled, TokenCountKind.Calibrated) ? scaled : null,
            Messages = history.Messages.Select(SerializeMessage).ToList()
        };

        // Saving under an id already used rewrites that file where it is, so an id names one file.
        var path = PathOf(safeId) ?? Path.Combine(FolderProvider?.Invoke() ?? Path.Combine(Root, safeId), HistoryFolder, $"{safeId}.json");
        return (safeId, path, JsonSerializer.Serialize(session, JsonOptions));
    }

    /// <summary>
    /// Load a conversation from disk.
    /// </summary>
    public Task<ConversationHistory?> LoadAsync(string sessionId) => Task.FromResult(Load(sessionId));

    /// <summary><see cref="LoadAsync"/> for callers that cannot await, such as writing a chained transcript.</summary>
    public ConversationHistory? Load(string sessionId)
    {
        if (PathOf(sessionId) is not { } path)
            return null;

        List<ChatMessage> chatMessages;
        int promptOffset, turnOffset;
        string? previousSessionId;
        try
        {
            var json = File.ReadAllText(path);
            var session = JsonSerializer.Deserialize<SessionData>(json, JsonOptions);
            if (session is null) return null;

            // DeserializeMessage is called here, inside the same try, not in a
            // separate loop below -- it's JSON-valid-but-malformed content (e.g. a
            // tool_use block missing "input") that this needs to catch too, not just
            // a parse failure. GetProperty throws KeyNotFoundException for a missing
            // field and GetString()/GetBoolean() throw InvalidOperationException for
            // a field of the wrong JSON type, both plausible from a hand-edited or
            // version-skewed session file.
            chatMessages = session.Messages.Select(DeserializeMessage).ToList();
            promptOffset = session.PromptOffset;
            turnOffset = session.TurnOffset;
            previousSessionId = session.PreviousSessionId;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException
            or KeyNotFoundException or InvalidOperationException)
        {
            // Corrupt/partially-written/unreadable/malformed session file -- treat
            // like "not found" rather than surfacing a raw deserialization exception.
            return null;
        }

        var history = new ConversationHistory();
        foreach (var chatMsg in chatMessages)
        {
            if (chatMsg.Role == MessageRole.Assistant)
                history.AddRestored(chatMsg);
            else if (chatMsg.Content.Any(b => b is ToolResultBlock))
                history.AddRestored(ChatMessage.ToolResults(chatMsg.Content.OfType<ToolResultBlock>()) with { Timestamp = chatMsg.Timestamp });
            else
                history.AddRestored(ChatMessage.UserText(chatMsg.GetText(), chatMsg.Kind) with { Timestamp = chatMsg.Timestamp });
        }

        history.RestoreOffsets(promptOffset, turnOffset);
        history.PreviousSessionId = previousSessionId;
        return history;
    }

    /// <summary>
    /// The handoff state saved with a session: who handed the conversation over, so it can be
    /// returned after loading. Null if the session was never handed over (including every
    /// session saved before handoff existed), or can't be read.
    /// </summary>
    public SessionEnvironment? LoadEnvironment(string sessionId)
    {
        if (PathOf(sessionId) is not { } path)
            return null;
        try
        {
            return JsonSerializer.Deserialize<SessionData>(File.ReadAllText(path), JsonOptions)?.Environment;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task<HandoffState?> LoadHandoffAsync(string sessionId)
    {
        if (PathOf(sessionId) is not { } path)
            return null;

        try
        {
            var session = JsonSerializer.Deserialize<SessionData>(await File.ReadAllTextAsync(path), JsonOptions);
            return session is { HandoffPersona: not null }
                ? new HandoffState(session.HandoffStack ?? [], session.HandoffPersona)
                : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads the optional arguments of /sessions, "[n] [query]": how many of the most recent sessions to show, a query (see
    /// <see cref="SelectSessions"/>), or both with the number first. Nothing means neither.
    /// False if the number isn't a whole number of 1 or more.
    /// </summary>
    public static bool TryParseListArgument(string? argument, out int? limit, out string? query)
    {
        limit = null;
        query = null;
        var text = argument?.Trim();
        if (string.IsNullOrEmpty(text)) return true;
        var space = text.IndexOf(' ');
        var first = space < 0 ? text : text[..space];
        var digits = first[0] is '-' or '+' ? first[1..] : first;
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit))
        {
            query = text;
            return true;
        }
        if (!int.TryParse(first, System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out var n) || n < 1)
            return false;
        limit = n;
        if (space >= 0) query = text[space..].TrimStart();
        return true;
    }

    /// <summary>
    /// <see cref="TryParseListArgument(string?, out int?, out string?)"/> plus the "-chains" switch ("--chains", "-chain" and "--chain" too), which may
    /// stand anywhere in the argument: "/sessions 10 -chains", "/sessions -chains ray".
    /// </summary>
    public static bool TryParseListArgument(string? argument, out int? limit, out string? query, out bool chains)
    {
        var tokens = (argument ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        string[] switches = ["-chains", "--chains", "-chain", "--chain"];
        chains = tokens.RemoveAll(t => switches.Contains(t, StringComparer.OrdinalIgnoreCase)) > 0;
        return TryParseListArgument(string.Join(' ', tokens), out limit, out query);
    }

    /// <summary>
    /// The top-level sessions of the chains: those no other session names as its
    /// <see cref="SessionInfo.PreviousSessionId"/>, i.e. the latest save of each conversation, newest first, optionally
    /// only those whose id contains <paramref name="query"/>. Each keeps its number in the whole list.
    /// </summary>
    public static IReadOnlyList<(int Number, SessionInfo Session)> SelectChainHeads(
        IReadOnlyList<SessionInfo> sessions, string? query = null)
    {
        var referenced = sessions.Where(s => s.PreviousSessionId is not null)
            .Select(s => s.PreviousSessionId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return SelectSessions(sessions, query).Where(s => !referenced.Contains(s.Session.Id)).ToList();
    }

    /// <summary>
    /// Reads the argument of /find: "[n] &lt;text&gt;", the text to search for and, optionally first, how many hits to return
    /// (default <paramref name="defaultLimit"/>). A lone number is the text, not n. False if there is no text or n is not a whole
    /// number of 1 or more. Text in double quotes (<c>/find 20 "fart"</c>) is a whole-word search: <paramref name="wholeWord"/> is
    /// true and <paramref name="text"/> is what is inside the quotes.
    /// </summary>
    public static bool TryParseFindArgument(string? argument, int defaultLimit, out int limit, out string text, out bool wholeWord)
    {
        limit = defaultLimit;
        text = "";
        wholeWord = false;
        var trimmed = argument?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return false;
        var space = trimmed.IndexOf(' ');
        if (space > 0 && trimmed[..space].All(char.IsAsciiDigit))
        {
            if (!int.TryParse(trimmed[..space], out limit) || limit < 1) return false;
            trimmed = trimmed[space..].TrimStart();
        }
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            var quoted = trimmed[1..^1].Trim();
            if (quoted.Length == 0) return false; // nothing between the quotes
            wholeWord = true;
            trimmed = quoted;
        }
        text = trimmed;
        return trimmed.Length > 0;
    }

    /// <summary>
    /// Matches <paramref name="text"/> where it is not part of a longer word. A word is letters and digits, which may be joined by an
    /// apostrophe (straight or curly), underscore, hyphen or ampersand when a letter or digit follows it: "fart's", "fart-knocker",
    /// "snake_fart" and "AT&amp;T" are each one word, so searching "fart" does not find them; "fart-", "'fart'", "(fart)" and "fart!" are
    /// the word "fart", and a period ends a word ("fart." at the end of a sentence).
    /// A search text that contains a period ("fart.com", "3.14") is a dotted name or number, which may run on after it ("fart.com.au",
    /// "fart.comic", "3.14159"), so only its start is bounded: it must not begin inside a longer word ("myfart.com", "13.14").
    /// Case ignored.
    /// </summary>
    internal static System.Text.RegularExpressions.Regex WholeWordPattern(string text)
    {
        const string alnum = @"[\p{L}\p{N}]", joiner = @"['’_\-&]";
        var before = $@"(?<!{alnum})(?<!{alnum}{joiner})";
        var after = text.Contains('.') ? "" : $@"(?!{alnum})(?!{joiner}{alnum})";
        return new($@"{before}{System.Text.RegularExpressions.Regex.Escape(text)}{after}",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    /// <summary>
    /// Chain search: looks for <paramref name="text"/> (case ignored) in the text of the messages (and tool results) of the saved
    /// sessions and returns the first <paramref name="limit"/> hits. It starts with the most recent chain (see
    /// <see cref="SelectChainHeads"/>) and goes down each chain from its latest session to the oldest one /compact saved; within a
    /// session the newest message comes first. A message that appears in more than one file (an earlier save of the same
    /// conversation) is reported once, from the first file that holds it.
    /// </summary>
    public IReadOnlyList<FindHit> Find(string text, int limit, IReadOnlyList<SessionInfo> sessions, bool wholeWord = false)
    {
        var hits = new List<FindHit>();
        if (text.Length == 0 || limit < 1) return hits;
        var wordPattern = wholeWord ? WholeWordPattern(text) : null;
        var byId = sessions.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenMessages = new HashSet<(DateTimeOffset, string, string)>();

        foreach (var (_, head) in SelectChainHeads(sessions))
        {
            for (var id = head.Id; id is not null && visited.Add(id); id = byId.TryGetValue(id, out var s) ? s.PreviousSessionId : null)
            {
                SessionData? data;
                try { data = JsonSerializer.Deserialize<SessionData>(File.ReadAllText(PathOf(id) ?? throw new FileNotFoundException()), JsonOptions); }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { continue; }
                if (data is null) continue;

                var personas = PersonaNames(id, data);
                var toolNames = ToolNames(data);
                for (var i = data.Messages.Count - 1; i >= 0; i--)
                {
                    var message = data.Messages[i];
                    var body = MessageText(message);
                    var at = wordPattern is null ? body.IndexOf(text, StringComparison.OrdinalIgnoreCase) : wordPattern.Match(body) is { Success: true } m ? m.Index : -1;
                    if (at < 0) continue;
                    if (message.Timestamp is { } stamp && !seenMessages.Add((stamp, message.Role, body))) continue;
                    // Who wrote it: "user", the persona's full name for an assistant reply, or the kind of local record.
                    var who = message.Role switch
                    {
                        "assistant" => message.Kind switch
                        {
                            "hnd" => "handoff", "cmp" => "compact", "sts" => "status", "err" => "error", _ => personas[i]
                        },
                        // A tool's output travels as a user-role message but is not something the user typed.
                        _ when ToolResultName(message, toolNames) is { } tool => tool,
                        _ => message.Kind switch { "sys" => "system", "chk" => "checkpoint", _ => message.Role }
                    };
                    hits.Add(new FindHit(id, i + 1, data.Messages.Count, who, message.Timestamp, Snippet(body, at, text.Length)));
                    if (hits.Count >= limit) return hits;
                }
            }
        }
        return hits;
    }

    private static readonly System.Text.RegularExpressions.Regex HandoffRecord =
        new(@"^(?:Handoff|Return): (?<from>.+?) -> (?<to>.+?)(?: \(|\. (?:PI|Handoff) stack|$)", System.Text.RegularExpressions.RegexOptions.Singleline);

    /// <summary>
    /// The persona that was answering at each message (the full name, "Andy Pando"), in step with <see cref="SessionData.Messages"/>.
    /// The handoff records in the history say where it changed, so the start is the "from" of the first one; with none (never
    /// handed over, or they were dropped by /compact) it is the persona in charge when saved, else the one the session id starts with.
    /// "assistant" when nothing says.
    /// </summary>
    private static string[] PersonaNames(string sessionId, SessionData data)
    {
        string? NameOf(string? key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            try { return AgentSharpLib.Context.SystemPromptBuilder.ResolveAgentName(key); }
            catch (ArgumentException) { return null; }
        }

        var records = data.Messages.Select(m => m.Kind == "hnd" ? HandoffRecord.Match(MessageText(m)) : null).ToList();
        var current = records.FirstOrDefault(r => r is { Success: true })?.Groups["from"].Value
                      ?? NameOf(data.HandoffPersona)
                      ?? NameOf(sessionId.Split('-')[0])
                      ?? "assistant";
        var names = new string[data.Messages.Count];
        for (var i = 0; i < names.Length; i++)
        {
            if (records[i] is { Success: true } record) current = record.Groups["to"].Value;
            names[i] = current;
        }
        return names;
    }

    /// <summary>Each tool call's id mapped to the tool's name, so a result can say which tool produced it.</summary>
    private static Dictionary<string, string> ToolNames(SessionData data)
    {
        var names = new Dictionary<string, string>();
        foreach (var block in data.Messages.SelectMany(m => m.Content))
            if (block.ValueKind == JsonValueKind.Object && block.TryGetProperty("type", out var type) && type.GetString() == "tool_use"
                && block.TryGetProperty("id", out var toolId) && block.TryGetProperty("name", out var name)
                && toolId.GetString() is { } key && name.GetString() is { } toolName)
                names[key] = toolName;
        return names;
    }

    /// <summary>The name of the tool whose result this message carries ("tool" if unknown); null if it carries no tool result.</summary>
    private static string? ToolResultName(SerializedMessage message, Dictionary<string, string> toolNames)
    {
        foreach (var block in message.Content)
            if (block.ValueKind == JsonValueKind.Object && block.TryGetProperty("type", out var type) && type.GetString() == "tool_result")
                return block.TryGetProperty("tool_use_id", out var useId) && useId.GetString() is { } key && toolNames.TryGetValue(key, out var name)
                    ? name : "tool";
        return null;
    }

    private static string MessageText(SerializedMessage message)
    {
        var parts = new List<string>();
        foreach (var block in message.Content)
        {
            if (block.ValueKind != JsonValueKind.Object || !block.TryGetProperty("type", out var type)) continue;
            var field = type.GetString() switch { "text" => "text", "tool_result" => "content", _ => null };
            if (field is not null && block.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String)
                parts.Add(value.GetString() ?? "");
        }
        return string.Join('\n', parts);
    }

    /// <summary>About 60 characters either side of the match, whitespace collapsed to single spaces, with "..." where cut.</summary>
    private static string Snippet(string body, int at, int length)
    {
        const int Context = 60;
        var start = Math.Max(0, at - Context);
        var end = Math.Min(body.Length, at + length + Context);
        var text = System.Text.RegularExpressions.Regex.Replace(body[start..end], @"\s+", " ").Trim();
        return $"{(start > 0 ? "..." : "")}{text}{(end < body.Length ? "..." : "")}";
    }

    /// <summary>
    /// The sessions whose id contains <paramref name="query"/> (case ignored), or all of them without one.
    /// Each keeps its number in the whole list, which is what /load &lt;n&gt; takes.
    /// </summary>
    public static IReadOnlyList<(int Number, SessionInfo Session)> SelectSessions(
        IReadOnlyList<SessionInfo> sessions, string? query = null)
    {
        var selected = sessions.Select((session, index) => (Number: index + 1, Session: session));
        if (query is not null)
            selected = selected.Where(s => s.Session.Id.Contains(query, StringComparison.OrdinalIgnoreCase));
        return selected.ToList();
    }

    /// <summary>
    /// List all saved sessions, most recently saved first.
    /// </summary>
    public IReadOnlyList<SessionInfo> ListSessions()
    {
        if (!Directory.Exists(Root))
            return [];

        var sessions = new List<SessionInfo>();
        var files = Directory.EnumerateDirectories(Root)
            .Select(session => Path.Combine(session, HistoryFolder))
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.GetFiles(folder, "*.json"));
        foreach (var file in files)
        {
            try
            {
                var json = File.ReadAllText(file);
                var session = JsonSerializer.Deserialize<SessionData>(json, JsonOptions);
                if (session is not null)
                {
                    sessions.Add(new SessionInfo
                    {
                        Id = session.Id,
                        CreatedAt = session.CreatedAt,
                        MessageCount = session.MessageCount,
                        PreviousSessionId = session.PreviousSessionId is { } link ? IdOf(link) : null,
                        QuestionCount = CountQuestions(session),
                        Tokens = session.ProviderTokens ?? session.CalibratedTokens ?? EstimateTokens(session),
                        TokensCalibrated = session.ProviderTokens is null && session.CalibratedTokens is not null,
                        TokensEstimated = session.ProviderTokens is null && session.CalibratedTokens is null
                    });
                }
            }
            catch
            {
                // Skip corrupt session files
            }
        }
        // CreatedAt is stamped on every save, so this is newest-saved first.
        return sessions.OrderByDescending(s => s.CreatedAt).ToList();
    }

    /// <summary>
    /// How many prompts the session holds, counted the way <see cref="ConversationHistory.QuestionCount"/> does: user messages
    /// with text (not tool results), plus any /compact dropped from the front. Works on older sessions too.
    /// </summary>
    private static int CountQuestions(SessionData session) =>
        session.PromptOffset + session.Messages.Count(m => m.Role == MessageRole.User && m.Content.Any(HasText));

    /// <summary>
    /// The messages' size in tokens, estimated from their text (see <see cref="HistoryCompactor"/>). A saved session keeps no
    /// provider count, and the estimate leaves out the system prompt and tool definitions (~28,000), so the real figure is higher.
    /// </summary>
    private static long EstimateTokens(SessionData session)
    {
        try { return HistoryCompactor.EstimateTokens(session.Messages.Select(DeserializeMessage)) + EstimatedRequestOverheadTokens; }
        catch (Exception) { return 0; } // never let a size estimate hide a session from the list
    }

    /// <summary>
    /// The system prompt and tool definitions every request carries, which a saved session does not hold: about 28,000 for
    /// a typical persona (Andy: ~21,300 + ~6,600). Added to a listing estimate so it is not short by that much.
    /// </summary>
    public const long EstimatedRequestOverheadTokens = 28_000;

    private static bool HasText(JsonElement block) =>
        block.ValueKind == JsonValueKind.Object
        && block.TryGetProperty("type", out var type) && type.GetString() == "text"
        && block.TryGetProperty("text", out var text) && !string.IsNullOrEmpty(text.GetString());

    private static bool IsUserText(ChatMessage msg) =>
        msg.Role == MessageRole.User && msg.Content.OfType<TextBlock>().Any(b => b.Text.Length > 0);

    private static SerializedMessage SerializeMessage(ChatMessage msg) => new()
    {
        Role = msg.Role,
        Timestamp = msg.Timestamp,
        Kind = IsUserText(msg) || msg.Kind is PromptKind.Err || msg.Kind.IsLocalRecord() ? msg.Kind.ToCode() : null,
        Content = msg.Content.Select(SerializeContentBlock).ToList()
    };

    private static JsonElement SerializeContentBlock(ContentBlock block)
    {
        // Must serialize with runtime type to include the abstract "type" property
        return block switch
        {
            TextBlock tb => JsonSerializer.SerializeToElement(
                new { type = "text", text = tb.Text }, JsonOptions),
            ToolUseBlock tub => JsonSerializer.SerializeToElement(
                new { type = "tool_use", id = tub.Id, name = tub.Name, input = tub.Input, parse_error = tub.ParseError }, JsonOptions),
            ToolResultBlock trb => JsonSerializer.SerializeToElement(
                new { type = "tool_result", tool_use_id = trb.ToolUseId, content = trb.Content, is_error = trb.IsError }, JsonOptions),
            _ => JsonSerializer.SerializeToElement(new { type = "unknown" }, JsonOptions)
        };
    }

    private static ChatMessage DeserializeMessage(SerializedMessage msg)
    {
        var blocks = new List<ContentBlock>();
        foreach (var element in msg.Content)
        {
            var type = element.GetProperty("type").GetString();
            switch (type)
            {
                case "text":
                    blocks.Add(new TextBlock { Text = element.GetProperty("text").GetString()! });
                    break;
                case "tool_use":
                    blocks.Add(new ToolUseBlock
                    {
                        Id = element.GetProperty("id").GetString()!,
                        Name = element.GetProperty("name").GetString()!,
                        Input = element.GetProperty("input").Clone(),
                        ParseError = element.TryGetProperty("parse_error", out var bad) && bad.ValueKind == JsonValueKind.String ? bad.GetString() : null
                    });
                    break;
                case "tool_result":
                    blocks.Add(new ToolResultBlock
                    {
                        ToolUseId = element.GetProperty("tool_use_id").GetString()!,
                        Content = element.GetProperty("content").GetString()!,
                        IsError = element.TryGetProperty("is_error", out var ie) && ie.GetBoolean()
                    });
                    break;
            }
        }

        return new ChatMessage { Role = msg.Role, Content = blocks, Timestamp = msg.Timestamp, Kind = PromptKinds.Parse(msg.Kind) };
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };
}

public record SessionData
{
    public required string Id { get; init; }
    public DateTime CreatedAt { get; init; }
    public int MessageCount { get; init; }
    /// <summary>Prompts and turns /compact dropped from the front; absent (0) in a session never compacted.</summary>
    public int PromptOffset { get; init; }
    public int TurnOffset { get; init; }
    /// <summary>The full path of the history file saved before the latest /compact (see <see cref="ConversationHistory.PreviousSessionId"/>); absent if never compacted.</summary>
    public string? PreviousSessionId { get; init; }
    /// <summary>Personas that handed the conversation over, most recent last; absent if it was never handed over.</summary>
    public List<string>? HandoffStack { get; init; }
    /// <summary>The persona in charge when saved; present only with <see cref="HandoffStack"/>.</summary>
    public string? HandoffPersona { get; init; }
    /// <summary>See <see cref="SessionState.HandoffContext"/>.</summary>
    public string? HandoffContext { get; init; }
    /// <summary>See <see cref="SessionState.PersonaFolders"/>.</summary>
    public List<string>? PersonaFolders { get; init; }
    /// <summary>See <see cref="SessionState.Approvals"/>.</summary>
    public Safety.ApprovalGrants? Approvals { get; init; }
    /// <summary>The running environment when saved (provider, model, switches); absent in sessions saved before it was recorded.</summary>
    public SessionEnvironment? Environment { get; init; }
    /// <summary>The run's usage totals when saved, for /status --chain; absent in sessions saved before it was recorded.</summary>
    public UsageSnapshot? Usage { get; init; }
    /// <summary>The last console commands/prompts typed (up to 10, oldest first), restored into Up/Down recall on /load; absent in older sessions.</summary>
    public List<string>? CommandHistory { get; init; }
    /// <summary>The provider's own token count for the last request, when it was exact at save time; absent otherwise and in older sessions.</summary>
    public long? ProviderTokens { get; init; }
    /// <summary>When there was no exact count: the last exact count plus the growth since, scaled (an estimate anchored to a real figure). Absent otherwise.</summary>
    public long? CalibratedTokens { get; init; }
    public required List<SerializedMessage> Messages { get; init; }
}

public record SerializedMessage
{
    public required string Role { get; init; }
    /// <summary>Absent in sessions saved before timestamps were recorded.</summary>
    public DateTimeOffset? Timestamp { get; init; }
    /// <summary>"std" (typed by the user), "sys" (loop nudge) or "chk" (/save and /load checkpoint) on user text messages; absent otherwise and in older sessions (read as std).</summary>
    public string? Kind { get; init; }
    public required List<JsonElement> Content { get; init; }
}

/// <summary>One /find hit: the session file, which message in it (1-based), who wrote it, when, and the text around the match.</summary>
public record FindHit(string SessionId, int MessageNumber, int MessageCount, string Role, DateTimeOffset? Timestamp, string Snippet);

/// <summary>The latest save: <paramref name="TokenCount"/> says how its token count was arrived at ("exact", "scaled from the last provider count", "estimated from the text").</summary>
public sealed record LastSave(string Id, DateTimeOffset At, int MessageCount, string TokenCount);

public record SessionInfo
{
    public required string Id { get; init; }
    public DateTime CreatedAt { get; init; }
    public int MessageCount { get; init; }
    /// <summary>The session saved before the latest /compact, which this one continues; null if none.</summary>
    public string? PreviousSessionId { get; init; }
    /// <summary>Prompts in the session (the number the REPL and transcripts count), a more meaningful size than messages.</summary>
    public int QuestionCount { get; init; }
    /// <summary>The session's size in tokens: the provider's count when the save recorded one, else that count scaled for later growth (<see cref="TokensCalibrated"/>), else an estimate from the message text (<see cref="TokensEstimated"/>).</summary>
    public long Tokens { get; init; }
    /// <summary>True when <see cref="Tokens"/> is a pure estimate from the message text (no provider count was ever saved), plus a typical ~28,000 for the system prompt and tools.</summary>
    public bool TokensEstimated { get; init; }
    /// <summary>True when <see cref="Tokens"/> is the provider's last count scaled for what was added after it: close, but not exact.</summary>
    public bool TokensCalibrated { get; init; }
}
