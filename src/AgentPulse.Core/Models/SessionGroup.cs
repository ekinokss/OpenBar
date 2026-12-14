namespace AgentPulse.Core.Models;

/// <summary>A root session and the visible subagent rows beneath it.</summary>
public sealed record SessionGroup(
    AgentSession Root,
    IReadOnlyList<SessionRow> Children,
    bool IsOrphan = false);
