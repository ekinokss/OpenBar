namespace OpenBar.Core.Models;

/// <summary>The fully derived state a taskbar preview or flyout renders.</summary>
public sealed record PulseViewState
{
    public required IReadOnlyList<SessionGroup> Groups { get; init; }

    /// <summary>Sessions executing now, excluding sessions waiting for the user.</summary>
    public int ActiveCount { get; init; }

    public int RunningCount { get; init; }

    /// <summary>Running subagents among the active count.</summary>
    public int SubagentCount { get; init; }

    /// <summary>Distinct sessions waiting for a permission, question or form.</summary>
    public int AttentionCount { get; init; }

    /// <summary>
    /// Distinct sessions whose previous pending request could not be
    /// re-verified this pass. These are shown as unverified, never as waiting.
    /// </summary>
    public int UnverifiedAttentionCount { get; init; }

    /// <summary>
    /// Distinct sessions that could not be verified this pass: visible
    /// unverified-request sessions united with form-only-unknown and failed
    /// candidate ids from coverage. A retained session counted as form-only
    /// is counted once.
    /// </summary>
    public int UnverifiedSessionCount { get; init; }

    /// <summary>
    /// Waiting sessions whose request list mixes a confirmed request with a
    /// retained unverified one. Such a session counts as both confirmed and
    /// unverified and is rendered as "waiting + unverified".
    /// </summary>
    public int MixedAttentionCount { get; init; }

    /// <summary>Successful completions inside the recent-finished window.</summary>
    public int FinishedCount { get; init; }

    /// <summary>
    /// Root sessions whose latest successful completion is still unread,
    /// including completions older than the finished window.
    /// </summary>
    public int UnreadCount { get; init; }

    /// <summary>
    /// Older unread successful roots kept in a clearly labelled review
    /// section instead of the normal recent-activity groups.
    /// </summary>
    public IReadOnlyList<SessionGroup> EarlierUnread { get; init; } = Array.Empty<SessionGroup>();

    /// <summary>YELLOW when any pending input exists, otherwise GREEN when unread.</summary>
    public NotificationPriority AlertKind { get; init; } = NotificationPriority.None;

    public NotificationPriority PulseKind { get; init; } = NotificationPriority.None;

    /// <summary>Global tracker pulse token; consumed by every preview exactly once.</summary>
    public long PulseToken { get; init; }

    /// <summary>True when the latest pulse concerns a session visible to this instance.</summary>
    public bool PulseApplies { get; init; }

    public bool NotificationsUnverified { get; init; }

    /// <summary>Terminal failures retained for diagnostics; never rendered as cards.</summary>
    public int FailedCount { get; init; }

    public int IdleCount { get; init; }

    /// <summary>
    /// Sessions currently hidden in this instance (after any idle-hide
    /// auto-reappearance). Hidden sessions are excluded from every count above.
    /// </summary>
    public int HiddenSessionCount { get; init; }

    /// <summary>Visible idle sessions eligible for the bulk Hide idle sessions action.</summary>
    public int HideableIdleCount { get; init; }

    /// <summary>
    /// Hidden-while-idle records that became active or require attention during
    /// this build and must be removed from the instance's hidden store.
    /// </summary>
    public IReadOnlyList<string> AutoRestoredSessionIds { get; init; } = Array.Empty<string>();

    /// <summary>All completed sessions known to the snapshot, including expired ones.</summary>
    public int CompletedCount { get; init; }

    public int UnknownCount { get; init; }

    public ConnectionState Connection { get; init; }

    public bool IsStale { get; init; }

    public AgentSnapshotCoverage Coverage { get; init; } = AgentSnapshotCoverage.Unknown;

    public DateTimeOffset? LastSuccessAt { get; init; }

    public bool HasDepthTruncation { get; init; }

    public string Source { get; init; } = string.Empty;

    public string? Detail { get; init; }

    public DateTimeOffset ObservedAt { get; init; }

    public bool HasAttention => AttentionCount > 0;

    public bool HasFinished => FinishedCount > 0;

    public bool HasUnread => UnreadCount > 0;

    public bool HasEarlierUnread => EarlierUnread.Count > 0;

    public bool HasAlert => AlertKind != NotificationPriority.None;

    public bool IsDisconnected => Connection == ConnectionState.Disconnected;

    public bool IsConnected => Connection == ConnectionState.Connected && !IsStale;

    public bool AttentionAvailable => Coverage.AttentionAvailable;

    public bool AttentionPartial => Coverage.AttentionPartial;

    public bool AttentionIncomplete => Coverage.AttentionIncomplete;

    public int AttentionCandidates => Coverage.AttentionCandidates;

    public int AttentionChecked => Coverage.AttentionChecked;

    /// <summary>Retained requests dropped by the unverified horizon this pass.</summary>
    public int ExpiredAttention => VisibleExpiredAttention ?? Coverage.ExpiredAttention;

    /// <summary>
    /// Coverage unverified count minus hidden sessions whose ids are known;
    /// null falls back to <see cref="AgentSnapshotCoverage.AttentionUnverified"/>.
    /// </summary>
    public int? VisibleAttentionUnverified { get; init; }

    public int AttentionUnverified => VisibleAttentionUnverified ?? Coverage.AttentionUnverified;

    /// <summary>
    /// Expired retained-request count minus hidden sessions whose ids are known;
    /// null falls back to <see cref="AgentSnapshotCoverage.ExpiredAttention"/>.
    /// </summary>
    public int? VisibleExpiredAttention { get; init; }

    public bool HasExpiredAttention => ExpiredAttention > 0;

    public int AttentionProjects => Coverage.AttentionProjects;

    public int AttentionPendingProjects => Coverage.AttentionPendingProjects;

    public bool SessionsTruncated => Coverage.SessionsTruncated;

    public bool LiveStatusAvailable => Coverage.LiveStatusAvailable;

    public int MissingActiveSessions => Coverage.ActiveSessionsMissing;

    public DateTimeOffset LastUpdated => LastSuccessAt ?? DateTimeOffset.MinValue;

    public static PulseViewState Empty(string source = "Unknown") => new()
    {
        Groups = Array.Empty<SessionGroup>(),
        Connection = ConnectionState.Disconnected,
        Coverage = AgentSnapshotCoverage.Unknown,
        Source = source,
        ObservedAt = DateTimeOffset.MinValue,
    };
}
