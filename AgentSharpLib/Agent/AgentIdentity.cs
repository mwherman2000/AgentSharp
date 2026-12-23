namespace AgentSharpLib.Agent;

/// <summary>Which agent is acting: the top-level one (<see cref="Main"/>) or a sub-agent.</summary>
/// <param name="Id">"main", or a sub-agent's 8 hex characters. Tagged on telemetry spans as agent.id.</param>
/// <param name="Name">"main", or the name the delegating model gave the sub-agent, which need not be unique.</param>
/// <param name="Persona">The Pando Intellectual speaking for this agent (display name), or null under a custom system prompt.</param>
public sealed record AgentIdentity(string Id, string Name, string? Persona = null)
{
    public static AgentIdentity Main { get; } = new("main", "main");

    public bool IsMain => Id == Main.Id;

    /// <summary>What the user sees: "main", "main (Andy Pando)" when a persona speaks for it, or "name #id".</summary>
    public string Label => IsMain ? (Persona is null ? Name : $"{Name} ({Persona})") : $"{Name} #{Id}";
}
