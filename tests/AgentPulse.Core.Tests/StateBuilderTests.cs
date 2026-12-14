using AgentPulse.Core.Models;
using AgentPulse.Core.Settings;
using AgentPulse.Core.State;

namespace AgentPulse.Core.Tests;

public sealed class StateBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CountsActiveNeedsYouFinishedAndDiagnosticsSeparately()
    {
        var snapshot = BuildSnapshot(Now);
        var state = AgentPulseStateBuilder.Build(snapshot, new AgentPulseSettings(), Now);

        Assert.Equal(2, state.ActiveCount);
        Assert.Equal(2, state.RunningCount);
        Assert.Equal(1, state.SubagentCount);
        Assert.Equal(1, state.AttentionCount);
        Assert.Equal(0, state.FinishedCount);
        Assert.Equal(1, state.FailedCount);
        Assert.Equal(1, state.IdleCount);
        Assert.Equal(0, state.CompletedCount);
        Assert.Equal(0, state.UnknownCount);
        Assert.Equal(2, state.Groups.Count);

        var rootGroup = Assert.Single(state.Groups, group => group.Root.Id == "root");
        Assert.Equal(2, rootGroup.Children.Count);
        Assert.Equal("attention-child", rootGroup.Children[0].Session.Id);
        Assert.Equal(1, rootGroup.Children[0].Depth);
        Assert.Equal(1, rootGroup.Children[1].Depth);
        Assert.DoesNotContain(state.Groups, group => group.Root.Id == "idle-child");
    }

    [Fact]
    public void OldCompletedParentIsContextOnlyAndNotCountedAsFinished()
    {
        var sessions = new[]
        {
            Session("old-parent", null, AgentStatus.Completed, activity: Now.AddHours(-2)),
            Session("recent-child", "old-parent", AgentStatus.Completed, activity: Now.AddMinutes(-5)),
        };

        var state = AgentPulseStateBuilder.Build(
            Snapshot(sessions),
            new AgentPulseSettings { ShowIdleSessions = false },
            Now);

        var group = Assert.Single(state.Groups);
        Assert.Equal("old-parent", group.Root.Id);
        Assert.Equal("recent-child", Assert.Single(group.Children).Session.Id);
        Assert.Equal(1, state.FinishedCount);
        Assert.Equal(2, state.CompletedCount);
    }

    [Fact]
    public void CompletedAndUnknownSessionsAreCountedSeparately()
    {
        var sessions = new[]
        {
            Session("completed", null, AgentStatus.Completed, activity: Now.AddMinutes(-5)),
            Session("unknown", null, AgentStatus.Unknown),
            Session("idle", null, AgentStatus.Idle),
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        Assert.Equal(1, state.CompletedCount);
        Assert.Equal(1, state.FinishedCount);
        Assert.Equal(1, state.UnknownCount);
        Assert.Equal(1, state.IdleCount);
        Assert.Equal(0, state.ActiveCount);
    }

    [Fact]
    public void HidingIdleSessionsKeepsActiveParentsAsContext()
    {
        var sessions = new[]
        {
            Session("idle-root", null, AgentStatus.Idle),
            Session("running-child", "idle-root", AgentStatus.Running),
            Session("unrelated-idle", null, AgentStatus.Idle),
        };

        var state = AgentPulseStateBuilder.Build(
            Snapshot(sessions),
            new AgentPulseSettings { ShowIdleSessions = false },
            Now);

        Assert.Single(state.Groups);
        var group = Assert.Single(state.Groups, item => item.Root.Id == "idle-root");
        Assert.Single(group.Children);
        Assert.Equal(1, state.ActiveCount);
        Assert.Equal(1, state.IdleCount);
        Assert.DoesNotContain(state.Groups, item => item.Root.Id == "unrelated-idle");
    }

    [Fact]
    public void ProjectFilterMatchesNameOrPath()
    {
        var state = AgentPulseStateBuilder.Build(
            BuildSnapshot(Now),
            new AgentPulseSettings { ProjectFilter = "agentpulse" },
            Now);

        Assert.Single(state.Groups);
        Assert.Equal("root", state.Groups[0].Root.Id);
        Assert.Equal(2, state.ActiveCount);
        Assert.Equal(1, state.AttentionCount);
    }

    [Fact]
    public void StaleSnapshotIsMarkedAndNotConnected()
    {
        var snapshot = BuildSnapshot(Now) with
        {
            ObservedAt = Now.AddSeconds(-120),
            LastSuccessAt = Now.AddSeconds(-120),
        };

        var state = AgentPulseStateBuilder.Build(
            snapshot,
            new AgentPulseSettings { StaleAfterSeconds = 90 },
            Now);

        Assert.True(state.IsStale);
        Assert.Equal(ConnectionState.Stale, state.Connection);
        Assert.False(state.IsConnected);
        Assert.Equal(2, state.ActiveCount);
    }

    [Fact]
    public void DisconnectedSnapshotKeepsLastKnownRowsButIsNotStale()
    {
        var snapshot = BuildSnapshot(Now) with
        {
            Connection = ConnectionState.Disconnected,
            ObservedAt = Now.AddMinutes(-10),
            LastSuccessAt = Now.AddMinutes(-10),
            Detail = "offline",
        };

        var state = AgentPulseStateBuilder.Build(snapshot, new AgentPulseSettings(), Now);

        Assert.True(state.IsDisconnected);
        Assert.False(state.IsStale);
        Assert.Equal(2, state.ActiveCount);
        Assert.Equal("offline", state.Detail);
        Assert.Equal(Now.AddMinutes(-10), state.LastUpdated);
    }

    [Fact]
    public void MissingParentCreatesAnOrphanGroup()
    {
        var sessions = new[]
        {
            Session("orphan", "missing-parent", AgentStatus.Running),
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        var group = Assert.Single(state.Groups);
        Assert.True(group.IsOrphan);
        Assert.Empty(group.Children);
    }

    [Fact]
    public void ArchivedSessionsAreExcluded()
    {
        var sessions = new[]
        {
            Session("archived", null, AgentStatus.Running, archived: true),
            Session("visible", null, AgentStatus.Idle),
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        var group = Assert.Single(state.Groups);
        Assert.Equal("visible", group.Root.Id);
        Assert.Equal(0, state.ActiveCount);
    }

    [Fact]
    public void NestedSubagentsKeepTheirDepth()
    {
        var sessions = new[]
        {
            Session("root", null, AgentStatus.Running),
            Session("child", "root", AgentStatus.Running),
            Session("grandchild", "child", AgentStatus.Running),
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        var group = Assert.Single(state.Groups);
        Assert.Equal(2, group.Children.Count);
        Assert.Equal(1, group.Children[0].Depth);
        Assert.Equal(2, group.Children[1].Depth);
        Assert.Equal(2, state.SubagentCount);
        Assert.Equal(3, state.ActiveCount);
    }

    [Fact]
    public void DeepTreesAreCappedWithoutRecursionFailure()
    {
        var sessions = new List<AgentSession> { Session("root", null, AgentStatus.Running) };
        var parent = "root";
        for (var index = 1; index <= 60; index++)
        {
            var id = "child-" + index;
            sessions.Add(Session(id, parent, AgentStatus.Running));
            parent = id;
        }

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        var group = Assert.Single(state.Groups);
        Assert.True(state.HasDepthTruncation);
        Assert.Equal(AgentPulseStateBuilder.MaxTreeDepth, group.Children.Count);
        Assert.Equal(AgentPulseStateBuilder.MaxTreeDepth, group.Children.Max(row => row.Depth));
    }

    [Fact]
    public void DuplicateSessionIdsPreferTheNewestObservation()
    {
        var sessions = new[]
        {
            Session("dup", null, AgentStatus.Completed, activity: Now.AddMinutes(-10)),
            Session("dup", null, AgentStatus.Running, activity: Now.AddMinutes(-1)),
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        var group = Assert.Single(state.Groups);
        Assert.Equal(AgentStatus.Running, group.Root.Status);
        Assert.Equal(1, state.ActiveCount);
        Assert.Equal(0, state.CompletedCount);
        Assert.Equal(0, state.FinishedCount);
    }

    [Fact]
    public void AttentionUnavailableAndPartialArePropagated()
    {
        var snapshot = BuildSnapshot(Now);
        snapshot = snapshot with
        {
            Coverage = snapshot.Coverage with
            {
                AttentionScope = CoverageScope.PerSession,
                AttentionCandidates = 3,
                AttentionChecked = 1,
                AttentionFailedSessions = 2,
                AttentionFailed = false,
                PermissionApiAvailable = false,
                FormApiAvailable = true,
            },
        };

        var state = AgentPulseStateBuilder.Build(snapshot, new AgentPulseSettings(), Now);

        Assert.True(state.AttentionAvailable);
        Assert.True(state.AttentionPartial);
        Assert.True(state.AttentionIncomplete);
        Assert.Equal(2, state.AttentionUnverified);
        Assert.Equal(3, state.AttentionCandidates);
        Assert.Equal(1, state.AttentionChecked);
    }

    [Fact]
    public void TotalAttentionFailureIsUnavailable()
    {
        var snapshot = BuildSnapshot(Now);
        snapshot = snapshot with
        {
            Coverage = snapshot.Coverage with
            {
                AttentionScope = CoverageScope.PerSession,
                AttentionCandidates = 3,
                AttentionChecked = 0,
                AttentionFailedSessions = 3,
                AttentionFailed = true,
                PermissionApiAvailable = false,
                FormApiAvailable = false,
            },
        };

        var state = AgentPulseStateBuilder.Build(snapshot, new AgentPulseSettings(), Now);

        Assert.False(state.AttentionAvailable);
        Assert.True(state.AttentionPartial);
        Assert.Equal(3, state.AttentionUnverified);
    }

    [Fact]
    public void NeedsYouTakesPrecedenceOverActiveAndSortsFirst()
    {
        var sessions = new[]
        {
            Session("active", null, AgentStatus.Running, activity: Now.AddMinutes(-1)),
            Session(
                "waiting",
                null,
                AgentStatus.AwaitingAttention,
                activity: Now.AddMinutes(-5),
                pending: PendingInputKind.Permission),
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        Assert.Equal(1, state.ActiveCount);
        Assert.Equal(1, state.AttentionCount);
        Assert.Equal("waiting", state.Groups[0].Root.Id);
        Assert.Equal("active", state.Groups[1].Root.Id);
    }

    [Fact]
    public void PendingSubagentKeepsParentContextAndSortsFirst()
    {
        var sessions = new[]
        {
            Session("idle-parent", null, AgentStatus.Idle, activity: Now.AddMinutes(-20)),
            Session(
                "waiting-child",
                "idle-parent",
                AgentStatus.AwaitingAttention,
                activity: Now.AddMinutes(-3),
                pending: PendingInputKind.Question),
            Session("active-other", null, AgentStatus.Running, activity: Now.AddMinutes(-1)),
        };

        var state = AgentPulseStateBuilder.Build(
            Snapshot(sessions),
            new AgentPulseSettings { ShowIdleSessions = false },
            Now);

        Assert.Equal("idle-parent", state.Groups[0].Root.Id);
        Assert.Equal("waiting-child", state.Groups[0].Children[0].Session.Id);
        Assert.Equal("active-other", state.Groups[1].Root.Id);
        Assert.Equal(1, state.ActiveCount);
        Assert.Equal(1, state.AttentionCount);
    }

    [Fact]
    public void OrderingIsNeedsYouActiveFinishedIdle()
    {
        var sessions = new[]
        {
            Session("idle", null, AgentStatus.Idle, activity: Now.AddMinutes(-1)),
            Session("finished", null, AgentStatus.Completed, activity: Now.AddMinutes(-5)),
            Session("active", null, AgentStatus.Running, activity: Now.AddMinutes(-2)),
            Session(
                "waiting",
                null,
                AgentStatus.AwaitingAttention,
                activity: Now.AddMinutes(-6),
                pending: PendingInputKind.Question),
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        Assert.Equal(new[] { "waiting", "active", "finished", "idle" },
            state.Groups.Select(group => group.Root.Id));
        Assert.Equal(1, state.AttentionCount);
        Assert.Equal(1, state.ActiveCount);
        Assert.Equal(1, state.FinishedCount);
        Assert.Equal(1, state.IdleCount);
    }

    [Fact]
    public void FinishedWindowIncludesRecentAndExcludesOldCompletions()
    {
        var sessions = new[]
        {
            Session("recent", null, AgentStatus.Completed, activity: Now.AddMinutes(-29)),
            Session("old", null, AgentStatus.Completed, activity: Now.AddMinutes(-31)),
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        Assert.Equal(1, state.FinishedCount);
        Assert.Equal(2, state.CompletedCount);
        Assert.Single(state.Groups);
        Assert.Equal("recent", state.Groups[0].Root.Id);
    }

    [Fact]
    public void FinishedEntriesExpireNaturally()
    {
        var sessions = new[]
        {
            Session("finished", null, AgentStatus.Completed, activity: Now.AddMinutes(-10)),
        };
        var snapshot = Snapshot(sessions);

        var atBuild = AgentPulseStateBuilder.Build(snapshot, new AgentPulseSettings(), Now);
        Assert.Equal(1, atBuild.FinishedCount);

        var later = AgentPulseStateBuilder.Build(snapshot, new AgentPulseSettings(), Now.AddMinutes(31));
        Assert.Equal(0, later.FinishedCount);
        Assert.Empty(later.Groups);
    }

    [Fact]
    public void FinishedNeverCountsAnActivelyRunningSession()
    {
        var sessions = new[]
        {
            Session(
                "active",
                null,
                AgentStatus.Running,
                activity: Now.AddMinutes(-3),
                completedAt: Now.AddMinutes(-3)),
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        Assert.Equal(1, state.ActiveCount);
        Assert.Equal(0, state.FinishedCount);
    }

    [Fact]
    public void OldFailedSessionsAreAbsentFromTheDefaultList()
    {
        var sessions = new[]
        {
            Session("failed-root", null, AgentStatus.Failed, activity: Now.AddHours(-2)),
            Session("failed-child", "failed-root", AgentStatus.Failed, activity: Now.AddHours(-2)),
            Session("active", null, AgentStatus.Running, activity: Now.AddMinutes(-1)),
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        Assert.Equal(2, state.FailedCount);
        Assert.DoesNotContain(state.Groups, group => group.Root.Status == AgentStatus.Failed);
        Assert.DoesNotContain(
            state.Groups.SelectMany(group => group.Children),
            row => row.Session.Status == AgentStatus.Failed);
        Assert.Equal("active", Assert.Single(state.Groups).Root.Id);
    }

    [Fact]
    public void MultiplePendingKindsInOneSessionCountOnce()
    {
        var sessions = new[]
        {
            Session(
                "waiting",
                null,
                AgentStatus.AwaitingAttention,
                pending: PendingInputKind.Question),
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        Assert.Equal(1, state.AttentionCount);
        Assert.Single(state.Groups);
    }

    [Fact]
    public void TruncatedCoverageIsPropagated()
    {
        var snapshot = BuildSnapshot(Now);
        snapshot = snapshot with
        {
            Coverage = snapshot.Coverage with
            {
                SessionsComplete = false,
                SessionsTruncated = true,
                SessionsFetched = 300,
            },
        };

        var state = AgentPulseStateBuilder.Build(snapshot, new AgentPulseSettings(), Now);

        Assert.True(state.SessionsTruncated);
        Assert.False(state.Coverage.SessionsComplete);
        Assert.Equal(300, state.Coverage.SessionsFetched);
    }

    [Fact]
    public void ActiveExecutionSuppressesAPreviousUnreadSuccess()
    {
        var sessions = new[]
        {
            new AgentSession
            {
                Id = "root",
                Title = "root",
                ProjectName = "AgentPulse",
                ProjectPath = @"C:\synthetic\AgentPulse",
                Status = AgentStatus.Running,
                LastActivity = Now.AddMinutes(-1),
                Outcome = "succeeded",
                IdleAt = Now.AddMinutes(-5),
                BusyAt = Now.AddMinutes(-1),
                ViewedAt = null,
            },
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        Assert.Equal(1, state.ActiveCount);
        Assert.Equal(0, state.UnreadCount);
        Assert.Equal(NotificationPriority.None, state.AlertKind);
    }

    [Fact]
    public void UnreadSuccessOutsideFinishedWindowAppearsInEarlierReviewSection()
    {
        var sessions = new[]
        {
            Session("old-unread", null, AgentStatus.Completed, activity: Now.AddHours(-2), unread: true),
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        Assert.Equal(0, state.FinishedCount);
        Assert.Equal(1, state.UnreadCount);
        Assert.Empty(state.Groups);
        var earlier = Assert.Single(state.EarlierUnread);
        Assert.Equal("old-unread", earlier.Root.Id);
        Assert.True(earlier.Root.IsUnreadSuccess);
        Assert.Equal(NotificationPriority.Green, state.AlertKind);
    }

    [Fact]
    public void RecentUnreadSuccessStaysInMainGroupsAndCountsAsFinished()
    {
        var sessions = new[]
        {
            Session("recent-unread", null, AgentStatus.Completed, activity: Now.AddMinutes(-5), unread: true),
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        Assert.Equal(1, state.FinishedCount);
        Assert.Equal(1, state.UnreadCount);
        Assert.Single(state.Groups);
        Assert.Empty(state.EarlierUnread);
    }

    [Fact]
    public void UnreadIsNeverCountedAsActiveOrNeedsYou()
    {
        var sessions = new[]
        {
            Session("unread", null, AgentStatus.Completed, activity: Now.AddMinutes(-5), unread: true),
            Session("active", null, AgentStatus.Running, activity: Now.AddMinutes(-1)),
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        Assert.Equal(1, state.UnreadCount);
        Assert.Equal(1, state.ActiveCount);
        Assert.Equal(0, state.AttentionCount);
        Assert.Equal(NotificationPriority.Green, state.AlertKind);
    }

    [Fact]
    public void ProjectFilterScopesUnreadStateAndPulseRelevance()
    {
        var sessions = new[]
        {
            Session("root-a", null, AgentStatus.Completed, project: "Alpha", activity: Now.AddMinutes(-5), unread: true),
            Session("root-b", null, AgentStatus.Completed, project: "Beta", activity: Now.AddMinutes(-5), unread: true),
        };
        var snapshot = Snapshot(sessions);
        var notifications = new AgentNotificationState
        {
            UnreadCompletions = new[] { new UnreadCompletion("root-a", Now.AddMinutes(-5)) },
            Priority = NotificationPriority.Green,
            PulseKind = NotificationPriority.Green,
            PulseToken = 3,
            PulseRootIds = new[] { "root-a" },
        };

        var alpha = AgentPulseStateBuilder.Build(
            snapshot,
            new AgentPulseSettings { ProjectFilter = "Alpha" },
            Now,
            notifications);
        var beta = AgentPulseStateBuilder.Build(
            snapshot,
            new AgentPulseSettings { ProjectFilter = "Beta" },
            Now,
            notifications);

        Assert.Equal(1, alpha.UnreadCount);
        Assert.True(alpha.PulseApplies);
        Assert.Equal(3, alpha.PulseToken);

        Assert.Equal(1, beta.UnreadCount);
        Assert.False(beta.PulseApplies);
        Assert.Equal(3, beta.PulseToken);
    }

    [Fact]
    public void PendingRequestsCountOneWaitingSessionAndDriveYellowPriority()
    {
        var requests = new[]
        {
            new PendingRequest("per_1", PendingInputKind.Permission),
            new PendingRequest("frm_1", PendingInputKind.Question),
        };
        var sessions = new[]
        {
            Session(
                "waiting",
                null,
                AgentStatus.AwaitingAttention,
                activity: Now.AddMinutes(-1),
                pending: PendingInputKind.Question,
                requests: requests),
            Session("unread", null, AgentStatus.Completed, activity: Now.AddMinutes(-3), unread: true),
        };

        var state = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        Assert.Equal(1, state.AttentionCount);
        Assert.Equal(1, state.UnreadCount);
        Assert.Equal(NotificationPriority.Yellow, state.AlertKind);
        var waiting = Assert.Single(state.Groups, group => group.Root.Id == "waiting");
        Assert.Equal(2, waiting.Root.PendingRequests.Count);
    }

    [Fact]
    public void AcknowledgingOneUnreadRootKeepsGreenForTheRemainingUnread()
    {
        var sessions = new[]
        {
            Session("read-a", null, AgentStatus.Completed, activity: Now.AddMinutes(-5), unread: true),
            Session("unread-b", null, AgentStatus.Completed, activity: Now.AddMinutes(-4), unread: true),
        };
        var before = AgentPulseStateBuilder.Build(Snapshot(sessions), new AgentPulseSettings(), Now);

        var after = AgentPulseStateBuilder.Build(
            Snapshot(new[]
            {
                sessions[0] with { ViewedAt = sessions[0].IdleAt },
                sessions[1],
            }),
            new AgentPulseSettings(),
            Now);

        Assert.Equal(2, before.UnreadCount);
        Assert.Equal(1, after.UnreadCount);
        Assert.Equal(NotificationPriority.Green, after.AlertKind);
        var readGroup = Assert.Single(after.Groups, group => group.Root.Id == "read-a");
        Assert.False(readGroup.Root.IsUnreadAlert);
        Assert.Contains(after.Groups, group => group.Root.Id == "unread-b");
    }

    [Fact]
    public void AcknowledgingTheLastUnreadCompletionClearsGreen()
    {
        var session = Session("read", null, AgentStatus.Completed, activity: Now.AddMinutes(-5), unread: true);
        var before = AgentPulseStateBuilder.Build(Snapshot(new[] { session }), new AgentPulseSettings(), Now);

        var after = AgentPulseStateBuilder.Build(
            Snapshot(new[] { session with { ViewedAt = session.IdleAt } }),
            new AgentPulseSettings(),
            Now);

        Assert.Equal(1, before.UnreadCount);
        Assert.Equal(NotificationPriority.Green, before.AlertKind);
        Assert.Equal(0, after.UnreadCount);
        Assert.Equal(NotificationPriority.None, after.AlertKind);
    }

    [Fact]
    public void AcknowledgingEarlierUnreadRemovesItFromTheReviewSection()
    {
        var session = Session("old-unread", null, AgentStatus.Completed, activity: Now.AddHours(-2), unread: true);
        var after = AgentPulseStateBuilder.Build(
            Snapshot(new[] { session with { ViewedAt = session.IdleAt } }),
            new AgentPulseSettings(),
            Now);

        Assert.Equal(0, after.UnreadCount);
        Assert.Empty(after.EarlierUnread);
        Assert.Equal(NotificationPriority.None, after.AlertKind);
    }

    [Fact]
    public void YellowSurvivesAcknowledgingTheLastGreenCompletion()
    {
        var sessions = new[]
        {
            Session("unread", null, AgentStatus.Completed, activity: Now.AddMinutes(-5), unread: true),
            Session(
                "waiting",
                null,
                AgentStatus.AwaitingAttention,
                activity: Now.AddMinutes(-1),
                pending: PendingInputKind.Question),
        };

        var after = AgentPulseStateBuilder.Build(
            Snapshot(new[]
            {
                sessions[0] with { ViewedAt = sessions[0].IdleAt },
                sessions[1],
            }),
            new AgentPulseSettings(),
            Now);

        Assert.Equal(0, after.UnreadCount);
        Assert.Equal(1, after.AttentionCount);
        Assert.Equal(NotificationPriority.Yellow, after.AlertKind);
    }

    private static AgentSnapshot BuildSnapshot(DateTimeOffset now) => Snapshot(new[]
    {
        Session("root", null, AgentStatus.Running, project: "AgentPulse", activity: now.AddMinutes(-4)),
        Session("running-child", "root", AgentStatus.Running, project: "AgentPulse", activity: now.AddMinutes(-2)),
        Session(
            "attention-child",
            "root",
            AgentStatus.AwaitingAttention,
            project: "AgentPulse",
            activity: now.AddSeconds(-30),
            pending: PendingInputKind.Question),
        Session("idle-root", null, AgentStatus.Idle, project: "WidBar", activity: now.AddMinutes(-45)),
        Session("failed-root", null, AgentStatus.Failed, project: "Legacy", activity: now.AddHours(-2)),
        Session("idle-child", "failed-root", AgentStatus.Idle, project: "Legacy", activity: now.AddHours(-2)),
    }, now);

    private static AgentSnapshot Snapshot(IReadOnlyList<AgentSession> sessions, DateTimeOffset? now = null) => new()
    {
        Sessions = sessions,
        Connection = ConnectionState.Connected,
        ObservedAt = now ?? Now,
        LastSuccessAt = now ?? Now,
        Source = "Test",
        Coverage = new AgentSnapshotCoverage
        {
            SessionScope = CoverageScope.Global,
            SessionsComplete = true,
            SessionsFetched = sessions.Count,
            SessionPages = 1,
            SessionPageSize = 100,
            LiveStatusAvailable = true,
            AttentionScope = CoverageScope.PerSession,
            AttentionCandidates = sessions.Count,
            AttentionChecked = sessions.Count,
            AttentionPending = sessions.Count(session => session.PendingInput != PendingInputKind.None),
            PermissionApiAvailable = true,
            FormApiAvailable = true,
        },
    };

    private static AgentSession Session(
        string id,
        string? parent,
        AgentStatus status,
        string? project = null,
        DateTimeOffset? activity = null,
        bool archived = false,
        PendingInputKind pending = PendingInputKind.None,
        DateTimeOffset? completedAt = null,
        bool unread = false,
        IReadOnlyList<PendingRequest>? requests = null)
    {
        var resolvedActivity = activity ?? Now.AddMinutes(-1);
        var resolvedCompletedAt = completedAt
            ?? (status is AgentStatus.Completed or AgentStatus.Failed ? resolvedActivity : null);
        requests ??= pending == PendingInputKind.None
            ? Array.Empty<PendingRequest>()
            : new[] { new PendingRequest($"request:{id}:{pending}", pending) };

        return new AgentSession
        {
            Id = id,
            ParentId = parent,
            Title = id,
            ProjectName = project,
            ProjectPath = project is null ? null : $@"C:\synthetic\{project}",
            Status = status,
            LastActivity = resolvedActivity,
            IsArchived = archived,
            PendingInput = pending,
            PendingRequests = requests,
            PendingVerified = true,
            IdleAt = status is AgentStatus.Completed or AgentStatus.Failed ? resolvedCompletedAt : null,
            ViewedAt = status == AgentStatus.Completed
                ? (unread ? null : resolvedCompletedAt)
                : null,
            BusyAt = status == AgentStatus.Running ? resolvedActivity : null,
            Outcome = status switch
            {
                AgentStatus.Completed => "succeeded",
                AgentStatus.Failed => "failed",
                _ => null,
            },
            CompletedAt = status == AgentStatus.Completed ? resolvedCompletedAt : null,
        };
    }
}
