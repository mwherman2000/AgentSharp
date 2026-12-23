namespace AgentSharpApp.Ui;

/// <summary>
/// Parses slash commands in user input.
/// Commands start with '/' and provide REPL control.
/// </summary>
public enum CommandType
{
    None,       // Regular message, not a command
    Help,
    Exit,
    Abort,
    Clear,
    Handoff,
    Call,
    Return,
    Personas,
    Compact,
    Save,
    Load,
    Sessions,
    Find,
    Model,
    Status,
    Abstract,
    Summarize,
    Memory,
    History,
    Tools,
    Request,
    Sync,
    Heartbeat,
    Debug,
    Transcript,
    Jaeger,
    Shell,      // !command: run the command in a new pwsh session
    Unknown
}

public record ParsedCommand(CommandType Type, string? Argument = null);

public static class CommandParser
{
    /// <summary>
    /// The argument of /debug: "--autosave" (toggle: <paramref name="minutes"/> is null) or "--autosave &lt;n&gt;"
    /// (n &lt;= 0 stops it, n &gt; 0 turns it on with an n-minute interval; n may be decimal, 0.5 is 30 seconds). False for anything else,
    /// including a number that is not finite.
    /// </summary>
    public static bool TryParseDebugAutosave(string? argument, out double? minutes)
    {
        minutes = null;
        var parts = (argument ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is 0 or > 2 || !parts[0].Equals("--autosave", StringComparison.OrdinalIgnoreCase))
            return false;
        if (parts.Length == 1)
            return true;
        if (!double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n))
            return false;
        minutes = n;
        return true;
    }

    public static ParsedCommand Parse(string input)
    {
        if (!string.IsNullOrWhiteSpace(input) && input.TrimStart().StartsWith('!'))
        {
            var script = input.TrimStart()[1..].Trim();
            return new ParsedCommand(CommandType.Shell, script.Length == 0 ? null : script);
        }

        if (string.IsNullOrWhiteSpace(input) || !input.StartsWith('/'))
            return new ParsedCommand(CommandType.None);

        var parts = input.TrimStart('/').Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        // A bare "/" (or "/" followed only by whitespace) trims/splits down to an
        // empty array -- parts[0] below would throw IndexOutOfRangeException, and
        // with no try/catch around command dispatch that used to take down the
        // entire REPL session over a single stray keystroke.
        if (parts.Length == 0)
            return new ParsedCommand(CommandType.Unknown, "");

        var command = parts[0].ToLowerInvariant();
        var argument = parts.Length > 1 ? parts[1] : null;

        return command switch
        {
            "help" or "h" or "?" => new ParsedCommand(CommandType.Help),
            "exit" or "quit" or "q" => new ParsedCommand(CommandType.Exit),
            "abort" => new ParsedCommand(CommandType.Abort),
            "clear" or "cls" => new ParsedCommand(CommandType.Clear, argument),
            "handoff" => new ParsedCommand(CommandType.Handoff, argument),
            "call" => new ParsedCommand(CommandType.Call, argument),
            "return" => new ParsedCommand(CommandType.Return, argument),
            "personas" => new ParsedCommand(CommandType.Personas, argument),
            "compact" =>new ParsedCommand(CommandType.Compact, argument),
            "save" => new ParsedCommand(CommandType.Save, argument),
            "load" or "resume" => new ParsedCommand(CommandType.Load, argument),
            "sessions" or "ls" => new ParsedCommand(CommandType.Sessions, argument),
            "find" => new ParsedCommand(CommandType.Find, argument),
            "model" =>new ParsedCommand(CommandType.Model, argument),
            "status" => new ParsedCommand(CommandType.Status, argument),
            "abstract" => new ParsedCommand(CommandType.Abstract),
            "summarize" or "summarise" or "summary" => new ParsedCommand(CommandType.Summarize, argument),
            "memory" or "mem" => new ParsedCommand(CommandType.Memory, argument),
            "history" => new ParsedCommand(CommandType.History, argument),
            "tools" => new ParsedCommand(CommandType.Tools, argument),
            "request" => new ParsedCommand(CommandType.Request),
            "sync" => new ParsedCommand(CommandType.Sync),
            "heartbeat" => new ParsedCommand(CommandType.Heartbeat),
            "debug" => new ParsedCommand(CommandType.Debug, argument),
            "transcribe" => new ParsedCommand(CommandType.Transcript, argument),
            "jaeger" => new ParsedCommand(CommandType.Jaeger, argument),
            _ => new ParsedCommand(CommandType.Unknown, command)
        };
    }
}
