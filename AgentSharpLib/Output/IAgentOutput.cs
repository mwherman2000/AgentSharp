using AgentSharpLib.Llm;
using AgentSharpLib.Agent.MultiAgent;

namespace AgentSharpLib.Output;

/// <summary>
/// Everything the library reports while it works -- model text as it arrives,
/// status/warning/error lines, and sub-agent lifecycle -- expressed as semantic
/// events rather than console calls, so the host decides how (or whether) to render
/// them. The CLI renders these with Spectre.Console; a library consumer that doesn't
/// care can pass nothing and get <see cref="NullAgentOutput"/>.
///
/// Implementations must tolerate concurrent calls: parallel sub-agents share one
/// instance.
/// </summary>
public interface IAgentOutput
{
    /// <summary>A chunk of model response text (a streamed delta, or a whole
    /// non-streamed response). May contain newlines and braces; render literally.</summary>
    void Text(string text);

    /// <summary>Ends the current line -- after a response's text, and as a separator
    /// before tool execution output.</summary>
    void LineBreak();

    /// <summary>Raw diagnostic dump (the RequestTrace/ToolsTrace/HistoryTrace
    /// payloads in <see cref="AgentFlags"/>).</summary>
    void Trace(string text);

    /// <summary>Low-emphasis status line (retry notices, recovery hints).</summary>
    void Info(string message);

    /// <summary>Something the user should notice but the turn continues or stops
    /// cleanly (token-limit nudges, stall detection, iteration cap).</summary>
    void Warning(string message);

    /// <summary>A non-retryable failure (e.g. auth or bad request from the LLM).</summary>
    void Error(string message);

    /// <summary>A transient failure the loop is about to retry, with full exception
    /// detail for diagnosis.</summary>
    void TransientError(Exception exception);

    /// <summary>A prompt the user didn't type was added to the conversation (a loop nudge,
    /// kind sys, or a /save or /load checkpoint, kind chk). <paramref name="number"/> is its
    /// number in the conversation, as in the prompt "21 Ray Pando>". Echo it like a typed
    /// prompt, in a different color; the default does nothing.</summary>
    void SystemPrompt(PromptKind kind, int number, string text, string? speaker = null) { }

    /// <summary>A turn is about to start: <paramref name="turn"/> is its number. Called by the session, so a turn
    /// the model queued with the handoff tool's prompt gets its header too, after the handoff line.</summary>
    void TurnStart(int turn) { }

    /// <summary>The conversation was handed to another persona or returned: a line such as
    /// "Handoff: Andy Pando -> Ray Pando (reason). PI stack: andy > ray (current)". The default
    /// shows it as <see cref="Info"/>.</summary>
    void Handoff(string message) => Info(message);

    /// <summary>A streaming request was sent and nothing of the answer has arrived. <paramref name="who"/> is the persona or sub-agent
    /// waiting, or null. The default does nothing.</summary>
    void ModelWaitStarted(string? who = null) { }

    /// <summary>The answer started (text or a tool call), or the request ended or failed. Follows every
    /// <see cref="ModelWaitStarted"/> once, before any tool input is reported.</summary>
    void ModelWaitEnded() { }

    /// <summary>Something arrived on a streaming response; <paramref name="isPing"/> is true for a keep-alive.
    /// Only streaming turns report this; the default does nothing.</summary>
    void Heartbeat(bool isPing) { }

    /// <summary>The provider has said how many tokens this request's prompt has (input plus cache), which it does at the
    /// start of the reply, before any answer. A host may show it beside the heartbeat. The default does nothing.</summary>
    void PromptTokens(long tokens) { }

    /// <summary>The model has started composing a call to a tool. Its input arrives silently, which can take
    /// minutes for a large one, so a host may show progress. Only streaming turns report this; the default does
    /// nothing, as for the two methods below.</summary>
    void ToolInputStarted(string toolName) { }

    /// <summary>More of the current tool call's input arrived; <paramref name="totalCharacters"/> so far.</summary>
    void ToolInputReceived(int totalCharacters) { }

    /// <summary>Tool input is no longer arriving: the call is complete, or the response ended or failed. May be
    /// called when no call was started.</summary>
    void ToolInputEnded() { }

    /// <summary>A Write-risk tool was run without prompting.</summary>
    void ToolAutoApproved(string toolName);

    /// <summary>Tool discovery found a tool type whose constructor threw.</summary>
    void ToolSkipped(string toolTypeName, string reason);

    /// <summary>A sub-agent is starting. <paramref name="inBatch"/> is true when it
    /// is one of a parallel batch (see <see cref="SubAgentBatchStarted"/>).</summary>
    void SubAgentStarted(string name, string task, bool inBatch);

    /// <summary>A sub-agent has stopped, successfully or not.</summary>
    void SubAgentFinished(string name, SubAgentStatus status, bool inBatch);

    /// <summary>A parallel batch of sub-agents is about to run.</summary>
    void SubAgentBatchStarted(int count, int maxConcurrent);

    /// <summary>Every sub-agent in a parallel batch has stopped.</summary>
    void SubAgentBatchFinished(int count);
}
