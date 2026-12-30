namespace AgentSharpLib;

/// <summary>
/// A call was cancelled after at least one Pando Intellectual had answered. The answers that had finished are in the history, so
/// whoever catches this must not trim it back; <see cref="Exception.Message"/> says who is missing and how to ask them.
/// </summary>
public sealed class CallInterruptedException(string message, CancellationToken ct) : OperationCanceledException(message, ct);
