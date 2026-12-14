using AgentPulse.Core.Models;
using AgentPulse.Core.Settings;

namespace AgentPulse.Core.State;

/// <summary>
/// Pure transformation from a raw snapshot + per-instance settings into the
/// view state. No timers, no UI, no I/O: every transition is unit-testable.
/// </summary>
public static class AgentPulseStateBuilder
{
    /// <summary>Hard cap for recursive subagent rendering; cycles are also guarded.</summary>
    public const int MaxTreeDepth = 24;

    /// <summary>Successful completions older than this are not current activity.</summary>
    public static readonly TimeSpan FinishedWindow = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan FutureClockTolerance = TimeSpan.FromMinutes(5);

    public static PulseViewState Build(
        AgentSnapshot snapshot,
        AgentPulseSettings settings,
        DateTimeOffset now,
        AgentNotificationState? notifications = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(settings);
        notifications ??= AgentNotificationState.Empty;

        var normalized = settings.Normalized();
        var lastSuccess = snapshot.LastSuccessAt ?? snapshot.ObservedAt;
        var stale = snapshot.Connection == ConnectionState.Connected
            && lastSuccess != DateTimeOffset.MinValue
            && now - lastSuccess > normalized.StaleAfter;

        var connection = stale ? ConnectionState.Stale : snapshot.Connection;

        var deduplicated = snapshot.Sessions
            .Where(session => !session.IsArchived)
            .GroupBy(session => session.Id, StringComparer.Ordinal)
            .Select(group => group
                .OrderByDescending(session => session.LastActivity)
                .ThenByDescending(session => StatusPriority(session.Status))
                .First());

        if (!string.IsNullOrWhiteSpace(normalized.ProjectFilter))
        {
            var filter = normalized.ProjectFilter;
            deduplicated = deduplicated.Where(session => MatchesProject(session, filter));
        }

        var all = deduplicated.ToList();
        var byId = all.ToDictionary(session => session.Id, StringComparer.Ordinal);

        bool IsNeedsYou(AgentSession session) =>
            session.HasConfirmedAttention;

        bool IsUnverifiedAttention(AgentSession session) =>
            session.HasUnverifiedAttention;

        bool IsActive(AgentSession session) =>
            session.Status == AgentStatus.Running && !IsNeedsYou(session);

        bool IsFinished(AgentSession session) =>
            session.Status == AgentStatus.Completed
            && !IsNeedsYou(session)
            && IsWithinFinishedWindow(session, now);

        bool HasFailedAncestor(AgentSession session)
        {
            var current = session;
            while (current.ParentId is not null
                   && byId.TryGetValue(current.ParentId, out var parent))
            {
                if (parent.Status == AgentStatus.Failed)
                {
                    return true;
                }

                current = parent;
            }

            return false;
        }

        bool IsIdleVisible(AgentSession session) =>
            normalized.ShowIdleSessions
            && session.Status == AgentStatus.Idle
            && !HasFailedAncestor(session);

        bool IsCoreVisible(AgentSession session) =>
            IsNeedsYou(session)
            || IsUnverifiedAttention(session)
            || IsActive(session)
            || IsFinished(session)
            || IsIdleVisible(session);

        var keep = new HashSet<string>(StringComparer.Ordinal);
        foreach (var session in all.Where(IsCoreVisible))
        {
            var current = session;
            while (current is not null && keep.Add(current.Id))
            {
                current = current.ParentId is not null
                    && byId.TryGetValue(current.ParentId, out var parent)
                    && parent.Status != AgentStatus.Failed
                        ? parent
                        : null;
            }
        }

        var visible = all.Where(session => keep.Contains(session.Id)).ToList();
        var visibleIds = visible.Select(session => session.Id).ToHashSet(StringComparer.Ordinal);
        var byParent = visible
            .Where(session => !string.IsNullOrWhiteSpace(session.ParentId))
            .GroupBy(session => session.ParentId!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(SortRank).ThenByDescending(session => session.LastActivity).ToList(),
                StringComparer.Ordinal);

        var groups = new List<SessionGroup>();
        var roots = visible
            .Where(session => string.IsNullOrWhiteSpace(session.ParentId) || !visibleIds.Contains(session.ParentId))
            .OrderBy(session => GroupRank(session, byParent))
            .ThenByDescending(session => session.LastActivity)
            .ToList();

        var depthTruncated = false;
        foreach (var root in roots)
        {
            var children = new List<SessionRow>();
            var visited = new HashSet<string>(StringComparer.Ordinal) { root.Id };
            AddDescendants(root.Id, depth: 1, children, byParent, visited, ref depthTruncated);

            groups.Add(new SessionGroup(
                root,
                children,
                IsOrphan: !string.IsNullOrWhiteSpace(root.ParentId)));
        }

        var visibleRootIds = groups
            .Select(group => group.Root.Id)
            .ToHashSet(StringComparer.Ordinal);
        var unreadRootIds = all
            .Where(session => string.IsNullOrWhiteSpace(session.ParentId) && session.IsUnreadAlert)
            .Select(session => session.Id)
            .ToHashSet(StringComparer.Ordinal);
        var earlierUnread = all
            .Where(session => unreadRootIds.Contains(session.Id) && !visibleRootIds.Contains(session.Id))
            .OrderByDescending(session => session.IdleAt ?? session.LastActivity)
            .ThenBy(session => session.Id, StringComparer.Ordinal)
            .Select(session => new SessionGroup(session, Array.Empty<SessionRow>()))
            .ToList();

        var pendingSessionIds = all
            .Where(session => session.HasConfirmedAttention)
            .Select(session => session.Id)
            .ToHashSet(StringComparer.Ordinal);

        var alertKind = pendingSessionIds.Count > 0
            ? NotificationPriority.Yellow
            : unreadRootIds.Count > 0
                ? NotificationPriority.Green
                : NotificationPriority.None;

        var pulseApplies = alertKind switch
        {
            NotificationPriority.Yellow => notifications.PulseSessionIds.Any(pendingSessionIds.Contains),
            NotificationPriority.Green => notifications.PulseRootIds.Any(unreadRootIds.Contains),
            _ => false,
        };

        return new PulseViewState
        {
            Groups = groups,
            ActiveCount = visible.Count(IsActive),
            RunningCount = visible.Count(IsActive),
            SubagentCount = visible.Count(session => IsActive(session) && session.IsSubagent),
            AttentionCount = visible.Count(IsNeedsYou),
            UnverifiedAttentionCount = visible.Count(IsUnverifiedAttention),
            UnverifiedSessionCount = DistinctUnverifiedCount(visible, snapshot.Coverage, IsUnverifiedAttention),
            MixedAttentionCount = visible.Count(session => session.HasMixedAttention),
            FinishedCount = visible.Count(IsFinished),
            UnreadCount = unreadRootIds.Count,
            EarlierUnread = earlierUnread,
            FailedCount = all.Count(session => session.Status == AgentStatus.Failed),
            IdleCount = visible.Count(session => session.Status == AgentStatus.Idle),
            CompletedCount = all.Count(session => session.Status == AgentStatus.Completed),
            UnknownCount = all.Count(session => session.Status == AgentStatus.Unknown),
            AlertKind = alertKind,
            PulseKind = notifications.PulseKind,
            PulseToken = notifications.PulseToken,
            PulseApplies = pulseApplies,
            NotificationsUnverified = notifications.IsUnverified
                || notifications.HasUnverifiedPending
                || visible.Any(IsUnverifiedAttention)
                || snapshot.Coverage.FormOnlyUnverified > 0
                || snapshot.Coverage.ExpiredAttention > 0,
            Connection = connection,
            IsStale = stale,
            Coverage = snapshot.Coverage,
            LastSuccessAt = snapshot.LastSuccessAt,
            HasDepthTruncation = depthTruncated,
            Source = snapshot.Source,
            Detail = snapshot.Detail,
            ObservedAt = snapshot.ObservedAt,
        };
    }

    private static int DistinctUnverifiedCount(
        IReadOnlyList<AgentSession> visible,
        AgentSnapshotCoverage coverage,
        Func<AgentSession, bool> isUnverifiedAttention)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var session in visible)
        {
            if (isUnverifiedAttention(session))
            {
                ids.Add(session.Id);
            }
        }

        ids.UnionWith(coverage.FormOnlyUnverifiedSessionIds);
        ids.UnionWith(coverage.AttentionFailedSessionIds);
        return ids.Count;
    }

    private static bool IsWithinFinishedWindow(AgentSession session, DateTimeOffset now)
    {
        var completedAt = session.CompletedAt ?? session.LastActivity;
        if (completedAt == DateTimeOffset.MinValue)
        {
            return false;
        }

        var age = now - completedAt;
        return age <= FinishedWindow && age >= -FutureClockTolerance;
    }

    private static void AddDescendants(
        string parentId,
        int depth,
        List<SessionRow> rows,
        IReadOnlyDictionary<string, List<AgentSession>> byParent,
        HashSet<string> visited,
        ref bool depthTruncated)
    {
        if (!byParent.TryGetValue(parentId, out var children))
        {
            return;
        }

        if (depth > MaxTreeDepth)
        {
            depthTruncated = true;
            return;
        }

        foreach (var child in children)
        {
            if (!visited.Add(child.Id))
            {
                continue;
            }

            rows.Add(new SessionRow(child, depth));
            AddDescendants(child.Id, depth + 1, rows, byParent, visited, ref depthTruncated);
        }
    }

    private static int GroupRank(
        AgentSession root,
        IReadOnlyDictionary<string, List<AgentSession>> byParent)
    {
        var rank = SortRank(root);
        var visited = new HashSet<string>(StringComparer.Ordinal) { root.Id };
        AddRank(root.Id, depth: 1, byParent, visited, ref rank);
        return rank;
    }

    private static void AddRank(
        string parentId,
        int depth,
        IReadOnlyDictionary<string, List<AgentSession>> byParent,
        HashSet<string> visited,
        ref int rank)
    {
        if (depth > MaxTreeDepth || !byParent.TryGetValue(parentId, out var children))
        {
            return;
        }

        foreach (var child in children)
        {
            if (!visited.Add(child.Id))
            {
                continue;
            }

            rank = Math.Min(rank, SortRank(child));
            AddRank(child.Id, depth + 1, byParent, visited, ref rank);
        }
    }

    private static bool MatchesProject(AgentSession session, string filter) =>
        (session.ProjectName?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false)
        || (session.ProjectPath?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false);

    private static int SortRank(AgentSession session)
    {
        if (session.PendingInput != PendingInputKind.None
            || session.Status == AgentStatus.AwaitingAttention)
        {
            return 0;
        }

        return session.Status switch
        {
            AgentStatus.Running => 1,
            AgentStatus.Completed => 2,
            AgentStatus.Idle => 3,
            AgentStatus.Unknown => 5,
            AgentStatus.Failed => 6,
            _ => 5,
        };
    }

    private static int StatusPriority(AgentStatus status) => status switch
    {
        AgentStatus.AwaitingAttention => 6,
        AgentStatus.Running => 5,
        AgentStatus.Completed => 4,
        AgentStatus.Failed => 3,
        AgentStatus.Idle => 2,
        _ => 1,
    };
}
