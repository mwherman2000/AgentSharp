using System.Globalization;
using System.Text.Json;
using AgentSharpLib.Llm;

using AgentSharpLib.Context;

namespace AgentSharpLib;

/// <summary>What the CLI was asked to do.</summary>
/// <param name="Prompt">One-shot prompt (<c>--prompt X</c>, or the first bare argument);
/// null means start the interactive REPL.</param>
public sealed record CommandLine(AgentOptions Options, string? Prompt, bool ShowHelp, bool ShowVersion);

/// <summary>
/// Builds <see cref="AgentOptions"/> for the CLI. Later sources override earlier ones:
/// <list type="number">
/// <item>~/.agentsharp/config.json (snake_case keys matching AgentOptions)</item>
/// <item>AGENT_* environment variables</item>
/// <item>command-line flags</item>
/// <item>the provider's own API key variable (e.g. ANTHROPIC_API_KEY), only if no key
/// was set above -- read last so a --provider flag picks which variable applies</item>
/// </list>
/// Flags are matched case-insensitively.
/// </summary>
public static class CommandLineParser
{
    /// <summary>The options both apps accept, as (flags, description) pairs, for their --help text, so the two
    /// stay the same. <paramref name="superPromptHelp"/> says which persona is the default and lists the others.</summary>
    public static IReadOnlyList<(string Flags, string Description)> OptionHelp(string superPromptHelp) =>
    [
        ("-p, --provider <name>", "LLM provider: anthropic, openai, grok, gemini, ollama"),
        ("-m, --model <name>", "Model identifier (e.g., claude-sonnet-4-20250514, gpt-4o)"),
        ("-k, --api-key <key>", "API key (or set via environment variable)"),
        ("--base-url <url>", "Custom API base URL for compatible providers"),
        ("--timeout <minutes>", "Request timeout, e.g. for slow local Ollama models (default: 60)"),
        ("--max-tokens <n>", "Max output tokens per request (default: 128000; lower this for small-context local models)"),
        ("--max-iterations <n>", "Max LLM/tool round-trips per turn (default: 100)"),
        ("--max-referral-calls <n>", "Hard maximum for N in /call --delegate N and --follow N (default: 1000)"),
        ("--max-repeat <n>", "Most times /repeat may run a prompt or command (default: 25)"),
        ("--dir <path>", "Project directory to run in (default: current directory)"),
        ("--memory-dir <path>", "Folder for the memory files, or 'pando' to keep memory in the session folder (default: pando); '.' is the working directory"),
        ("--output-root <path>", "Folder that session folders are created in (default: c:\\Pando on Windows, ~/Pando elsewhere)"),
        ("--Superprompt <name>", superPromptHelp),
        ("--prompt <text>", "One-shot mode: run a single prompt and exit (a bare first argument does the same)"),
        ("-h, --help", "Show this help"),
        ("-v, --version", "Show version"),
    ];

    /// <summary>The slash commands both apps accept, as (command, description) pairs, for their --help text.</summary>
    /// <summary>Expands "/? &lt;query&gt;" to the prompt "ask_answer_engine &lt;query&gt;". Anything else, including a bare
    /// "/?" (help), comes back unchanged.</summary>
    public static string ExpandAlias(string input)
    {
        var text = input.Trim();
        return text.Length > 2 && text.StartsWith("/?", StringComparison.Ordinal) && char.IsWhiteSpace(text[2])
            ? $"ask_answer_engine {text[2..].TrimStart()}"
            : input;
    }

    public static IReadOnlyList<(string Command, string Description)> ReplCommandHelp { get; } =
    [
        ("/help", "Show commands"),
        ("/? <query>", "Ask the answer engine: sends the prompt \"ask_answer_engine <query>\""),
        ("/exit", "Exit the agent"),
        ("/abort (or /exit --abort)", "Exit the agent at once, with no autosave and no transcript"),
        ("/clear [persona] [prompt]", "Start a new conversation, optionally as another Pando Intellectual and with a first prompt"),
        ("/personas [n] [filter]", "List the Pando Intellectuals, or those whose name, nickname, alias or superprompt contains the filter; n for the first n"),
        ("/handoff <persona> [prompt]", "Hand the conversation, with its history, to another Pando Intellectual"),
        ("/call [options] <personas> <prompt>", $"Put the prompt to each listed Pando Intellectual (nicknames, aliases or groups: {PersonaGroups.Summary}) at the same time, each starting from the conversation as it is now and independent of the others; control returns to the caller. Options: --noparallel runs them one after another; --privatememory (each reads no other persona's private memory; off by default), --nohistory, --nomemory, --nofiles and --blind (all three) withhold those, and with _first (--blind_first) only for a Pando Intellectual that has not answered yet, read left to right; --delegate, --follow and --noreferral set what happens to referrals (/help in the app for all)"),
        ("/repeat [n] <prompt | /call ...>", "Run the prompt or /call command n times (default 2, at most 25 unless --max-repeat says otherwise), one after another, as if typed each time"),
        ("/return [reason]", "Hand it back to the Pando Intellectual that handed it over"),
        ("/trim -N | +N | N", "Drop the oldest turns (-N drops N%, +N keeps N%)"),
        ("/save [id]", "Save the session"),
        ("/load <id|n>", "Load a saved session, by id or by its number in the last /sessions list"),
        ("/sessions [n] [query] [-chains]", "List saved sessions, or those whose id contains the query; n for the most recent; -chains nests each session's /trim predecessors"),
        ("/find [n] <text>", "Search saved sessions for the text, most recent chain first; shows the first n hits (default 10); in double quotes, whole words only"),
        ("/status", "Agent status"),
        ("/summarize [prompt]", "Show a summary of the conversation as it is now: the Summary section alone (one model call). The optional prompt is guidance for the summary, e.g. /summarize for my manager, in 100 words; /abstract takes none"),
        ("/abstract", "Show an abstract, summary and key points of the conversation as it is now (one model call)"),
        ("/model", "Show the current provider and model"),
        ("/memory [clear [shared]]", "View memory; delete this Pando Intellectual's, or the shared one"),
        ("/transcribe [name] [Qn] [--tools] [--thinking|--no-thinking] [--chain] [--memory] [--nohandoff]", "Write a Q&A transcript; --tools adds tool calls, --thinking (default) keeps thoughts, --no-thinking omits them, --chain adds the turns /trim dropped, --memory includes memories, --nohandoff leaves out handoff and return entries and extra blank lines and adds -handoff to the file name, Qn begins at that prompt"),
        ("/request", "Toggle request trace"),
        ("/history", "Toggle history trace"),
        ("/tools", "Toggle tools trace"),
        ("/sync", "Toggle SendAsync (non-streaming) vs StreamAsync (default)"),
        ("/heartbeat", "Toggle last-data and ping details on the waiting line"),
        ("/debug --autosave [n]", "Toggle the debugger-attached autosave (off by default); n <= 0 stops it, n > 0 sets the interval in minutes, decimals allowed (default 1)"),
        ("/jaeger [endpoint]", "Switch OTel export to Jaeger"),
        ("!<command>", "Run the command in a new pwsh session (not sent to the model)"),
    ];

    /// <summary>The environment variables both apps read, as (name, description) pairs.</summary>
    public static IReadOnlyList<(string Name, string Description)> EnvironmentHelp { get; } =
    [
        ("ANTHROPIC_API_KEY", "API key for Anthropic (Claude)"),
        ("OPENAI_API_KEY", "API key for OpenAI"),
        ("XAI_API_KEY", "API key for xAI (Grok)"),
        ("GEMINI_API_KEY", "API key for Google (Gemini); ollama needs no API key (run 'ollama serve' locally)"),
        ("AGENT_PROVIDER", "Default provider"),
        ("AGENT_MODEL", "Default model"),
        ("AGENT_API_KEY", "Generic API key (any provider)"),
        ("AGENT_TIMEOUT_MINUTES", "Request timeout in minutes (default: 60, Ollama only)"),
        ("AGENT_MAX_TOKENS", "Max output tokens per request (default: 128000)"),
        ("AGENT_MAX_ITERATIONS", "Max LLM/tool round-trips per turn (default: 100)"),
        ("AGENT_MAX_REFERRAL_CALLS", "Hard maximum for N in /call --delegate N and --follow N (default: 1000)"),
        ("AGENT_MAX_REPEAT", "Most times /repeat may run a prompt or command (default: 25)"),
        ("AGENT_MEMORY_DIR", "Folder for the memory files, or 'pando' (see --memory-dir)"),
        ("AGENT_OUTPUT_ROOT", "Folder that session folders are created in (default: c:\\Pando on Windows, ~/Pando elsewhere)"),
        ("AGENT_BASE_URL", "Custom API base URL"),
        ("AGENT_ENABLE_OTEL", "Emit OpenTelemetry traces via the console exporter (default: off)"),
    ];

    /// <summary>The persona line for --help: "andy (default), angie, ..." for the current registry, with
    /// <paramref name="defaultPersona"/> first.</summary>
    public static string SuperPromptHelp(string defaultPersona) =>
        "Base Pando Intellectual/prompt: " + defaultPersona + " (default), " +
        string.Join(", ", Context.PersonaRegistry.Current.Keys.Where(k => k != defaultPersona));

    public static string DefaultConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agentsharp", "config.json");

    /// <summary>Flags that take a value, and how each applies it. The same table
    /// decides which arguments are flag values rather than a one-shot prompt, so a new
    /// flag can't be mistaken for a prompt (as --max-iterations once was).</summary>
    private static readonly Dictionary<string, Action<AgentOptions, string>> ValueFlags =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["--provider"] = (o, v) => o.Provider = v,
            ["-p"] = (o, v) => o.Provider = v,
            ["--model"] = (o, v) => o.Model = v,
            ["-m"] = (o, v) => o.Model = v,
            ["--api-key"] = (o, v) => o.ApiKey = v,
            ["-k"] = (o, v) => o.ApiKey = v,
            ["--base-url"] = (o, v) => o.BaseUrl = v,
            ["--timeout"] = (o, v) => { if (TryParseDouble(v, out var d)) o.TimeoutMinutes = d; },
            ["--max-tokens"] = (o, v) => { if (TryParseInt(v, out var n)) o.MaxTokens = n; },
            ["--max-iterations"] = (o, v) => { if (TryParseInt(v, out var n)) o.MaxIterations = n; },
            ["--max-referral-calls"] = (o, v) => { if (TryParseInt(v, out var n) && n >= 1) o.MaxReferralCalls = n; },
            ["--max-repeat"] = (o, v) => { if (TryParseInt(v, out var n) && n >= 1) o.MaxRepeat = n; },
            ["--dir"] = (o, v) => o.WorkingDirectory = v,
            ["--output-root"] = (o, v) => o.OutputRoot = v,
            ["--memory-dir"] = (o, v) => o.MemoryDir = v,
            ["--superprompt"] = (o, v) => o.SuperPrompt = v,
        };

    /// <param name="getEnv">Environment lookup; defaults to the real environment.</param>
    /// <param name="configPath">Config file to read; defaults to <see cref="DefaultConfigPath"/>.</param>
    public static CommandLine Parse(string[] args, Func<string, string?>? getEnv = null, string? configPath = null)
    {
        getEnv ??= Environment.GetEnvironmentVariable;
        var options = LoadConfigFile(configPath ?? DefaultConfigPath) ?? new AgentOptions();

        // Environment variables
        options.Provider = getEnv("AGENT_PROVIDER") ?? options.Provider;
        options.ApiKey = getEnv("AGENT_API_KEY") ?? options.ApiKey;
        options.Model = getEnv("AGENT_MODEL") ?? options.Model;
        options.BaseUrl = getEnv("AGENT_BASE_URL") ?? options.BaseUrl;
        if (TryParseDouble(getEnv("AGENT_TIMEOUT_MINUTES"), out var envTimeout))
            options.TimeoutMinutes = envTimeout;
        if (TryParseInt(getEnv("AGENT_MAX_TOKENS"), out var envMaxTokens))
            options.MaxTokens = envMaxTokens;
        if (TryParseInt(getEnv("AGENT_MAX_ITERATIONS"), out var envMaxIterations))
            options.MaxIterations = envMaxIterations;
        if (TryParseInt(getEnv("AGENT_MAX_REFERRAL_CALLS"), out var envMaxReferralCalls) && envMaxReferralCalls >= 1)
            options.MaxReferralCalls = envMaxReferralCalls;
        if (TryParseInt(getEnv("AGENT_MAX_REPEAT"), out var envMaxRepeat) && envMaxRepeat >= 1)
            options.MaxRepeat = envMaxRepeat;

        options.MemoryDir = getEnv("AGENT_MEMORY_DIR") is { Length: > 0 } memoryDir ? memoryDir : options.MemoryDir;
        options.OutputRoot = getEnv("AGENT_OUTPUT_ROOT") is { Length: > 0 } outputRoot ? outputRoot : options.OutputRoot;

        // Command-line flags
        string? prompt = null;
        bool showHelp = false, showVersion = false;
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (Is(arg, "--help") || Is(arg, "-h"))
                showHelp = true;
            else if (Is(arg, "--version") || Is(arg, "-v"))
                showVersion = true;
            else if (Is(arg, "--prompt"))
            {
                if (i + 1 < args.Length)
                    prompt ??= args[++i];
            }
            else if (ValueFlags.TryGetValue(arg, out var apply))
            {
                if (i + 1 < args.Length)
                    apply(options, args[++i]);
            }
            else if (!arg.StartsWith('-'))
                prompt ??= arg; // agentsharp "do something"
            // Unknown flags are ignored.
        }

        // Provider-specific key variable, now that --provider is known.
        options.ApiKey ??= LlmClientFactory.ApiKeyEnvironmentVariables(options.Provider)
            .Select(getEnv)
            .FirstOrDefault(v => v is not null);

        return new CommandLine(options, prompt, showHelp, showVersion);
    }

    private static AgentOptions? LoadConfigFile(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            return JsonSerializer.Deserialize<AgentOptions>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
        }
        catch
        {
            return null; // A malformed config file falls back to defaults, as it always has.
        }
    }

    private static bool Is(string arg, string flag) => string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase);

    private static bool TryParseInt(string? s, out int value) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static bool TryParseDouble(string? s, out double value) =>
        double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);
}
