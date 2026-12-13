namespace AgentSharpLib;

/// <summary>
/// Process-wide diagnostic and execution-mode switches. Hosts (e.g. the REPL's
/// /historytrace, /toolstrace, /requesttrace and /sync commands) toggle these;
/// the agent loop and sub-agents read them.
/// </summary>
public static class AgentFlags
{
    public static bool HistoryTrace;
    public static bool ToolsTrace;
    public static bool RequestTrace;

    /// <summary>When true, use AgentLoop.RunTurnNonStreamingAsync (SendAsync) instead
    /// of the default RunTurnAsync (StreamAsync). Toggled via the /sync REPL command.</summary>
    public static bool SyncMode;

    /// <summary>When true, the status line also says how long ago the stream last sent anything, and how many
    /// pings it has sent. On by default; toggled via the /heartbeat REPL command.</summary>
    public static bool Heartbeat = true;

    /// <summary>When true and a debugger is attached, the REPL rewrites a "debugging" session file every minute
    /// (Stop Debugging kills the process without a signal). Off by default; toggled via /debug --autosave.</summary>
    public static bool DebugAutosave = false;

    /// <summary>Minutes between debug autosaves (see <see cref="DebugAutosave"/>). Set via /debug --autosave &lt;n&gt;.</summary>
    public static double DebugAutosaveMinutes = 1;
}
