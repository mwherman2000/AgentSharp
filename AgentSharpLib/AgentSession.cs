using System.Text.Json;
using AgentSharpLib.Agent;
using AgentSharpLib.Agent.MultiAgent;
using AgentSharpLib.Context;
using AgentSharpLib.Llm;
using AgentSharpLib.Memory;
using AgentSharpLib.Output;
using AgentSharpLib.Safety;
using AgentSharpLib.Tools;
using AgentSharpLib.Tools.Implementations;
using AgentSharpLib.Transcripts;

namespace AgentSharpLib;

/// <summary>
/// A ready-to-use agent: one conversation plus everything wired around it (LLM client,
/// tools, approval gate, output, project context, memory). Built by
/// <see cref="AgentBuilder"/>. The conversation can be restarted -- optionally with a
/// different persona -- or replaced with a saved history without rebuilding the rest.
/// </summary>
public sealed class AgentSession
{
    private readonly string? _customSystemPrompt;
    private string? _superPrompt;
    private bool _useCustomSystemPrompt;
    private readonly HandoffQueue? _handoff;
    private readonly ToolScope _toolScope;
    private string? _handoffContext;
    private readonly List<string> _handoffStack = [];

    public ILlmClient Llm { get; }
    public ToolRegistry Tools { get; }
    public ApprovalGate Approval { get; }
    public IAgentOutput Output { get; }
    public ProjectContext Project { get; }

    /// <summary>Project memory shared by every persona (MEMORY.md), or null if built without memory.</summary>
    public MemoryManager? Memory { get; }

    /// <summary>The memory only the persona in charge sees; <see cref="Memory"/> itself under a custom system
    /// prompt, and null if built without memory.</summary>
    public MemoryManager? PersonaMemory => Memory?.ForPersona(_toolScope.Persona);

    /// <summary>Where <see cref="AutoSave"/> writes sessions, or null if the session was built without
    /// one (then nothing is saved automatically).</summary>
    public SessionManager? Sessions { get; }

    public int MaxTokens { get; }
    public int MaxIterations { get; }

    /// <summary>Elapsed time and tokens consumed over the whole session -- every
    /// conversation (across <see cref="Reset"/> and <see cref="Restore"/>) and every
    /// sub-agent. <see cref="Loop"/>'s own totals cover only the current conversation.</summary>
    public SessionUsage Usage { get; }

    /// <summary>The active persona name passed to --Superprompt / <see cref="Reset"/>;
    /// null means the default. Ignored while a custom system prompt is in use.</summary>
    public string? SuperPrompt => _superPrompt;

    /// <summary>True when a system prompt of the caller's own is in use, so no persona is in charge.</summary>
    public bool UsesCustomSystemPrompt => _useCustomSystemPrompt;

    /// <summary>The agent loop running the current conversation. Replaced by
    /// <see cref="Reset"/> and <see cref="Restore"/>.</summary>
    public AgentLoop Loop { get; private set; }

    public ConversationHistory History => Loop.History;
    public string SystemPrompt => Loop.SystemPrompt;

    /// <summary>The tally of prompts answered by each persona, or null when none is kept.</summary>
    public PersonaUsage? PersonaUsage { get; init; }

    /// <summary>Raised when a tool starts, whichever conversation is current: (toolName, inputSummary).</summary>
    public event Action<string, string>? OnToolStart;

    /// <summary>Raised when a tool finishes (or is denied), whichever conversation is current.</summary>
    public event Action<string, ToolResult>? OnToolEnd;

    internal AgentSession(
        ILlmClient llm,
        ToolRegistry tools,
        ApprovalGate approval,
        IAgentOutput output,
        ProjectContext project,
        MemoryManager? memory,
        int maxTokens,
        int maxIterations,
        string? superPrompt,
        string? customSystemPrompt,
        SessionUsage usage,
        HandoffQueue? handoff = null,
        SessionManager? sessions = null,
        ToolScope? toolScope = null)
    {
        _toolScope = toolScope ?? new ToolScope();
        _handoff = handoff;
        Sessions = sessions;
        if (sessions is not null)
        {
            sessions.EnvironmentProvider = () => SessionEnvironment.Capture(this);
            sessions.UsageProvider = usage.Snapshot;
        }
        Usage = usage;
        Llm = llm;
        Tools = tools;
        Approval = approval;
        Output = output;
        Project = project;
        Memory = memory;
        MaxTokens = maxTokens;
        MaxIterations = maxIterations;
        _superPrompt = superPrompt;
        _customSystemPrompt = customSystemPrompt;
        _useCustomSystemPrompt = customSystemPrompt is not null;
        Loop = CreateLoop(history: null);
    }

    /// <summary>
    /// Send one user message and run the agent until it produces a final answer
    /// (calling tools along the way). Streams unless <see cref="AgentFlags.SyncMode"/>
    /// is set. Returns the assistant's text for the turn. If the model handed the conversation over with
    /// the <c>handoff</c> tool's <c>prompt</c>, that prompt then runs as the new persona's first turn
    /// (<see cref="PromptKind.Ini"/>) and its reply is returned.
    /// </summary>
    public Task<string> SendAsync(string message, CancellationToken ct = default, PromptKind kind = PromptKind.Std)
        => SendAsync(message, ct, kind, allowInitialPrompt: true);

    private async Task<string> SendAsync(string message, CancellationToken ct, PromptKind kind, bool allowInitialPrompt)
    {
        string? initialPrompt = null;
        (IReadOnlyList<string> Personas, string Prompt, bool Parallel, CallIsolation Isolation)? call = null;
        string reply;
        try
        {
            // A prompt the model queued is shown above its turn header, like a typed one.
            if (kind == PromptKind.Ini)
                Output.SystemPrompt(kind, History.QuestionCount + 1, message, SystemPromptBuilder.ResolveAgentName(_superPrompt));
            Output.TurnStart(History.TurnCount + 1);
            // Prompts the app itself sends (checkpoints, retries) are not uses of the persona.
            if (kind is PromptKind.Std or PromptKind.Ini && !_useCustomSystemPrompt)
                PersonaUsage?.Record(SystemPromptBuilder.ResolveKey(_superPrompt));
            reply = await (AgentFlags.SyncMode
                ? Loop.RunTurnNonStreamingAsync(message, ct, kind)
                : Loop.RunTurnStreamingAsync(message, ct, kind));
        }
        finally
        {
            // A handoff the model asked for during the turn takes effect now, for the next prompt.
            var request = _handoff?.Take();
            call = _handoff?.TakeCall();
            if (request is { } queued)
            {
                if (queued.Persona == SystemPromptBuilder.ReturnTarget)
                    Return();
                else
                    Handoff(queued.Persona);
                initialPrompt = queued.Prompt;
            }
        }

        if (call is { } queuedCall)
            await CallAsync(queuedCall.Personas, queuedCall.Prompt, ct, queuedCall.Parallel, isolation: queuedCall.Isolation);

        if (initialPrompt is null)
            return reply;

        // The prompt the model queued runs now, as the new persona's first turn. Only one per user prompt: a
        // prompt queued by that turn's own handoff is dropped (the handoff itself still applies), so personas
        // cannot pass the conversation back and forth on their own.
        if (!allowInitialPrompt)
        {
            Output.Warning("The model queued a prompt with a second handoff in a row; it was not run. Type your next prompt to continue.");
            return reply;
        }
        return await SendAsync(initialPrompt, ct, PromptKind.Ini, allowInitialPrompt: false);
    }

    /// <summary>
    /// Start a fresh conversation. The system prompt is rebuilt, so it picks up any
    /// MEMORY.md changes. Passing <paramref name="superPrompt"/> switches persona (and
    /// replaces a custom system prompt); an unknown name throws
    /// <see cref="ArgumentException"/> and leaves the session unchanged.
    /// </summary>
    public void Reset(string? superPrompt = null)
    {
        if (superPrompt is not null)
        {
            SystemPromptBuilder.ResolveSuperPrompt(superPrompt); // validate before changing anything
            _superPrompt = superPrompt;
            _useCustomSystemPrompt = false;
        }
        _handoffContext = null;
        _handoffStack.Clear();
        _handoff?.Discard();
        Loop = CreateLoop(history: null);
    }

    /// <summary>
    /// Continue a previously saved conversation (see SessionManager). Pass the
    /// <see cref="HandoffState"/> saved with it to make it returnable again: the persona that
    /// was in charge takes over and the stack of personas that handed it over is restored.
    /// Without one, the current persona stays and the stack is empty. A state naming an
    /// unknown persona is ignored.
    /// </summary>
    public void Restore(ConversationHistory history, HandoffState? handoff = null)
    {
        _handoffContext = null;
        _handoffStack.Clear();
        _handoff?.Discard();
        if (handoff is not null && !_useCustomSystemPrompt)
        {
            try
            {
                var persona = SystemPromptBuilder.ResolveKey(handoff.Persona);
                var stack = handoff.Stack.Select(SystemPromptBuilder.ResolveKey).ToList();
                _superPrompt = persona;
                _handoffStack.AddRange(stack);
            }
            catch (ArgumentException)
            {
                // A session file naming a persona this build doesn't have: load the history only.
            }
        }
        Loop = CreateLoop(history);
    }

    /// <summary>The personas that handed this conversation over, the most recent last; empty if
    /// it was never handed over (or has been returned all the way).</summary>
    public IReadOnlyList<string> HandoffStack => _handoffStack;

    /// <summary>How many ">" the command prompt shows: one for the persona in charge and one for each persona
    /// that handed the conversation over, so a conversation that was never handed over has 1.</summary>
    public int PromptDepth => _handoffStack.Count + 1;

    /// <summary>What to save with the conversation so a /load can bring back the persona in charge
    /// (and the stack to return through, empty if never handed over), or null when a custom system
    /// prompt is in use.</summary>
    public HandoffState? HandoffState =>
        _useCustomSystemPrompt
            ? null
            : new HandoffState(_handoffStack.ToList(), SystemPromptBuilder.ResolveKey(_superPrompt));

    /// <summary>
    /// Return the conversation to the persona that handed it over, popping it off
    /// <see cref="HandoffStack"/>. The same history continues; the persona's system prompt says
    /// the conversation was returned to it. Applies to the next prompt. Throws
    /// <see cref="InvalidOperationException"/> if there is nothing to return to.
    /// </summary>
    public void Return(string? reason = null, string? commandText = null)
    {
        if (_handoffStack.Count == 0)
            throw new InvalidOperationException("Nothing to return to: this conversation has not been handed over.");
        // The command line a user typed goes on the record as the caller's own prompt, ahead of the return record.
        if (commandText is not null) History.AddUserMessage(commandText);

        var to = _handoffStack[^1];

        // Like a handoff, a return keeps the conversation as it is before the switch, with a transcript,
        // named for the persona giving it back ("donald-return-ray-...").
        AutoSaveAndReport($"return-{to}");

        _handoffStack.RemoveAt(_handoffStack.Count - 1);
        ApplyHandoff(to, reason, returning: true);
    }

    private int _callRunning;

    /// <summary>How many of the Pando Intellectuals in one call answer at the same time; the rest wait their turn. A group such as
    /// <c>world</c> can be every persona, and that many requests at once would hit the provider's rate limits. It is the sub-agent
    /// limit, <see cref="AgentOrchestrator.DefaultMaxConcurrentSubAgents"/>, so the two are always the same number.</summary>
    public const int MaxParallelCalls = AgentOrchestrator.DefaultMaxConcurrentSubAgents;

    /// <summary>
    /// What the <c>/call</c> command runs: the same <c>call</c> tool the model uses, so both are checked and queued by one piece of
    /// code, then run exactly as the model's call is when its turn ends. (The tool's per-persona limit is the model's, not the user's.)
    /// Throws <see cref="InvalidOperationException"/> with the tool's own message when it refuses, for example a call to oneself.
    /// </summary>
    public async Task<IReadOnlyList<CallResult>> CallWithToolAsync(IReadOnlyList<string> personas, string prompt, CancellationToken ct = default, bool parallel = true, CallIsolation isolation = default)
    {
        if (Tools.Get("call") is not { } tool || _handoff is null)
            throw new InvalidOperationException("The call tool is not available in this session (a custom system prompt, or handoff is switched off).");
        _handoff.CurrentPersona = _useCustomSystemPrompt ? "" : SystemPromptBuilder.ResolveKey(_superPrompt);
        var input = JsonSerializer.SerializeToElement(new { personas, prompt, parallel, nohistory = isolation.NoHistory, nomemory = isolation.NoMemory });
        // What the user typed, as it goes on the record: the command line itself, so the transcript shows it as the caller's prompt.
        var commandText = $"/call {(parallel ? "" : CallRequest.NoParallel + " ")}{isolation.Options}{string.Join(' ', personas)} {prompt}";
        var result = await tool.ExecuteAsync(input, ct);
        if (result.IsError)
        {
            _handoff.Discard();
            throw new InvalidOperationException(result.Output);
        }
        var queued = _handoff.TakeCall() ?? throw new InvalidOperationException("The call tool queued nothing.");
        return await CallAsync(queued.Personas, queued.Prompt, ct, queued.Parallel, commandText, queued.Isolation);
    }

    /// <summary>
    /// Put <paramref name="prompt"/> to each of <paramref name="personas"/> (nicknames or aliases) at the same time. Each is completely
    /// independent: it starts from its own copy of the conversation as it is when the call begins, with its own system prompt and tool
    /// permissions, and never sees another's answer. The session itself is not touched while they work, so the persona in charge stays
    /// in charge throughout and "returns" automatically. The first one's output is shown live; the others' is kept and shown, in the
    /// order given, as each finishes after the ones before it. When one has answered, its handoff, prompt, answer and return are
    /// appended to the real history, in the order given. If one fails or is cancelled, the rest are stopped, those before it stay in the
    /// history and the exception is thrown. The persona in charge is skipped if it is on the list. One auto-save, with a transcript,
    /// is made first. With <paramref name="parallel"/> false (<c>/call --noparallel</c>, mostly for testing) the same independent
    /// copies are used but the targets run one after another, each shown live. Throws <see cref="ArgumentException"/> for an unknown name (before anything happens) and
    /// <see cref="InvalidOperationException"/> with a custom system prompt or while another call is running.
    /// </summary>
    public async Task<IReadOnlyList<CallResult>> CallAsync(IReadOnlyList<string> personas, string prompt, CancellationToken ct = default, bool parallel = true, string? commandText = null, CallIsolation isolation = default)
    {
        if (_useCustomSystemPrompt)
            throw new InvalidOperationException("A custom system prompt is not a persona, so it cannot call others.");
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("There is no prompt to put to them.", nameof(prompt));

        var issuer = SystemPromptBuilder.ResolveKey(_superPrompt);
        var keys = personas.Select(SystemPromptBuilder.ResolveKey).Distinct().ToList(); // validates all before changing anything
        if (keys.Remove(issuer))
            Output.Warning($"{SystemPromptBuilder.ResolveAgentName(issuer)} is the one calling, so was not called.");
        if (keys.Count == 0)
            return [];
        if (Interlocked.Exchange(ref _callRunning, 1) == 1)
            throw new InvalidOperationException("A call is already running.");

        try
        {
            if (_handoff is not null) _handoff.CallInProgress = true;   // the handoff and call tools now refuse the targets
            // What was typed (for /call) goes on the record first as the caller's own prompt, so a transcript shows it as the first thing in the
            // call, numbered like any prompt; then a local record of who was called, with what and how. Both are there for the auto-save below and
            // any later /save. The targets do not start from them: they copy the history as it was before, so none sees the command line.
            var copyCount = History.Count;
            if (commandText is not null) History.AddUserMessage(commandText);
            History.AddHandoffRecord($"Call: {SystemPromptBuilder.ResolveAgentName(issuer)} -> {string.Join(", ", keys.Select(SystemPromptBuilder.ResolveAgentName))} " +
                                     $"({keys.Count} Pando Intellectual{(keys.Count == 1 ? "" : "s")}, {(parallel ? "in parallel" : "one at a time")}{isolation.Describe()}). Prompt: {prompt}");
            AutoSaveAndReport($"call-{(keys.Count > 3 ? $"{keys.Count}-personas" : string.Join('-', keys))}");
            if (keys.Count >= 3)
                Output.Info($"Calling {keys.Count} Pando Intellectuals{(parallel ? (keys.Count > MaxParallelCalls ? $", {MaxParallelCalls} at a time" : "") : ", one at a time")}: {string.Join(", ", keys)}");

            var main = History;
            var startCount = copyCount;
            var commandPrompts = commandText is null ? 0 : 1;   // the command takes a prompt number of its own; the targets' come after it
            var stack = _handoffStack.Append(issuer).ToList();           // who handed over to whom, as each target sees it
            var issuerName = SystemPromptBuilder.ResolveAgentName(issuer);
            var returnRecord = $"Return: {{0}} -> {issuerName} (answered the call; control is back with {issuer}). Handoff stack: {DescribeHandoffStack()}";

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var slots = new SemaphoreSlim(MaxParallelCalls);
            // One writer at a time on the console: the first target's live output, each replay and tool lines all go through the approval gate's
            // output hold. It runs a write at once, one at a time, but queues it while the user is being asked to approve something, so an
            // approval prompt is never printed in the middle of an answer and no answer is printed over the prompt.
            Action<Action> console = Approval.Hold.Write;
            var liveOutput = new LockedAgentOutput(Output, console);
            // Task.Run, so that no target's synchronous start (building its prompt, the first request) holds up the others starting.
            var tasks = new List<Task<(string Persona, string Reply, ConversationHistory History, RecordingAgentOutput? Recording)>>();
            if (parallel)
                for (var i = 0; i < keys.Count; i++) { var (key, index) = (keys[i], i); tasks.Add(Task.Run(() => AskAsync(key, index))); }
            var results = new List<CallResult>();
            try
            {
                for (var i = 0; i < keys.Count; i++)
                {
                    if (!parallel) { var (key, index) = (keys[i], i); tasks.Add(Task.Run(() => AskAsync(key, index))); }
                    var done = await tasks[i];
                    if (done.Recording is { } recorded) console(() => recorded.Replay(Output));
                    foreach (var message in done.History.Messages.Skip(isolation.NoHistory ? 0 : startCount))
                        main.AddRestored(message);
                    results.Add(new CallResult(done.Persona, done.Reply));
                }
            }
            catch
            {
                cts.Cancel();
                if (results.Count == 0) main.TruncateTo(copyCount);   // nothing was answered: the command and its record are taken back too
                try { await Task.WhenAll(tasks); } catch { /* already failing; the first error is the one thrown */ }
                throw;
            }
            // A handoff or call a called persona queued is not passed on: control stays with the caller.
            if (_handoff is { Pending: not null } or { PendingCall: not null })
                Output.Warning("A handoff or call made while answering a call was ignored.");
            _handoff?.Discard();
            return results;

            async Task<(string Persona, string Reply, ConversationHistory History, RecordingAgentOutput? Recording)> AskAsync(string key, int index)
            {
                if (parallel) await slots.WaitAsync(cts.Token);   // at most MaxParallelCalls at once; the rest wait here
                try
                {
                    // Its own copy of the conversation as it is now, numbered as if the targets before it had answered.
                    var own = main.Copy(startCount, extraPrompts: index + commandPrompts);
                    if (isolation.NoHistory)
                    {
                        // No history: nothing of the conversation, only the prompt. The numbering still goes on from where it is, so the transcript stays consistent.
                        var (questions, turns) = (own.QuestionCount, own.TurnCount);
                        own.TruncateTo(0);
                        own.RestoreOffsets(questions, turns);
                    }
                    var name = SystemPromptBuilder.ResolveAgentName(key);
                    var recording = index == 0 || !parallel ? null : new RecordingAgentOutput();
                    IAgentOutput output = recording is not null ? recording : liveOutput;

                    var reason = $"called to answer one prompt; control returns to {issuer} by itself afterwards, so do not hand off or return";
                    var handoffRecord = $"Handoff: {issuerName} -> {name} ({reason}). Handoff stack: " +
                                        $"{string.Join(" > ", stack.Select(SystemPromptBuilder.ResolveAgentName))} > {name} (current)";
                    var systemPrompt = new SystemPromptBuilder(Project, isolation.NoMemory ? null : Memory, key, offerHandoff: false,   // a called persona only answers: no handoff catalog to tempt it
                        handoffContext: HandoffContextText(issuer, issuerName, key, reason, returning: false), returnTo: null, handoffStack: stack).Build();   // no "return" to offer: the call hands control back itself
                    var loop = new AgentLoop(Llm, Tools, Approval, systemPrompt, own, MaxTokens, MaxIterations, output, Usage,
                        toolScope: new ToolScope { Persona = key, Denied = isolation.NoMemory ? new HashSet<string> { "remember" } : null }, identityReminder: IdentityReminderFor(key));
                    // A recorded target's tool lines are kept with its text and shown when its answer is replayed, so they never land in the
                    // middle of another target's answer; the live one prints them as they happen, in step with its own text.
                    loop.OnToolStart += (toolName, summary) =>
                    {
                        if (recording is not null) recording.Defer(() => OnToolStart?.Invoke(toolName, summary));
                        else console(() => OnToolStart?.Invoke(toolName, summary));
                    };
                    loop.OnToolEnd += (toolName, result) =>
                    {
                        if (recording is not null) recording.Defer(() => OnToolEnd?.Invoke(toolName, result));
                        else console(() => OnToolEnd?.Invoke(toolName, result));
                    };

                    own.AddHandoffRecord(handoffRecord);
                    output.Handoff(handoffRecord);
                    output.SystemPrompt(PromptKind.Ini, own.QuestionCount + 1, prompt, name);
                    output.TurnStart(own.TurnCount + 1);
                    PersonaUsage?.Record(key);
                    var reply = await (AgentFlags.SyncMode
                        ? loop.RunTurnNonStreamingAsync(prompt, cts.Token, PromptKind.Ini)
                        : loop.RunTurnStreamingAsync(prompt, cts.Token, PromptKind.Ini));

                    var back = string.Format(returnRecord, name);
                    own.AddHandoffRecord(back);
                    output.Handoff(back);
                    return (key, reply, own, recording);
                }
                finally
                {
                    if (parallel) slots.Release();
                }
            }
        }
        finally
        {
            if (_handoff is not null) _handoff.CallInProgress = false;
            Interlocked.Exchange(ref _callRunning, 0);
        }
    }

    /// <summary>Auto-save with a transcript and tell the user how it went. A failed save is reported
    /// but never stops the caller.</summary>
    private void AutoSaveAndReport(string kind)
    {
        if (AutoSave(kind, withTranscript: true) is { } saved)
        {
            if (saved.Error is null) Output.Info(saved.Describe());
            else Output.Warning(saved.Describe());
        }
    }

    /// <summary>
    /// Hand the current conversation to another persona: the same history continues under the
    /// new persona's system prompt, which says who handed it over and why. Applies to the next
    /// prompt. An unknown name throws <see cref="ArgumentException"/> and leaves the session
    /// unchanged. Switching to the persona already in charge does nothing. Unlike the
    /// <c>handoff</c> tool, any persona is allowed here, not just
    /// <see cref="SystemPromptBuilder.HandoffPersonas"/>.
    /// </summary>
    public void Handoff(string superPrompt, string? reason = null, string? commandText = null)
    {
        // The command line a user typed goes on the record as the caller's own prompt, ahead of the handoff record. Taken back if the
        // handoff is refused (an unknown persona) or is not one (that persona is already in charge).
        var before = History.Count;
        if (commandText is not null) History.AddUserMessage(commandText);
        try
        {
            HandoffCore(superPrompt, reason);
        }
        catch
        {
            if (commandText is not null) History.TruncateTo(before);
            throw;
        }
        if (commandText is not null && History.Count == before + 1)
            History.TruncateTo(before);
    }

    private void HandoffCore(string superPrompt, string? reason)
    {
        var to = SystemPromptBuilder.ResolveKey(superPrompt); // validate before changing anything
        if (!_useCustomSystemPrompt && to == SystemPromptBuilder.ResolveKey(_superPrompt))
            return;

        // Keep what the conversation looks like before the switch, with a transcript. Taken here, at the
        // start of the handoff, because this is the first point where the history is consistent: the
        // handoff tool only queues the request, and the history would still end in its unanswered tool call.
        // A failed save is reported but does not stop the handoff, which loses nothing.
        AutoSaveAndReport($"handoff-{to}");

        // The persona being left goes on the stack so the conversation can be returned to it.
        // A custom system prompt is not a persona, so there is nothing to return to.
        if (!_useCustomSystemPrompt)
            _handoffStack.Add(SystemPromptBuilder.ResolveKey(_superPrompt));
        ApplyHandoff(to, reason, returning: false);
    }

    /// <summary>
    /// The name a save is given when the user does not choose one: "{persona}-{kind}-{local date, 24-hour
    /// time and zone}", for example "ray-saved-2026-10-29_14-05-33-MDT". The persona is the one in charge
    /// now (a custom system prompt is named after the persona the session was built with, like any other). <see cref="AutoSave"/> uses it too, with its own kinds ("compact-before", "handoff-donald").
    /// </summary>
    public string SaveName(string kind) =>
        $"{SystemPromptBuilder.ResolveKey(_superPrompt)}-{kind}-{LocalTime.FileStamp(DateTimeOffset.Now)}";

    /// <summary>
    /// Save the conversation now, programmatically: no checkpoint prompt and no model call, so it is
    /// instant and costs no tokens. The session is written as "{persona}-{kind}-{local time}" -- for
    /// example "ray-handoff-donald-2026-10-29_14-05-33-MDT" -- with the handoff stack, as /save does,
    /// and optionally a .docx transcript of the same name in the project directory. The persona is the
    /// one in charge now. Returns null if the session was built without a <see cref="Sessions"/>.
    /// </summary>
    public AutoSaveResult? AutoSave(string kind, bool withTranscript)
    {
        if (Sessions is null) return null;

        var name = SaveName(kind);
        // Names are only unique to the second. A second compact within it must not overwrite the first one's
        // "before" file, which holds turns no other file may have and is a link in the chain.
        if (kind == "compact-before")
        {
            var stamped = name;
            for (var n = 2; Sessions.Exists(name); n++)
                name = $"{stamped}-{n}";
        }
        var id = Sessions.Save(History, name, HandoffState);
        if (id is null)
            return new AutoSaveResult(null, null, $"Could not auto-save session '{name}'.");
        if (!withTranscript)
            return new AutoSaveResult(id, null, null);

        try
        {
            return new AutoSaveResult(id, WriteTranscript($"{id}.docx"), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new AutoSaveResult(id, null, $"Auto-saved {id}, but its transcript could not be written: {ex.Message}");
        }
    }

    /// <summary>
    /// /compact with the safety net: the conversation is saved, with a transcript, before anything is
    /// dropped ("{persona}-compact-before-..."), and saved again, without a transcript, after it
    /// ("{persona}-compact-after-..."), so the dropped turns are never lost. The shortened conversation points back
    /// to the first of these (<see cref="ConversationHistory.PreviousSessionId"/>). If the first save fails nothing is
    /// dropped. If there is nothing to drop, that is found out first and nothing is saved. See
    /// <see cref="HistoryCompactor.Compact"/> for the arguments.
    /// </summary>
    public CompactOutcome Compact(int percent, bool dropOldest, string? commandText = null)
    {
        // The command line a user typed goes on the record as the caller's own prompt, ahead of the compaction record; taken back if nothing was dropped.
        var before = History.Count;
        if (commandText is not null) History.AddUserMessage(commandText);
        var outcome = CompactCore(percent, dropOldest);
        if (commandText is not null && outcome.Result is not { TurnsDropped: > 0 } && History.Count > before)
            History.TruncateTo(before);
        return outcome;
    }

    private CompactOutcome CompactCore(int percent, bool dropOldest)
    {
        var preview = HistoryCompactor.Preview(History, percent, dropOldest);
        if (preview.TurnsDropped == 0)
            return new CompactOutcome(preview, null, null);

        var before = AutoSave("compact-before", withTranscript: true);
        if (before is { Saved: false })
            return new CompactOutcome(null, before, null);

        var result = HistoryCompactor.Compact(History, percent, dropOldest, before?.SessionId);
        var after = AutoSave("compact-after", withTranscript: false);
        return new CompactOutcome(result, before, after);
    }

    /// <summary>Switch to <paramref name="to"/> on the existing history and say so; the caller
    /// has already updated <see cref="_handoffStack"/>.</summary>
    private void ApplyHandoff(string to, string? reason, bool returning)
    {
        // Two spellings of each persona: the nickname ("ray") is what the model is told, as it is what the
        // handoff tool takes; the full name ("Ray Pando") is for people, on the console and in transcripts.
        var fromKey = _useCustomSystemPrompt ? "the previous assistant" : SystemPromptBuilder.ResolveKey(_superPrompt);
        var fromName = _useCustomSystemPrompt ? "the previous assistant" : SystemPromptBuilder.ResolveAgentName(_superPrompt);
        var toName = SystemPromptBuilder.ResolveAgentName(to);
        var verb = returning ? "returned" : "handed over";
        var because = string.IsNullOrWhiteSpace(reason) ? "" : $" Reason: {reason.Trim().TrimEnd('.', ' ')}.";

        _superPrompt = to;
        _useCustomSystemPrompt = false;
        _handoffContext = HandoffContextText(fromKey, fromName, to, reason, returning);
        Loop = CreateLoop(Loop.History);

        // A record in the history, so the saved session and its transcript show where the persona changed
        // (the same text goes to the console). Full names; never sent to the provider.
        var record = $"{(returning ? "Return" : "Handoff")}: {fromName} -> {toName}" +
                     $"{(string.IsNullOrWhiteSpace(reason) ? "" : $" ({reason.Trim()})")}. Handoff stack: {DescribeHandoffStack()}";
        Loop.History.AddHandoffRecord(record);
        Output.Handoff(record);
    }

    /// <summary>What a persona is told when the conversation is handed or returned to it (see <see cref="ApplyHandoff"/>).</summary>
    private static string HandoffContextText(string fromKey, string fromName, string to, string? reason, bool returning)
    {
        var verb = returning ? "returned" : "handed over";
        var because = string.IsNullOrWhiteSpace(reason) ? "" : $" Reason: {reason.Trim().TrimEnd('.', ' ')}.";
        var toName = SystemPromptBuilder.ResolveAgentName(to);
        return $"This conversation was {verb} to you by {fromKey}.{because} " +
               $"Assistant turns earlier in the history were written by {fromKey} or an earlier Pando Intellectual" +
               (returning ? ", including you before the handoff" : "") + ", " +
               $"not by you now. You are {toName} ({SystemPromptBuilder.ResolveKey(to)}), not {fromName}: if the user asks who you are, " +
               $"answer as {toName}, a Pando Intellectual, whatever name the earlier turns used for the assistant. Continue from where it left off, in your own voice.";
    }

    /// <summary>
    /// The handoff stack on one line for people (the console and transcripts), by full name, oldest first
    /// and ending with the persona in charge: "Andy Pando > Ray Pando > Donald J. Pando (current)";
    /// "(empty)" when the conversation was never handed over (or has been returned all the way). The
    /// model is shown the same stack by nickname, in the system prompt.
    /// </summary>
    public string DescribeHandoffStack() =>
        _handoffStack.Count == 0
            ? "(empty)"
            : $"{string.Join(" > ", _handoffStack.Select(SystemPromptBuilder.ResolveAgentName))} > {SystemPromptBuilder.ResolveAgentName(_superPrompt)} (current)";

    /// <summary>
    /// Write a Q&amp;A transcript of the current conversation into the project
    /// directory and return its path, headed by the session's elapsed time and tokens
    /// consumed so far. See <see cref="ConversationTranscript.Write"/> for naming,
    /// format, and the exceptions it throws.
    /// </summary>
    public string WriteTranscript(string name, TranscriptOptions? options = null, TranscriptSummary? summary = null) =>
        WriteTranscript(name, options, out _, summary);

    /// <summary>
    /// The abstract and key points for a transcript, of the currently loaded session: the conversation as it is now, whatever
    /// the transcript's own scope (--chain, Qn). One model call, so only /save, /exit and /transcribe ask for it.
    /// Null, with the reason, if the model could not provide it; the transcript is then written without.
    /// </summary>
    public Task<(TranscriptSummary? Summary, string? Error)> SummarizeForTranscriptAsync(CancellationToken ct = default, string? guidance = null) =>
        TranscriptSummarizer.SummarizeAsync(Llm, History, Usage, _useCustomSystemPrompt ? null : SystemPromptBuilder.ResolveAgentName(_superPrompt), ct, guidance);

    /// <summary><see cref="WriteTranscript(string, TranscriptOptions?)"/>, also saying what --chain added:
    /// <paramref name="chainNote"/> is a line for the console, or null when the chain was not asked for.</summary>
    public string WriteTranscript(string name, TranscriptOptions? options, out string? chainNote, TranscriptSummary? summary = null)
    {
        var chained = options is { Chain: true } ? HistoryChain.Expand(History, Sessions) : null;
        chainNote = chained?.Describe();
        return ConversationTranscript.Write(chained?.History ?? History, SystemPrompt, Project.WorkingDirectory, name, Usage, options,
            _useCustomSystemPrompt ? null : SystemPromptBuilder.ResolveKey(_superPrompt), summary);
    }

    /// <summary>Once the conversation has passed between personas, a line saying who is in charge now. Earlier assistant
    /// turns by other personas outweigh the system prompt, so the model needs it next to the prompt it is answering.</summary>
    private string? IdentityReminder() =>
        _useCustomSystemPrompt || (_handoffStack.Count == 0 && _handoffContext is null) ? null : IdentityReminderFor(_superPrompt);

    private static string IdentityReminderFor(string persona) =>
        $"[Note from the application: you are {SystemPromptBuilder.ResolveAgentName(persona)} ({SystemPromptBuilder.ResolveKey(persona)}), a Pando Intellectual; say so if asked who you are. " +
        "Earlier assistant turns may have been written by other Pando Intellectuals; they were not you. Answer as yourself.]";

    private AgentLoop CreateLoop(ConversationHistory? history)
    {
        var returnTo = _handoffStack.Count > 0 ? _handoffStack[^1] : null;
        if (_handoff is not null)
        {
            _handoff.CurrentPersona = _useCustomSystemPrompt ? "" : SystemPromptBuilder.ResolveKey(_superPrompt);
            _handoff.ReturnTo = returnTo;
        }

        var systemPrompt = _useCustomSystemPrompt
            ? _customSystemPrompt!
            : new SystemPromptBuilder(Project, Memory, _superPrompt, offerHandoff: _handoff is not null,
                handoffContext: _handoffContext, returnTo: returnTo, handoffStack: _handoffStack).Build();

        // Which tools the persona in charge may use; empty when a custom system prompt is in use (no persona).
        _toolScope.Persona = _useCustomSystemPrompt ? "" : SystemPromptBuilder.ResolveKey(_superPrompt);

        var loop = new AgentLoop(Llm, Tools, Approval, systemPrompt, history, MaxTokens, MaxIterations, Output, Usage, toolScope: _toolScope,
            identityReminder: IdentityReminder());
        loop.OnToolStart += (name, summary) => OnToolStart?.Invoke(name, summary);
        loop.OnToolEnd += (name, result) => OnToolEnd?.Invoke(name, result);
        return loop;
    }
}
