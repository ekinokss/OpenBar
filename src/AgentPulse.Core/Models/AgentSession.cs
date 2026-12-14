namespace AgentPulse.Core.Models;

/// <summary>
/// Metadata for one OpenCode session or subagent. This intentionally contains no
/// transcript, prompt, tool output, credential or permission payload.
/// </summary>
public sealed record AgentSession
{
    public required string Id { get; init; }

    /// <summary>Parent session id when this row is a subagent; otherwise null.</summary>
    public string? ParentId { get; init; }

    public required string Title { get; init; }

    public string? ProjectName { get; init; }

    public string? ProjectPath { get; init; }

    public AgentStatus Status { get; init; } = AgentStatus.Unknown;

    public DateTimeOffset LastActivity { get; init; }

    /// <summary>
    /// Verified pending interactive input for this session. This is a kind
    /// only; no prompt, form field, permission resource or transcript is kept.
    /// </summary>
    public PendingInputKind PendingInput { get; init; } = PendingInputKind.None;

    /// <summary>
    /// Stable identities of the pending requests behind <see cref="PendingInput"/>.
    /// Only request ids and kinds are retained.
    /// </summary>
    public IReadOnlyList<PendingRequest> PendingRequests { get; init; } = Array.Empty<PendingRequest>();

    /// <summary>
    /// True when this refresh actually verified the session's pending-input
    /// queues. False means the previous state must be retained, not cleared.
    /// </summary>
    public bool PendingVerified { get; init; } = true;

    /// <summary>
    /// Authoritative attention state for this observation. PendingVerified is
    /// retained for compatibility; this property distinguishes verified clear
    /// from unchecked/unknown, which a cold form endpoint cannot do.
    /// </summary>
    public AttentionVerification AttentionState { get; init; } = AttentionVerification.Unknown;

    /// <summary>
    /// True when the attention monitor expired a retained request under the
    /// unverified horizon. The tracker must clear rather than resurrect it.
    /// </summary>
    public bool AttentionExpired { get; init; }

    /// <summary>OpenCode's terminal idle watermark (<c>time.idle</c>).</summary>
    public DateTimeOffset? IdleAt { get; init; }

    /// <summary>OpenCode's viewed watermark (<c>time.viewed</c>); server-global.</summary>
    public DateTimeOffset? ViewedAt { get; init; }

    /// <summary>OpenCode's execution-start watermark (<c>time.busy</c>).</summary>
    public DateTimeOffset? BusyAt { get; init; }

    /// <summary>Raw terminal outcome: <c>succeeded</c>, <c>failed</c> or <c>interrupted</c>.</summary>
    public string? Outcome { get; init; }

    /// <summary>
    /// Completion time for a successful terminal session. The mapper uses the
    /// exact <c>time.idle</c> watermark when present.
    /// </summary>
    public DateTimeOffset? CompletedAt { get; init; }

    public bool IsArchived { get; init; }

    public bool IsSubagent => !string.IsNullOrWhiteSpace(ParentId);

    /// <summary>True only when at least one pending request is currently confirmed.</summary>
    public bool HasConfirmedAttention =>
        AttentionState is AttentionVerification.UnverifiedPending or AttentionVerification.VerifiedClear
            ? false
            : PendingRequests.Any(request => request.Verified)
                || (PendingRequests.Count == 0
                    && (AttentionState == AttentionVerification.VerifiedPending
                        || (AttentionState == AttentionVerification.Unknown
                            && PendingInput != PendingInputKind.None
                            && PendingVerified)));

    /// <summary>True when a previous pending request is retained without verification.</summary>
    public bool HasUnverifiedAttention =>
        PendingRequests.Any(request => !request.Verified)
        || AttentionState == AttentionVerification.UnverifiedPending;

    /// <summary>True when confirmed and unverified requests coexist in one session.</summary>
    public bool HasMixedAttention => HasConfirmedAttention && HasUnverifiedAttention;

    public int ConfirmedPendingRequestCount => PendingRequests.Count(request => request.Verified);

    public int UnverifiedPendingRequestCount => PendingRequests.Count(request => !request.Verified);

    /// <summary>
    /// Aggregate state when set. Mixed sessions report VerifiedPending and
    /// retain per-request flags; HasMixedAttention distinguishes them.
    /// Hand-built rows and the mock provider that set only PendingInput/
    /// PendingVerified keep their historical meaning.
    /// </summary>
    public AttentionVerification EffectiveAttentionState =>
        AttentionState != AttentionVerification.Unknown
            ? AttentionState
            : PendingRequests.Any(request => request.Verified)
                ? AttentionVerification.VerifiedPending
                : PendingRequests.Count > 0
                    ? AttentionVerification.UnverifiedPending
                    : PendingInput != PendingInputKind.None && PendingVerified
                        ? AttentionVerification.VerifiedPending
                        : PendingInput == PendingInputKind.None && PendingVerified
                            ? AttentionVerification.VerifiedClear
                            : AttentionVerification.Unknown;

    /// <summary>
    /// Legacy-compatible attention flag. Explicit states are authoritative;
    /// an unset state keeps the old PendingInput behaviour for hand-built rows.
    /// </summary>
    public bool NeedsAttention => HasConfirmedAttention;

    /// <summary>Native OpenCode unread expression: idle exists and viewed is older.</summary>
    public bool IsUnread =>
        IdleAt is { } idle && (ViewedAt is null || idle > ViewedAt.Value);

    /// <summary>True only when the newest terminal outcome was a success and remains unread.</summary>
    public bool IsUnreadSuccess =>
        IsUnread
        && string.Equals(Outcome?.Trim(), "succeeded", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the unread success should be shown. A newer active execution
    /// suppresses the previous completion until it reaches a new terminal.
    /// </summary>
    public bool IsUnreadAlert =>
        IsUnreadSuccess
        && Status != AgentStatus.Running
        && !HasNewerExecution;

    /// <summary>
    /// True when a newer execution started after the recorded idle watermark,
    /// even if the live active map was unavailable.
    /// </summary>
    public bool HasNewerExecution =>
        BusyAt is { } busy && IdleAt is { } idle && busy > idle;
}
