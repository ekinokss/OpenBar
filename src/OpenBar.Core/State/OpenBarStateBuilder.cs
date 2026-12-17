using OpenBar.Core.Models;
using OpenBar.Core.Settings;

namespace OpenBar.Core.State;

/// <summary>
/// Pure transformation from a raw snapshot + per-instance settings into the
/// view state. No timers, no UI, no I/O: every transition is unit-testable.
/// </summary>
public static class OpenBarStateBuilder
{
    /// <summary>Hard cap for recursive subagent rendering; cycles are also guarded.</summary>
    public const int MaxTreeDepth = 24;

    /// <summary>Successful completions older than this are not current activity.</summary>
    public static readonly TimeSpan FinishedWindow = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan FutureClockTolerance = TimeSpan.FromMinutes(5);

    public static PulseViewState Build(
        AgentSnapshot snapshot,
        OpenBarSettings settings,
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

        var deduplicatedGlobal = snapshot.Sessions
            .Where(session => !session.IsArchived)
            .GroupBy(session => session.Id, StringComparer.Ordinal)
            .Select(group => group
                .OrderByDescending(session => session.LastActivity)
                .ThenByDescending(session => StatusPriority(session.Status))
                .First())
            .ToList();
        var globalById = deduplicatedGlobal.ToDictionary(session => session.Id, StringComparer.Ordinal);

        // Resolve hidden-session records against the current observation before
        // applying the project filter: a hidden-while-idle session reappears
        // (and its record is removed by the plugin) even when another project
        // filter is active.
        var hiddenById = new Dictionary<string, HiddenSession>(StringComparer.Ordinal);
        foreach (var record in normalized.HiddenSessions)
        {
            if (!string.IsNullOrWhiteSpace(record.SessionId))
            {
                hiddenById[record.SessionId] = record;
            }
        }

        var autoRestoredSessionIds = new List<string>();
        foreach (var record in hiddenById.Values.ToList())
        {
            if (globalById.TryGetValue(record.SessionId, out var session)
                && HiddenSessionPolicy.ShouldAutoRestore(record, session))
            {
                hiddenById.Remove(record.SessionId);
                autoRestoredSessionIds.Add(record.SessionId);
            }
        }

        var effectiveHiddenIds = hiddenById.Keys.ToHashSet(StringComparer.Ordinal);

        var all = deduplicatedGlobal;
        if (!string.IsNullOrWhiteSpace(normalized.ProjectFilter))
        {
            var filter = normalized.ProjectFilter;
            all = all.Where(session => MatchesProject(session, filter)).ToList();
        }

        var byId = all.ToDictionary(session => session.Id, StringComparer.Ordinal);

        bool HasHiddenAncestor(AgentSession session)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal) { session.Id };
            var parentId = session.ParentId;
            while (!string.IsNullOrWhiteSpace(parentId))
            {
                if (effectiveHiddenIds.Contains(parentId))
                {
                    return true;
                }

                // Walk the full deduplicated observation, not the project-filtered
                // set, so a hidden grandparent still applies when an intermediate
                // parent is filtered out by the active project filter.
                if (!globalById.TryGetValue(parentId, out var parent) || !visited.Add(parent.Id))
                {
                    break;
                }

                parentId = parent.ParentId;
            }

            return false;
        }

        // A hidden session is removed together with its non-exempt descendants.
        // Active subagents and outstanding attention requests stay visible even
        // when a parent is hidden; they surface as orphan roots because hidden
        // ancestors are never re-added as context rows.
        bool IsExcluded(AgentSession session) =>
            effectiveHiddenIds.Contains(session.Id)
            || (HasHiddenAncestor(session) && !HiddenSessionPolicy.IsExemptFromHiddenAncestor(session));

        var excludedIds = all
            .Where(IsExcluded)
            .Select(session => session.Id)
            .ToHashSet(StringComparer.Ordinal);
        var allowed = all.Where(session => !excludedIds.Contains(session.Id)).ToList();
        var allowedIds = allowed
            .Select(session => session.Id)
            .ToHashSet(StringComparer.Ordinal);
        var excludedCoverageIds = excludedIds
            .Concat(effectiveHiddenIds)
            .ToHashSet(StringComparer.Ordinal);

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
        foreach (var session in allowed.Where(IsCoreVisible))
        {
            var current = session;
            while (current is not null && keep.Add(current.Id))
            {
                current = current.ParentId is not null
                    && allowedIds.Contains(current.ParentId)
                    && byId.TryGetValue(current.ParentId, out var parent)
                    && parent.Status != AgentStatus.Failed
                        ? parent
                        : null;
            }
        }

        var visible = allowed.Where(session => keep.Contains(session.Id)).ToList();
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
        var unreadRootIds = allowed
            .Where(session => string.IsNullOrWhiteSpace(session.ParentId) && session.IsUnreadAlert)
            .Select(session => session.Id)
            .ToHashSet(StringComparer.Ordinal);
        var earlierUnread = allowed
            .Where(session => unreadRootIds.Contains(session.Id) && !visibleRootIds.Contains(session.Id))
            .OrderByDescending(session => session.IdleAt ?? session.LastActivity)
            .ThenBy(session => session.Id, StringComparer.Ordinal)
            .Select(session => new SessionGroup(session, Array.Empty<SessionRow>()))
            .ToList();

        var pendingSessionIds = allowed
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

        var notificationsUnverifiedPending = notifications.PendingInputs.Any(state =>
            !excludedCoverageIds.Contains(state.SessionId)
            && (state.UnverifiedRequestCount > 0
                || state.AttentionState == AttentionVerification.UnverifiedPending));

        // Coverage unverified totals are sums of categories (failed + skipped +
        // form-only), and a failed form-only candidate appears in both the failed
        // and form-only category sets. Subtract each category's hidden membership
        // count separately so overlap and skipped candidates are removed exactly.
        var coverage = snapshot.Coverage;
        var hiddenFailedCount = coverage.AttentionFailedSessionIds.Count(excludedCoverageIds.Contains);
        var hiddenSkippedCount = coverage.AttentionSkippedSessionIds.Count(excludedCoverageIds.Contains);
        var hiddenFormOnlyCount = coverage.FormOnlyUnverifiedSessionIds.Count(excludedCoverageIds.Contains);
        var hiddenExpiredCount = coverage.ExpiredAttentionSessionIds.Count(excludedCoverageIds.Contains);
        var visibleFailedSessions = Math.Max(0, coverage.AttentionFailedSessions - hiddenFailedCount);
        var visibleSkippedSessions = Math.Max(0, coverage.AttentionSkipped - hiddenSkippedCount);
        var visibleFormOnly = Math.Max(0, coverage.FormOnlyUnverified - hiddenFormOnlyCount);
        var visibleExpiredAttention = Math.Max(0, coverage.ExpiredAttention - hiddenExpiredCount);
        var hiddenUnverifiedContribution = hiddenFailedCount + hiddenSkippedCount + hiddenFormOnlyCount;
        var hasVisibleFormOnlyUnverified = visibleFormOnly > 0;
        var visibleAttentionIncomplete = visibleFailedSessions + visibleSkippedSessions > 0
            || !coverage.PermissionApiAvailable
            || !coverage.FormApiAvailable
            || coverage.PermissionAdmissionBlocked
            || coverage.ActiveMapStale
            || visibleFormOnly > 0;
        var hasHiddenExclusions = excludedCoverageIds.Count > 0;
        var notificationsUnverified = hasHiddenExclusions
            ? notificationsUnverifiedPending
                || visible.Any(IsUnverifiedAttention)
                || hasVisibleFormOnlyUnverified
                || visibleExpiredAttention > 0
                || (coverage.AttentionScope == CoverageScope.PerSession && visibleAttentionIncomplete)
                || (connection == ConnectionState.Disconnected && notifications.IsUnverified)
            : notifications.IsUnverified
                || notificationsUnverifiedPending
                || visible.Any(IsUnverifiedAttention)
                || coverage.FormOnlyUnverified > 0
                || coverage.ExpiredAttention > 0;

        return new PulseViewState
        {
            Groups = groups,
            ActiveCount = visible.Count(IsActive),
            RunningCount = visible.Count(IsActive),
            SubagentCount = visible.Count(session => IsActive(session) && session.IsSubagent),
            AttentionCount = visible.Count(IsNeedsYou),
            UnverifiedAttentionCount = visible.Count(IsUnverifiedAttention),
            UnverifiedSessionCount = DistinctUnverifiedCount(
                visible,
                snapshot.Coverage,
                IsUnverifiedAttention,
                excludedCoverageIds),
            VisibleAttentionUnverified = hiddenUnverifiedContribution > 0
                ? Math.Max(0, coverage.AttentionUnverified - hiddenUnverifiedContribution)
                : null,
            VisibleExpiredAttention = hiddenExpiredCount > 0
                ? visibleExpiredAttention
                : null,
            MixedAttentionCount = visible.Count(session => session.HasMixedAttention),
            FinishedCount = visible.Count(IsFinished),
            UnreadCount = unreadRootIds.Count,
            EarlierUnread = earlierUnread,
            FailedCount = allowed.Count(session => session.Status == AgentStatus.Failed),
            IdleCount = visible.Count(session => session.Status == AgentStatus.Idle),
            HiddenSessionCount = hiddenById.Count,
            HideableIdleCount = visible.Count(HiddenSessionPolicy.IsHiddenWhileIdle),
            AutoRestoredSessionIds = autoRestoredSessionIds,
            CompletedCount = allowed.Count(session => session.Status == AgentStatus.Completed),
            UnknownCount = allowed.Count(session => session.Status == AgentStatus.Unknown),
            AlertKind = alertKind,
            PulseKind = notifications.PulseKind,
            PulseToken = notifications.PulseToken,
            PulseApplies = pulseApplies,
            NotificationsUnverified = notificationsUnverified,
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
        Func<AgentSession, bool> isUnverifiedAttention,
        IReadOnlySet<string> excludedIds)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var session in visible)
        {
            if (isUnverifiedAttention(session))
            {
                ids.Add(session.Id);
            }
        }

        ids.UnionWith(coverage.FormOnlyUnverifiedSessionIds.Where(id => !excludedIds.Contains(id)));
        ids.UnionWith(coverage.AttentionFailedSessionIds.Where(id => !excludedIds.Contains(id)));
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
