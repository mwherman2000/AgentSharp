namespace AgentSharpLib.Transcripts;

/// <summary>
/// What a /transcribe transcript includes beyond the user's prompts and the
/// assistant's text replies.
/// </summary>
/// <param name="IncludeThinking">Record the assistant's "think" tool calls as
/// blockquoted thoughts. On by default.</param>
/// <param name="IncludeToolCalls">Record every other tool call (name and input) and its
/// result, in the order they happened. Off by default.</param>
/// <param name="Chain">Put back the turns /trim dropped, from the sessions saved before each trim
/// (see <see cref="HistoryChain"/>). Off by default.</param>
/// <param name="IncludeMemory">Include memories: those recalled at the start of the conversation, and each
/// one saved with the "remember" tool. Off by default.</param>
/// <param name="StartAt">The label to begin at ("Q12", "C12", "M12"); earlier entries are left out.
/// Null (the default) writes the whole conversation.</param>
/// <param name="OmitHandoffs">Leave out the "Handoff:" and "Return:" record entries, heading and text, and reduce each run of blank lines
/// to one. Off by default.</param>
public sealed record TranscriptOptions(bool IncludeThinking = true, bool IncludeToolCalls = false, bool Chain = false, bool IncludeMemory = false, string? StartAt = null, bool OmitHandoffs = false)
{
    public const string Usage = "/transcribe [name] [Qn] [--tools] [--thinking|--no-thinking] [--chain] [--memory] [--nohandoff]";

    /// <summary>The kind in the name of a /transcribe file given no name ("ray-transcript-handoff-&lt;time&gt;").</summary>
    public string DefaultKind => OmitHandoffs ? "transcript-handoff" : "transcript";

    /// <summary>A file name typed to /transcribe, with "-handoff" added before its .md or .docx extension under --nohandoff, unless
    /// it already ends that way.</summary>
    public string Named(string name)
    {
        if (!OmitHandoffs || Path.GetFileName(name).Length == 0) return name;
        var extension = Path.GetExtension(name);
        if (!extension.Equals(".md", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
            extension = "";
        var stem = name[..^extension.Length];
        return stem.EndsWith("-handoff", StringComparison.OrdinalIgnoreCase) ? name : $"{stem}-handoff{extension}";
    }

    /// <summary>
    /// Splits a /transcribe argument into the file name and its flags. Flags may appear
    /// anywhere; everything else is rejoined as the name. Returns null (with
    /// <paramref name="error"/> set) on an unknown flag or a request for help. With <paramref name="allowStart"/>, a prompt label
    /// such as "Q12" is <see cref="StartAt"/> rather than part of the name.
    /// </summary>
    public static TranscriptOptions? Parse(string argument, out string name, out string? error, bool allowStart = false)
    {
        var options = new TranscriptOptions();
        var nameParts = new List<string>();
        error = null;

        foreach (var token in argument.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (token.ToLowerInvariant())
            {
                case "--tools":
                    options = options with { IncludeToolCalls = true };
                    break;
                case "--chain":
                    options = options with { Chain = true };
                    break;
                case "--memory":
                    options = options with { IncludeMemory = true };
                    break;
                case "--nohandoff":
                    options = options with { OmitHandoffs = true };
                    break;
                case "--thinking":
                    options = options with { IncludeThinking = true };
                    break;
                case "--no-thinking":
                    options = options with { IncludeThinking = false };
                    break;
                default:
                    if (allowStart && IsLabel(token))
                    {
                        if (options.StartAt is not null)
                        {
                            name = "";
                            error = $"Only one starting prompt can be given, not both '{options.StartAt}' and '{token}'.";
                            return null;
                        }
                        options = options with { StartAt = token.ToUpperInvariant() };
                        break;
                    }
                    // A word starting with a dash is meant as an option, never as the file name; asking for help writes nothing.
                    var help = token.ToLowerInvariant() is "--help" or "-help" or "-h" or "-?" or "/?";
                    if (help || token.StartsWith('-'))
                    {
                        name = "";
                        error = help ? "Nothing written." : $"Unknown option '{token}'.";
                        return null;
                    }
                    nameParts.Add(token);
                    break;
            }
        }

        name = string.Join(' ', nameParts);
        return options;
    }

    /// <summary>A transcript label: one of the prefixes of <see cref="Llm.PromptKindExtensions.ToLabel"/> and a number.</summary>
    private static bool IsLabel(string token) =>
        token.Length > 1 && "QSCEMHTI".Contains(char.ToUpperInvariant(token[0]))
        && token.Skip(1).All(char.IsAsciiDigit) && int.TryParse(token.AsSpan(1), out _);
}
