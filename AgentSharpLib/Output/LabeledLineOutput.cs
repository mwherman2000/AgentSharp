using System.Text;
using AgentSharpLib.Agent.MultiAgent;
using AgentSharpLib.Llm;

namespace AgentSharpLib.Output;

/// <summary>
/// The output of one sub-agent in a parallel batch. Streamed text is held until a line is complete and then written
/// in one call as "[name] line", so agents sharing a console cannot split each other's words. Blank lines are dropped,
/// as are the progress events (model wait, tool input): they drive a single status line the agents cannot share.
/// </summary>
/// <param name="hold">Shared by every sub-agent: only one writes to <paramref name="inner"/> at a time, and none
/// while an approval prompt is open.</param>
internal sealed class LabeledLineOutput(IAgentOutput inner, string name, OutputHold hold) : IAgentOutput
{
    private readonly StringBuilder _line = new();
    private readonly string _label = $"[{name}] ";

    public void Text(string text)
    {
        lock (_line)
        {
            foreach (var c in text)
            {
                if (c == '\n') Flush();
                else _line.Append(c);
            }
        }
    }

    /// <summary>Writes any unfinished line.</summary>
    public void Flush()
    {
        lock (_line)
        {
            var line = _line.ToString().TrimEnd();
            _line.Clear();
            if (line.Length > 0) hold.Write(() => inner.Text(_label + line + "\n"));
        }
    }

    public void LineBreak() => Flush();

    // Every other message ends the unfinished line first, so it stays in order.
    private void After(Action write)
    {
        lock (_line)
        {
            Flush();
            hold.Write(write);
        }
    }

    private string Label(string message) => _label + message.TrimStart('\r', '\n');

    public void Trace(string text) => After(() => inner.Trace(Label(text)));
    public void Info(string message) => After(() => inner.Info(Label(message)));
    public void Warning(string message) => After(() => inner.Warning(Label(message)));
    public void Error(string message) => After(() => inner.Error(Label(message)));

    public void TransientError(Exception exception) => After(() =>
    {
        inner.Info(Label("a request failed:"));
        inner.TransientError(exception);
    });

    public void SystemPrompt(PromptKind kind, int number, string text, string? speaker = null) => After(() => inner.SystemPrompt(kind, number, Label(text), speaker));
    public void ToolAutoApproved(string toolName) => After(() => inner.ToolAutoApproved(toolName));
    public void ToolSkipped(string toolTypeName, string reason) => After(() => inner.ToolSkipped(toolTypeName, reason));
    public void SubAgentStarted(string agent, string task, bool inBatch) => After(() => inner.SubAgentStarted(agent, task, inBatch));
    public void SubAgentFinished(string agent, SubAgentStatus status, bool inBatch) => After(() => inner.SubAgentFinished(agent, status, inBatch));
    public void SubAgentBatchStarted(int count, int maxConcurrent) => After(() => inner.SubAgentBatchStarted(count, maxConcurrent));
    public void SubAgentBatchFinished(int count) => After(() => inner.SubAgentBatchFinished(count));
}
