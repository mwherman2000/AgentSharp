using AgentSharpLib;
using AgentSharpLib.Agent;
using AgentSharpLib.Context;
using AgentSharpLib.Llm;
using AgentSharpLib.Memory;
using AgentSharpLib.Output;
using AgentSharpLib.Telemetry;
using AgentSharpLib.Transcripts;
using AgentSharpLib.Tools.Implementations;
using Spectre.Console;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AgentSharpApp.Ui;

/// <summary>
/// The main REPL (Read-Eval-Print Loop) host.
/// Manages the interactive session, handles slash commands,
/// and delegates user messages to the agent loop.
/// </summary>
public class ReplHost
{
    private readonly AgentSession _session;
    private const int StartupSessionLimit = 10;
    private readonly SessionManager _sessions;
    private readonly List<string> _inputHistory = new();
    private CancellationTokenSource? _turnCts;

    public ReplHost(AgentSession session, SessionManager sessions)
    {
        _session = session;
        _sessions = sessions;
        _sessions.CommandHistoryProvider = () => _inputHistory.ToArray();
        WireEvents();
    }

    /// <summary>
    /// Start the interactive REPL loop.
    /// </summary>
    public async Task RunAsync(CancellationToken ct = default)
    {
        Console.CancelKeyPress += OnCancelKeyPress;

        // Windows shutdown, restart, logoff and console-window close arrive as SIGTERM/SIGHUP.
        using var termReg = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnTerminationSignal);
        using var hupReg = PosixSignalRegistration.Create(PosixSignal.SIGHUP, OnTerminationSignal);

        // Visual Studio's Stop Debugging kills the process with no signal, so while a debugger is attached,
        // keep a rolling session file up to date instead.
        using var debugAutosaveCts = new CancellationTokenSource();
        if (Debugger.IsAttached)
            _ = DebugAutosaveLoopAsync(debugAutosaveCts.Token);

        // The web search check runs while the banner and recent sessions are read and printed, so startup waits for the slower of the two.
        await CheckWebSearchAsync(ct, () =>
        {
            PrintWelcome();
            PrintSessionChains(StartupSessionLimit);
        });

        while (!ct.IsCancellationRequested)
        {
            WriteContextWarning();
            AnsiConsole.WriteLine();
            var input = ReadMultiLineInput(_inputHistory);

            if (string.IsNullOrWhiteSpace(input))
                continue;

            // Record in history (skip consecutive duplicates)
            if (_inputHistory.Count == 0 || _inputHistory[^1] != input)
                _inputHistory.Add(input);

            // After recording, so Up recalls what was typed.
            input = CommandLineParser.ExpandAlias(input);

            // Parse and dispatch slash commands. Unlike the regular-message path
            // below, this had no exception handling at all -- an exception from
            // parsing (a bare "/" used to throw IndexOutOfRangeException, now fixed
            // at the source, but this stays as defense in depth) or from any command
            // handler (e.g. a corrupt /load session file) would propagate straight
            // out of RunAsync and take down the entire interactive session over a
            // single command, not just fail that one command.
            try
            {
                var command = CommandParser.Parse(input);
                if (command.Type != CommandType.None)
                {
                    var shouldContinue = await HandleCommandAsync(command, ct);
                    if (!shouldContinue)
                        break;
                    continue;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AnsiConsole.MarkupLine($"\n[red]Error:[/] {Markup.Escape(ex.Message)}");
                continue;
            }

            // Regular message -- send to agent loop
            await RunTurnAsync(input, ct);
        }

        debugAutosaveCts.Cancel();
        Console.CancelKeyPress -= OnCancelKeyPress;
        AnsiConsole.MarkupLine("[dim]Goodbye![/]");
    }

    // Says before the first prompt of a conversation whether web_search works. The check starts first and
    // runs while <paramref name="meanwhile"/> does, so only what is left of it is waited for.
    private async Task CheckWebSearchAsync(CancellationToken ct, Action? meanwhile = null)
    {
        if (_session.Tools.Get("web_search") is null)
        {
            meanwhile?.Invoke();
            return;
        }
        using var skip = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Task.Run, so that nothing in the request's synchronous start holds up what runs meanwhile.
        var check = Task.Run(() => WebSearchTool.CheckSearchAsync(skip.Token), skip.Token);
        meanwhile?.Invoke();

        var bar = new ToolInputStatusLine(Console.Write, () => Console.WindowWidth, () => Console.CursorLeft == 0);
        if (!Console.IsOutputRedirected && !check.IsCompleted) bar.StartTimed("Checking web search", WebSearchTool.CheckTimeout);
        string? problem;
        _turnCts = skip; // so Ctrl+C skips the check instead of closing the app
        try { problem = await check; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            bar.Stop();
            AnsiConsole.MarkupLine("[dim]Web search check skipped.[/]");
            return;
        }
        finally
        {
            _turnCts = null;
            bar.Stop();
        }
        if (problem is null)
            AnsiConsole.MarkupLine("[dim]Web search: OK[/]");
        else
            AnsiConsole.MarkupLine($"[orange1]Web search is unavailable: DuckDuckGo (https://html.duckduckgo.com) check failed ({Markup.Escape(problem)}).[/]");
    }

    /// <summary>
    /// Sends one message through the agent loop and waits until the reply is complete and
    /// recorded in the history. Returns false if the turn was interrupted or failed.
    /// </summary>
    /// <summary>Run a /call, interruptible like a turn. Control is back with the caller afterwards whatever happens; an interrupted call leaves no half-written turn behind.</summary>
    private static bool IsUnknownOption(string error) => error.StartsWith("Unknown option", StringComparison.Ordinal);

    // Orange for a mistyped option; yellow for the other things said in place of running the command.
    private static string OptionErrorColor(string error) => IsUnknownOption(error) ? "orange1" : "yellow";

    private async Task<bool> RunCallAsync(string? argument, CancellationToken ct)
    {
        // /call <persona list> <prompt>: each listed persona (or group) answers the prompt, independently and at the same time; control stays with this one.
        var resume = string.Equals(argument?.Trim(), CallRequest.Resume, StringComparison.OrdinalIgnoreCase);
        CallRequest? request = null;
        string? callError = null;
        if (!resume && !CallRequest.TryParse(argument, PersonaRegistry.Current, out request, out callError))
        {
            if (callError is not null && IsUnknownOption(callError)) AnsiConsole.MarkupLine($"[orange1]Error: {Markup.Escape(callError)}[/]");
            else if (callError is not null) AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(callError)}");
            else AnsiConsole.MarkupLine("[yellow]Usage:[/] /call [[--noparallel]] <persona> [[<persona> ...]] <prompt> (personas are nicknames or aliases; the prompt is everything after the last one). Groups: " + Markup.Escape(string.Join(", ", PersonaGroups.Names)));
            return false;
        }
        _turnCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var historyCountBeforeCall = _session.History.Count;
        try
        {
            if (resume) await _session.ResumeCallAsync(_turnCts.Token, "/call " + argument);
            else await _session.CallWithToolAsync(request!.Personas, request.Prompt, _turnCts.Token, request.Parallel, request.Isolation, request.Referral, request.Ordered, "/call " + argument);
            return true;
        }
        catch (CallInterruptedException ex)
        {
            AnsiConsole.MarkupLine($"\n[yellow]{Markup.Escape(ex.Message)}[/]");
        }
        catch (OperationCanceledException)
        {
            _session.History.TruncateTo(historyCountBeforeCall);
            AnsiConsole.MarkupLine("\n[yellow]Call interrupted (Ctrl+C). Control is back with the caller.[/]");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
        }
        catch (HttpRequestException ex)
        {
            AnsiConsole.MarkupLine($"\n[red]API Error:[/] {Markup.Escape(ex.Message)}");
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"\n[red]Error:[/] {Markup.Escape(ex.Message)}");
        }
        finally
        {
            var completedCts = _turnCts;
            _turnCts = null;
            completedCts.Dispose();
        }
        return false;
    }

    /// <summary>
    /// /repeat [n] &lt;string&gt;: each run is shown after its own numbered prompt and dispatched as a typed line is.
    /// </summary>
    private async Task RunRepeatAsync(string? argument, CancellationToken ct)
    {
        if (!RepeatRequest.TryParse(argument, out var repeat, out var error))
        {
            AnsiConsole.MarkupLine(error is null
                ? $"[yellow]Usage:[/] {Markup.Escape(RepeatRequest.Usage)}"
                : $"[red]Error:[/] {Markup.Escape(error)}");
            return;
        }
        _session.History.AddCommand("/repeat " + argument);
        var done = await repeat!.RunAsync(async line =>
        {
            if (ct.IsCancellationRequested) return false;
            WriteContextWarning();
            AnsiConsole.WriteLine();
            WritePromptPrefix();
            Console.WriteLine(line);
            var input = CommandLineParser.ExpandAlias(line);
            var command = CommandParser.Parse(input);
            return command.Type switch
            {
                CommandType.None => await RunTurnAsync(input, ct),
                CommandType.Call => await RunCallAsync(command.Argument, ct),
                _ => throw new InvalidOperationException($"/repeat cannot run '{line}'.")
            };
        });
        if (done < repeat.Times)
            AnsiConsole.MarkupLine($"[yellow]Repeat stopped: {done} of {repeat.Times} completed.[/]");
    }

    /// <summary>!command: run the command in a new pwsh session on the user's own console. Nothing is sent to the model or recorded in the history.</summary>
    private async Task RunUserShellAsync(string? script, CancellationToken ct)
    {
        if (script is null)
        {
            AnsiConsole.MarkupLine("[yellow]Usage:[/] !<command>   runs the command in a new pwsh session");
            return;
        }
        Process? process = null;
        try
        {
            var (shell, args) = AgentSharpLib.Tools.Implementations.RunShellTool.GetUserPowerShellCommand(script);
            process = Process.Start(new ProcessStartInfo { FileName = shell, Arguments = args, UseShellExecute = false })
                      ?? throw new InvalidOperationException("pwsh did not start.");
            using var registration = ct.Register(() => { try { process.Kill(true); } catch { } });
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0)
                AnsiConsole.MarkupLine($"[dim]Exit code: {process.ExitCode}[/]");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
        }
        finally
        {
            process?.Dispose();
        }
    }

    private async Task<bool> RunTurnAsync(string input, CancellationToken ct, PromptKind kind = PromptKind.Std)
    {
        _turnCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var historyCountBeforeTurn = _session.History.Count;
        try
        {
            await _session.SendAsync(input, _turnCts.Token, kind);
            return true;
        }
        catch (CallInterruptedException ex)
        {
            // A call the model made: the turn and the finished answers stay.
            AnsiConsole.MarkupLine($"\n[yellow]{Markup.Escape(ex.Message)}[/]");
        }
        catch (OperationCanceledException)
        {
            // Roll back so the interrupted user message and any partial
            // assistant/tool-result messages don't linger in history.
            _session.History.TruncateTo(historyCountBeforeTurn);
            AnsiConsole.MarkupLine(_turnCts.IsCancellationRequested && !ct.IsCancellationRequested
                ? "\n[yellow]Interrupted (Ctrl+C). Returning to prompt.[/]"
                : "\n[yellow]Cancelled. OperationCanceledException[/]");
        }
        catch (HttpRequestException ex)
        {
            AnsiConsole.MarkupLine($"\n[red]API Error:[/] {Markup.Escape(ex.Message)}");
            AnsiConsole.MarkupLine("[dim]Check your API key and network connection.[/]");
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"\n[red]Error:[/] {Markup.Escape(ex.Message)}");
        }
        finally
        {
            var completedCts = _turnCts;
            _turnCts = null;
            completedCts.Dispose();
        }
        return false;
    }

    /// <summary>
    /// Intercepts Ctrl+C while a prompt is being processed: cancels the in-flight
    /// turn and returns control to the input prompt instead of terminating the
    /// process. Outside of turn processing, Ctrl+C falls through to the default
    /// behavior (process termination).
    /// </summary>
    private void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e)
    {
        var cts = _turnCts;
        if (cts is null)
            return;

        e.Cancel = true;
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Turn finished and disposed its token source between the null-check
            // above and Cancel() -- nothing left to interrupt.
        }
    }

    private object? _debugSavedHistory;
    private int _debugSavedCount = -1;
    private readonly Dictionary<string, string> _debugSaveIds = [];

    /// <summary>
    /// Debugger attached only: every DebugAutosaveMinutes (default 1), if the history changed, overwrite the "{persona}-debugging-{time}"
    /// session file of the persona in charge (one file per persona per run, named at its first save), so a file's name always matches
    /// the persona /load brings back from it. No model call and no transcript.
    /// Skipped while a turn is running, so a half-finished turn is never written.
    /// </summary>
    private async Task DebugAutosaveLoopAsync(CancellationToken ct)
    {
        // Ticks every second and compares against the interval now in force, so /debug --autosave <n> applies at once.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var sinceLastSave = Stopwatch.StartNew();
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    if (sinceLastSave.Elapsed < TimeSpan.FromMinutes(Math.Min(AgentFlags.DebugAutosaveMinutes, 1_000_000)))
                        continue;
                    sinceLastSave.Restart();
                    if (!AgentFlags.DebugAutosave || _turnCts is not null || _session.History.Count == 0
                        || (ReferenceEquals(_debugSavedHistory, _session.History) && _debugSavedCount == _session.History.Count))
                        continue;
                    var history = _session.History;
                    var count = history.Count;
                    var handoffState = _session.HandoffState;
                    var persona = handoffState?.Persona ?? "custom";
                    if (!_debugSaveIds.TryGetValue(persona, out var debugSaveId))
                        _debugSaveIds[persona] = debugSaveId = UniqueSaveName("debugging");
                    if (await _sessions.SaveAsync(history, debugSaveId, handoffState) is not null)
                    {
                        _session.CreateSaveFolder(debugSaveId);
                        _debugSavedHistory = history;
                        _debugSavedCount = count;
                    }
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    // A background save must never disturb the session; try again next interval.
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// The OS is shutting down, restarting, logging off or closing the console. Windows kills the process a few
    /// seconds after this, too little for /exit's checkpoint turn (a model call) or the .docx transcript, so this
    /// is /exit minus those: cancel any turn in flight, then write just the session file so /load can recover it.
    /// </summary>
    private void OnTerminationSignal(PosixSignalContext context)
    {
        try
        {
            var cts = _turnCts;
            if (cts is not null)
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
                // RunTurnAsync rolls the interrupted turn back; give it a moment so no partial turn is saved.
                SpinWait.SpinUntil(() => _turnCts is null, TimeSpan.FromMilliseconds(1500));
            }

            // Always a new save, even if /save just ran: a fresh session file and transcript with their own date and time.
            if (_session.History.Count > 0)
            {
                var signal = context.Signal == PosixSignal.SIGHUP ? "SIGHUP" : "SIGTERM";
                // A local record (shown in the transcript, never sent to a provider) marking where and why it stopped.
                _session.History.AddStatusRecord(
                    $"System shutdown: the session was saved because the OS or console sent {signal} "
                    + $"({(signal == "SIGHUP" ? "console window closed" : "shutdown, restart or logoff")}) "
                    + $"at {LocalTime.Format(DateTimeOffset.Now, LocalTime.Seconds)}.");
                var id = _sessions.SaveAsync(_session.History, UniqueSaveName($"shutdown-{signal}"), _session.HandoffState)
                    .GetAwaiter().GetResult();
                if (id is not null)
                {
                    Console.WriteLine($"\nSystem is shutting down. Session saved: {id}");
                    // No model call (so no abstract or summary): just the .docx, written after the session file so a slow disk cannot lose the session.
                    try { if (_session.WriteSavedTranscript(id, null, out _) is { } transcript) Console.WriteLine($"Transcript written: {transcript}"); }
                    catch { }
                }
            }
        }
        catch
        {
            // Nothing useful to do; the process is going away.
        }
        // context.Cancel stays false: the process terminates once this returns.
    }

    // The history object and message count as of the last successful save; /exit skips its save if unchanged.
    private object? _lastSavedHistory;
    private int _lastSavedCount = -1;
    private (string Id, TranscriptOptions Options, ConversationHistory History, int Count, TranscriptSummary? Summary)? _lastSave;

    /// <summary>/save: a checkpoint turn, then the session and its .docx transcript. <paramref name="argument"/> is
    /// "[id] [--tools] [--no-thinking] [--chain] [--memory]"; with no id the name is "&lt;persona&gt;-saved-&lt;time&gt;". Also what /exit does, naming the files
    /// "&lt;persona&gt;-exit-&lt;time&gt;".</summary>
    private async Task<bool> SaveAsync(string? argument, CancellationToken ct, bool recordStatus = false, bool checkpoint = true)
    {
        // The transcript flags only shape the .docx transcript written with the
        // save; they are stripped before the id reaches the session file.
        var saveOptions = TranscriptOptions.Parse(argument ?? "", out var saveId, out var saveError);
        if (saveOptions is null)
        {
            AnsiConsole.MarkupLine($"[{OptionErrorColor(saveError!)}]{Markup.Escape(saveError!)} Usage: /save [[id]] [[--tools]] [[--thinking|--no-thinking]] [[--chain]] [[--memory]] [[--nohandoff]][/]");
            return false;
        }
        // Saving under a name that is already taken replaces that session and its transcript for good, so
        // ask first -- before the checkpoint turn, which would otherwise be spent on a save that is declined.
        if (saveId.Length > 0 && SaveTargetsExist(saveId)
            && !AnsiConsole.Confirm($"[yellow]'{Markup.Escape(saveId)}' already exists (the saved session and/or its .docx transcript). Overwrite?[/]", defaultValue: false))
        {
            AnsiConsole.MarkupLine("[yellow]Save cancelled; nothing was changed.[/]");
            return false;
        }
        // Checkpoint first: a normal turn, so the marker and the agent's reply are part
        // of the conversation (and the transcript) before it is written out.
        var historyBeforeCheckpoint = _session.History.Count;
        if (checkpoint && !await RunTurnAsync($"Checkpoint (/save) {LocalTime.Format(DateTimeOffset.Now, LocalTime.Seconds)}", ct, kind: PromptKind.Chk))
        {
            // A cancelled turn is rolled back, so this was a Ctrl+C: honour it. A failed one
            // (e.g. the context is full) still left the marker in the history: save anyway.
            if (_session.History.Count <= historyBeforeCheckpoint)
            {
                AnsiConsole.MarkupLine("[orange1]Checkpoint did not complete; session not saved.[/]");
                return false;
            }
            AnsiConsole.MarkupLine("[orange1]Checkpoint failed; saving the session anyway.[/]");
        }
        // /exit: the status goes on the record after the checkpoint, so it is in the files written next.
        // It is printed last, after the abstract, summary and key points (below).
        var exitStatus = recordStatus ? await RecordStatusAsync(ct, print: false) : null;
        // No name given: ray-saved-<date, 24-hour time, zone> (ray-exit-... on /exit). Named here, after the checkpoint turn, so it
        // carries the persona in charge now (the turn may have handed the conversation over).
        var sessionId = await _sessions.SaveAsync(_session.History, saveId.Length > 0 ? saveId : UniqueSaveName(recordStatus ? "exit" : "saved"), _session.HandoffState);
        if (sessionId is not null)
        {
            // Both files are written before anything optional: the provider's token count is a nicety
            // (bounded to a few seconds, and it cannot throw), so it can't hold up or break the save.
            var saveSummary = await SummarizeAsync(ct);
            var savedTranscriptPath = WriteTranscript(sessionId, saveOptions, saveSummary, saved: true);
            await _session.Loop.RefreshTokenCountAsync(ct);
            WarnIfCountNotExact();
            // The save is already on disk without a count; add the provider's, so /load lists the real figure, not a guess.
            if (_session.Loop.EstimateContextTokens() is (var counted, TokenCountKind.Actual))
                _sessions.RecordProviderTokens(sessionId, counted);
            _sessions.RecordUsage(sessionId); // with the summary's tokens, so a /load starts from the transcript's totals
            AnsiConsole.MarkupLine($"[green]Session saved:[/] {Markup.Escape(sessionId)} ({_session.History.Count} messages, {_session.History.QuestionCount} questions, {_session.Loop.DescribeTokenCount()})");
            if (savedTranscriptPath is not null)
                AnsiConsole.MarkupLine($"[green]Transcript written:[/] {savedTranscriptPath}");
            _lastSavedHistory = _session.History;
            _lastSavedCount = _session.History.Count;
            _lastSave = (sessionId, saveOptions, _session.History, _session.History.Count, saveSummary);
            if (exitStatus is not null) PrintExitReport(saveSummary, exitStatus);
            return true;
        }
        AnsiConsole.MarkupLine($"[red]Error:[/] Could not save session '{Markup.Escape(argument ?? "")}'.");
        return false;
    }

    /// <summary>A default save name (&lt;persona&gt;-&lt;kind&gt;-&lt;date_time&gt;) that no saved session already has: names are to the second, so a second
    /// save within it gets "-2", never replaces the first.</summary>
    private string UniqueSaveName(string kind)
    {
        var stamped = _session.SaveName(kind);
        var name = stamped;
        for (var n = 2; _sessions.Exists(name); n++) name = $"{stamped}-{n}";
        return name;
    }

    /// <summary>The abstract, summary and key points for a transcript: one model call. If it fails or is cancelled the transcript is written without them.</summary>
    private async Task<TranscriptSummary?> SummarizeAsync(CancellationToken ct)
    {
        AnsiConsole.MarkupLine("[grey]Composing the abstract, summary and key points for the transcript...[/]");
        try
        {
            var (summary, error) = await _session.SummarizeForTranscriptAsync(ct);
            if (summary is null)
                AnsiConsole.MarkupLine($"[orange1]No abstract, summary or key points in the transcript: {Markup.Escape(error ?? "unknown reason")}.[/]");
            return summary;
        }
        catch (OperationCanceledException)
        {
            AnsiConsole.MarkupLine("[yellow]Abstract, summary and key points skipped (Ctrl+C); the transcript is written without them.[/]");
            return null;
        }
    }

    /// <summary>/status: prints the listing and records it in the history (and so in /save and the transcript).</summary>
    private async Task<IReadOnlyList<StatusRow>> RecordStatusAsync(CancellationToken ct, bool chain = false, bool print = true)
    {
        // Every row is printed and also collected, so the same listing can be recorded once it is complete.
        var statusRows = await StatusReport.BuildAsync(_session, ct, chain);
        if (print) PrintStatusRows(statusRows);
        _session.History.AddStatusRecord(string.Join(Environment.NewLine, statusRows));
        return statusRows;
    }

    private static void PrintStatusRows(IReadOnlyList<StatusRow> statusRows)
    {
        foreach (var row in statusRows)
            AnsiConsole.MarkupLine($"[bold]{row.Label}:[/] {Markup.Escape(row.Value)}{(row.Note is null ? "" : $" [dim]{Markup.Escape(row.Note)}[/]")}");
    }

    /// <summary>What /exit ends with: the abstract, summary and key points (when there are any), then the /status listing.</summary>
    private static void PrintExitReport(TranscriptSummary? summary, IReadOnlyList<StatusRow> statusRows)
    {
        if (summary is not null)
        {
            AnsiConsole.WriteLine();
            PrintSummary(summary);
            AnsiConsole.WriteLine();
        }
        PrintStatusRows(statusRows);
    }

    private static void PrintSummary(TranscriptSummary summary)
    {
        AnsiConsole.MarkupLine("[bold]Abstract[/]");
        AnsiConsole.MarkupLine(Markup.Escape(summary.Abstract));
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]Summary[/]");
        AnsiConsole.MarkupLine(Markup.Escape(summary.Summary));
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]Key points[/]");
        foreach (var point in summary.KeyPoints)
            AnsiConsole.MarkupLine($"  - {Markup.Escape(point)}");
        AnsiConsole.MarkupLine("[dim]Composed by Pando Intellectuals[/]");
    }

    private async Task<bool> HandleCommandAsync(ParsedCommand command, CancellationToken ct)
    {
        // "/clear <saved-session-id>" is "/load <saved-session-id>": an argument that names a saved session
        // (and nothing else follows it) loads that session instead of clearing. Session ids carry a persona
        // and a timestamp, so they do not collide with persona names.
        if (command.Type == CommandType.Clear
            && command.Argument?.Trim() is { Length: > 0 } clearArg
            && !clearArg.Contains(' ')
            && _sessions.Exists(clearArg))
            command = new ParsedCommand(CommandType.Load, clearArg);

        switch (command.Type)
        {
            case CommandType.Help:
                PrintHelp(AnsiConsole.Console);
                break;

            case CommandType.Exit:
                if (string.Equals(command.Argument?.Trim(), "--abort", StringComparison.OrdinalIgnoreCase))
                    return false;   // /exit --abort is /abort: no save, no transcript
                // Quitting saves first, exactly as /save does (checkpoint turn, session, .docx transcript), under the
                // default name. The files are ALWAYS new, with a fresh date and time in the name, even when a /save just ran: /exit never
                // reuses or rewrites an earlier save. Only the checkpoint turn (a model call) is skipped when nothing has been added since the
                // last save. An empty conversation has nothing worth saving.
                // If the save did not happen (Ctrl+C during the checkpoint, a write error) stay, so nothing is lost:
                // /exit again to retry, or Ctrl+C at the prompt to quit without saving.
                // The checkpoint is skipped when a /save just ran and nothing has been added since. Either way the
                // status is listed and recorded first, for the record.
                var alreadySaved = ReferenceEquals(_lastSavedHistory, _session.History) && _lastSavedCount == _session.History.Count;
                if (_session.History.HasConversation
                    && !await SaveAsync(null, ct, recordStatus: true, checkpoint: !alreadySaved))
                {
                    AnsiConsole.MarkupLine("[orange1]Not exiting: the session was not saved. Type /exit to try again, or press Ctrl+C at the prompt to quit without saving.[/]");
                    break;
                }
                return false;

            case CommandType.Abort:
                // Quit at once: no checkpoint, no session file, no transcript, no status. Whatever was saved earlier stays.
                return false;

            case CommandType.History:
                AgentFlags.HistoryTrace = !AgentFlags.HistoryTrace;
                Console.WriteLine($"HistoryTrace: {AgentFlags.HistoryTrace.ToString()}");
                break;

            case CommandType.Tools:
                AgentFlags.ToolsTrace = !AgentFlags.ToolsTrace;
                Console.WriteLine($"ToolsTrace: {AgentFlags.ToolsTrace.ToString()}");
                break;

            case CommandType.Request:
                AgentFlags.RequestTrace = !AgentFlags.RequestTrace;
                Console.WriteLine($"RequestTrace: {AgentFlags.RequestTrace.ToString()}");
                break;

            case CommandType.Debug:
                if (!CommandParser.TryParseDebugAutosave(command.Argument, out var autosaveMinutes))
                {
                    AnsiConsole.MarkupLine("[yellow]Usage: /debug --autosave [[n]] (no n toggles; n <= 0 stops it; n > 0 saves every n minutes, decimals allowed)[/]");
                    break;
                }
                if (autosaveMinutes is { } requestedMinutes)
                {
                    AgentFlags.DebugAutosave = requestedMinutes > 0;
                    if (requestedMinutes > 0)
                        AgentFlags.DebugAutosaveMinutes = requestedMinutes;
                }
                else
                    AgentFlags.DebugAutosave = !AgentFlags.DebugAutosave;
                AnsiConsole.MarkupLine(AgentFlags.DebugAutosave
                    ? $"[bold]Debug autosave:[/] on, every {AgentFlags.DebugAutosaveMinutes:G} minute(s) ({(Debugger.IsAttached ? "a debugger is attached: saving" : "it only runs while a debugger is attached")})"
                    : "[bold]Debug autosave:[/] off");
                break;

            case CommandType.Heartbeat:
                AgentFlags.Heartbeat = !AgentFlags.Heartbeat;
                AnsiConsole.MarkupLine(AgentFlags.Heartbeat
                    ? "[bold]Heartbeat:[/] on (the waiting line shows the last data and ping count)"
                    : "[bold]Heartbeat:[/] off");
                break;

            case CommandType.Sync:
                AgentFlags.SyncMode = !AgentFlags.SyncMode;
                _session.History.AddCommand("/sync");
                AnsiConsole.MarkupLine(AgentFlags.SyncMode
                    ? "[bold]SyncMode:[/] on (using SendAsync, non-streaming)"
                    : "[bold]SyncMode:[/] off (using StreamAsync, default)");
                break;

            case CommandType.Shell:
                await RunUserShellAsync(command.Argument, ct);
                break;

            case CommandType.Jaeger:
                var jaegerEndpoint = string.IsNullOrWhiteSpace(command.Argument)
                    ? AgentTelemetry.DefaultJaegerEndpoint
                    : command.Argument;
                if (!AgentTelemetry.IsValidEndpoint(jaegerEndpoint))
                {
                    AnsiConsole.MarkupLine($"[red]Error:[/] Not a valid endpoint URL: {Markup.Escape(jaegerEndpoint)} [dim](expected e.g. {AgentTelemetry.DefaultJaegerEndpoint})[/]");
                    break;
                }
                AgentTelemetry.SwitchToJaeger(jaegerEndpoint);
                AnsiConsole.MarkupLine($"[green]OTel export switched to Jaeger[/] (OTLP @ {Markup.Escape(jaegerEndpoint)}).");
                AnsiConsole.MarkupLine($"[dim]View traces at {AgentTelemetry.DefaultJaegerUiUrl} (assumes Jaeger is running locally).[/]");
                break;

            case CommandType.Clear:
                var clearParts = (command.Argument ?? "").Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                try
                {
                    if (clearParts.Length > 0)
                        SystemPromptBuilder.ResolveSuperPrompt(clearParts[0]); // validate before saving anything
                    // Keep the conversation being cleared, with a transcript, automatically: no checkpoint prompt, no model call.
                    // Skipped when there is nothing to keep. A failed save stops the clear, which would otherwise lose the history.
                    if (_session.History.HasConversation && _session.AutoSave("clear", withTranscript: true) is { } clearSaved)
                    {
                        AnsiConsole.MarkupLine(clearSaved.Error is null ? $"[green]{Markup.Escape(clearSaved.Describe())}[/]" : $"[orange1]{Markup.Escape(clearSaved.Describe())}[/]");
                        if (!clearSaved.Saved)
                        {
                            AnsiConsole.MarkupLine("[orange1]Not cleared: the conversation was not saved. Use /save, then /clear.[/]");
                            break;
                        }
                    }
                    _session.Reset(clearParts.Length == 0 ? null : clearParts[0]);
                    _session.History.AddCommand($"/clear {command.Argument}");   // prompt 1 of the new conversation
                }
                catch (ArgumentException ex)
                {
                    AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
                    break;
                }
                AnsiConsole.Clear();
                PrintWelcome();
                AnsiConsole.MarkupLine("[green]Conversation cleared.[/]");
                if (clearParts.Length > 0)
                    AnsiConsole.MarkupLine($"[green]Superprompt switched to:[/] {Markup.Escape(SystemPromptBuilder.ResolveAgentName(_session.SuperPrompt))}");
                await CheckWebSearchAsync(ct);
                // Text after the persona is submitted as the first prompt of the new conversation.
                if (clearParts.Length > 1)
                {
                    AnsiConsole.MarkupLine($"[bold]>[/] {Markup.Escape(clearParts[1])}");
                    await RunTurnAsync(clearParts[1], ct);
                }
                break;

            case CommandType.Handoff:
                // Hand this conversation, history and all, to another persona: /handoff <persona> [reason].
                // Any persona is allowed here (the model's handoff tool is limited to the handoff targets).
                // The session prints the "Handoff: A -> B ... PI stack: ..." line itself.
                var handoffParts = (command.Argument ?? "").Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (handoffParts.Length == 0)
                {
                    AnsiConsole.MarkupLine($"[yellow]Usage:[/] /handoff <persona> [[prompt]]. [bold]PI stack:[/] {Markup.Escape(_session.DescribeHandoffStack())}");
                    break;
                }
                try
                {
                    _session.Handoff(handoffParts[0], commandText: $"/handoff {command.Argument}");   // the command is recorded as the caller's prompt
                }
                catch (ArgumentException ex)
                {
                    AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
                    break;
                }
                // Text after the persona is submitted as the next prompt, so the new persona answers it now.
                if (handoffParts.Length > 1)
                    await RunTurnAsync(handoffParts[1], ct);
                break;

            case CommandType.Call:
                await RunCallAsync(command.Argument, ct);
                break;

            case CommandType.Repeat:
                await RunRepeatAsync(command.Argument, ct);
                break;

            case CommandType.Personas:
                // "[n] [filter]": Pando Intellectuals whose name, nickname, alias or text contains the filter;
                // n keeps only the first n of them.
                if (!SessionManager.TryParseListArgument(command.Argument, out var personaLimit, out var personaQuery))
                {
                    AnsiConsole.MarkupLine("[yellow]Usage: /personas [[n]] [[filter]] (n is the number of results to show)[/]");
                    break;
                }
                var matches = PersonaRegistry.Current.Matching(personaQuery);
                var mentions = PersonaRegistry.Current.Mentioning(personaQuery);
                // One list, whether the name or the text matched: most used first (name matches win ties), then cut to n.
                // Every line has the same layout; only the text differs (the role, or where it was mentioned). "*" marks a match in the text only.
                IReadOnlyList<(Persona Persona, string Text, string Mark)> results =
                    [.. matches.Select(p => (p, p.Role, "")), .. mentions.Select(m => (m.Persona, m.Snippet, "*"))];
                if (_session.PersonaUsage is { } tally)
                    results = tally.MostUsedFirst(results, r => r.Persona.Id);
                var total = results.Count;
                if (total == 0)
                    AnsiConsole.MarkupLine($"[yellow]No Pando Intellectuals match[/] '{Markup.Escape(personaQuery ?? "")}'.");
                if (personaLimit is { } most)
                    results = results.Take(most).ToArray();
                var uses = _session.PersonaUsage?.Counts();
                foreach (var (persona, text, mark) in results)
                    AnsiConsole.MarkupLine($"  [bold]{Markup.Escape(persona.Key + mark),-14}[/] {Markup.Escape(persona.Name)} - {Markup.Escape(text)}" +
                        (persona.Source == PersonaSource.BuiltIn ? "" : $" [dim][[{persona.Source.ToString().ToLowerInvariant()}]][/]") +
                        $" [dim](used {uses?.GetValueOrDefault(persona.Id) ?? 0})[/]");
                if (results.Count < total)
                    AnsiConsole.MarkupLine($"[dim]Showing {results.Count} of {total}.[/]");
                break;

            case CommandType.Return:
                // Hand the conversation back to the persona that handed it over (the optional argument is
                // the reason); applies to the next prompt. The session prints the "Return: A -> B ... Handoff
                // stack: ..." line itself, the same line /status shows, so only the empty case is printed here.
                if (_session.HandoffStack.Count == 0)
                    AnsiConsole.MarkupLine($"[yellow]Nothing to return to:[/] this conversation has not been handed over. [bold]PI stack:[/] {Markup.Escape(_session.DescribeHandoffStack())}");
                else
                    _session.Return(string.IsNullOrWhiteSpace(command.Argument) ? null : command.Argument,
                        commandText: string.IsNullOrWhiteSpace(command.Argument) ? "/return" : $"/return {command.Argument}");   // recorded as the caller's prompt
                break;

            case CommandType.Trim:
                if (!HistoryCompactor.TryParse(command.Argument, out var compactPercent, out var compactDropOldest))
                {
                    AnsiConsole.MarkupLine("[yellow]Usage: /trim -N (drop the oldest turns making up at least N% of the estimated tokens) or /trim +N | N (keep the most recent turns making up at least N%); N is 1-99.[/]");
                    break;
                }
                // Saved before (with a transcript) and after (without), automatically: no checkpoint prompt, no model call.
                var outcome = _session.Compact(compactPercent, compactDropOldest, commandText: $"/trim {command.Argument}".TrimEnd());   // recorded as the caller's prompt
                if (outcome.Before is { } savedBefore)
                    AnsiConsole.MarkupLine(savedBefore.Error is null ? $"[green]{Markup.Escape(savedBefore.Describe())}[/]" : $"[orange1]{Markup.Escape(savedBefore.Describe())}[/]");
                if (outcome.Result is not { } trimmed)
                {
                    AnsiConsole.MarkupLine("[red]Trim cancelled:[/] the session could not be saved first, so nothing was dropped.");
                    break;
                }
                AnsiConsole.MarkupLine(trimmed.TurnsDropped == 0
                    ? $"[yellow]{Markup.Escape(trimmed.DescribeNothingDropped())}[/]"
                    : $"[yellow]Trimmed:[/] dropped the {trimmed.TurnsDropped} oldest turns, kept {trimmed.TurnsKept}; {(trimmed.Calibrated ? "calibrated" : "estimated")} tokens {trimmed.TokensBefore:N0} -> {trimmed.TokensAfter:N0}. The next request re-writes the prompt cache (~{trimmed.TokensAfter:N0} tokens at the cache-write price), so trim less often rather than more. The dropped turns are in the session saved before the trim.");
                if (outcome.After is { } savedAfter)
                    AnsiConsole.MarkupLine(savedAfter.Error is null ? $"[green]{Markup.Escape(savedAfter.Describe())}[/]" : $"[orange1]{Markup.Escape(savedAfter.Describe())}[/]");
                break;

            case CommandType.Save:
                await SaveAsync(command.Argument, ct);
                break;

            case CommandType.Load:
                if (command.Argument is null)
                {
                    AnsiConsole.MarkupLine("[yellow]Usage: /load <session-id> | /load <n> (number in the last /sessions list)[/]");
                    break;
                }
                var loadId = command.Argument.Trim();
                // An integer is the n-th most recent saved session (1 = newest); 0 or negative is an error.
                if (int.TryParse(loadId, System.Globalization.NumberStyles.AllowLeadingSign,
                        System.Globalization.CultureInfo.InvariantCulture, out var nth))
                {
                    if (nth < 1)
                    {
                        AnsiConsole.MarkupLine("[red]/load <n>: n must be 1 or more (the number in the last /sessions list).[/]");
                        break;
                    }
                    // The numbers are those of the list last shown: a save since then (the debug autosave runs on a timer)
                    // moves every session down one.
                    var recent = _listedSessions ?? _sessions.ListSessions();
                    if (nth > recent.Count)
                    {
                        AnsiConsole.MarkupLine($"[red]/load {nth}:[/] only {recent.Count} saved session(s).");
                        break;
                    }
                    loadId = recent[nth - 1].Id;
                }
                var history = await _sessions.LoadAsync(loadId);
                if (history is null)
                {
                    AnsiConsole.MarkupLine($"[red]Session not found:[/] {Markup.Escape(loadId)}");
                    break;
                }
                // The provider and model are fixed for this process, so a session saved under others cannot be put back:
                // ask before carrying on with the ones running now. Declining changes nothing.
                var savedEnvironment = _sessions.LoadEnvironment(loadId);
                var runningEnvironment = SessionEnvironment.Capture(_session);
                if (savedEnvironment?.ProviderModelDifference(runningEnvironment) is { } providerDifference
                    && !AnsiConsole.Confirm($"[yellow]This session was {Markup.Escape(providerDifference)}. Load it and continue with {Markup.Escape(runningEnvironment.Provider ?? "")} / {Markup.Escape(runningEnvironment.Model ?? "")}?[/] [dim](to switch, restart with --provider/--model)[/]", defaultValue: false))
                {
                    AnsiConsole.MarkupLine("[yellow]Not loaded; nothing was changed.[/]");
                    break;
                }
                // Keep the conversation being replaced, with a transcript, automatically: no checkpoint prompt, no model call.
                // Skipped only when it is empty; otherwise always a new save, even if a /save just ran. A failed save stops the load.
                if (_session.History.HasConversation
                    && _session.AutoSave("load", withTranscript: true) is { } loadSaved)
                {
                    AnsiConsole.MarkupLine(loadSaved.Error is null ? $"[green]{Markup.Escape(loadSaved.Describe())}[/]" : $"[orange1]{Markup.Escape(loadSaved.Describe())}[/]");
                    if (!loadSaved.Saved)
                    {
                        AnsiConsole.MarkupLine("[orange1]Not loaded: the current conversation was not saved. Use /save, then /load.[/]");
                        break;
                    }
                }
                // Like /clear <persona>: the persona in effect when the session was saved takes over (and the
                // handoff stack, if it was handed over). Sessions saved before the persona was recorded keep the current one.
                var state = _sessions.LoadState(loadId);
                // "Always allow" answers are asked about, not put back silently: the session file is one the agent's own tools can write.
                if (state?.Approvals is { } grants
                    && !AnsiConsole.Confirm($"[yellow]This session had \"always allow\" on for: {Markup.Escape(string.Join(", ", grants.Tools.Concat(grants.Files)))}. Turn it on again?[/]", defaultValue: false))
                    state = state with { Approvals = null };
                _session.Restore(history, await _sessions.LoadHandoffAsync(loadId), state);
                _debugSaveIds.Clear(); // the debugger autosave must not rewrite a file from before the load
                // The console's Up/Down recall: the loaded session's saved commands first, then what was typed this run (including this /load).
                var savedCommands = _sessions.LoadCommandHistory(loadId);
                if (savedCommands.Count > 0)
                {
                    var typedThisRun = _inputHistory.ToList();
                    _inputHistory.Clear();
                    _inputHistory.AddRange(savedCommands);
                    foreach (var typed in typedThisRun)
                        if (_inputHistory[^1] != typed) _inputHistory.Add(typed);
                }
                AnsiConsole.MarkupLine($"[green]Superprompt switched to:[/] {Markup.Escape(SystemPromptBuilder.ResolveAgentName(_session.SuperPrompt))}");
                // The REPL switches (sync, heartbeat, traces, debug autosave) go back as they were when it was saved; the
                // fixed settings can only be reported.
                if (savedEnvironment is not null)
                {
                    var restored = savedEnvironment.RestoreFlags();
                    if (savedEnvironment.JaegerEndpoint is { } jaeger && jaeger != AgentTelemetry.JaegerEndpoint && AgentTelemetry.IsValidEndpoint(jaeger))
                    {
                        AgentTelemetry.SwitchToJaeger(jaeger);
                        restored.Add($"traces to Jaeger at {jaeger}");
                    }
                    if (restored.Count > 0)
                        AnsiConsole.MarkupLine($"[green]Settings restored:[/] {Markup.Escape(string.Join(", ", restored))}");
                    var otherDifferences = savedEnvironment.OtherDifferences(runningEnvironment);
                    if (otherDifferences.Count > 0)
                        AnsiConsole.MarkupLine($"[yellow]Saved under different settings (not changed):[/] {Markup.Escape(string.Join("; ", otherDifferences))}");
                }
                _sessions.NoteLoaded(loadId, _session.History); // before the resume turn: the file holds exactly this conversation
                await _session.Loop.RefreshTokenCountAsync(ct); // the provider's own count, when it will say
                WarnIfCountNotExact();
                AnsiConsole.MarkupLine($"[green]Session loaded:[/] {Markup.Escape(loadId)} ({history.Count} messages, {history.QuestionCount} questions, {_session.Loop.DescribeTokenCount()})");
                if (_session.HandoffStack.Count > 0)
                    AnsiConsole.MarkupLine($"[bold]PI stack:[/] {Markup.Escape(_session.DescribeHandoffStack())}");
                // A normal turn, so the marker and the agent's reply become part of the conversation.
                await RunTurnAsync($"Resumed (/load) {LocalTime.Format(DateTimeOffset.Now, LocalTime.Seconds)}", ct, kind: PromptKind.Chk);
                break;

            case CommandType.Sessions:
                if (SessionManager.TryParseListArgument(command.Argument, out var sessionLimit, out var sessionQuery, out var sessionChains))
                {
                    if (sessionChains)
                        PrintSessionChains(sessionLimit, sessionQuery);
                    else
                        PrintSessions(sessionLimit, sessionQuery);
                }
                else
                    AnsiConsole.MarkupLine("[yellow]Usage: /sessions [[n]] [[query]] [[-chains]] (n is the number of most recent sessions to show; with -chains, of top-level sessions)[/]");
                break;

            case CommandType.Find:
                if (SessionManager.TryParseFindArgument(command.Argument, StartupSessionLimit, out var findLimit, out var findText, out var findWholeWord))
                    PrintFindResults(findText, findLimit, findWholeWord);
                else
                    AnsiConsole.MarkupLine("[yellow]Usage: /find [[n]] <text> | /find [[n]] \"word\" (the first n hits, default 10, searching the most recent chain first; in quotes, whole words only)[/]");
                break;

            case CommandType.Status:
                if (command.Argument?.Trim() is { Length: > 0 } statusArgument && !statusArgument.Equals("--chain", StringComparison.OrdinalIgnoreCase))
                {
                    AnsiConsole.MarkupLine("[yellow]Usage: /status [[--chain]][/]");
                    break;
                }
                await RecordStatusAsync(ct, chain: command.Argument is not null);
                break;

            case CommandType.Summarize:
                // Just the summary, from the same model call /abstract makes.
                if (_session.History.QuestionCount == 0)
                {
                    AnsiConsole.MarkupLine("[yellow]Nothing to summarize yet.[/]");
                    break;
                }
                AnsiConsole.MarkupLine(string.IsNullOrWhiteSpace(command.Argument) ? "[grey]Composing the summary...[/]" : "[grey]Composing the summary, with your guidance...[/]");
                try
                {
                    var (summarized, summarizeError) = await _session.SummarizeForTranscriptAsync(ct, command.Argument);
                    if (summarized is null)
                    {
                        AnsiConsole.MarkupLine($"[orange1]No summary: {Markup.Escape(summarizeError ?? "unknown reason")}.[/]");
                        break;
                    }
                    AnsiConsole.MarkupLine("[bold]Summary[/]");
                    AnsiConsole.MarkupLine(Markup.Escape(summarized.Summary));
                    AnsiConsole.MarkupLine($"[dim]Composed by Pando Intellectuals[/]");
                }
                catch (OperationCanceledException)
                {
                    AnsiConsole.MarkupLine("[yellow]Cancelled.[/]");
                }
                break;

            case CommandType.Abstract:
                if (_session.History.QuestionCount == 0)
                {
                    AnsiConsole.MarkupLine("[yellow]Nothing to summarize yet.[/]");
                    break;
                }
                AnsiConsole.MarkupLine("[grey]Composing the abstract, summary and key points...[/]");
                try
                {
                    var (abstractSummary, abstractError) = await _session.SummarizeForTranscriptAsync(ct);
                    if (abstractSummary is null)
                    {
                        AnsiConsole.MarkupLine($"[orange1]No abstract, summary or key points: {Markup.Escape(abstractError ?? "unknown reason")}.[/]");
                        break;
                    }
                    PrintSummary(abstractSummary);
                }
                catch (OperationCanceledException)
                {
                    AnsiConsole.MarkupLine("[yellow]Cancelled.[/]");
                }
                break;

            case CommandType.Model:
                AnsiConsole.MarkupLine($"[bold]Current model:[/] {_session.Llm.ProviderName} / {_session.Llm.ModelId}");
                AnsiConsole.MarkupLine("[dim]To change the model, restart with --model <name>[/]");
                break;

            case CommandType.Memory:
                if (_session.Memory is not { } shared || _session.PersonaMemory is not { } own)
                    AnsiConsole.MarkupLine("[dim]Memory is turned off.[/]");
                else if (command.Argument is "clear" or "clear shared")
                {
                    var target = command.Argument == "clear" ? own : shared;
                    var cleared = target.Clear();
                    if (cleared) _session.History.AddCommand($"/memory {command.Argument}");
                    AnsiConsole.MarkupLine(cleared
                        ? $"[green]Cleared {Markup.Escape(target.DisplayName)}.[/]"
                        : $"[dim]{Markup.Escape(target.DisplayName)} has nothing to clear.[/]");
                }
                else if (command.Argument is not null)
                    AnsiConsole.MarkupLine("[yellow]Usage: /memory [[clear [[shared]]]][/]");
                else
                {
                    var found = false;
                    foreach (var file in new[] { shared, own }.Distinct())
                    {
                        if (file.Read() is not { } mem) continue;
                        AnsiConsole.Write(new Panel(Markup.Escape(mem)).Header(Markup.Escape(file.DisplayName)));
                        found = true;
                    }
                    if (!found)
                        AnsiConsole.MarkupLine("[dim]No memory file found.[/]");
                }
                break;

            case CommandType.Transcript:
                var transcriptOptions = TranscriptOptions.Parse(command.Argument ?? "", out var transcriptName, out var transcriptError, allowStart: true);
                if (transcriptOptions is null)
                {
                    AnsiConsole.MarkupLine($"[{OptionErrorColor(transcriptError!)}]{Markup.Escape(transcriptError!)} Usage: {Markup.Escape(TranscriptOptions.Usage)}[/]");
                    break;
                }
                // No name given: ray-transcript-<date, 24-hour time, zone>.docx, like the transcript /save writes.
                transcriptName = transcriptName.Length == 0
                    ? _session.SaveName(transcriptOptions.DefaultKind) + ".docx"
                    : transcriptOptions.Named(transcriptName);
                var transcriptTarget = ConversationTranscript.PathFor(_session.TranscriptFolder, transcriptName);
                if (transcriptTarget is not null && File.Exists(transcriptTarget)
                    && !AnsiConsole.Confirm($"[yellow]{Markup.Escape(Path.GetFileName(transcriptTarget))} already exists. Overwrite?[/]", defaultValue: false))
                {
                    AnsiConsole.MarkupLine("[yellow]Transcript cancelled; nothing was changed.[/]");
                    break;
                }
                var transcriptSummary = await SummarizeAsync(ct);
                var transcriptPath = WriteTranscript(transcriptName, transcriptOptions, transcriptSummary);
                if (transcriptPath is not null)
                    AnsiConsole.MarkupLine($"[green]Transcript written:[/] {transcriptPath}");
                break;

            case CommandType.Unknown:
                AnsiConsole.MarkupLine($"[orange1]Unknown command: /{Markup.Escape(command.Argument ?? "")}. Type /help for available commands.[/]");
                break;
        }

        return true;
    }

    private void WireEvents()
    {
        _session.OnToolStart += (name, summary, persona) =>
        {
            AnsiConsole.Write(new Rule($"[cyan]{Markup.Escape(persona is null ? name : $"{name} ({persona})")}[/]").RuleStyle("dim"));
            if (name == "run_shell")
                AnsiConsole.MarkupLine($"[dim]Shell: {Markup.Escape(AgentSharpLib.Tools.Implementations.RunShellTool.LabelForSummary(summary))}[/]");
            AnsiConsole.MarkupLine($"[dim]{Markup.Escape(summary)}[/]");
        };

        _session.OnToolEnd += (name, result) =>
        {
            // The thought itself was shown at tool start; its "Thought recorded" result is noise.
            if (name == "think" && !result.IsError)
                return;

            var output = SanitizeForTerminal(result.Output);
            if (result.IsError)
            {
                // Orange, not red: a tool's error goes back to the model, which carries on. Red is for what stops a turn.
                AnsiConsole.MarkupLine($"[orange1]  Error: {Markup.Escape(TruncateForDisplay(output))}[/]");
            }
            else
            {
                var preview = TruncateForDisplay(output, 200);
                var firstLine = preview.Split('\n')[0].TrimEnd('\r');
                AnsiConsole.MarkupLine($"[green]  Done[/] [dim]({Markup.Escape(firstLine)})[/]");
            }
        };
    }

    /// <summary>
    /// Writes a Q&amp;A transcript of the conversation (see
    /// <see cref="AgentSession.WriteTranscript"/>) and returns its path, or reports
    /// the problem and returns null.
    /// </summary>
    private string? WriteTranscript(string name, TranscriptOptions? options = null, TranscriptSummary? summary = null, bool saved = false)
    {
        try
        {
            string? chainNote;
            var written = saved
                ? _session.WriteSavedTranscript(name, options, out chainNote, summary)
                : _session.WriteTranscript(name, options, out chainNote, summary);
            if (chainNote is not null)
                AnsiConsole.MarkupLine($"[grey]{Markup.Escape(chainNote)}[/]");
            return written;
        }
        catch (ArgumentException ex)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine($"[red]Error writing transcript:[/] {Markup.Escape(ex.Message)}");
        }
        return null;
    }

    /// <summary>The command prompt's text, numbered like the Q&amp;A pairs in a transcript and named by full
    /// name for the persona now in charge: "21 Ray Pando>", with one more ">" for each persona that handed the
    /// conversation over ("21 Ray Pando>>" after one handoff). Built fresh for every prompt, so it follows
    /// /clear, a handoff and a return.</summary>
    public static string PromptPrefix(int number, string? superPrompt, int depth = 1) =>
        $"{number} {SystemPromptBuilder.ResolveAgentName(superPrompt)}{new string('>', Math.Max(1, depth))}";

    /// <summary>Prints one /status row ("Label: value", the note dimmed) and adds the same text, without markup, to <paramref name="record"/>.</summary>
    private static string TruncateForDisplay(string text, int maxLength = 500)
    {
        if (text.Length <= maxLength) return text;
        // Avoid splitting a surrogate pair (e.g. an emoji) in half at the cut point.
        if (char.IsHighSurrogate(text[maxLength - 1]))
            maxLength--;
        return text[..maxLength] + "...";
    }

    /// <summary>
    /// Strips raw control characters (e.g. ESC-prefixed ANSI/VT sequences) from
    /// untrusted tool output (web_fetch, run_shell, etc.) before it reaches the
    /// terminal. Markup.Escape only neutralizes '['/']' for Spectre's own markup
    /// parser -- it does nothing to stop injected terminal control sequences.
    /// </summary>
    private static string SanitizeForTerminal(string text)
    {
        Span<char> buffer = text.Length <= 1024 ? stackalloc char[text.Length] : new char[text.Length];
        var written = 0;
        foreach (var c in text)
        {
            if (c == '\n' || c == '\r' || c == '\t' || !char.IsControl(c))
                buffer[written++] = c;
        }
        return new string(buffer[..written]);
    }

    private void PrintWelcome()
    {
        AnsiConsole.Write(new FigletText("Pando Intellectuals").Color(Color.Blue));
        AnsiConsole.MarkupLine($"[bold green]{Markup.Escape(SystemPromptBuilder.ResolveAgentName(_session.SuperPrompt))}[/] Pando Intellectual at Web 7.0 Foundation");
        AnsiConsole.MarkupLine($"[dim]Provider: {_session.Llm.ProviderName} | Model: {_session.Llm.ModelId} | Max tokens: {_session.MaxTokens} | Tools: {_session.Tools.All.Count}[/]");
        if (_session.Project.IsGitRepo)
            AnsiConsole.MarkupLine($"[dim]Git: {_session.Project.GitBranch} | Dir: {_session.Project.WorkingDirectory}[/]");
        var systemPromptFirstLine = _session.SystemPrompt.Split('\n', 2)[0].TrimEnd('\r');
        if (systemPromptFirstLine.Length > 0)
            AnsiConsole.MarkupLine($"[dim]{Markup.Escape(systemPromptFirstLine)}[/]");
        AnsiConsole.MarkupLine("[dim]Type /help for commands, or start chatting.[/]");
        AnsiConsole.Write(new Rule().RuleStyle("dim"));
    }

    /// <summary>The whole session list as of the last one shown, which /load &lt;n&gt; picks from.</summary>
    private IReadOnlyList<SessionInfo>? _listedSessions;

    /// <summary>
    /// Lists saved sessions, same as the /sessions command. Also run once at
    /// startup, right after the welcome banner, so returning users see what's
    /// available to /load without having to ask. Startup shows only the most
    /// recent <paramref name="limit"/>; /sessions shows them all, or those matching
    /// <paramref name="query"/>, and with a number only that many of the most recent.
    /// </summary>
    private void PrintSessions(int? limit = null, string? query = null)
    {
        var all = _listedSessions = _sessions.ListSessions();
        var matching = SessionManager.SelectSessions(all, query);
        var sessions = matching.Take(limit ?? matching.Count).ToList();
        if (sessions.Count == 0)
        {
            ReportNoSessions(query);
            return;
        }
        var table = new Table()
            .AddColumn("ID")
            .AddColumn("Created")
            .AddColumn("Questions");
        // Numbered newest first; the number is what /load <n> takes.
        foreach (var (number, s) in sessions)
            table.AddRow($"{number}. {Markup.Escape(s.Id)}",LocalTime.Format(s.CreatedAt, LocalTime.Minutes), s.QuestionCount.ToString());
        AnsiConsole.Write(table);
        if (sessions.Count < matching.Count)
            AnsiConsole.MarkupLine($"[dim]Showing the {sessions.Count} most recent of {matching.Count} {(query is null ? "saved" : "matching")} sessions; /sessions lists all.[/]");
    }

    /// <summary>The next input line, offered ready-typed (Enter runs it, Backspace edits it); set when a /sessions query matched no ID.</summary>
    private string? _suggestedInput;

    private void ReportNoSessions(string? query)
    {
        if (query is null)
        {
            AnsiConsole.MarkupLine("[dim]No saved sessions.[/]");
            return;
        }
        AnsiConsole.MarkupLine($"[yellow]No session IDs match[/] '{Markup.Escape(query)}'. [dim]/sessions only checks the IDs, not what was said; /find searches the conversations, so it is queued on the next input line (Enter to run, Backspace to edit).[/]");
        _suggestedInput = $"/find {query}";
    }

    /// <summary>
    /// /sessions -chains: a nested hierarchy of session ids. Each top-level session (the latest save of a conversation; the
    /// <paramref name="limit"/> most recent) has the session saved before its /trim nested under it, and that one's
    /// predecessor under it, and so on. Numbers are the same as in the plain list, so /load &lt;n&gt; still works.
    /// </summary>
    private void PrintSessionChains(int? limit = null, string? query = null)
    {
        var all = _listedSessions = _sessions.ListSessions();
        var heads = SessionManager.SelectChainHeads(all, query);
        var shown = heads.Take(limit ?? heads.Count).ToList();
        if (shown.Count == 0)
        {
            ReportNoSessions(query);
            return;
        }
        var numbers = all.Select((s, i) => (s.Id, Number: i + 1)).ToDictionary(x => x.Id, x => x.Number, StringComparer.OrdinalIgnoreCase);
        var byId = all.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var tree = new Tree("[bold]Session chains[/]");
        foreach (var (number, head) in shown)
        {
            var node = tree.AddNode(ChainLabel(number, head));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { head.Id };
            var previousId = head.PreviousSessionId;
            while (previousId is not null && seen.Add(previousId))
            {
                if (byId.TryGetValue(previousId, out var previous))
                {
                    node = node.AddNode(ChainLabel(numbers[previous.Id], previous));
                    previousId = previous.PreviousSessionId;
                }
                else
                {
                    node.AddNode($"[dim]{Markup.Escape(previousId)} (file missing)[/]");
                    break;
                }
            }
        }
        AnsiConsole.Write(tree);
        if (shown.Count < heads.Count)
            AnsiConsole.MarkupLine($"[dim]Showing the {shown.Count} most recent of {heads.Count} top-level sessions; /sessions -chains lists all.[/]");
    }

    /// <summary>
    /// /find: a chain search of the saved sessions for the text, newest chain first, printing the first <paramref name="limit"/> hits
    /// with the session each is in (the number is the one /load takes).
    /// </summary>
    private void PrintFindResults(string text, int limit, bool wholeWord = false)
    {
        var all = _listedSessions = _sessions.ListSessions();
        var numbers = all.Select((s, i) => (s.Id, Number: i + 1)).ToDictionary(x => x.Id, x => x.Number, StringComparer.OrdinalIgnoreCase);
        var hits = _sessions.Find(text, limit, all, wholeWord);
        var shownText = wholeWord ? $"\"{text}\"" : text;
        if (hits.Count == 0)
        {
            AnsiConsole.MarkupLine($"[yellow]No saved session contains[/] {(wholeWord ? "the word " : "")}'{Markup.Escape(text)}'.");
            return;
        }
        // The same nesting as /sessions -chains: each chain that has a hit, newest first, from its latest session down to the
        // last session with a hit (sessions between with none are dimmed); each hit sits under the session file it is in.
        var byId = all.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var hitsBySession = hits.ToLookup(h => h.SessionId, StringComparer.OrdinalIgnoreCase);
        var tree = new Tree($"[bold]Found {(wholeWord ? "the word " : "")}'{Markup.Escape(text)}'[/]");
        foreach (var (_, head) in SessionManager.SelectChainHeads(all))
        {
            var chain = new List<SessionInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var s = head; s is not null && seen.Add(s.Id); s = s.PreviousSessionId is { } p && byId.TryGetValue(p, out var prev) ? prev : null)
                chain.Add(s);
            var last = chain.FindLastIndex(s => hitsBySession.Contains(s.Id));
            if (last < 0) continue;

            IHasTreeNodes parent = tree;
            for (var i = 0; i <= last; i++)
            {
                var session = chain[i];
                var isHit = hitsBySession.Contains(session.Id);
                var label = ChainLabel(numbers[session.Id], session);
                var node = parent.AddNode(isHit ? label : $"[dim]{label}[/]");
                foreach (var hit in hitsBySession[session.Id])
                {
                    var when = hit.Timestamp is { } t ? $", {LocalTime.Format(t, LocalTime.Minutes)}" : "";
                    node.AddNode($"[grey]{hit.MessageNumber}/{hit.MessageCount}[/] [aqua]({Markup.Escape(hit.Role)}{when})[/] [white]{Markup.Escape(hit.Snippet)}[/]");
                }
                parent = node;
            }
        }
        AnsiConsole.Write(tree);
        if (hits.Count == limit)
            AnsiConsole.MarkupLine($"[dim]First {limit} hits; /find {limit * 2} {Markup.Escape(shownText)} shows more. /load <n> continues a session.[/]");
    }

    private string ChainLabel(int number, SessionInfo s) =>
        $"{number}. {Markup.Escape(s.Id)} [dim]{LocalTime.Format(s.CreatedAt, LocalTime.Minutes)}, {s.QuestionCount} questions,[/] " +
        TokenLabel(s.Tokens, _session.Loop.ContextWindowTokens, s.TokensEstimated, s.TokensCalibrated);

    /// <summary>"1,264,618 tokens (126%)"; "~1,264,618 tokens (126%)" when it is the provider's count scaled for later growth; "1,065,345* tokens (106%)" when it is only an estimate. Red once over the context window (the session can no longer be sent).</summary>
    internal static string TokenLabel(long tokens, int contextWindow, bool estimated, bool calibrated = false)
    {
        var percent = tokens * 100 / Math.Max(contextWindow, 1);
        var colour = tokens > contextWindow ? "red" : percent >= 80 ? "yellow" : "dim";
        return $"[{colour}]{(calibrated ? "~" : "")}{tokens:N0}{(estimated ? "*" : "")} tokens ({percent}%)[/]";
    }

    /// <summary>Says so when the provider would not give an exact token count, so the figure shown (and saved) is not mistaken for one.</summary>
    private void WarnIfCountNotExact()
    {
        if (_session.Loop.EstimateContextTokens().Kind != TokenCountKind.Actual)
            AnsiConsole.MarkupLine("[yellow]The provider did not give an exact token count (timed out or unavailable); the count shown is scaled or estimated.[/]");
    }

    /// <summary>Whether /save under this id would replace a saved session or its transcript.</summary>
    private bool SaveTargetsExist(string id) =>
        _sessions.Exists(id) || File.Exists(_session.SavedTranscriptPath(id));

    /// <summary>Shared by both /help tables so their columns line up.</summary>
    private const int CommandColumnWidth = 24;

    public static void PrintHelp(IAnsiConsole console)
    {
        // Same sections, order, and wording as AgentLucyApp's /help, so the two apps
        // read alike; this one adds /clear's optional persona switch.
        var commands = new Table()
            .Title("[bold]Commands[/]")
            .AddColumn(new TableColumn("Command").Width(CommandColumnWidth))
            .AddColumn("Description")
            .AddRow("/help, /h, /?", "Show this help")
            .AddRow("/? <query>", "Ask the answer engine: sends the prompt \"ask_answer_engine <query>\"")
            .AddRow("/trim -N | +N | N", "Drop the oldest turns making up at least N% of the estimated tokens (-N), or keep only the most recent turns making up at least N% (+N or N). Saves the session first (with a .docx transcript) and again after, automatically, as <persona>-trim-before-<time> and -after-<time>")
            .AddRow("/clear, /cls [[persona]] [[prompt]]", $"Start a new conversation; optionally switch Pando Intellectual ({string.Join(", ", SystemPromptBuilder.AvailableSuperPrompts)}); /clear <saved-session-id> is /load <saved-session-id>")
            .AddRow("/personas [[n]] [[filter]]", "List the Pando Intellectuals, including ones created with create_digital (the alchemist's tool), or those whose name, nickname, alias, superprompt or role contains the filter; most used first, and n shows only the first n")
            .AddRow("/handoff <persona> [[prompt]]", "Hand the conversation, with its history, to another Pando Intellectual, then submit the optional prompt to it; shows the handoff stack")
            .AddRow("/abort", "(also /exit --abort) Quit at once without the save /exit does: no checkpoint, session or .docx transcript (anything saved earlier stays)")
            .AddRow("/call --resume", "Ask those an interrupted /call did not hear from; they do not see the kept answers")
            .AddRow("/call [[--delegate [[N]]]] [[--depth M]] [[--assess|--handback]] | [[--follow [[N]]]] | [[--noreferral]]  [[--noparallel]] [[--nohistory]] [[--nomemory]] [[--nofiles]] [[--blind]] [[--nohistory_first]] [[--nomemory_first]] [[--nofiles_first]] [[--blind_first]] [[--privatememory]] <personas> <prompt>", $"Put the prompt to each listed Pando Intellectual (nicknames, aliases or groups) at the same time, each starting from the conversation as it is now and independent of the others; at most {AgentSession.MaxParallelCalls} answer at a time. Each prompt and answer is recorded in the history and control returns to the caller. --noparallel runs them one after another (for testing). --nohistory starts them with no conversation history (only the prompt), --nomemory without any earlier memory (shared or their own; they can still save new ones); --nofiles leaves the listing of the local files in the working folder out of their system prompt; the three are independent and --blind is all three. --nohistory_first, --nomemory_first, --nofiles_first and --blind_first are the same but only for a persona that has not yet answered anything in this conversation. These are read left to right, a later one overriding an earlier one: --blind --nomemory_first is no history or file listing every time, and no memory for a first answer only. --privatememory (off by default) lets each persona read shared memory and its own private memory but no other persona's, and withholds run_shell. When one says the prompt is not its own and names another (the refer tool), by default it calls that one itself and assesses the answer (--delegate [[N]], total 16; --depth M, default 2; --handback hands the answer back as it is); --follow [[N]] has you call the referred ones after everyone has answered (total 16); --noreferral only shows the referral. The three are exclusive. The model's call tool is limited to Connie")
            .AddRow("  /call groups", Markup.Escape(PersonaGroups.Summary) + ". The location groups follow the time zone each superprompt states; a group leaves out the caller")
            .AddRow("/repeat [[n]] <prompt | /call ...>", "Run the prompt or /call command n times (default 2; at most 25, or what --max-repeat says), one after another, each shown and recorded as if typed (the /repeat line is recorded ahead of them, with a prompt number of its own); Ctrl+C or a failed run stops the rest. No other command can be repeated yet")
            .AddRow("/return [[reason]]", "Hand the conversation back to the Pando Intellectual that handed it over (the same history continues); shows the handoff stack. The stack is saved with /save and restored by /load")
            .AddRow("/save [[id]] [[--tools]] [[--thinking|--no-thinking]] [[--chain]] [[--memory]] [[--nohandoff]]", "Send a \"Checkpoint (/save)\" prompt, wait for the reply, then save the conversation (and a .docx transcript; without an id it is named <persona>-saved-<time>; the flags shape the transcript only)")
            .AddRow("/load, /resume <id|n>", "Continue a saved conversation, by id or by its number in the last /sessions list (sends a \"Resumed (/load)\" prompt and shows the reply)")
            .AddRow("/sessions, /ls [[n]] [[query]] [[-chains]]", "List saved conversations, or those whose id contains the query; n shows only the n most recent; -chains shows a nested hierarchy: each top-level session with the earlier sessions it continues (from /trim) nested under it, n counting top-level sessions")
            .AddRow("/find [[n]] <text>", "Search the saved conversations for the text, most recent chain first (each chain from its latest session back through the sessions /trim saved), newest message first; shows the first n hits (default 10) with their session and message number. In double quotes (/find 20 \"fart\") it matches whole words only: the characters either side must not be letters or digits, and a word may contain ' _ - or & between letters or digits (fart's, fart-knocker, snake_fart are not \"fart\"); a search containing a . (\"fart.com\", \"3.14\") is bounded at the start only, so it also finds fart.com.au and 3.14159")
            .AddRow("/status [[--chain]]", "Model, superprompts, handoff stack, tools, token usage, directory. The figures are for this session; --chain adds, on the same line, the figures for the whole chain (this conversation and the earlier sessions /trim saved)")
            .AddRow("/summarize [[prompt]] (also /summary)", "Show a summary of the conversation as it is now: the Summary section alone (one model call). The optional prompt is guidance for the summary, e.g. /summarize for my manager, in 100 words; /abstract takes none")
            .AddRow("/abstract", "Show an abstract, summary and key points of the conversation as it is now (one model call; the same text a transcript opens with)")
            .AddRow("/model", "Show the current provider and model")
            .AddRow("/memory, /mem [[clear [[shared]]]]", "Show memory; clear this Pando Intellectual's, or the shared one")
            .AddRow("/transcribe [[name]] [[Qn]] [[--tools]] [[--thinking|--no-thinking]] [[--chain]] [[--memory]] [[--nohandoff]]", "Write a Q&A transcript (<name>.md, or <name>.docx; without a name it is <persona>-transcript-<time>.docx); --tools adds tool calls and results, --thinking (the default) includes thoughts and --no-thinking omits them, --chain adds the turns /trim dropped, --memory includes memories, --nohandoff leaves out the Handoff: and Return: entries and reduces runs of blank lines to one; Qn (or Cn, Sn...) begins at that prompt")
            .AddRow("/exit, /quit, /q", "Do a /save (checkpoint, session and .docx transcript), then quit. If the save fails it does not quit: /exit again to retry, or Ctrl+C at the prompt to quit without saving")
            .AddRow("Ctrl+C", "Interrupt the agent mid-reply (at the prompt: quit)");

        var diagnostics = new Table()
            .Title("[bold]Diagnostics[/]")
            .AddColumn(new TableColumn("Command").Width(CommandColumnWidth))
            .AddColumn("Description")
            .AddRow("/sync", "Toggle streaming vs. non-streaming replies")
            .AddRow("/debug --autosave [[n]]", "Toggle the debugger-attached autosave (off by default); n <= 0 stops it, n > 0 sets the interval in minutes, decimals allowed (default 1)")
            .AddRow("/heartbeat", "Toggle last-data and ping details on the waiting line")
            .AddRow("/request", "Toggle dumping each request sent to the model")
            .AddRow("/history", "Toggle dumping the conversation history with each request")
            .AddRow("/tools", "Toggle dumping the tool definitions with each request")
            .AddRow("!<command>", "Run the command in a new pwsh session (not sent to the model)")
            .AddRow("/jaeger [[endpoint]]", $"Send OpenTelemetry traces to Jaeger (default {AgentTelemetry.DefaultJaegerEndpoint})");

        console.Write(commands);
        console.Write(diagnostics);
    }

    /// <summary>Past 95% the warning precedes every prompt, not just the turn that crossed it.</summary>
    private void WriteContextWarning()
    {
        if (_session.Loop.ContextWarningForPrompt() is { } contextWarning)
            AnsiConsole.MarkupLine($"\n[orange1]{Markup.Escape(contextWarning)}[/]");
    }

    private void WritePromptPrefix() =>
        AnsiConsole.Markup($"[bold blue]{Markup.Escape(PromptPrefix(_session.History.QuestionCount + 1, _session.SuperPrompt, _session.PromptDepth))}[/] ");

    /// <summary>
    /// Read user input with multiline support.
    /// Alt+Enter inserts a newline, Enter submits.
    /// Trailing backslash also continues to the next line.
    /// Up/Down arrows recall previous entries from <paramref name="history"/>
    /// (only while still on the first line of input, before any continuation).
    /// </summary>
    private string ReadMultiLineInput(List<string> history)
    {
        var lines = new List<string>();
        var current = new System.Text.StringBuilder();
        // Built per prompt: /clear <persona>, a handoff and /return can all switch the agent mid-session.
        WritePromptPrefix();

        // historyIndex == history.Count means "not currently navigating history"
        // (i.e. showing the user's own in-progress draft).
        var historyIndex = history.Count;
        var draft = string.Empty;

        if (_suggestedInput is { } suggestion)
        {
            _suggestedInput = null;
            current.Append(suggestion);
            Console.Write(suggestion);
        }

        // While blocked in Console.ReadKey, Ctrl+C is handled inline below rather
        // than via Console.CancelKeyPress: on Windows, the OS delivers the Ctrl+C
        // control event on a separate thread that can deadlock against the console
        // lock held by a pending synchronous ReadKey call. Treating it as ordinary
        // input sidesteps that. RunAsync's CancelKeyPress handler takes over once
        // this method returns and the main thread is only awaiting the agent turn.
        Console.TreatControlCAsInput = true;
        try
        {
            while (true)
            {
                var key = Console.ReadKey(intercept: true);

                if (key.Key == ConsoleKey.C && key.Modifiers.HasFlag(ConsoleModifiers.Control))
                {
                    Console.Write("^C");
                    Console.WriteLine();
                    return string.Empty;
                }

                if (key.Key == ConsoleKey.Enter)
                {
                    // More keys buffered (or arriving within a few ms, for a chunked paste) = paste.
                    var isPaste = Console.KeyAvailable || WaitForKey(TimeSpan.FromMilliseconds(30));
                    if (key.Modifiers.HasFlag(ConsoleModifiers.Alt) || isPaste)
                    {
                        // Alt+Enter or paste: insert newline, continue editing
                        lines.Add(current.ToString());
                        current.Clear();
                        Console.WriteLine();
                        if (!isPaste)
                            AnsiConsole.Markup("[bold blue]..[/] ");
                    }
                    else
                    {
                        // Enter: check for backslash continuation
                        var line = current.ToString();
                        Console.WriteLine();
                        if (line.EndsWith('\\'))
                        {
                            lines.Add(line[..^1]);
                            current.Clear();
                            AnsiConsole.Markup("[bold blue]..[/] ");
                        }
                        else
                        {
                            lines.Add(line);
                            return string.Join('\n', lines);
                        }
                    }
                }
                else if (key.Key == ConsoleKey.UpArrow)
                {
                    // Only recall history while on the first (only) line so far.
                    if (lines.Count == 0 && history.Count > 0 && historyIndex > 0)
                    {
                        if (historyIndex == history.Count)
                            draft = current.ToString();

                        historyIndex--;
                        ReplaceCurrentLine(current, history[historyIndex]);
                    }
                }
                else if (key.Key == ConsoleKey.DownArrow)
                {
                    if (lines.Count == 0 && historyIndex < history.Count)
                    {
                        historyIndex++;
                        ReplaceCurrentLine(current, historyIndex == history.Count ? draft : history[historyIndex]);
                    }
                }
                else if (key.Key == ConsoleKey.Backspace)
                {
                    if (current.Length > 0)
                    {
                        current.Remove(current.Length - 1, 1);
                        Console.Write("\b \b");
                    }
                }
                else if (key.KeyChar >= ' ')
                {
                    current.Append(key.KeyChar);
                    Console.Write(key.KeyChar);
                }
            }
        }
        finally
        {
            Console.TreatControlCAsInput = false;
        }
    }

    private static bool WaitForKey(TimeSpan wait)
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

    /// <summary>
    /// Erases the currently displayed input line on the console and replaces
    /// both the buffer and the visible text with <paramref name="newText"/>.
    /// Used for Up/Down arrow history recall.
    /// </summary>
    private static void ReplaceCurrentLine(System.Text.StringBuilder current, string newText)
    {
        // Erase existing characters: backspace, overwrite with space, backspace again.
        if (current.Length > 0)
        {
            Console.Write(new string('\b', current.Length));
            Console.Write(new string(' ', current.Length));
            Console.Write(new string('\b', current.Length));
        }

        current.Clear();
        current.Append(newText);
        Console.Write(newText);
    }
}
