using AgentSharpLib.Agent;
using AgentSharpLib.Safety;

namespace AgentSharpLib.Memory;

/// <summary>
/// What a session holds besides its conversation and persona that a /load needs to carry on as if the app had never
/// closed. <see cref="SessionFolder"/> is not written to the file: it is where the file is.
/// </summary>
public sealed record SessionState
{
    public string? SessionFolder { get; init; }
    /// <summary>What the persona in charge was told about the latest handoff or return, part of its system prompt.</summary>
    public string? HandoffContext { get; init; }
    /// <summary>Every persona's output folder, relative to <see cref="SessionFolder"/>.</summary>
    public IReadOnlyList<string> PersonaFolders { get; init; } = [];
    /// <summary>The "always allow" answers in force.</summary>
    public ApprovalGrants? Approvals { get; init; }
    public UsageSnapshot? Usage { get; init; }
}
