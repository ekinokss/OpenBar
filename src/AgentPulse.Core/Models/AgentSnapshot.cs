namespace AgentPulse.Core.Models;

/// <summary>One immutable observation of the OpenCode activity feed.</summary>
public sealed record AgentSnapshot
{
    public required IReadOnlyList<AgentSession> Sessions { get; init; }

    public ConnectionState Connection { get; init; } = ConnectionState.Disconnected;

    /// <summary>When this refresh attempt completed.</summary>
    public DateTimeOffset ObservedAt { get; init; }

    /// <summary>Last refresh that actually reached the provider.</summary>
    public DateTimeOffset? LastSuccessAt { get; init; }

    public string Source { get; init; } = "Unknown";

    /// <summary>Short, redacted, user-safe explanation when the feed is not healthy.</summary>
    public string? Detail { get; init; }

    public AgentSnapshotCoverage Coverage { get; init; } = AgentSnapshotCoverage.Unknown;

    /// <summary>
    /// True only when attention was actually queried and not reported as
    /// partial. Use <see cref="Coverage"/> for the exact scope.
    /// </summary>
    public bool AttentionAvailable => Coverage.AttentionAvailable;

    /// <summary>Timestamp the UI should use for "last successful update".</summary>
    public DateTimeOffset LastUpdated => LastSuccessAt ?? DateTimeOffset.MinValue;

    public static AgentSnapshot Empty(string source = "Unknown") => new()
    {
        Sessions = Array.Empty<AgentSession>(),
        Connection = ConnectionState.Disconnected,
        ObservedAt = DateTimeOffset.MinValue,
        LastSuccessAt = null,
        Source = source,
        Detail = null,
        Coverage = AgentSnapshotCoverage.Unknown,
    };

    public static AgentSnapshot Disconnected(
        string source,
        string detail,
        IReadOnlyList<AgentSession>? previousSessions = null,
        DateTimeOffset? observedAt = null,
        AgentSnapshotCoverage? previousCoverage = null,
        DateTimeOffset? lastSuccessAt = null) => new()
    {
        Sessions = previousSessions ?? Array.Empty<AgentSession>(),
        Connection = ConnectionState.Disconnected,
        ObservedAt = observedAt ?? DateTimeOffset.UtcNow,
        LastSuccessAt = lastSuccessAt,
        Source = source,
        Detail = detail,
        Coverage = (previousCoverage ?? AgentSnapshotCoverage.Unknown) with
        {
            AttentionScope = CoverageScope.Unknown,
            AttentionFailed = true,
        },
    };
}
