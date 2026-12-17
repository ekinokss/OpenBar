namespace OpenBar.Core.Models;

/// <summary>
/// Machine-readable description of what a live refresh covered. This is kept
/// separate from the session rows so the UI can explain partial results without
/// inferring them from counts.
/// </summary>
public sealed record AgentSnapshotCoverage
{
    public static AgentSnapshotCoverage Unknown { get; } = new();

    /// <summary>Scope of the session enumeration. The live endpoint is global.</summary>
    public CoverageScope SessionScope { get; init; } = CoverageScope.Unknown;

    /// <summary>True when the cursor chain ended before the page cap.</summary>
    public bool SessionsComplete { get; init; }

    /// <summary>True when the page cap was reached with a cursor still present.</summary>
    public bool SessionsTruncated { get; init; }

    public int SessionPages { get; init; }

    public int SessionPageSize { get; init; }

    public int SessionsFetched { get; init; }

    /// <summary>False when the active-session map could not be read.</summary>
    public bool LiveStatusAvailable { get; init; } = true;

    /// <summary>Active ids that were newer than the fetched page window.</summary>
    public int ActiveSessionsOutsideWindow { get; init; }

    /// <summary>Detail requests issued for those active sessions.</summary>
    public int ActiveSessionDetailsFetched { get; init; }

    /// <summary>Active sessions still missing metadata after bounded detail fetches.</summary>
    public int ActiveSessionsMissing { get; init; }

    /// <summary>Scope of the pending-input query.</summary>
    public CoverageScope AttentionScope { get; init; } = CoverageScope.Unknown;

    /// <summary>
    /// Legacy location list retained for old snapshots. Per-session coverage
    /// leaves this empty because no single directory scopes the query.
    /// </summary>
    public IReadOnlyList<string> AttentionLocations { get; init; } = Array.Empty<string>();

    /// <summary>True when every monitored candidate check failed.</summary>
    public bool AttentionFailed { get; init; }

    /// <summary>Distinct session ids selected for pending-input monitoring.</summary>
    public int AttentionCandidates { get; init; }

    /// <summary>Candidates whose permission and form queries both succeeded.</summary>
    public int AttentionChecked { get; init; }

    /// <summary>Candidates with at least one failed permission/form query.</summary>
    public int AttentionFailedSessions { get; init; }

    /// <summary>Candidates not queried because of the bound, backoff or outage.</summary>
    public int AttentionSkipped { get; init; }

    /// <summary>Distinct sessions with verified pending interactive input.</summary>
    public int AttentionPending { get; init; }

    /// <summary>Distinct project directories represented by checked candidates.</summary>
    public int AttentionProjects { get; init; }

    /// <summary>Distinct project directories represented by pending sessions.</summary>
    public int AttentionPendingProjects { get; init; }

    /// <summary>False when every attempted permission query failed.</summary>
    public bool PermissionApiAvailable { get; init; } = true;

    /// <summary>False when every attempted form query failed.</summary>
    public bool FormApiAvailable { get; init; } = true;

    /// <summary>True when the active map used for permission admission was stale or re-read.</summary>
    public bool ActiveMapStale { get; init; }

    /// <summary>True when permission admission was withheld because the active map was not trustworthy.</summary>
    public bool PermissionAdmissionBlocked { get; init; }

    /// <summary>Sessions eligible for a permission request this pass.</summary>
    public int PermissionCandidates { get; init; }

    /// <summary>Sessions checked for forms only because permission admission did not apply.</summary>
    public int FormOnlyCandidates { get; init; }

    /// <summary>Form-only sessions whose empty result could not prove absence.</summary>
    public int FormOnlyUnverified { get; init; }

    /// <summary>Distinct form-only unverified session ids behind <see cref="FormOnlyUnverified"/>.</summary>
    public IReadOnlySet<string> FormOnlyUnverifiedSessionIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Distinct session ids whose attention check failed this pass.</summary>
    public IReadOnlySet<string> AttentionFailedSessionIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Distinct session ids skipped by the candidate bound or backoff.</summary>
    public IReadOnlySet<string> AttentionSkippedSessionIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Distinct session ids whose retained requests expired this pass.</summary>
    public IReadOnlySet<string> ExpiredAttentionSessionIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    public string? ServiceVersion { get; init; }

    public bool AttentionAvailable => AttentionScope != CoverageScope.Unknown && !AttentionFailed;

    /// <summary>True when some monitored sessions could not be fully verified.</summary>
    public bool AttentionIncomplete =>
        AttentionFailedSessions + AttentionSkipped > 0
        || !PermissionApiAvailable
        || !FormApiAvailable
        || PermissionAdmissionBlocked
        || ActiveMapStale
        || FormOnlyUnverified > 0;

    public int AttentionUnverified => AttentionFailedSessions + AttentionSkipped + FormOnlyUnverified;

    /// <summary>Retained requests dropped by the unverified horizon this pass.</summary>
    public int ExpiredAttention { get; init; }

    /// <summary>True whenever attention is not proven for every monitored candidate.</summary>
    public bool AttentionPartial => AttentionScope == CoverageScope.PerSession
        ? AttentionIncomplete
        : AttentionScope is CoverageScope.CurrentLocation or CoverageScope.KnownLocations;

    public string? AttentionLocation => AttentionLocations.FirstOrDefault();

    public bool HasMultipleAttentionLocations => AttentionLocations.Count > 1;
}

