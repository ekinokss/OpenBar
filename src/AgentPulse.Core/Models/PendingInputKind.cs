namespace AgentPulse.Core.Models;

/// <summary>
/// The kind of interactive input a session is waiting for. Only the kind is
/// retained; titles, fields, prompts and permission payloads are never stored.
/// </summary>
public enum PendingInputKind
{
    None = 0,
    Permission = 1,
    Form = 2,
    Question = 3,
}
