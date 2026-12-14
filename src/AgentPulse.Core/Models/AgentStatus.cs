namespace AgentPulse.Core.Models;

/// <summary>
/// Read-only status of an OpenCode session as presented by Agent Pulse.
/// The order is intentional: attention first, then failure, then work, then rest.
/// </summary>
public enum AgentStatus
{
    Unknown = 0,
    Idle = 1,
    Running = 2,
    AwaitingAttention = 3,
    Failed = 4,
    Completed = 5,
}
