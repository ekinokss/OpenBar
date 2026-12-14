namespace AgentPulse.Core.Models;

/// <summary>
/// Authoritative attention state for one session. The distinction between a
/// verified clear queue and an unchecked queue is required because a cold form
/// endpoint returns an empty body without proving absence.
/// </summary>
public enum AttentionVerification
{
    /// <summary>The session was not checked, or the check was inconclusive.</summary>
    Unknown = 0,

    /// <summary>The session's queues were authoritatively checked and are empty.</summary>
    VerifiedClear = 1,

    /// <summary>A pending request was observed by an authoritative check.</summary>
    VerifiedPending = 2,

    /// <summary>
    /// A previously pending request is retained, but the current pass could not
    /// authoritatively verify or clear it.
    /// </summary>
    UnverifiedPending = 3,
}
