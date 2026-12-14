namespace AgentPulse.Core.Models;

/// <summary>A visible child row with its nesting depth beneath the group root.</summary>
public sealed record SessionRow(AgentSession Session, int Depth);
