using AgentLucyApp;
using AgentSharpLib;
using AgentSharpLib.Agent;
using AgentSharpLib.Context;
using AgentSharpLib.Llm;
using AgentSharpLib.Memory;
using AgentSharpLib.Output;
using AgentSharpLib.Telemetry;
using AgentSharpLib.Tools.Implementations;
using AgentSharpLib.Transcripts;

// ============================================================================
// AgentLucyApp - a minimal chat with Lucy, built only on AgentSharpLib.
//
// Everything agent-related (LLM client, tools, memory, sub-agents, the Lucy
// persona, saved sessions, transcripts) comes from the library; this file only
// supplies the console I/O.
// ============================================================================

// Same command line as the main app: --provider, --model, --api-key, --base-url, --timeout, --max-tokens,
// --max-iterations, --dir, --Superprompt, --prompt (one-shot), --help, --version; ~/.agentsharp/config.json
// and the AGENT_* variables apply too (see CommandLineParser). Lucy is the default persona.
var commandLine = CommandLineParser.Parse(args);
if (commandLine.ShowHelp)
{
    PrintUsage(Console.Out);
    return 0;
}
if (commandLine.ShowVersion)
{
    Console.WriteLine("AgentLucy v0.1.0");
    return 0;
}
var options = commandLine.Options;
options.SuperPrompt ??= "lucy";

// Only for an interactive session; a one-shot --prompt run leaves the window alone.
if (commandLine.Prompt is null)
    ConsoleWindow.Maximize();

// Set the process directory first: everything that reads it (the project scan, memory, session files,
// transcripts, the project superprompts folder) follows, as in the main app.
if (options.WorkingDirectory is not null)
    Directory.SetCurrentDirectory(options.WorkingDirectory);

// Tracing is off unless AGENT_ENABLE_OTEL is set, or /jaeger turns it on mid-session.
AgentTelemetry.Initialize();

// Lucy's saved conversations live apart from the main CLI's (in "lucy" beneath the output root),
// so /load and /sessions only ever show Lucy conversations. The automatic saves (before/after
// /trim, before a handoff) go here too.
var sessions = new SessionManager(Path.Combine(options.OutputRoot ?? AgentOptions.DefaultOutputRoot, "lucy"));
string? suggestedInput = null; // a command queued for the next prompt: Enter on an empty line runs it

// Personas: the built-in superprompts, plus any files in ~/.agentsharp/superprompts and
// ./.agentsharp/superprompts, rescanned whenever one is added, changed or deleted.
using var personaWatcher = PersonaRegistry.WatchAndReport(Directory.GetCurrentDirectory(),
    what => Console.Error.WriteLine(what), warning => Console.Error.WriteLine(warning));

AgentSession lucy = null!; // assigned below; the approval prompt reads it later to name the current persona
try
{
    lucy = await new AgentBuilder()
        .WithOptions(options)
        .WithOutput(new ConsoleAgentOutput())
        .WithApprovalPrompt(new ConsoleApprovalPrompt(() => SystemPromptBuilder.ResolveAgentName(lucy.SuperPrompt)))
        .WithSessionManager(sessions)
        .WithPersonaUsage(new PersonaUsage())
        .BuildAsync();
}
catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
{
    Console.Error.WriteLine(ex.Message);
    PrintUsage(Console.Error);
    return 1;
}

var agentName = SystemPromptBuilder.ResolveAgentName(lucy.SuperPrompt);

if (commandLine.Prompt is null)
{
    Console.ForegroundColor = ConsoleColor.Magenta;
    Console.WriteLine($"{agentName}  ({lucy.Llm.ProviderName} / {lucy.Llm.ModelId})");
    Console.ResetColor();
    Console.WriteLine("Type a message, or /help for commands.");
}

// Ctrl+C during a reply cancels just that turn; at the prompt it exits as usual.
CancellationTokenSource? turnCts = null;
Console.CancelKeyPress += (_, e) =>
{
    if (turnCts is { } cts)
    {
        e.Cancel = true;
        cts.Cancel();
    }
};

// One-shot mode (a prompt on the command line): run a single turn and exit, as the main app does.
if (commandLine.Prompt is { } oneShotPrompt)
{
    var completed = await RunTurnAsync(oneShotPrompt);
    AgentTelemetry.Shutdown();
    return completed ? 0 : 1;
}

var running = true;
var typedHistory = new List<string>(); // what was typed at the prompt; the last 10 are saved with a session and come back on /load
sessions.CommandHistoryProvider = () => typedHistory.ToArray();
object? lastSavedHistory = null; // history object and message count at the last successful /save; /exit skips its save if unchanged
var lastSavedCount = -1;
(string Id, TranscriptOptions Options, ConversationHistory History, int Count, TranscriptSummary? Summary)? lastSave = null;
await CheckWebSearchAsync();
while (running)
{
    WritePrompt();
    var input = ReadInput();
    if (input is null)
        break; // end of input
    if (input.Trim().Length > 0 && (typedHistory.Count == 0 || typedHistory[^1] != input.Trim()))
        typedHistory.Add(input.Trim());
    input = CommandLineParser.ExpandAlias(input.Trim());
    // ReadLine cannot pre-type a line, so a queued suggestion is taken by pressing Enter on an empty line.
    var queued = suggestedInput;
    suggestedInput = null;
    if (input.Length == 0)
    {
        if (queued is null)
            continue;
        input = queued;
        Console.WriteLine($"(running {input})");
    }

    if (input.StartsWith('/'))
    {
        var parts = input.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var argument = parts.Length > 1 ? parts[1] : null;
        switch (parts[0].ToLowerInvariant())
        {
            case "/exit" or "/quit" or "/q" when string.Equals(argument, "--abort", StringComparison.OrdinalIgnoreCase):
                running = false;   // /exit --abort is /abort: no save, no transcript
                break;
            case "/exit" or "/quit" or "/q":
                // Quitting saves first, exactly as /save does (checkpoint turn, session, .docx transcript).
                // If the save did not happen (Ctrl+C during the checkpoint, a write error) stay, so nothing is lost:
                // /exit again to retry, or Ctrl+C at the prompt to quit without saving.
                // The checkpoint is skipped when a /save just ran and nothing has been added since. Either way the
                // status is listed and recorded first, for the record.
                var alreadySaved = ReferenceEquals(lastSavedHistory, lucy.History) && lastSavedCount == lucy.History.Count;
                if (lucy.History.HasConversation && !(alreadySaved ? await AddStatusToLastSaveAsync() : await SaveAsync(null, recordStatus: true)))
                {
                    Console.WriteLine("Not exiting: the session was not saved. Type /exit to try again, or press Ctrl+C at the prompt to quit without saving.");
                    break;
                }
                running = false;
                break;
            case "/abort":
                // Quit at once: no checkpoint, no session file, no transcript, no status. Whatever was saved earlier stays.
                running = false;
                break;
            case "/help" or "/h" or "/?":
                PrintHelp(SystemPromptBuilder.ResolveAgentName(lucy.SuperPrompt));
                break;
            case "/clear" or "/cls":
                // An optional persona name starts the new conversation as that persona, including one
                // just made with create_digital (see /personas).
                var clearParts = (argument ?? "").Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                try
                {
                    lucy.Reset(clearParts.Length == 0 ? null : clearParts[0]);
                    lucy.History.AddCommand($"/clear {argument}");   // prompt 1 of the new conversation
                }
                catch (ArgumentException ex)
                {
                    Console.WriteLine(ex.Message);
                    break;
                }
                agentName = SystemPromptBuilder.ResolveAgentName(lucy.SuperPrompt);
                Console.WriteLine(clearParts.Length == 0 ? "(new conversation)" : $"(new conversation with {agentName})");
                await CheckWebSearchAsync();
                // Text after the persona is submitted as the first prompt of the new conversation.
                if (clearParts.Length > 1)
                {
                    Console.WriteLine($"> {clearParts[1]}");
                    await RunTurnAsync(clearParts[1]);
                }
                break;
            case "/handoff":
                // Hand this conversation, history and all, to another persona: /handoff <persona> [prompt].
                // Any persona is allowed here (the model's handoff tool is limited to the handoff targets).
                var handoffParts = (argument ?? "").Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (handoffParts.Length == 0)
                {
                    Console.WriteLine($"Usage: /handoff <persona> [prompt]. PI stack: {lucy.DescribeHandoffStack()}");
                    break;
                }
                try
                {
                    lucy.Handoff(handoffParts[0], commandText: $"/handoff {argument}");   // the command is recorded as the caller's prompt
                }
                catch (ArgumentException ex)
                {
                    Console.WriteLine(ex.Message);
                    break;
                }
                agentName = SystemPromptBuilder.ResolveAgentName(lucy.SuperPrompt);
                // Text after the persona is submitted as the next prompt, so the new persona answers it now.
                if (handoffParts.Length > 1)
                    await RunTurnAsync(handoffParts[1]);
                break;
            case "/call":
                await RunCallAsync(argument);
                break;
            case "/repeat":
                await RunRepeatAsync(argument);
                break;
            case "/return":
                // Hand the conversation back to the persona that handed it over: /return [reason].
                if (lucy.HandoffStack.Count == 0)
                {
                    Console.WriteLine($"Nothing to return to: this conversation has not been handed over. PI stack: {lucy.DescribeHandoffStack()}");
                    break;
                }
                lucy.Return(string.IsNullOrWhiteSpace(argument) ? null : argument,
                    commandText: string.IsNullOrWhiteSpace(argument) ? "/return" : $"/return {argument}");   // recorded as the caller's prompt
                agentName = SystemPromptBuilder.ResolveAgentName(lucy.SuperPrompt);
                break;
            case "/personas":
                // "[n] [filter]": matches by name, nickname, alias or text; n keeps the first n.
                if (!SessionManager.TryParseListArgument(argument, out var personaLimit, out var personaQuery))
                {
                    Console.WriteLine("Usage: /personas [n] [filter] (n is the number of results to show)");
                    break;
                }
                var matches = PersonaRegistry.Current.Matching(personaQuery);
                var mentions = PersonaRegistry.Current.Mentioning(personaQuery);
                // One list, whether the name or the text matched: most used first (name matches win ties), then cut to n.
                // Every line has the same layout; only the text differs (the role, or where it was mentioned). "*" marks a match in the text only.
                IReadOnlyList<(Persona Persona, string Text, string Mark)> results =
                    [.. matches.Select(p => (p, p.Role, "")), .. mentions.Select(m => (m.Persona, m.Snippet, "*"))];
                if (lucy.PersonaUsage is { } tally)
                    results = tally.MostUsedFirst(results, r => r.Persona.Id);
                var found = results.Count;
                if (found == 0)
                    Console.WriteLine($"No Pando Intellectuals match '{personaQuery}'.");
                if (personaLimit is { } most)
                    results = results.Take(most).ToArray();
                var uses = lucy.PersonaUsage?.Counts();
                foreach (var (persona, text, mark) in results)
                    Console.WriteLine($"  {persona.Key + mark,-14} {persona.Name} - {text}" +
                        (persona.Source == PersonaSource.BuiltIn ? "" : $" [{persona.Source.ToString().ToLowerInvariant()}]") +
                        $" (used {uses?.GetValueOrDefault(persona.Id) ?? 0})");
                if (results.Count < found)
                    Console.WriteLine($"Showing {results.Count} of {found}.");
                break;
            case "/trim":
                if (!HistoryCompactor.TryParse(argument, out var compactPercent, out var compactDropOldest))
                {
                    Console.WriteLine("Usage: /trim -N (drop the oldest turns making up at least N% of the estimated tokens) or /trim +N | N (keep the most recent turns making up at least N%); N is 1-99.");
                    break;
                }
                // Saved before (with a transcript) and after (without), automatically: no checkpoint prompt, no model call.
                var outcome = lucy.Compact(compactPercent, compactDropOldest, commandText: $"/trim {argument}".TrimEnd());   // recorded as the caller's prompt
                if (outcome.Before is { } savedBefore)
                    Console.WriteLine(savedBefore.Describe());
                if (outcome.Result is not { } trimmed)
                {
                    Console.WriteLine("Trim cancelled: the session could not be saved first, so nothing was dropped.");
                    break;
                }
                Console.WriteLine(trimmed.TurnsDropped == 0
                    ? trimmed.DescribeNothingDropped()
                    : $"Trimmed: dropped the {trimmed.TurnsDropped} oldest turns, kept {trimmed.TurnsKept}; {(trimmed.Calibrated ? "calibrated" : "estimated")} tokens {trimmed.TokensBefore:N0} -> {trimmed.TokensAfter:N0}. The next request re-writes the prompt cache (~{trimmed.TokensAfter:N0} tokens at the cache-write price), so trim less often rather than more. The dropped turns are in the session saved before the trim.");
                if (outcome.After is { } savedAfter)
                    Console.WriteLine(savedAfter.Describe());
                break;
            case "/save":
                await SaveAsync(argument);
                break;
            case "/load" or "/resume":
                await LoadAsync(argument);
                break;
            case "/sessions" or "/ls":
                if (SessionManager.TryParseListArgument(argument, out var sessionLimit, out var sessionQuery))
                    PrintSessions(sessionLimit, sessionQuery);
                else
                    Console.WriteLine("Usage: /sessions [n] [query] (n is the number of most recent sessions to show)");
                break;
            case "/find":
                if (SessionManager.TryParseFindArgument(argument, 10, out var findLimit, out var findText, out var findWholeWord))
                    PrintFindResults(findText, findLimit, findWholeWord);
                else
                    Console.WriteLine("Usage: /find [n] <text> | /find [n] \"word\" (the first n hits, default 10, newest first; in quotes, whole words only)");
                break;
            case "/status":
                await PrintStatusAsync(argument);
                break;
            case "/summarize" or "/summarise" or "/summary":
                if (lucy.History.QuestionCount == 0)
                {
                    Console.WriteLine("Nothing to summarize yet.");
                    break;
                }
                Console.WriteLine(string.IsNullOrWhiteSpace(argument) ? "Composing the summary..." : "Composing the summary, with your guidance...");
                if (await SummarizeAsync(announce: false, guidance: argument) is { } summarized)
                {
                    Console.WriteLine("Summary");
                    Console.WriteLine(summarized.Summary);
                    Console.WriteLine($"Composed by Pando Intellectuals");
                }
                break;
            case "/abstract":
                if (lucy.History.QuestionCount == 0)
                {
                    Console.WriteLine("Nothing to summarize yet.");
                    break;
                }
                Console.WriteLine("Composing the abstract, summary and key points...");
                if (await SummarizeAsync(announce: false) is { } shown)
                {
                    Console.WriteLine("Abstract");
                    Console.WriteLine(shown.Abstract);
                    Console.WriteLine();
                    Console.WriteLine("Summary");
                    Console.WriteLine(shown.Summary);
                    Console.WriteLine();
                    Console.WriteLine("Key points");
                    foreach (var point in shown.KeyPoints)
                        Console.WriteLine($"  - {point}");
                    Console.WriteLine($"Composed by Pando Intellectuals");
                }
                break;
            case "/model":
                Console.WriteLine($"Current model: {lucy.Llm.ProviderName} / {lucy.Llm.ModelId}");
                Console.WriteLine("To change the model, restart with --model <name>.");
                break;
            case "/memory" or "/mem":
                HandleMemory(argument);
                break;
            case "/heartbeat":
                AgentFlags.Heartbeat = !AgentFlags.Heartbeat;
                Console.WriteLine(AgentFlags.Heartbeat
                    ? "Heartbeat: on (the waiting line shows the last data and ping count)"
                    : "Heartbeat: off");
                break;

            case "/sync":
                AgentFlags.SyncMode = !AgentFlags.SyncMode;
                lucy.History.AddCommand("/sync");
                Console.WriteLine(AgentFlags.SyncMode
                    ? "SyncMode: on (non-streaming replies)"
                    : "SyncMode: off (streaming replies, default)");
                break;
            case "/request":
                AgentFlags.RequestTrace = !AgentFlags.RequestTrace;
                Console.WriteLine($"RequestTrace: {AgentFlags.RequestTrace}");
                break;
            case "/history":
                AgentFlags.HistoryTrace = !AgentFlags.HistoryTrace;
                Console.WriteLine($"HistoryTrace: {AgentFlags.HistoryTrace}");
                break;
            case "/tools":
                AgentFlags.ToolsTrace = !AgentFlags.ToolsTrace;
                Console.WriteLine($"ToolsTrace: {AgentFlags.ToolsTrace}");
                break;
            case "/jaeger":
                var endpoint = argument ?? AgentTelemetry.DefaultJaegerEndpoint;
                if (!AgentTelemetry.IsValidEndpoint(endpoint))
                {
                    Console.WriteLine($"Not a valid endpoint URL: {endpoint} (expected e.g. {AgentTelemetry.DefaultJaegerEndpoint})");
                    break;
                }
                AgentTelemetry.SwitchToJaeger(endpoint);
                Console.WriteLine($"OTel export switched to Jaeger (OTLP @ {endpoint}).");
                Console.WriteLine($"View traces at {AgentTelemetry.DefaultJaegerUiUrl} (assumes Jaeger is running locally).");
                break;
            case "/transcribe":
                if (TranscriptOptions.Parse(argument ?? "", out var transcriptName, out var transcriptError, allowStart: true) is not { } transcriptOptions)
                {
                    Console.WriteLine($"{transcriptError} Usage: {TranscriptOptions.Usage}   (.md by default, or <name>.docx)");
                    break;
                }
                // No name given: <persona>-transcript-<date, 24-hour time, zone>.docx, like the transcript /save writes.
                transcriptName = transcriptName.Length == 0
                    ? lucy.SaveName(transcriptOptions.DefaultKind) + ".docx"
                    : transcriptOptions.Named(transcriptName);
                if (ConversationTranscript.PathFor(lucy.TranscriptFolder, transcriptName) is { } target && File.Exists(target)
                    && !ConfirmOverwrite(Path.GetFileName(target)))
                    Console.WriteLine("Transcript cancelled; nothing was changed.");
                else if (TryWriteTranscript(transcriptName, transcriptOptions, await SummarizeAsync()) is { } path)
                    Console.WriteLine($"Transcript written: {path}");
                break;
            default:
                // Don't send a mistyped command to Lucy as a chat message.
                Console.WriteLine($"Unknown command '{parts[0]}'. Type /help for commands.");
                break;
        }
        continue;
    }

    await RunTurnAsync(input);
}

// Flush whichever trace exporter ended up active (console, or Jaeger via /jaeger).
AgentTelemetry.Shutdown();
return 0;

// The context warning (past 95% it precedes every prompt, not just the turn that crossed it), then the prompt itself.
void WritePrompt()
{
    if (lucy.Loop.ContextWarningForPrompt() is { } contextWarning)
    {
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine($"\n{contextWarning}");
        Console.ResetColor();
    }

    Console.ForegroundColor = ConsoleColor.Magenta;
    // Numbered like the Q&A pairs in a transcript, e.g. "21 Lucy Pando> ".
    // Resolved per prompt, not once at startup: the model can hand the conversation to another persona.
    Console.Write($"\n{lucy.History.QuestionCount + 1} {SystemPromptBuilder.ResolveAgentName(lucy.SuperPrompt)}{new string('>', lucy.PromptDepth)} ");
    Console.ResetColor();
}

// /call <persona list> <prompt>: each listed persona (or group) answers the prompt, independently and at the same time; control stays with this one.
// Ctrl+C cancels the call, not the app. Returns false if it did not run to the end.
async Task<bool> RunCallAsync(string? argument)
{
    if (!CallRequest.TryParse(argument, PersonaRegistry.Current, out var request, out var callError))
    {
        Console.WriteLine(callError is not null
            ? $"Error: {callError}"
            : $"Usage: /call [--noparallel] <persona> [<persona> ...] <prompt> (personas are nicknames or aliases; the prompt is everything after the last one). Groups: {string.Join(", ", PersonaGroups.Names)}");
        return false;
    }
    var historyBeforeCall = lucy.History.Count;
    turnCts = new CancellationTokenSource();
    try
    {
        await lucy.CallWithToolAsync(request!.Personas, request.Prompt, turnCts.Token, parallel: request.Parallel, isolation: request.Isolation, referral: request.Referral, ordered: request.Ordered, typedCommand: "/call " + argument);
        return true;
    }
    catch (OperationCanceledException)
    {
        // Drop the interrupted call so no half-written turn is left behind.
        lucy.History.TruncateTo(historyBeforeCall);
        Console.WriteLine("\nCall interrupted (Ctrl+C). Control is back with the caller.");
        return false;
    }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or HttpRequestException)
    {
        Console.WriteLine(ex.Message);
        return false;
    }
    finally
    {
        turnCts.Dispose();
        turnCts = null;
    }
}

// /repeat [n] <string>: each run is shown after its own numbered prompt and dispatched as a typed line is.
async Task RunRepeatAsync(string? argument)
{
    if (!RepeatRequest.TryParse(argument, out var repeat, out var error))
    {
        Console.WriteLine(error ?? $"Usage: {RepeatRequest.Usage}");
        return;
    }
    lucy.History.AddCommand("/repeat " + argument);
    var done = await repeat!.RunAsync(async line =>
    {
        WritePrompt();
        Console.WriteLine(line);
        var input = CommandLineParser.ExpandAlias(line);
        if (!input.StartsWith('/'))
            return await RunTurnAsync(input);
        var parts = input.Split((char[]?)null, 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts[0].ToLowerInvariant() switch
        {
            "/call" => await RunCallAsync(parts.Length > 1 ? parts[1] : null),
            _ => throw new InvalidOperationException($"/repeat cannot run '{line}'.")
        };
    });
    if (done < repeat.Times)
        Console.WriteLine($"Repeat stopped: {done} of {repeat.Times} completed.");
}

// Says before the first prompt of a conversation whether web_search works.
async Task CheckWebSearchAsync()
{
    if (lucy.Tools.Get("web_search") is null)
        return;
    var bar = new ToolInputStatusLine(Console.Write, () => Console.WindowWidth, () => Console.CursorLeft == 0);
    if (!Console.IsOutputRedirected) bar.StartTimed("Checking web search", WebSearchTool.CheckTimeout);
    string? problem;
    using var skip = new CancellationTokenSource();
    turnCts = skip; // so Ctrl+C skips the check instead of closing the app
    try { problem = await WebSearchTool.CheckSearchAsync(skip.Token); }
    catch (OperationCanceledException)
    {
        bar.Stop();
        Console.WriteLine("Web search check skipped.");
        return;
    }
    finally
    {
        turnCts = null;
        bar.Stop();
    }
    if (problem is null)
    {
        Console.WriteLine("Web search: OK");
        return;
    }
    Console.ForegroundColor = ConsoleColor.Yellow;
    Console.WriteLine($"Web search is unavailable: DuckDuckGo (https://html.duckduckgo.com) check failed ({problem}).");
    Console.ResetColor();
}

// Reads one prompt. A pasted multi-line block arrives as several Enter presses, which
// Console.ReadLine() would turn into one prompt per line, so lines that are already
// waiting in the input buffer (or arrive within a few ms, for a chunked paste) are
// folded into the same prompt. A paste with no trailing newline leaves its last line
// pending until you press Enter.
static string? ReadInput()
{
    var first = Console.ReadLine();
    if (first is null || Console.IsInputRedirected)
        return first;

    var lines = new List<string> { first };
    while (KeyArrivesWithin(TimeSpan.FromMilliseconds(30)))
        lines.Add(Console.ReadLine() ?? "");
    return string.Join('\n', lines);
}

static bool KeyArrivesWithin(TimeSpan wait)
{
    var deadline = DateTime.UtcNow + wait;
    while (!Console.KeyAvailable)
    {
        if (DateTime.UtcNow >= deadline)
            return false;
        Thread.Sleep(2);
    }
    return true;
}

// Sends one message and waits until the reply is complete and recorded in the history.
// Returns false if the turn was interrupted.
async Task<bool> RunTurnAsync(string input, PromptKind kind = PromptKind.Std)
{
    var historyBeforeTurn = lucy.History.Count;
    turnCts = new CancellationTokenSource();
    try
    {
        await lucy.SendAsync(input, turnCts.Token, kind);
        return true;
    }
    catch (OperationCanceledException)
    {
        // Drop the interrupted exchange so the next turn starts clean.
        lucy.History.TruncateTo(historyBeforeTurn);
        Console.WriteLine("\n(interrupted)");
        return false;
    }
    finally
    {
        turnCts.Dispose();
        turnCts = null;
    }
}

// Asks before replacing something that already exists; anything but "y" is a no.
bool ConfirmOverwrite(string what)
{
    Console.Write($"{what} already exists. Overwrite? [y/N] ");
    return string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase);
}

// Saves the conversation, plus a .docx transcript of it next to the project (same
// as the main CLI's /save).
async Task<bool> SaveAsync(string? id, bool recordStatus = false)
{
    // The transcript flags only shape the .docx transcript written with the save;
    // they are stripped before the id reaches the session file.
    if (TranscriptOptions.Parse(id ?? "", out var saveId, out var saveError) is not { } saveOptions)
    {
        Console.WriteLine($"{saveError} Usage: /save [id] [--tools] [--thinking|--no-thinking] [--chain] [--memory] [--nohandoff]");
        return false;
    }
    id = saveId.Length > 0 ? saveId : null;
    // Saving under a name that is already taken replaces that session and its transcript for good, so ask first --
    // before the checkpoint turn, which would otherwise be spent on a save that is declined.
    if (id is not null
        && (sessions.Exists(id) || File.Exists(lucy.SavedTranscriptPath(id))))
    {
        if (!ConfirmOverwrite($"'{id}' (the saved session and/or its .docx transcript)"))
        {
            Console.WriteLine("Save cancelled; nothing was changed.");
            return false;
        }
    }
    // Checkpoint first: a normal turn, so the marker and the reply are part of the
    // conversation (and the transcript) before it is written out.
    var historyBeforeCheckpoint = lucy.History.Count;
    if (!await RunTurnAsync($"Checkpoint (/save) {LocalTime.Format(DateTimeOffset.Now, LocalTime.Seconds)}", kind: PromptKind.Chk))
    {
        // A cancelled turn is rolled back (Ctrl+C: honour it); a failed one left the marker in
        // the history, so save anyway.
        if (lucy.History.Count <= historyBeforeCheckpoint)
        {
            Console.WriteLine("Checkpoint did not complete; session not saved.");
            return false;
        }
        Console.WriteLine("Checkpoint failed; saving the session anyway.");
    }
    // /exit: the status goes on the record after the checkpoint, so it is in the files written next.
    // It is printed last, after the abstract, summary and key points (below).
    var exitStatus = recordStatus ? await PrintStatusAsync(print: false) : null;
    // No name given: <persona>-saved-<date, 24-hour time, zone>, named after the checkpoint turn so it carries the persona in charge now.
    var savedId = await sessions.SaveAsync(lucy.History, id ?? lucy.SaveName("saved"), lucy.HandoffState);
    if (savedId is null)
    {
        Console.WriteLine($"Could not save session '{id}'.");
        return false;
    }
    // Both files are written before anything optional: the provider's token count is a nicety (bounded to a few
    // seconds, and it cannot throw), so it can't hold up or break the save.
    var saveSummary = await SummarizeAsync();
    var savedPath = TryWriteTranscript(savedId, saveOptions, saveSummary, saved: true);
    await lucy.Loop.RefreshTokenCountAsync();
    Console.WriteLine($"Session saved: {savedId} ({lucy.History.Count} messages, {lucy.History.QuestionCount} questions, {lucy.Loop.DescribeTokenCount()})");
    if (savedPath is { } path)
        Console.WriteLine($"Transcript written: {path}");
    lastSavedHistory = lucy.History;
    lastSavedCount = lucy.History.Count;
    lastSave = (savedId, saveOptions, lucy.History, lucy.History.Count, saveSummary);
    if (exitStatus is not null) PrintExitReport(saveSummary, exitStatus);
    return true;
}

// /exit just after a /save: the status is added to that session and transcript, with no second checkpoint.
async Task<bool> AddStatusToLastSaveAsync()
{
    var rows = await PrintStatusAsync();
    // Only when this run's own /save is still current (the status record is the one entry added since); a session
    // that was merely loaded is left as it is.
    if (lastSave is not { } last || !ReferenceEquals(last.History, lucy.History) || last.Count + 1 != lucy.History.Count)
        return true;
    if (await sessions.SaveAsync(lucy.History, last.Id, lucy.HandoffState) is null)
    {
        Console.WriteLine($"Could not add the status to session '{last.Id}'.");
        return false;
    }
    var written = TryWriteTranscript(last.Id, last.Options, last.Summary, saved: true) is not null;
    if (rows is not null) PrintExitReport(last.Summary, rows);
    return written;
}

// /find: the first hits for the text across the saved sessions, newest chain first, each with the session it is in
// (the number is the one /sessions lists).
void PrintFindResults(string text, int limit, bool wholeWord)
{
    var all = sessions.ListSessions();
    var numbers = all.Select((s, i) => (s.Id, Number: i + 1)).ToDictionary(x => x.Id, x => x.Number, StringComparer.OrdinalIgnoreCase);
    var hits = sessions.Find(text, limit, all, wholeWord);
    if (hits.Count == 0)
    {
        Console.WriteLine($"No saved session contains {(wholeWord ? "the word " : "")}'{text}'.");
        return;
    }
    foreach (var group in hits.GroupBy(h => h.SessionId, StringComparer.OrdinalIgnoreCase))
    {
        Console.WriteLine($"{(numbers.TryGetValue(group.Key, out var n) ? n + ". " : "")}{group.Key}");
        foreach (var hit in group)
        {
            var when = hit.Timestamp is { } t ? $", {LocalTime.Format(t, LocalTime.Minutes)}" : "";
            Console.WriteLine($"    {hit.MessageNumber}/{hit.MessageCount} ({hit.Role}{when}) {hit.Snippet}");
        }
    }
    if (hits.Count == limit)
        Console.WriteLine($"First {limit} hits; /find {limit * 2} {(wholeWord ? $"\"{text}\"" : text)} shows more. /load <id> continues a session.");
}

async Task LoadAsync(string? id)
{
    if (id is null)
    {
        Console.WriteLine("Usage: /load <session-id>   (see /sessions)");
        return;
    }
    var history = await sessions.LoadAsync(id);
    if (history is null)
    {
        Console.WriteLine($"Session not found: {id}");
        return;
    }
    lucy.Restore(history, await sessions.LoadHandoffAsync(id), sessions.LoadState(id) is { } state ? state with { Approvals = null } : null); // the handoff stack, if it was handed over
    var savedCommands = sessions.LoadCommandHistory(id); // the loaded session's last typed commands, then this run's
    if (savedCommands.Count > 0)
    {
        var typedThisRun = typedHistory.ToList();
        typedHistory.Clear();
        typedHistory.AddRange(savedCommands);
        foreach (var typed in typedThisRun)
            if (typedHistory[^1] != typed) typedHistory.Add(typed);
    }
    await lucy.Loop.RefreshTokenCountAsync(); // the provider's own count, when it will say
    Console.WriteLine($"Session loaded: {id} ({history.Count} messages, {history.QuestionCount} questions, {lucy.Loop.DescribeTokenCount()})");
    // A normal turn, so the marker and the reply become part of the conversation.
    await RunTurnAsync($"Resumed (/load) {LocalTime.Format(DateTimeOffset.Now, LocalTime.Seconds)}", kind: PromptKind.Chk);
}

void PrintSessions(int? limit = null, string? query = null)
{
    var all = sessions.ListSessions();
    var matching = SessionManager.SelectSessions(all, query);
    var saved = matching.Take(limit ?? matching.Count).ToList();
    if (saved.Count == 0)
    {
        if (query is null)
        {
            Console.WriteLine("No saved sessions.");
            return;
        }
        Console.WriteLine($"No session IDs match '{query}'. /sessions only checks the IDs, not what was said; /find searches the conversations.");
        Console.WriteLine($"Press Enter on the empty prompt to run: /find {query}");
        suggestedInput = $"/find {query}";
        return;
    }
    Console.WriteLine($"{"ID",-24} {"Created",-16} Questions");
    foreach (var (_, s) in saved)
        Console.WriteLine($"{s.Id,-24} {LocalTime.Format(s.CreatedAt, LocalTime.Minutes)} {s.QuestionCount,9}");
    if (saved.Count < matching.Count)
        Console.WriteLine($"Showing the {saved.Count} most recent of {matching.Count} {(query is null ? "saved" : "matching")} sessions; /sessions lists all.");
}

async Task<IReadOnlyList<StatusRow>?> PrintStatusAsync(string? argument = null, bool print = true)
{
    if (argument?.Trim() is { Length: > 0 } flag && !flag.Equals("--chain", StringComparison.OrdinalIgnoreCase))
    {
        Console.WriteLine("Usage: /status [--chain]");
        return null;
    }
    // The same rows as the main app (see StatusReport); only the drawing differs.
    var rows = await StatusReport.BuildAsync(lucy, chain: argument is not null);
    if (print)
        foreach (var row in rows)
            Console.WriteLine(row);
    // Recorded in the history too, so /save keeps it and the transcript shows it.
    lucy.History.AddStatusRecord(string.Join(Environment.NewLine, rows));
    return rows;
}

// What /exit ends with: the abstract, summary and key points (when there are any), then the /status listing.
void PrintExitReport(TranscriptSummary? summary, IReadOnlyList<StatusRow> rows)
{
    if (summary is not null)
    {
        Console.WriteLine();
        PrintSummary(summary);
        Console.WriteLine();
    }
    foreach (var row in rows)
        Console.WriteLine(row);
}

void PrintSummary(TranscriptSummary summary)
{
    Console.WriteLine("Abstract");
    Console.WriteLine(summary.Abstract);
    Console.WriteLine();
    Console.WriteLine("Summary");
    Console.WriteLine(summary.Summary);
    Console.WriteLine();
    Console.WriteLine("Key points");
    foreach (var point in summary.KeyPoints)
        Console.WriteLine($"  - {point}");
    Console.WriteLine("Composed by Pando Intellectuals");
}

// /memory shows the shared and persona memory; /memory clear deletes the persona's, clear shared the shared one.
void HandleMemory(string? argument)
{
    if (lucy.Memory is not { } shared || lucy.PersonaMemory is not { } own)
    {
        Console.WriteLine("Memory is turned off.");
        return;
    }
    if (argument is null)
    {
        var found = false;
        foreach (var file in new[] { shared, own }.Distinct())
        {
            if (file.Read() is not { } content) continue;
            Console.WriteLine($"--- {file.FilePath} ---");
            Console.WriteLine(content);
            found = true;
        }
        if (!found) Console.WriteLine($"No memory yet ({own.FilePath}).");
        return;
    }
    var target = argument.ToLowerInvariant() switch { "clear" => own, "clear shared" => shared, _ => null };
    if (target is null)
    {
        Console.WriteLine("Usage: /memory [clear [shared]]");
        return;
    }
    var name = target.DisplayName;
    var cleared = target.Clear();
    if (cleared) lucy.History.AddCommand($"/memory {argument}");
    Console.WriteLine(cleared ? $"Cleared {name}." : $"{name} has nothing to clear.");
}

// The abstract, summary and key points for a transcript: one model call. If it fails the transcript is written without them.
async Task<TranscriptSummary?> SummarizeAsync(bool announce = true, string? guidance = null)
{
    if (announce) Console.WriteLine("Composing the abstract, summary and key points for the transcript...");
    var (summary, error) = await lucy.SummarizeForTranscriptAsync(default, guidance);
    if (summary is null)
        Console.WriteLine($"No abstract, summary or key points{(announce ? " in the transcript" : "")}: {error ?? "unknown reason"}.");
    return summary;
}

string? TryWriteTranscript(string name, TranscriptOptions? options = null, TranscriptSummary? summary = null, bool saved = false)
{
    try
    {
        string? chainNote;
        var written = saved
            ? lucy.WriteSavedTranscript(name, options, out chainNote, summary)
            : lucy.WriteTranscript(name, options, out chainNote, summary);
        if (chainNote is not null)
            Console.WriteLine(chainNote);
        return written;
    }
    catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
    {
        Console.WriteLine($"Could not write transcript: {ex.Message}");
        return null;
    }
}

static void PrintHelp(string agentName)
{
    Console.WriteLine($"""
        Commands:
          /help, /h, /?                     Show this help
          /? <query>                        Ask the answer engine: sends the prompt "ask_answer_engine <query>"
          /clear, /cls [persona] [prompt]   Start a new conversation with {agentName}, or with another persona (for example alchemist)
          /personas [n] [filter]            List the Pando Intellectuals, including ones created with create_digital; a filter matches names, aliases and superprompt text; most used first, n shows the first n
          /call [--noparallel] [--nohistory] [--nomemory] [--nofiles] [--blind[_first]] [--privatememory] <personas> <prompt>  Put the prompt to each listed persona (nicknames, aliases or groups) at the same time, each independent of the others;
                                            at most {AgentSession.MaxParallelCalls} at a time; control returns to this one. --noparallel runs them one after another. --nohistory: no conversation history, only the prompt;
                                            --nomemory: no earlier memory (they can still save new ones); --nofiles: no listing of the local files in the working folder; --blind: all three.
                                            --nohistory_first, --nomemory_first, --nofiles_first, --blind_first: only for a persona that has not answered yet. Read left to right: a later one overrides.
                                            --privatememory (off by default): each reads shared memory and its own private memory, no other persona's.
                                            A persona that says the prompt is not its own (refer tool) calls the one it names itself by default (--delegate [N], 16 in all;
                                            --depth M; --handback), or you do after everyone answered (--follow [N], 16), or nothing happens (--noreferral).
                                            Groups: {PersonaGroups.Summary}
          /repeat [n] <prompt | /call ...>  Run the prompt or /call command n times (default 2; at most 25, or what --max-repeat says), one after another,
                                            each shown and recorded as if typed, after the /repeat line itself, which takes a prompt number; Ctrl+C or a failed run stops the rest. No other command can be repeated yet
          /handoff <persona> [prompt]       Hand this conversation, with its history, to another persona, then submit the optional prompt to it
          /return [reason]                  Hand it back to the persona that handed it over (the stack is saved with /save)
          /trim -N | +N | N              Drop the oldest turns making up at least N% of the estimated tokens (-N), or keep the most recent turns making up at least N% (+N or N)
          /save [id] [--tools] [--thinking|--no-thinking] [--chain] [--memory] [--nohandoff]
                                            Send a "Checkpoint (/save)" prompt, wait for the reply, then save (and a .docx transcript; the flags shape the transcript only)
          /load, /resume <id>               Continue a saved conversation (sends a "Resumed (/load)" prompt)
          /sessions, /ls [n] [query]        List saved conversations, or those whose id contains the query; n shows only the n most recent
          /find [n] <text>                  Search what was said in the saved conversations (quote a word for whole words only)
          /status [--chain]                 Model, superprompts, handoff stack, tools, token usage, directory; --chain adds the whole chain's figures on the same line
          /summarize [prompt] (or /summary) Show a summary of the conversation as it is now: the Summary section alone (one model call); the optional prompt is guidance, /abstract takes none
          /abstract                         Show an abstract, summary and key points of the conversation as it is now (one model call)
          /model                            Show the current provider and model
          /memory, /mem [clear [shared]]    Show memory; clear {agentName}'s, or the shared one
          /transcribe [name] [Qn] [--tools] [--thinking|--no-thinking] [--chain] [--memory] [--nohandoff]
                                            Write a Q&A transcript (<name>.md, or <name>.docx);
                                            --tools adds tool calls and results, --thinking (default) keeps thoughts, --no-thinking omits,
                                            --chain adds the turns /trim dropped, --memory includes memories, --nohandoff drops Handoff: and Return: entries and extra blank lines (/transcribe also adds -handoff to the file name),
                                            Qn (or Cn, Sn...) begins at that prompt
          /abort, /exit --abort              Quit at once without the save /exit does: no checkpoint, session or transcript
          /exit, /quit, /q                  Do a /save (checkpoint, session and .docx transcript), then quit; if the save fails it stays (retry, or Ctrl+C at the prompt to quit without saving)
          Ctrl+C                            Interrupt {agentName} mid-reply (at the prompt: quit)

        Diagnostics:
          /sync                             Toggle streaming vs. non-streaming replies
          /heartbeat                        Toggle last-data and ping details on the waiting line
          /request                          Toggle dumping each request sent to the model
          /history                          Toggle dumping the conversation history with each request
          /tools                            Toggle dumping the tool definitions with each request
          /jaeger [endpoint]                Send OpenTelemetry traces to Jaeger (default {AgentTelemetry.DefaultJaegerEndpoint})
        """);
}

// The same --help text as the main app has (both build it from CommandLineParser's tables).
static void PrintUsage(TextWriter output)
{
    output.WriteLine("AgentLucy - chat with a digital person (the main app's sibling: same options and commands)");
    output.WriteLine();
    output.WriteLine("USAGE:");
    output.WriteLine("  AgentLucyApp                        Start interactive chat");
    output.WriteLine("  AgentLucyApp \"hello\"                One-shot mode");
    output.WriteLine("  AgentLucyApp --prompt \"hello\"      One-shot mode (explicit)");
    output.WriteLine();
    output.WriteLine("OPTIONS:");
    foreach (var (flags, description) in CommandLineParser.OptionHelp(CommandLineParser.SuperPromptHelp("lucy")))
        output.WriteLine($"  {flags,-26}{description}");
    output.WriteLine();
    output.WriteLine("ENVIRONMENT VARIABLES:");
    foreach (var (name, description) in CommandLineParser.EnvironmentHelp)
        output.WriteLine($"  {name,-26}{description}");
    output.WriteLine();
    output.WriteLine("REPL COMMANDS:");
    foreach (var (command, description) in CommandLineParser.ReplCommandHelp)
        output.WriteLine($"  {command,-30}{description}");
}
