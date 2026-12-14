namespace AgentPulse.Core.Models;

/// <summary>
/// Minimal identity of one pending interactive request. Only the stable request
/// id and its kind are retained; form fields, question text, answers, permission
/// resources and transcripts are deliberately excluded.
/// </summary>
public sealed record PendingRequest(string Id, PendingInputKind Kind)
{
    public bool IsValid => !string.IsNullOrWhiteSpace(Id) && Kind != PendingInputKind.None;

    /// <summary>
    /// True only when this request was positively observed by an authoritative
    /// endpoint in the current pass. Retained historical requests are false.
    /// </summary>
    public bool Verified { get; init; } = true;
}
