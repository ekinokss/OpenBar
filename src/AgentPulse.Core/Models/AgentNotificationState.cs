namespace AgentPulse.Core.Models;

/// <summary>Visual priority for the notification indicator: yellow over green.</summary>
public enum NotificationPriority
{
    None = 0,
    Green = 1,
    Yellow = 2,
}

/// <summary>One root session whose latest successful completion is still unread.</summary>
public sealed record UnreadCompletion(string RootSessionId, DateTimeOffset IdleAt);

/// <summary>One session with verified pending interactive input.</summary>
public sealed record PendingInputState(
    string SessionId,
    string RootSessionId,
    IReadOnlyList<PendingRequest> Requests,
    bool Verified)
{
    /// <summary>
    /// Authoritative state. Defaults to the legacy Verified flag so existing
    /// hand-built states remain coherent.
    /// </summary>
    public AttentionVerification AttentionState { get; init; } =
        Verified ? AttentionVerification.VerifiedPending : AttentionVerification.UnverifiedPending;

    public bool IsConfirmed => AttentionState == AttentionVerification.VerifiedPending;

    public int ConfirmedRequestCount => Requests.Count(request => request.Verified);

    public int UnverifiedRequestCount => Requests.Count(request => !request.Verified);

    public PendingInputKind ConfirmedKind =>
        Requests.Any(request => request.Verified && request.Kind == PendingInputKind.Question)
            ? PendingInputKind.Question
            : Requests.Any(request => request.Verified && request.Kind == PendingInputKind.Permission)
                ? PendingInputKind.Permission
                : Requests.Any(request => request.Verified)
                    ? PendingInputKind.Form
                    : PendingInputKind.None;

    public PendingInputKind Kind =>
        ConfirmedKind != PendingInputKind.None
            ? ConfirmedKind
            : Requests.Any(request => request.Kind == PendingInputKind.Question)
                ? PendingInputKind.Question
                : Requests.Any(request => request.Kind == PendingInputKind.Permission)
                    ? PendingInputKind.Permission
                    : Requests.Count > 0
                        ? PendingInputKind.Form
                        : PendingInputKind.None;
}

/// <summary>
/// Immutable result of one notification-tracker pass. The pulse token changes
/// only when a genuinely new completion watermark or request id was observed,
/// so repeated polling cannot retrigger the same animation.
/// </summary>
public sealed record AgentNotificationState
{
    public static AgentNotificationState Empty { get; } = new();

    public IReadOnlyList<UnreadCompletion> UnreadCompletions { get; init; } = Array.Empty<UnreadCompletion>();

    public IReadOnlyList<PendingInputState> PendingInputs { get; init; } = Array.Empty<PendingInputState>();

    public NotificationPriority Priority { get; init; } = NotificationPriority.None;

    public NotificationPriority PulseKind { get; init; } = NotificationPriority.None;

    public long PulseToken { get; init; }

    /// <summary>Root sessions whose new completion produced the latest pulse.</summary>
    public IReadOnlyList<string> PulseRootIds { get; init; } = Array.Empty<string>();

    /// <summary>Sessions whose new request produced the latest pulse.</summary>
    public IReadOnlyList<string> PulseSessionIds { get; init; } = Array.Empty<string>();

    /// <summary>True when some last-known state could not be re-verified this pass.</summary>
    public bool IsUnverified { get; init; }

    public int UnreadCount => UnreadCompletions.Count;

    public int PendingSessionCount => PendingInputs.Count;

    /// <summary>Pending sessions currently confirmed by an authoritative check.</summary>
    public int ConfirmedPendingCount => PendingInputs.Count(state => state.IsConfirmed);

    /// <summary>Previously pending sessions retained without current verification.</summary>
    public int UnverifiedPendingCount => PendingInputs.Count(state =>
        state.UnverifiedRequestCount > 0
        || state.AttentionState == AttentionVerification.UnverifiedPending);

    public bool HasUnread => UnreadCompletions.Count > 0;

    /// <summary>True only when at least one pending request is currently confirmed.</summary>
    public bool HasPending => ConfirmedPendingCount > 0;

    public bool HasUnverifiedPending => UnverifiedPendingCount > 0;

    public bool HasPulse => PulseKind != NotificationPriority.None;
}
