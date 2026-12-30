using System.Text.RegularExpressions;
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

    /// <summary>Raised when a tool starts, whichever conversation is current: (toolName, inputSummary, persona), the persona being the display name of the
    /// Pando Intellectual using it, or null under a custom system prompt.</summary>
    public event Action<string, string, string?>? OnToolStart;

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
        ToolScope? toolScope = null,
        string? memoryDir = null)
    {
        _memoryDir = string.IsNullOrWhiteSpace(memoryDir) ? null : memoryDir;
        _toolScope = toolScope ?? new ToolScope();
        _handoff = handoff;
        Sessions = sessions;
        if (sessions is not null)
        {
            sessions.EnvironmentProvider = () => SessionEnvironment.Capture(this);
            sessions.FolderProvider = () => SessionFolder;
            sessions.UsageProvider = usage.Snapshot;
            sessions.StateProvider = CaptureState;
        }
        Usage = usage;
        Llm = llm;
        Tools = tools;
        Approval = approval;
        Output = output;
        Project = project;
        Memory = memory;
        if (memory is not null) memory.PathFor = MemoryPath;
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
        (IReadOnlyList<string> Personas, string Prompt, bool Parallel, CallIsolation Isolation, CallReferral Referral, bool Ordered)? call = null;
        string reply;
        // The persona in charge works in its folder beneath the session's.
        var outputFolder = _useCustomSystemPrompt ? null : CreateOutputFolder(PersonaFolder(SystemPromptBuilder.ResolveId(_superPrompt)));
        EnsureSessionMemory();
        if (!_useCustomSystemPrompt) EnsureSessionMemory(SystemPromptBuilder.ResolveId(_superPrompt));
        using var workingFolder = ToolWorkingDirectory.Use(outputFolder, editsProject: true);
        var subAgents = SubAgentLog.Begin();
        try
        {
            // A prompt the model queued is shown above its turn header, like a typed one.
            if (kind == PromptKind.Ini)
                Output.SystemPrompt(kind, History.QuestionCount + 1, message, SystemPromptBuilder.ResolveAgentName(_superPrompt));
            Output.TurnStart(History.TurnCount + 1);
            // Prompts the app itself sends (checkpoints, retries) are not uses of the persona.
            if (kind is PromptKind.Std or PromptKind.Ini && !_useCustomSystemPrompt)
                PersonaUsage?.Record(SystemPromptBuilder.ResolveId(_superPrompt));
            reply = await (AgentFlags.SyncMode
                ? Loop.RunTurnNonStreamingAsync(message, ct, kind)
                : Loop.RunTurnStreamingAsync(message, ct, kind));
            if (!_useCustomSystemPrompt)
                RecordOutput(History, PersonaIds.Ref(SystemPromptBuilder.ResolveId(_superPrompt)), subAgents, outputFolder);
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
            await CallAsync(queuedCall.Personas, queuedCall.Prompt, ct, queuedCall.Parallel, isolation: queuedCall.Isolation, referral: queuedCall.Referral, ordered: queuedCall.Ordered);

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
        _sessionFolder = null;
        Loop = CreateLoop(history: null);
    }

    /// <summary>
    /// Continue a previously saved conversation (see SessionManager). Pass the
    /// <see cref="HandoffState"/> saved with it to make it returnable again: the persona that
    /// was in charge takes over and the stack of personas that handed it over is restored.
    /// Without one, the current persona stays and the stack is empty. A state naming an
    /// unknown persona is ignored. With a <see cref="SessionState"/> the conversation carries on where it was: the next
    /// version of its session folder, handoff note, "always allow" answers and usage totals. A part it does not hold is left as it is,
    /// except the approvals, which a null there leaves alone too.
    /// </summary>
    public void Restore(ConversationHistory history, HandoffState? handoff = null, SessionState? state = null)
    {
        _handoffContext = null;
        _handoffStack.Clear();
        _handoff?.Discard();
        if (handoff is not null && !_useCustomSystemPrompt)
        {
            try
            {
                var persona = SystemPromptBuilder.ResolveId(handoff.Persona);
                var stack = handoff.Stack.Select(SystemPromptBuilder.ResolveId).ToList();
                _superPrompt = persona;
                _handoffStack.AddRange(stack);
            }
            catch (ArgumentException)
            {
                // A session file naming a persona this build doesn't have: load the history only.
            }
        }
        _handoffContext = state?.HandoffContext;
        _sessionFolder = Sessions is not null && state?.SessionFolder is { } loaded ? NextVersionOf(loaded) : null;
        if (state is not null && _sessionFolder is { } folder)
            foreach (var persona in state.PersonaFolders)
                _personaFolders.TryAdd(Path.GetFullPath(Path.Combine(folder, persona)), 0);
        if (Memory is not null && SessionMemoryInUse && state?.SessionFolder is not null)
        {
            EnsureSessionMemory();
            if (!_useCustomSystemPrompt) EnsureSessionMemory(SystemPromptBuilder.ResolveId(_superPrompt));
            Output.Info($"Memory: from {SessionFolder}");
        }
        if (state?.Approvals is { } approvals) Approval.Restore(approvals);
        if (state?.Usage is { } usage) Usage.Restore(usage);
        Loop = CreateLoop(history);
    }

    private SessionState CaptureState()
    {
        var folder = SessionFolder;
        return new SessionState
        {
            HandoffContext = _handoffContext,
            PersonaFolders = folder is null ? [] : _personaFolders.Keys
                .Where(f => f.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                .Select(f => Path.GetRelativePath(folder, f)).Order(StringComparer.Ordinal).ToList(),
            Approvals = Approval.Grants,
        };
    }

    private string? _sessionFolder;

    private readonly string? _memoryDir;

    /// <summary>Where a persona's memory file is now (no persona: the shared one), or null for the project directory. By default, and
    /// with --memory-dir pando, it is in the session folder: memory\MEMORY.md for the shared one and memory\{id}\MEMORY.md for a
    /// persona's, however it was reached. --memory-dir with a folder keeps MEMORY.md and memory\{id}\MEMORY.md there.</summary>
    private string? MemoryPath(string? persona)
    {
        if (!SessionMemoryInUse)
            return _memoryDir is null ? null : MemoryManager.PathIn(_memoryDir, persona);
        return persona is null ? Path.Combine(SessionFolder!, SessionMemory, MemoryManager.FileName) : MemoryManager.PathIn(SessionFolder!, persona);
    }

    private bool SessionMemoryInUse =>
        Sessions is not null && (_memoryDir is null || string.Equals(_memoryDir, AgentOptions.SessionMemoryDir, StringComparison.OrdinalIgnoreCase));

    private const string SessionMemory = MemoryManager.Subfolder;

    /// <summary>Where memory is kept, in --memory-dir's words, for /status.</summary>
    internal string DescribeMemoryFolder() =>
        Memory is null ? "(none: this session has no memory)"
        : SessionMemoryInUse ? $"pando ({(_memoryDir is null ? "default" : "--memory-dir")}: in the session folder)"
        : _memoryDir is not null ? $"{_memoryDir} (--memory-dir)"
        : "the working directory (no session store)";

    // The session's shared memory is there from the start of the conversation, and a persona's from when it first takes part.
    private void EnsureSessionMemory(string? persona = null)
    {
        if (Memory is null || !SessionMemoryInUse) return;
        var target = Memory.ForPersona(persona);
        try { target.EnsureExists(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Output.Warning($"Could not create the memory file {target.FilePath}: {ex.Message}");
        }
    }

    /// <summary>
    /// The folder of this conversation's output, "{persona}-session-{time}-v0.1" in <see cref="SessionManager.Root"/>, named when the
    /// conversation starts and new after a reset. A restore of a saved session makes its next version, "-v0.2" and so on, starting
    /// with a copy of its persona folders. Each persona has a folder beneath it, and those it calls and its sub-agents have folders
    /// beneath that. Null without <see cref="Sessions"/>.
    /// </summary>
    public string? SessionFolder => Sessions is null ? null : _sessionFolder ??= NewSessionFolder();

    private static readonly Regex VersionSuffix = new(@"-v0\.(\d+)$", RegexOptions.Compiled);

    // The versions there are of the session folder name, without its suffix; a folder with no suffix is the first.
    private List<int> Versions(string name) =>
        Directory.Exists(Sessions!.Root)
            ? Directory.EnumerateDirectories(Sessions.Root).Select(d => Path.GetFileName(d))
                .Select(d => d.Equals(name, StringComparison.OrdinalIgnoreCase) ? 1
                    : VersionSuffix.Match(d) is { Success: true } m && d[..m.Index].Equals(name, StringComparison.OrdinalIgnoreCase) ? int.Parse(m.Groups[1].Value) : 0)
                .Where(v => v > 0).ToList()
            : [];

    // The root may be shared by several projects and processes, so a name already taken gets "-2" and so on.
    private string NewSessionFolder()
    {
        var first = SaveName("session");
        var name = first;
        for (var n = 2; Versions(name).Count > 0; n++) name = $"{first}-{n}";
        return Path.Combine(Sessions!.Root, $"{name}-v0.1");
    }

    // The next version of the loaded session's folder, holding a copy of its persona folders, so that what is done from here
    // on leaves the loaded version as it was. Its history and transcripts stay where they are.
    private string NextVersionOf(string loaded)
    {
        var name = VersionSuffix.Replace(Path.GetFileName(Path.TrimEndingDirectorySeparator(loaded)), "");
        var folder = Path.Combine(Sessions!.Root, $"{name}-v0.{Versions(name).DefaultIfEmpty(1).Max() + 1}");
        try
        {
            Directory.CreateDirectory(folder);
            if (Directory.Exists(loaded))
                foreach (var source in new DirectoryInfo(loaded).EnumerateDirectories())
                    if (!source.Name.Equals("history", StringComparison.OrdinalIgnoreCase))
                        Copy(source, Path.Combine(folder, source.Name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Output.Warning($"Could not copy all of {loaded} to {folder}: {ex.Message}");
        }
        return folder;

        static void Copy(DirectoryInfo from, string to)
        {
            if (from.LinkTarget is not null) return; // a link could lead anywhere, or back here
            Directory.CreateDirectory(to);
            foreach (var file in from.EnumerateFiles())
                file.CopyTo(Path.Combine(to, file.Name), overwrite: true);
            foreach (var child in from.EnumerateDirectories())
                Copy(child, Path.Combine(to, child.Name));
        }
    }

    // Every persona's folder made so far: what is in one is that persona's work, not that of the persona whose folder holds it.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _personaFolders = new(StringComparer.OrdinalIgnoreCase);

    // Local records, for the transcript's Referral Graph: the sub-agents a persona ran, and that it (or they) left files.
    private void RecordOutput(ConversationHistory history, string name, IReadOnlyList<SubAgentRun> subAgents, string? folder)
    {
        foreach (var run in subAgents)
            history.AddHandoffRecord($"Sub-agent: {name} -> {run.Name} #{run.Id}{(run.Artifacts ? " (artifacts)" : "")}{Suffix(run.Language)}");
        var files = OwnFiles(folder);
        if (files.Count == 0) return;
        var record = $"Artifacts: {name}{Suffix(ArtifactLanguage.Of(folder!, files))}";
        if (!history.Messages.Any(m => m.Kind == PromptKind.Hnd && m.GetText() == record))
            history.AddHandoffRecord(record);

        static string Suffix(string? language) => language is null ? "" : $" [{language}]";
    }

    private List<string> OwnFiles(string? folder)
    {
        if (folder is null || !Directory.Exists(folder)) return [];
        var others = _personaFolders.Keys
            .Where(other => other.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .Select(other => other + Path.DirectorySeparatorChar).ToList();
        return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(file => !others.Any(other => file.StartsWith(other, StringComparison.OrdinalIgnoreCase))
                           && !file.StartsWith(Path.Combine(folder, SessionMemory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private string? PersonaFolder(string key) => SessionFolder is { } session ? Path.Combine(session, key) : null;

    // The folder, created; null if there is none or it cannot be made.
    private string? CreateOutputFolder(string? folder)
    {
        if (folder is null) return null;
        try
        {
            Directory.CreateDirectory(folder);
            _personaFolders.TryAdd(folder, 0);
            return folder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Output.Warning($"Could not create the output folder {folder}: {ex.Message}");
            return null;
        }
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
            : new HandoffState(_handoffStack.ToList(), SystemPromptBuilder.ResolveId(_superPrompt));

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

    /// <summary>What a called persona may not use: handing off and calling (it only answers, or refers). They are
    /// not in its tool list; if it asks for one anyway it is told why.</summary>
    private static IReadOnlyDictionary<string, string> CalledPersonaDenials(bool restricted)
    {
        var denied = new Dictionary<string, string> { ["handoff"] = HandoffQueue.CalledMessage, ["call"] = HandoffQueue.CalledMessage };
        if (restricted) denied["run_shell"] = ToolWorkingDirectory.WithheldMessage;
        return denied;
    }

    // What a persona of a call may not read. Asked without memory or history: the output root (every session's memory, histories,
    // transcripts and personas' files), ~/.agentsharp and the memory files of --memory-dir. With --privatememory: the other personas'
    // private memory, and the saved histories and transcripts, which can quote it. Null when there is nothing to keep from it.
    private Func<string, bool>? WithheldFrom(CallIsolation kept, string key)
    {
        var all = kept.NoMemory || kept.NoHistory;
        if (!all && !kept.PrivateMemory) return null;
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agentsharp");
        var root = Sessions?.Root;
        var folders = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agentsharp") };
        if (Sessions is not null) folders.Add(Sessions.Root);
        var memoryDir = SessionMemoryInUse || _memoryDir is null ? null : Path.GetFullPath(_memoryDir);
        bool MemoryFile(string path) => Path.GetFileName(path).StartsWith("MEMORY", StringComparison.OrdinalIgnoreCase) &&
                                        path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
        if (all)
            return path => folders.Any(folder => ToolWorkingDirectory.IsWithin(path, folder))
                           || (memoryDir is not null && ToolWorkingDirectory.IsWithin(path, memoryDir) && MemoryFile(path));
        return path => ToolWorkingDirectory.IsWithin(path, home)
                       || (memoryDir is not null && ToolWorkingDirectory.IsWithin(path, memoryDir) && MemoryFile(path) &&
                           Path.GetRelativePath(memoryDir, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) is [MemoryManager.Subfolder, var owner, _] &&
                           !owner.Equals(key, StringComparison.OrdinalIgnoreCase))
                       || (root is not null && ToolWorkingDirectory.IsWithin(path, root) && SessionPrivate(Path.GetRelativePath(root, path), key));
    }

    // Under the output root, for --privatememory: another persona's memory folder (<session>/memory/<id>; <session>/memory/MEMORY.md is shared),
    // and a session folder's history and transcripts.
    private static bool SessionPrivate(string relative, string key)
    {
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var session = Array.FindIndex(parts, p => p.Contains("-session-", StringComparison.OrdinalIgnoreCase));
        if (session < 0 || session + 1 >= parts.Length) return false;
        var rest = parts[(session + 1)..];
        if (rest is ["history", ..]) return true;
        if (rest.Length == 1) return Path.GetExtension(rest[0]).ToLowerInvariant() is ".md" or ".docx" or ".json";   // saves and transcripts
        return rest is [SessionMemory, var id, ..] && !id.Equals(MemoryManager.FileName, StringComparison.OrdinalIgnoreCase)
                                                && !id.Equals(key, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The group (world, women, ...) whose personas, leaving out the caller, are exactly those called, or null.</summary>
    private static string? GroupCalled(IReadOnlyList<string> keys, string issuer) =>
        PersonaGroups.Names.FirstOrDefault(name =>
            PersonaGroups.Expand(name, PersonaRegistry.Current) is { } members && keys.ToHashSet().SetEquals(members.Where(k => k != issuer)));

    private static string? ReferralName(CallReferral? r) => r?.Mode switch { ReferralMode.Follow => "follow", ReferralMode.None => "none", _ => null };

    /// <summary>One conversation of a call: who answered, what, its history, how much of that was there before (skipped when it is added to the caller's), what was recorded of it (null if shown live) and what it referred.</summary>
    private sealed record CallAnswer(string Persona, string Reply, ConversationHistory History, int Skip, RecordingAgentOutput? Recording, List<Referral> Referrals);

    /// <summary>
    /// What the <c>/call</c> command runs: the same <c>call</c> tool the model uses, so both are checked and queued by one piece of
    /// code, then run exactly as the model's call is when its turn ends. (The tool's per-persona limit is the model's, not the user's.)
    /// Throws <see cref="InvalidOperationException"/> with the tool's own message when it refuses, for example a call to oneself.
    /// </summary>
    public async Task<IReadOnlyList<CallResult>> CallWithToolAsync(IReadOnlyList<string> personas, string prompt, CancellationToken ct = default, bool parallel = true, CallIsolation isolation = default, CallReferral? referral = null, bool ordered = false, string? typedCommand = null)
    {
        if (Tools.Get("call") is not { } tool || _handoff is null)
            throw new InvalidOperationException("The call tool is not available in this session (a custom system prompt, or handoff is switched off).");
        _handoff.CurrentPersona = _useCustomSystemPrompt ? "" : SystemPromptBuilder.ResolveId(_superPrompt);
        var input = JsonSerializer.SerializeToElement(new { personas, prompt, parallel, nohistory = isolation.NoHistory && !isolation.NoHistoryFirst, nomemory = isolation.NoMemory && !isolation.NoMemoryFirst, nofiles = isolation.NoFiles && !isolation.NoFilesFirst,
            nohistory_first = isolation.NoHistoryFirst, nomemory_first = isolation.NoMemoryFirst, nofiles_first = isolation.NoFilesFirst, referral = ReferralName(referral), limit = referral is { } rl && rl != CallReferral.Default ? rl.Total : (int?)null, depth = referral is { Mode: ReferralMode.Delegate } rd && rd != CallReferral.Default ? rd.Depth : (int?)null, handback = referral is { Mode: ReferralMode.Delegate, Assess: false }, ordered, privatememory = isolation.PrivateMemory });
        // What the user typed, as it goes on the record: the command line itself, so the transcript shows it as the caller's prompt.
        // The line as the user typed it (options where they put them), when there is one; otherwise one rebuilt from what was asked for.
        var commandText = !string.IsNullOrWhiteSpace(typedCommand) ? typedCommand.Trim() : $"/call {(parallel ? "" : CallRequest.NoParallel + " ")}{(ordered ? CallRequest.OrderedOption + " " : "")}{isolation.Options}{(referral ?? CallReferral.Default).Options}{string.Join(' ', personas)} {prompt}";
        var result = await tool.ExecuteAsync(input, ct);
        if (result.IsError)
        {
            _handoff.Discard();
            throw new InvalidOperationException(result.Output);
        }
        var queued = _handoff.TakeCall() ?? throw new InvalidOperationException("The call tool queued nothing.");
        return await CallAsync(queued.Personas, queued.Prompt, ct, queued.Parallel, commandText, queued.Isolation, queued.Referral, queued.Ordered);
    }

    /// <summary>
    /// Put <paramref name="prompt"/> to each of <paramref name="personas"/> (nicknames or aliases) at the same time. Each is completely
    /// independent: it starts from its own copy of the conversation as it is when the call begins, with its own system prompt and tool
    /// permissions, and never sees another's answer. The session itself is not touched while they work, so the persona in charge stays
    /// in charge throughout and "returns" automatically. The screen goes to whichever answer has something to show first and is written live; the
    /// others' output is kept and shown, in the order they got going, as each turn comes (see <see cref="OutputBaton"/>); the history takes the
    /// answers in the order given. When one has answered, its handoff, prompt, answer and return are
    /// appended to the real history, in the order given. If one fails, the rest are stopped, those before it stay in the
    /// history and the exception is thrown. If the call is cancelled, every answer that had finished is kept, whatever its place in
    /// the list, the call is recorded as interrupted and saved, and <see cref="CallInterruptedException"/> is thrown (with no finished
    /// answer the history is left as it was). The persona in charge is skipped if it is on the list. One auto-save, with a transcript,
    /// is made when the call is over. With <paramref name="parallel"/> false (<c>/call --noparallel</c>, mostly for testing) the same independent
    /// copies are used but the targets run one after another, each shown live. Throws <see cref="ArgumentException"/> for an unknown name (before anything happens) and
    /// <see cref="InvalidOperationException"/> with a custom system prompt or while another call is running.
    /// </summary>
    public Task<IReadOnlyList<CallResult>> CallAsync(IReadOnlyList<string> personas, string prompt, CancellationToken ct = default, bool parallel = true, string? commandText = null, CallIsolation isolation = default, CallReferral? referral = null, bool ordered = false)
        => CallFromAsync(personas, prompt, ct, parallel, commandText, isolation, referral, ordered, asOf: null);

    // Comes before the command line, in the record of an interrupted call, that asks the missing personas as a new call.
    private const string AsNewCall = "As a new call, which shows them the kept answers: ";

    /// <summary>
    /// <c>/call --resume</c>: ask the personas an interrupted call did not hear from, with its prompt and options, each starting from the
    /// conversation as it was when that call began, so none sees the answers already kept. Their answers are added after what is there now.
    /// Files and memory written since are not undone. Referred (follow-up) calls are only made again as these personas refer. Works on a
    /// loaded session too, since everything it needs is in the history. Throws <see cref="InvalidOperationException"/> when there is nothing
    /// to resume, the last call finished, or another persona is now in charge.
    /// </summary>
    public Task<IReadOnlyList<CallResult>> ResumeCallAsync(CancellationToken ct = default, string? commandText = null)
    {
        var messages = History.Messages;
        bool Record(int i, string start) => messages[i].Role == MessageRole.Assistant && messages[i].Kind == PromptKind.Hnd
                                            && messages[i].GetText().StartsWith(start, StringComparison.Ordinal);
        var last = messages.Count - 1;
        while (last >= 0 && !Record(last, "Call interrupted:") && !Record(last, "Call complete:")) last--;
        if (last < 0 || Record(last, "Call complete:"))
            throw new InvalidOperationException("There is no interrupted call to resume.");

        var record = messages[last].GetText();
        var at = record.IndexOf(AsNewCall + "/call ", StringComparison.Ordinal);
        if (at < 0 || !CallRequest.TryParse(record[(at + AsNewCall.Length + "/call ".Length)..], PersonaRegistry.Current, out var request))
            throw new InvalidOperationException("Everyone called had answered; only follow-up calls were unfinished, and those cannot be resumed.");

        // The call that was interrupted; if that was itself a resume, back to the call the first one interrupted.
        var began = last - 1;
        while (began >= 0 && !(Record(began, "Call: ") && !messages[began].GetText().Contains(", resumed). Prompt: ", StringComparison.Ordinal))) began--;
        if (began < 0)
            throw new InvalidOperationException("The start of that call is no longer in the history (was it trimmed?), so it cannot be resumed.");
        var issuer = SystemPromptBuilder.ResolveId(_superPrompt);
        if (!Record(began, $"Call: {PersonaIds.Ref(issuer)} -> "))
            throw new InvalidOperationException("Another Pando Intellectual made that call; only its caller can resume it.");
        if (began > 0 && messages[began - 1] is { Role: MessageRole.User } command && command.GetText().StartsWith("/call ", StringComparison.OrdinalIgnoreCase))
            began--;

        // Leave out any who have answered since, in a resume that then failed.
        var keys = request!.Personas.Select(SystemPromptBuilder.ResolveId)
            .Where(k => !Enumerable.Range(last + 1, messages.Count - last - 1).Any(i => Record(i, $"Return: {PersonaIds.Ref(k)} -> ")))
            .ToList();
        if (keys.Count == 0)
            throw new InvalidOperationException("There is no interrupted call to resume.");
        return CallFromAsync(keys, request.Prompt, ct, request.Parallel, commandText ?? $"/call {CallRequest.Resume}", request.Isolation, request.Referral, request.Ordered, asOf: began);
    }

    /// <summary>A call whose personas start from the first <paramref name="asOf"/> messages of the history (all of it when null).</summary>
    private async Task<IReadOnlyList<CallResult>> CallFromAsync(IReadOnlyList<string> personas, string prompt, CancellationToken ct, bool parallel, string? commandText, CallIsolation isolation, CallReferral? referral, bool ordered, int? asOf)
    {
        if (_useCustomSystemPrompt)
            throw new InvalidOperationException("A custom system prompt is not a persona, so it cannot call others.");
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("There is no prompt to put to them.", nameof(prompt));

        var issuer = SystemPromptBuilder.ResolveId(_superPrompt);
        var keys = personas.Select(SystemPromptBuilder.ResolveId).Distinct().ToList(); // validates all before changing anything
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
            // call, numbered like any prompt; then a local record of who was called, with what and how. Both are there for the auto-save at the end and
            // any later /save. The targets do not start from them: they copy the history as it was before, so none sees the command line.
            var copyCount = History.Count;
            EnsureSessionMemory();
            EnsureSessionMemory(issuer);
            // Who has answered before this call, for the "_first" options: decided once, so everyone in the call is judged on the same conversation.
            var asked = History.Copy(asOf);   // the conversation the targets start from
            var promptsSince = History.QuestionCount - asked.QuestionCount;   // resuming: prompts already numbered after that point
            var answeredBefore = Transcripts.ConversationTranscript.ContributorIds(asked, issuer)
                .Where(c => c.Responses > 0).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (commandText is not null) History.AddUserMessage(commandText);
            History.AddHandoffRecord($"Call: {PersonaIds.Ref(issuer)} -> {string.Join(", ", keys.Select(PersonaIds.Ref))} " +
                                     $"({keys.Count} Pando Intellectual{(keys.Count == 1 ? "" : "s")}, {(parallel ? "in parallel" : "one at a time")}{isolation.Describe()}{(referral ?? CallReferral.Default).Describe()}{(ordered && parallel ? ", shown in the order given" : "")}{(asOf is null ? "" : ", resumed")}). Prompt: {prompt}");
            // Its saves are named for how referrals are handled and who was called: call-delegate-ray-donald, call-follow-world.
            var mode = (referral ?? CallReferral.Default).Mode switch { ReferralMode.Follow => "follow", ReferralMode.None => "noreferral", _ => "delegate" };
            var saveKind = $"call-{mode}-{(keys.Count > 3 ? GroupCalled(keys, issuer) ?? $"{keys.Count}-personas" : string.Join('-', keys))}";
            // Each conversation of the call works in a folder of its own beneath the caller's; one delegated to, beneath its referrer's.
            var callFolder = PersonaFolder(issuer);
            var folderLock = new object();
            if (keys.Count >= 3)
                Output.Info($"Calling {keys.Count} Pando Intellectuals{(parallel ? (keys.Count > MaxParallelCalls ? $", {MaxParallelCalls} at a time" : "") : ", one at a time")}: {string.Join(", ", keys.Select(PersonaIds.DisplayName))}");
            Output.Info(DescribeCallSettings(isolation, keys.Count, keys.Count(k => !answeredBefore.Contains(k))));

            var main = History;
            var startCount = asked.Count;
            var commandPrompts = (commandText is null ? 0 : 1) + promptsSince;   // the command takes a prompt number of its own; the targets' come after it
            var stack = _handoffStack.Append(issuer).ToList();           // who handed over to whom, as each target sees it
            var issuerName = SystemPromptBuilder.ResolveAgentName(issuer);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var slots = new SemaphoreSlim(MaxParallelCalls);
            // One writer at a time on the console: the first target's live output, each replay and tool lines all go through the approval gate's
            // output hold. It runs a write at once, one at a time, but queues it while the user is being asked to approve something, so an
            // approval prompt is never printed in the middle of an answer and no answer is printed over the prompt.
            Action<Action> console = Approval.Hold.Write;
            var liveOutput = new LockedAgentOutput(Output, console);
            var plan = referral ?? CallReferral.Default;
            if (plan.Total > CallReferral.MaxTotal) plan = plan with { Total = CallReferral.MaxTotal };   // a default above a lowered hard maximum
            var serial = keys.Count;                    // numbering index of the next conversation beyond the targets (a delegated or followed-up one)
            var delegatedCalls = 0;                     // calls started by delegation, against plan.Total
            var shared = new Dictionary<string, Lazy<Task<CallAnswer>>>();   // delegated conversations by persona: one however many refer to it
            var sharedLock = new object();

            // Task.Run, so that no target's synchronous start (building its prompt, the first request) holds up the others starting.
            // In parallel every answer is recorded, and the screen goes to whichever has something to show first, then the next, and so on (the early
            // bird); the history still takes them in the order given. One at a time (--noparallel) each is shown live as it runs.
            // --ordered keeps the old way: the first is shown live and the others, recorded, one after another in the order given.
            var baton = parallel && !ordered ? new OutputBaton(Output, console) : null;
            var tasks = new List<Task<CallAnswer>>();
            if (parallel)
                for (var i = 0; i < keys.Count; i++) { var (key, index) = (keys[i], i); tasks.Add(Task.Run(() => AskLimitedAsync(key, index, null, record: !ordered || index != 0))); }
            var results = new List<CallResult>();
            var answers = new List<CallAnswer>();
            var followUps = new List<Task<CallAnswer>>();   // --follow: the conversations after the targets'
            var appended = new HashSet<CallAnswer>();
            try
            {
                for (var i = 0; i < keys.Count; i++)
                {
                    if (!parallel) { var (key, index) = (keys[i], i); tasks.Add(Task.Run(() => AskLimitedAsync(key, index, null, record: false))); }
                    var done = await tasks[i];
                    AppendAnswer(done);
                    answers.Add(done);
                }

                // --follow: once the targets have answered, the caller puts the prompt to each persona they referred it to, once however many
                // referred to it, at most plan.Total calls in all; those answers may refer again, and are followed the same way.
                if (plan.Mode == ReferralMode.Follow)
                {
                    var remaining = plan.Total;
                    var notFollowed = 0;
                    var pending = answers.SelectMany(a => a.Referrals).ToList();
                    while (remaining > 0)
                    {
                        var wanted = pending.Where(r => r.Names).GroupBy(r => r.To!).ToList();
                        if (wanted.Count == 0) break;
                        var take = wanted.Take(remaining).ToList();
                        remaining -= take.Count;
                        if (wanted.Count > take.Count)
                        {
                            notFollowed += wanted.Count - take.Count;
                            Output.Warning($"{wanted.Count - take.Count} referral(s) were not followed: the limit of {plan.Total} follow-up calls is reached.");
                        }
                        var round = new List<Task<CallAnswer>>();
                        foreach (var group in take)
                        {
                            var (target, number) = (group.Key, Interlocked.Increment(ref serial) - 1);
                            var names = group.Select(r => PersonaIds.Ref(r.From)).Distinct().ToList();
                            var via = $"referred by {string.Join(", ", names.Take(3))}{(names.Count > 3 ? $" and {names.Count - 3} others" : "")}";
                            var task = Task.Run(() => AskLimitedAsync(target, number, via, record: true));
                            round.Add(task);
                            followUps.Add(task);
                            if (!parallel) await task;
                        }
                        var next = new List<Referral>();
                        foreach (var task in round)
                        {
                            var done = await task;
                            AppendAnswer(done);
                            next.AddRange(done.Referrals);
                        }
                        pending = next;
                    }
                    if (remaining == 0 && pending.Any(r => r.Names))
                    {
                        notFollowed += pending.Where(r => r.Names).Select(r => r.To!).Distinct().Count();
                        Output.Warning($"Further referrals were not followed: the limit of {plan.Total} follow-up calls is reached.");
                    }
                    // For /status and the transcript: how many of the allowed follow-up calls were made, and how many were left out.
                    if (notFollowed > 0)
                        History.AddHandoffRecord($"Not followed: {notFollowed} referral{(notFollowed == 1 ? "" : "s")} (the limit of {plan.Total} follow-up calls was reached)");
                }
            }
            catch (Exception ex)
            {
                cts.Cancel();
                try { await Task.WhenAll(tasks.Concat(followUps)); } catch { /* already failing; the first error is the one thrown */ }
                var cancelled = ex is OperationCanceledException && ct.IsCancellationRequested;
                if (cancelled)
                    foreach (var task in tasks.Concat(followUps).Where(t => t.IsCompletedSuccessfully))
                        if (!appended.Contains(task.Result)) AppendAnswer(task.Result);
                if (results.Count == 0) main.TruncateTo(copyCount);   // nothing was answered: the command and its record are taken back too
                if (!cancelled || results.Count == 0) throw;

                _handoff?.Discard();
                var missing = keys.Except(results.Select(r => r.Persona)).ToList();
                var options = $"{(parallel ? "" : CallRequest.NoParallel + " ")}{(ordered ? CallRequest.OrderedOption + " " : "")}{isolation.Options}{(referral ?? CallReferral.Default).Options}";
                var again = $"{options}{string.Join(' ', missing)} {prompt}";
                // A prompt starting with a persona's name or a dash (the model's can) needs "--" to be read back as the prompt.
                if (missing.Count > 0 && !(CallRequest.TryParse(again, PersonaRegistry.Current, out var read) && read!.Prompt == prompt.Trim() && read.Personas.Count == missing.Count))
                    again = $"{options}{string.Join(' ', missing)} -- {prompt}";
                var interrupted = missing.Count == 0
                    ? "Call interrupted: everyone called had answered; the follow-up calls were not finished."
                    : $"Call interrupted: {results.Count} answer(s) kept. Not answered: {string.Join(", ", missing.Select(PersonaIds.Ref))}. " +
                      $"To ask them without showing them the kept answers: /call {CallRequest.Resume}. {AsNewCall}/call {again}";
                History.AddHandoffRecord(interrupted);
                AutoSaveAndReport(saveKind);
                throw new CallInterruptedException(PersonaIds.Display(interrupted), ct);
            }
            // A handoff or call a called persona queued is not passed on: control stays with the caller.
            if (_handoff is { Pending: not null } or { PendingCall: not null })
                Output.Warning("A handoff or call made while answering a call was ignored.");
            _handoff?.Discard();
            // The call is over: say so with the command line that started it, so a reader coming to the end of a long run of conversations (and the
            // Return: records in them) sees what kicked it off.
            var reminder = $"Call complete: {commandText?.Trim() ?? $"/call {string.Join(' ', keys)} {prompt}"}";
            History.AddHandoffRecord(reminder);
            Output.Info(reminder);
            // Saved once, when the call is over, with every answer (and the Referral Graph drawn from it has its counts).
            AutoSaveAndReport(saveKind);
            return results;

            // One answer's conversation goes into the real history, after showing it if it was not shown live.
            void AppendAnswer(CallAnswer done)
            {
                appended.Add(done);
                if (done.Recording is { } recorded) console(() => recorded.Replay(Output));
                foreach (var message in done.History.Messages.Skip(done.Skip))
                    main.AddRestored(message);
                results.Add(new CallResult(done.Persona, done.Reply));
            }

            async Task<CallAnswer> AskLimitedAsync(string key, int numbering, string? via, bool record)
            {
                if (parallel) await slots.WaitAsync(cts.Token);   // at most MaxParallelCalls at once; the rest wait here
                try { return await AskAsync(key, numbering, 1, issuer, stack, via, record, baton); }
                finally { if (parallel) slots.Release(); }
            }

            // The folder for one conversation: the next number not taken (1, 2, ...) in the persona's folder beneath the parent. The number is
            // taken now, but the folder is only made when a file goes into it.
            string? CreatePersonaFolder(string key, string? parent)
            {
                if (parent is null) return null;
                lock (folderLock)
                {
                    var n = 1;
                    while (Path.Exists(Path.Combine(parent, key, $"{n}")) || _personaFolders.ContainsKey(Path.Combine(parent, key, $"{n}"))) n++;
                    var folder = Path.Combine(parent, key, $"{n}");
                    _personaFolders.TryAdd(folder, 0);
                    return folder;
                }
            }

            // One persona answering the prompt, a target (depth 1), a delegated one (deeper) or a followed-up one. callerKey is who called it
            // and stackKeys the handoff stack as it sees it (ending with the caller).
            async Task<CallAnswer> AskAsync(string key, int numbering, int depth, string callerKey, IReadOnlyList<string> stackKeys, string? via, bool record, OutputBaton? baton = null)
            {
                // Its own copy of the conversation as it is now, numbered as if the conversations before it had been held.
                var own = main.Copy(startCount, extraPrompts: numbering + commandPrompts);
                // A persona that has answered before is not held to the restrictions meant for a first answer.
                var kept = isolation.For(answeredBefore.Contains(key));
                EnsureSessionMemory(key);
                if (kept.NoHistory)
                {
                    // No history: nothing of the conversation, only the prompt. The numbering still goes on from where it is, so the transcript stays consistent.
                    var (questions, turns) = (own.QuestionCount, own.TurnCount);
                    own.TruncateTo(0);
                    own.RestoreOffsets(questions, turns);
                }
                var labelled = own.LabelAnswers(issuer, key);
                var name = SystemPromptBuilder.ResolveAgentName(key);
                var callerName = SystemPromptBuilder.ResolveAgentName(callerKey);
                var recording = record ? new RecordingAgentOutput() : null;
                // Deeper than a target, this runs within the referrer's turn, so the current folder is the referrer's.
                var ownFolder = CreatePersonaFolder(key, depth > 1 ? ToolWorkingDirectory.OwnFolder ?? callFolder : callFolder);
                if (baton is not null && recording is not null) baton.Attach(recording);   // it takes its turn on the screen when it has something to show
                IAgentOutput output = recording is not null ? recording : liveOutput;

                // Whether it may say the prompt is not its own: in every mode but none, and when delegating only if a chain may still grow.
                var mayRefer = plan.Mode == ReferralMode.Follow || (plan.Mode == ReferralMode.Delegate && depth < plan.Depth);
                var reason = $"called to answer one prompt{(via is null ? "" : $", {via}")}; control returns to {PersonaIds.Ref(callerKey)} by itself afterwards, so do not hand off or return";
                var handoffRecord = $"Handoff: {PersonaIds.Ref(callerKey)} -> {PersonaIds.Ref(key)} ({reason}). PI stack: " +
                                    $"{string.Join(" > ", stackKeys.Append(key).Select(PersonaIds.Ref))} (current)";
                reason = PersonaIds.Display(reason);
                if (ownFolder is not null)
                    reason += $". Your own output folder is {ownFolder}: files you write by a relative path go there and your shell commands start there, " +
                              $"so write your files there. It is made when a file is first written in it, so do not look for it before then. The project is in {Project.WorkingDirectory} (give it as working_directory to run a command on it)";
                if (labelled > 0)
                    reason += ". Each earlier answer in this conversation starts with a [Written by ...] line added by the application, marked (you) " +
                              "where it is your own; do not write such a line yourself";
                var contextReason = mayRefer ? reason + ". If the prompt is not yours, say so with the refer tool (naming who it belongs with) instead of answering it" : reason;
                var systemPrompt = new SystemPromptBuilder(kept.NoFiles ? Project.WithoutFileTree() : Project, kept.NoMemory ? null : Memory, key, offerHandoff: false,   // a called persona only answers: no handoff catalog to tempt it
                    handoffContext: HandoffContextText(callerKey, callerName, key, contextReason, returning: false), returnTo: null, handoffStack: stackKeys).Build();   // no "return" to offer: the call hands control back itself

                var referrals = new List<Referral>();
                var started = new List<CallAnswer>();    // conversations this one started by delegating, in order
                string? handedBack = null;
                // Its own tool list: the session's "remember" would save "my own memory" to the persona in charge, not to this one.
                var loopTools = new ToolRegistry();
                foreach (var tool in Tools.All)
                    loopTools.Register(tool is MemoryTool && Memory is not null ? new MemoryTool(Memory, () => key, privateByDefault: kept.PrivateMemory) : tool);
                if (mayRefer)
                    loopTools.Register(new ReferTool(() => PersonaRegistry.Current, key, callerKey, (r, tct) => HandleReferralAsync(r)));
                var loop = new AgentLoop(labelled > 0 ? new AuthorMarkRemover(Llm) : Llm, loopTools, Approval, systemPrompt, own, MaxTokens, MaxIterations, output, Usage,
                    toolScope: new ToolScope { Persona = key, Denied = CalledPersonaDenials(kept.NoMemory || kept.NoHistory || kept.PrivateMemory) }, identityReminder: IdentityReminderFor(key))
                {
                    Identity = new AgentIdentity(SubAgent.NewId(), name, name)   // a sub-agent in its own right: tool lines and approval prompts show "name #id"
                };
                // A recorded target's tool lines are kept with its text and shown when its answer is replayed, so they never land in the
                // middle of another target's answer; the live one prints them as they happen, in step with its own text.
                loop.OnToolStart += (toolName, summary) =>
                {
                    if (recording is not null) recording.Defer(() => OnToolStart?.Invoke(toolName, summary, loop.Identity.Label));
                    else console(() => OnToolStart?.Invoke(toolName, summary, loop.Identity.Label));
                };
                loop.OnToolEnd += (toolName, result) =>
                {
                    if (recording is not null) recording.Defer(() => OnToolEnd?.Invoke(toolName, result));
                    else console(() => OnToolEnd?.Invoke(toolName, result));
                };

                own.AddHandoffRecord(handoffRecord);
                output.Handoff(PersonaIds.Display(handoffRecord));
                output.SystemPrompt(PromptKind.Ini, own.QuestionCount + 1, prompt, name);
                output.TurnStart(own.TurnCount + 1);
                PersonaUsage?.Record(key);
                string reply;
                var subAgents = SubAgentLog.Begin();
                using var workingFolder = ToolWorkingDirectory.Use(ownFolder, editsProject: false);
                if (kept.PrivateMemory) own.WithholdPrivateMemories();
                using var withheld = ToolWorkingDirectory.Withhold(WithheldFrom(kept, key));   // set either way: a delegated one is not held to its referrer's
                try
                {
                    reply = await (AgentFlags.SyncMode
                        ? loop.RunTurnNonStreamingAsync(prompt, cts.Token, PromptKind.Ini)
                        : loop.RunTurnStreamingAsync(prompt, cts.Token, PromptKind.Ini));
                }
                catch
                {
                    if (baton is not null && recording is not null) baton.Finished(recording);   // its turn on the screen is over, whatever happened
                    throw;
                }
                reply = handedBack ?? reply;

                // What it referred, then the conversations it started, go into its own history ahead of its return, so a transcript reads in order
                // and shows a delegated conversation one step further in than the one that started it.
                foreach (var r in referrals)
                    own.AddHandoffRecord($"Referral: {PersonaIds.Ref(key)} -> {(r.ToCaller ? $"{PersonaIds.Ref(callerKey)} (the caller)" : r.To is null ? "no one" : PersonaIds.Ref(r.To))} ({r.Kind}){(r.Reason.Length > 0 ? $": {r.Reason}" : "")}");
                foreach (var child in started)
                    foreach (var message in child.History.Messages.Skip(child.Skip))
                        own.AddRestored(message);
                RecordOutput(own, PersonaIds.Ref(key), subAgents, ownFolder);
                var back = $"Return: {PersonaIds.Ref(key)} -> {PersonaIds.Ref(callerKey)} (answered the call; control is back with {PersonaIds.Ref(callerKey)}). PI stack: {RecordStack()}";
                own.AddHandoffRecord(back);
                output.Handoff(PersonaIds.Display(back));
                if (baton is not null && recording is not null) baton.Finished(recording);   // the next one waiting gets the screen
                return new CallAnswer(key, reply, own, kept.NoHistory ? 0 : startCount, baton is null ? recording : null, referrals);   // null: it was shown as it ran

                // Who a referral points at, for the screen and the record: a persona, "Andy Pando (the caller)" or "no one".
                string ReferralTarget(Referral r) =>
                    r.ToCaller ? $"{callerName} (the caller)" : r.To is null ? "no one" : SystemPromptBuilder.ResolveAgentName(r.To);

                // What the persona is told when it uses the refer tool. In every mode the referral is shown and recorded; what is done depends on the mode.
                async Task<string> HandleReferralAsync(Referral r)
                {
                    lock (referrals) referrals.Add(r);
                    var toName = ReferralTarget(r);
                    output.Info($"{name} refers this prompt to {toName} ({r.Kind}){(r.Reason.Length > 0 ? $": {r.Reason}" : "")}");
                    if (r.ToCaller)
                        return $"Noted: {callerName}, who called you, will see this. Nobody else is called. Reply with one short sentence.";
                    if (!r.Names || plan.Mode == ReferralMode.None)
                        return "Noted. No one is called. Reply with one short sentence.";
                    if (plan.Mode == ReferralMode.Follow)
                        return $"Noted: {callerName} will put the prompt to {toName} once everyone has answered. Do not answer the prompt yourself; reply with one short sentence.";

                    // Delegating: call it now. One conversation per persona in the whole call, shared by everyone who refers to it.
                    Lazy<Task<CallAnswer>>? lazy;
                    var created = false;
                    lock (sharedLock)
                    {
                        if (!shared.TryGetValue(r.To!, out lazy))
                        {
                            if (delegatedCalls >= plan.Total)
                                return $"The limit of {plan.Total} calls caused by referrals is reached, so {toName} is not called. Answer the prompt yourself, or say you decline.";
                            delegatedCalls++;
                            var (target, number) = (r.To!, Interlocked.Increment(ref serial) - 1);
                            var childStack = stackKeys.Append(key).ToList();
                            lazy = new Lazy<Task<CallAnswer>>(() => AskAsync(target, number, depth + 1, key, childStack, $"delegated by {name}", record: true));
                            shared[target] = lazy;
                            created = true;
                        }
                    }
                    var nested = await lazy.Value;
                    if (created)
                    {
                        lock (started) started.Add(nested);
                        nested.Recording?.Replay(output);   // shown where it was asked, inside this persona's own answer
                    }
                    if (plan.Assess)
                        return $"{toName} answered:\n\n{nested.Reply}\n\nNow give your own answer to the prompt, using or correcting that.";
                    handedBack = nested.Reply;
                    return $"{toName}'s answer is handed back to {callerName} as the answer. Write nothing more.";
                }
            }
        }
        finally
        {
            if (_handoff is not null) _handoff.CallInProgress = false;
            Interlocked.Exchange(ref _callRunning, 0);
        }
    }

    /// <summary>The history, memory and file listing the personas of a call get, as a short status report:
    /// "  History: off for 12 answering for the first time, on for 18".</summary>
    private string DescribeCallSettings(CallIsolation isolation, int count, int firstTimers)
    {
        string Line(string label, bool off, bool firstOnly)
        {
            var without = !off ? 0 : firstOnly ? firstTimers : count;
            var state = without == 0 ? (off ? "on (all have answered before)" : "on")
                : without == count ? (firstOnly ? "off (none has answered before)" : "off")
                : $"off for {without} answering for the first time, on for {count - without}";
            return $"  {label,-14}{state}";
        }
        return string.Join('\n',
            Line("History:", isolation.NoHistory, isolation.NoHistoryFirst),
            Memory is null ? $"  {"Memory:",-14}none in this session" : Line("Memory:", isolation.NoMemory, isolation.NoMemoryFirst),
            Line("File listing:", isolation.NoFiles, isolation.NoFilesFirst),
            $"  {"Private memory:",-16}{(isolation.PrivateMemory ? "on (each reads only its own)" : "off")}");
    }

    /// <summary>Auto-save with a transcript and tell the user how it went. A failed save is reported
    /// but never stops the caller.</summary>
    private AutoSaveResult? AutoSaveAndReport(string kind)
    {
        var saved = AutoSave(kind, withTranscript: true);
        if (saved is not null)
        {
            if (saved.Error is null) Output.Info(saved.Describe());
            else Output.Warning(saved.Describe());
        }
        return saved;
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
        var to = SystemPromptBuilder.ResolveId(superPrompt); // validate before changing anything
        if (!_useCustomSystemPrompt && to == SystemPromptBuilder.ResolveId(_superPrompt))
            return;

        // Keep what the conversation looks like before the switch, with a transcript. Taken here, at the
        // start of the handoff, because this is the first point where the history is consistent: the
        // handoff tool only queues the request, and the history would still end in its unanswered tool call.
        // A failed save is reported but does not stop the handoff, which loses nothing.
        AutoSaveAndReport($"handoff-{to}");

        // The persona being left goes on the stack so the conversation can be returned to it.
        // A custom system prompt is not a persona, so there is nothing to return to.
        if (!_useCustomSystemPrompt)
            _handoffStack.Add(SystemPromptBuilder.ResolveId(_superPrompt));
        ApplyHandoff(to, reason, returning: false);
    }

    /// <summary>
    /// The name a save is given when the user does not choose one: "{persona}-{kind}-{local date, 24-hour
    /// time and zone}", for example "ray-saved-2026-10-29_14-05-33-MDT". The persona is the one in charge
    /// now (a custom system prompt is named after the persona the session was built with, like any other). <see cref="AutoSave"/> uses it too, with its own kinds ("trim-before", "handoff-donald").
    /// </summary>
    public string SaveName(string kind) =>
        $"{SystemPromptBuilder.ResolveId(_superPrompt)}-{kind}-{LocalTime.FileStamp(DateTimeOffset.Now)}";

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
        // Names are only unique to the second. A second save within it must not overwrite the first (a trim's "before" file holds turns
        // no other file may have, and is a link in the chain): every automatic save is a new file.
        {
            var stamped = name;
            for (var n = 2; Sessions.Exists(name); n++)
                name = $"{stamped}-{n}";
        }
        var id = Sessions.Save(History, name, HandoffState);
        if (id is null)
            return new AutoSaveResult(null, null, $"Could not auto-save session '{name}'.");
        if (!withTranscript)
        {
            try { CreateSaveFolder(id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new AutoSaveResult(id, null, $"Auto-saved {id}, but its folder could not be created: {ex.Message}");
            }
            return new AutoSaveResult(id, null, null);
        }

        try
        {
            return new AutoSaveResult(id, WriteSavedTranscript(id), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new AutoSaveResult(id, null, $"Auto-saved {id}, but its transcript could not be written: {ex.Message}");
        }
    }

    /// <summary>
    /// /trim with the safety net: the conversation is saved, with a transcript, before anything is
    /// dropped ("{persona}-trim-before-..."), and saved again, without a transcript, after it
    /// ("{persona}-trim-after-..."), so the dropped turns are never lost. The shortened conversation points back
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

        var before = AutoSave("trim-before", withTranscript: true);
        if (before is { Saved: false })
            return new CompactOutcome(null, before, null);

        var result = HistoryCompactor.Compact(History, percent, dropOldest, before?.SessionId is { } savedId ? Sessions!.PathOf(savedId) : null);
        var after = AutoSave("trim-after", withTranscript: false);
        return new CompactOutcome(result, before, after);
    }

    /// <summary>Switch to <paramref name="to"/> on the existing history and say so; the caller
    /// has already updated <see cref="_handoffStack"/>.</summary>
    private void ApplyHandoff(string to, string? reason, bool returning)
    {
        // Two spellings of each persona: the nickname ("ray") is what the model is told, as it is what the
        // handoff tool takes; the full name ("Ray Pando") is for people, on the console and in transcripts.
        var fromKey = _useCustomSystemPrompt ? "the previous assistant" : SystemPromptBuilder.ResolveId(_superPrompt);
        var fromName = _useCustomSystemPrompt ? "the previous assistant" : SystemPromptBuilder.ResolveAgentName(_superPrompt);
        var fromRef = _useCustomSystemPrompt ? fromName : PersonaIds.Ref(fromKey);

        _superPrompt = to;
        _useCustomSystemPrompt = false;
        _handoffContext = HandoffContextText(fromKey, fromName, to, reason, returning);
        Loop = CreateLoop(Loop.History);

        // A record in the history, so the saved session and its transcript show where the persona changed
        // (the same text, with display names, goes to the console). Never sent to the provider.
        var record = $"{(returning ? "Return" : "Handoff")}: {fromRef} -> {PersonaIds.Ref(to)}" +
                     $"{(string.IsNullOrWhiteSpace(reason) ? "" : $" ({reason.Trim()})")}. PI stack: {RecordStack()}";
        Loop.History.AddHandoffRecord(record);
        Output.Handoff(PersonaIds.Display(record));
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
               $"not by you now. You are {toName} ({SystemPromptBuilder.ResolveId(to)}), not {fromName}: if the user asks who you are, " +
               $"answer as {toName}, a Pando Intellectual, whatever name the earlier turns used for the assistant. Continue from where it left off, in your own voice.";
    }

    /// <summary>
    /// The handoff stack on one line for people (the console and transcripts), by full name, oldest first
    /// and ending with the persona in charge: "Andy Pando > Ray Pando > Donald J. Pando (current)";
    /// "(empty)" when the conversation was never handed over (or has been returned all the way). The
    /// model is shown the same stack by nickname, in the system prompt.
    /// </summary>
    public string DescribeHandoffStack() => PersonaIds.Display(RecordStack());

    /// <summary>The handoff stack as records hold it, by id.</summary>
    private string RecordStack() =>
        _handoffStack.Count == 0
            ? "(empty)"
            : $"{string.Join(" > ", _handoffStack.Append(SystemPromptBuilder.ResolveId(_superPrompt)).Select(PersonaIds.Ref))} (current)";

    /// <summary>
    /// Write a Q&amp;A transcript of the current conversation into the project
    /// directory and return its path, headed by the session's elapsed time and tokens
    /// consumed so far. See <see cref="ConversationTranscript.Write"/> for naming,
    /// format, and the exceptions it throws.
    /// </summary>
    public string WriteTranscript(string name, TranscriptOptions? options = null, TranscriptSummary? summary = null) =>
        WriteTranscript(name, options, out _, summary);

    /// <summary>The folder for the transcript of the save <paramref name="sessionId"/>: the session folder, which every save of the
    /// conversation shares. Without one, a folder named as the save's history file, in the project directory.</summary>
    public string SaveFolder(string sessionId)
    {
        if (SessionFolder is { } session) return session;
        var name = Path.GetFileName(sessionId);
        return name is "" or "." or ".." ? Project.WorkingDirectory : Path.Combine(Project.WorkingDirectory, name);
    }

    /// <summary>Create the folder of the save <paramref name="sessionId"/>.</summary>
    public void CreateSaveFolder(string sessionId) => Directory.CreateDirectory(SaveFolder(sessionId));

    /// <summary>Where the .docx transcript of the save <paramref name="sessionId"/> goes.</summary>
    public string SavedTranscriptPath(string sessionId) => Path.Combine(SaveFolder(sessionId), $"{Path.GetFileName(sessionId)}.docx");

    /// <summary>Write the .docx transcript of the save <paramref name="sessionId"/> into <see cref="SaveFolder"/>.</summary>
    public string WriteSavedTranscript(string sessionId, TranscriptOptions? options, out string? chainNote, TranscriptSummary? summary = null)
    {
        var folder = SaveFolder(sessionId);
        CreateSaveFolder(sessionId);
        return WriteTranscriptTo(folder, $"{Path.GetFileName(sessionId)}.docx", options, out chainNote, summary);
    }

    private string WriteSavedTranscript(string sessionId) => WriteSavedTranscript(sessionId, null, out _);

    /// <summary>
    /// The abstract and key points for a transcript, of the currently loaded session: the conversation as it is now, whatever
    /// the transcript's own scope (--chain, Qn). One model call, so only /save, /exit and /transcribe ask for it.
    /// Null, with the reason, if the model could not provide it; the transcript is then written without.
    /// </summary>
    public Task<(TranscriptSummary? Summary, string? Error)> SummarizeForTranscriptAsync(CancellationToken ct = default, string? guidance = null) =>
        TranscriptSummarizer.SummarizeAsync(Llm, History, Usage, _useCustomSystemPrompt ? null : SystemPromptBuilder.ResolveAgentName(_superPrompt), ct, guidance);

    /// <summary><see cref="WriteTranscript(string, TranscriptOptions?)"/>, also saying what --chain added:
    /// <paramref name="chainNote"/> is a line for the console, or null when the chain was not asked for.</summary>
    public string WriteTranscript(string name, TranscriptOptions? options, out string? chainNote, TranscriptSummary? summary = null) =>
        WriteTranscriptTo(TranscriptFolder, name, options, out chainNote, summary);

    /// <summary>Where a transcript asked for by name goes: the session folder, else the project directory.</summary>
    public string TranscriptFolder => SessionFolder ?? Project.WorkingDirectory;

    private string WriteTranscriptTo(string directory, string name, TranscriptOptions? options, out string? chainNote, TranscriptSummary? summary)
    {
        Directory.CreateDirectory(directory);
        var chained = options is { Chain: true } ? HistoryChain.Expand(History, Sessions) : null;
        chainNote = chained?.Describe();
        return ConversationTranscript.Write(chained?.History ?? History, SystemPrompt, directory, name, Usage, options,
            _useCustomSystemPrompt ? null : SystemPromptBuilder.ResolveId(_superPrompt), summary);
    }

    /// <summary>Once the conversation has passed between personas, a line saying who is in charge now. Earlier assistant
    /// turns by other personas outweigh the system prompt, so the model needs it next to the prompt it is answering.</summary>
    private string? IdentityReminder() =>
        _useCustomSystemPrompt || (_handoffStack.Count == 0 && _handoffContext is null) ? null : IdentityReminderFor(_superPrompt);

    private static string IdentityReminderFor(string persona) =>
        $"[Note from the application: you are {SystemPromptBuilder.ResolveAgentName(persona)} ({SystemPromptBuilder.ResolveId(persona)}), a Pando Intellectual; say so if asked who you are. " +
        "Earlier assistant turns may have been written by other Pando Intellectuals; they were not you. Answer as yourself.]";

    private AgentLoop CreateLoop(ConversationHistory? history)
    {
        var returnTo = _handoffStack.Count > 0 ? _handoffStack[^1] : null;
        if (_handoff is not null)
        {
            _handoff.CurrentPersona = _useCustomSystemPrompt ? "" : SystemPromptBuilder.ResolveId(_superPrompt);
            _handoff.ReturnTo = returnTo;
        }

        var systemPrompt = _useCustomSystemPrompt
            ? _customSystemPrompt!
            : new SystemPromptBuilder(Project, Memory, _superPrompt, offerHandoff: _handoff is not null,
                handoffContext: _handoffContext, returnTo: returnTo, handoffStack: _handoffStack)
                { OutputFolder = PersonaFolder(SystemPromptBuilder.ResolveId(_superPrompt)) }.Build();

        // Which tools the persona in charge may use; empty when a custom system prompt is in use (no persona).
        _toolScope.Persona = _useCustomSystemPrompt ? "" : SystemPromptBuilder.ResolveId(_superPrompt);

        var loop = new AgentLoop(Llm, Tools, Approval, systemPrompt, history, MaxTokens, MaxIterations, Output, Usage, toolScope: _toolScope,
            identityReminder: IdentityReminder())
        {
            Identity = AgentIdentity.Main with { Persona = _useCustomSystemPrompt ? null : SystemPromptBuilder.ResolveAgentName(_superPrompt) }
        };
        var persona = loop.Identity.Persona;
        loop.OnToolStart += (name, summary) => OnToolStart?.Invoke(name, summary, persona);
        loop.OnToolEnd += (name, result) => OnToolEnd?.Invoke(name, result);
        return loop;
    }
}
