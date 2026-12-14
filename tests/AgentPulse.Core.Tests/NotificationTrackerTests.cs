using AgentPulse.Core.Models;
using AgentPulse.Core.State;

namespace AgentPulse.Core.Tests;

public sealed class NotificationTrackerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NewSuccessfulCompletionTriggersExactlyOneGreenPulse()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));

        var first = tracker.Update(Snapshot(
            Now.AddMinutes(1),
            Session("root", idle: Now.AddMinutes(1), viewed: null)));

        Assert.Equal(NotificationPriority.Green, first.Priority);
        Assert.Equal(NotificationPriority.Green, first.PulseKind);
        Assert.Equal(1, first.UnreadCount);
        Assert.Equal("root", Assert.Single(first.PulseRootIds));

        var repeated = tracker.Update(Snapshot(
            Now.AddMinutes(2),
            Session("root", idle: Now.AddMinutes(1), viewed: null)));

        Assert.Equal(NotificationPriority.None, repeated.PulseKind);
        Assert.Equal(1, repeated.UnreadCount);
        Assert.Equal(first.PulseToken, repeated.PulseToken);
    }

    [Fact]
    public void ExistingUnreadCompletionAtStartupIsStatic()
    {
        var tracker = new AgentNotificationTracker();

        var state = tracker.Update(Snapshot(
            Now,
            Session("root", idle: Now.AddMinutes(-20), viewed: null)));

        Assert.Equal(NotificationPriority.Green, state.Priority);
        Assert.Equal(NotificationPriority.None, state.PulseKind);
        Assert.Equal(0, state.PulseToken);
        Assert.Equal(1, state.UnreadCount);
    }

    [Fact]
    public void ViewedAtOrAfterIdleClearsGreen()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));
        var idle = Now.AddMinutes(1);
        var unread = tracker.Update(Snapshot(Now.AddMinutes(1), Session("root", idle: idle, viewed: null)));
        Assert.Equal(NotificationPriority.Green, unread.Priority);

        var viewed = tracker.Update(Snapshot(Now.AddMinutes(2), Session("root", idle: idle, viewed: idle)));
        Assert.Equal(NotificationPriority.None, viewed.Priority);
        Assert.Equal(0, viewed.UnreadCount);

        var later = tracker.Update(Snapshot(Now.AddMinutes(3), Session("root", idle: idle, viewed: idle.AddSeconds(1))));
        Assert.Equal(NotificationPriority.None, later.Priority);
    }

    [Fact]
    public void ViewedBeforeIdleRetainsGreen()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(
            Now,
            Session("root", idle: Now.AddMinutes(-5), viewed: Now.AddMinutes(-5))));

        var idle = Now.AddMinutes(2);
        var state = tracker.Update(Snapshot(
            Now.AddMinutes(2),
            Session("root", idle: idle, viewed: idle.AddSeconds(-1))));

        Assert.Equal(NotificationPriority.Green, state.Priority);
        Assert.Equal(1, state.UnreadCount);
        Assert.Equal(NotificationPriority.Green, state.PulseKind);
    }

    [Fact]
    public void SecondSuccessfulCompletionUsesTheNewWatermarkAndPulsesAgain()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));

        var firstIdle = Now.AddMinutes(1);
        var first = tracker.Update(Snapshot(Now.AddMinutes(1), Session("root", idle: firstIdle, viewed: null)));
        Assert.Equal(NotificationPriority.Green, first.PulseKind);

        var secondIdle = Now.AddMinutes(2);
        var second = tracker.Update(Snapshot(Now.AddMinutes(2), Session("root", idle: secondIdle, viewed: firstIdle)));

        Assert.Equal(NotificationPriority.Green, second.PulseKind);
        Assert.True(second.PulseToken > first.PulseToken);
        Assert.Equal(secondIdle, Assert.Single(second.UnreadCompletions).IdleAt);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("interrupted")]
    [InlineData("cancelled")]
    public void FailedOrInterruptedTerminalDoesNotTriggerGreen(string outcome)
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));

        var state = tracker.Update(Snapshot(
            Now.AddMinutes(1),
            Session("root", outcome: outcome, idle: Now.AddMinutes(1), viewed: null, status: AgentStatus.Failed)));

        Assert.Equal(NotificationPriority.None, state.Priority);
        Assert.Equal(NotificationPriority.None, state.PulseKind);
        Assert.Equal(0, state.UnreadCount);
    }

    [Fact]
    public void FailedTerminalSupersedesAPreviousSuccessfulCompletion()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));
        var success = tracker.Update(Snapshot(
            Now.AddMinutes(1),
            Session("root", idle: Now.AddMinutes(1), viewed: null)));
        Assert.Equal(NotificationPriority.Green, success.Priority);

        var failed = tracker.Update(Snapshot(
            Now.AddMinutes(2),
            Session("root", outcome: "failed", idle: Now.AddMinutes(2), viewed: null, status: AgentStatus.Failed)));

        Assert.Equal(NotificationPriority.None, failed.Priority);
        Assert.Equal(0, failed.UnreadCount);
        Assert.Equal(NotificationPriority.None, failed.PulseKind);
    }

    [Fact]
    public void SubagentCompletionDoesNotCreateGreen()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));

        var state = tracker.Update(Snapshot(
            Now.AddMinutes(1),
            Session("root", idle: Now.AddMinutes(-10), viewed: Now.AddMinutes(-10)),
            Session("child", parent: "root", idle: Now.AddMinutes(1), viewed: null)));

        Assert.Equal(NotificationPriority.None, state.Priority);
        Assert.Equal(0, state.UnreadCount);
    }

    [Fact]
    public void ViewingASubagentAcknowledgesItsRootOnly()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));
        var rootIdle = Now.AddMinutes(1);
        var childIdle = Now.AddMinutes(2);

        var unread = tracker.Update(Snapshot(
            Now.AddMinutes(2),
            Session("root", idle: rootIdle, viewed: null),
            Session("child", parent: "root", idle: childIdle, viewed: null)));
        Assert.Equal(NotificationPriority.Green, unread.Priority);

        // OpenCode posts the view against the root, so the root's viewed
        // watermark advances even though the child row itself is untouched.
        var acknowledged = tracker.Update(Snapshot(
            Now.AddMinutes(3),
            Session("root", idle: rootIdle, viewed: rootIdle),
            Session("child", parent: "root", idle: childIdle, viewed: null)));

        Assert.Equal(NotificationPriority.None, acknowledged.Priority);
    }

    [Fact]
    public void CompletionAlreadyViewedByAFocusedTuiDoesNotAlert()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));
        var idle = Now.AddMinutes(1);

        var state = tracker.Update(Snapshot(Now.AddMinutes(1), Session("root", idle: idle, viewed: idle)));

        Assert.Equal(NotificationPriority.None, state.Priority);
        Assert.Equal(NotificationPriority.None, state.PulseKind);
    }

    [Fact]
    public void CompletionWhileActiveWaitsForTheNextTerminalWatermark()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));
        var oldIdle = Now.AddMinutes(-5);
        var busy = Now.AddMinutes(1);

        var active = tracker.Update(Snapshot(
            Now.AddMinutes(1),
            Session("root", idle: oldIdle, viewed: null, busy: busy, status: AgentStatus.Running)));
        Assert.Equal(NotificationPriority.None, active.Priority);

        var completedIdle = Now.AddMinutes(2);
        var completed = tracker.Update(Snapshot(
            Now.AddMinutes(2),
            Session("root", idle: completedIdle, viewed: oldIdle, busy: busy, status: AgentStatus.Completed)));

        Assert.Equal(NotificationPriority.Green, completed.Priority);
        Assert.Equal(NotificationPriority.Green, completed.PulseKind);
    }

    [Fact]
    public void BusyWatermarkSuppressesGreenWhenTheActiveMapIsUnavailable()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));

        var state = tracker.Update(Snapshot(
            Now.AddMinutes(1),
            Session(
                "root",
                idle: Now.AddMinutes(-5),
                viewed: null,
                busy: Now.AddMinutes(1),
                status: AgentStatus.Unknown)));

        Assert.Equal(NotificationPriority.None, state.Priority);
    }

    [Fact]
    public void NewPermissionRequestTriggersOneYellowPulse()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));
        var permission = new PendingRequest("per_1", PendingInputKind.Permission);

        var first = tracker.Update(Snapshot(
            Now.AddMinutes(1),
            Session(
                "waiting",
                outcome: null,
                idle: null,
                status: AgentStatus.AwaitingAttention,
                requests: new[] { permission })));

        Assert.Equal(NotificationPriority.Yellow, first.Priority);
        Assert.Equal(NotificationPriority.Yellow, first.PulseKind);
        Assert.Equal(1, first.PendingSessionCount);
        Assert.Equal("per_1", Assert.Single(Assert.Single(first.PendingInputs).Requests).Id);

        var repeated = tracker.Update(Snapshot(
            Now.AddMinutes(2),
            Session(
                "waiting",
                outcome: null,
                idle: null,
                status: AgentStatus.AwaitingAttention,
                requests: new[] { permission })));

        Assert.Equal(NotificationPriority.None, repeated.PulseKind);
        Assert.Equal(first.PulseToken, repeated.PulseToken);
        Assert.Equal(1, repeated.PendingSessionCount);
    }

    [Fact]
    public void NewQuestionTriggersOneYellowPulse()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));
        var question = new PendingRequest("frm_1", PendingInputKind.Question);

        var state = tracker.Update(Snapshot(
            Now.AddMinutes(1),
            Session(
                "waiting",
                outcome: null,
                idle: null,
                status: AgentStatus.AwaitingAttention,
                requests: new[] { question })));

        Assert.Equal(NotificationPriority.Yellow, state.PulseKind);
        Assert.Equal(PendingInputKind.Question, Assert.Single(state.PendingInputs).Kind);
    }

    [Fact]
    public void MultiplePendingRequestsCountOneWaitingSession()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));

        var state = tracker.Update(Snapshot(
            Now.AddMinutes(1),
            Session(
                "waiting",
                outcome: null,
                idle: null,
                status: AgentStatus.AwaitingAttention,
                requests: new[]
                {
                    new PendingRequest("per_1", PendingInputKind.Permission),
                    new PendingRequest("frm_1", PendingInputKind.Question),
                })));

        Assert.Equal(1, state.PendingSessionCount);
        Assert.Equal(2, Assert.Single(state.PendingInputs).Requests.Count);
        Assert.Equal(PendingInputKind.Question, Assert.Single(state.PendingInputs).Kind);
    }

    [Fact]
    public void VerifiedResolutionClearsYellow()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));
        var request = new PendingRequest("per_1", PendingInputKind.Permission);
        tracker.Update(Snapshot(
            Now.AddMinutes(1),
            Session(
                "waiting",
                outcome: null,
                idle: null,
                status: AgentStatus.AwaitingAttention,
                requests: new[] { request })));

        var resolved = tracker.Update(Snapshot(
            Now.AddMinutes(2),
            Session(
                "waiting",
                outcome: null,
                idle: null,
                status: AgentStatus.Idle,
                requests: Array.Empty<PendingRequest>())));

        Assert.Equal(NotificationPriority.None, resolved.Priority);
        Assert.Equal(0, resolved.PendingSessionCount);
    }

    [Fact]
    public void ViewingWithoutResolutionDoesNotClearYellow()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));
        var request = new PendingRequest("frm_1", PendingInputKind.Question);
        tracker.Update(Snapshot(
            Now.AddMinutes(1),
            Session(
                "waiting",
                outcome: null,
                idle: null,
                status: AgentStatus.AwaitingAttention,
                requests: new[] { request })));

        var viewed = tracker.Update(Snapshot(
            Now.AddMinutes(2),
            Session(
                "waiting",
                outcome: null,
                idle: null,
                viewed: Now.AddMinutes(2),
                status: AgentStatus.AwaitingAttention,
                requests: new[] { request })));

        Assert.Equal(NotificationPriority.Yellow, viewed.Priority);
        Assert.Equal(1, viewed.PendingSessionCount);
        Assert.Equal(NotificationPriority.None, viewed.PulseKind);
    }

    [Fact]
    public void YellowOverridesGreenAndClearingYellowRevealsGreenWithoutReplay()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));
        var idle = Now.AddMinutes(1);
        var request = new PendingRequest("per_1", PendingInputKind.Permission);

        var both = tracker.Update(Snapshot(
            Now.AddMinutes(1),
            Session("root", idle: idle, viewed: null),
            Session(
                "waiting-child",
                parent: "root",
                outcome: null,
                idle: null,
                status: AgentStatus.AwaitingAttention,
                requests: new[] { request })));

        Assert.Equal(NotificationPriority.Yellow, both.Priority);
        Assert.Equal(NotificationPriority.Yellow, both.PulseKind);
        Assert.Equal(1, both.UnreadCount);
        Assert.Equal(1, both.PendingSessionCount);

        var yellowCleared = tracker.Update(Snapshot(
            Now.AddMinutes(2),
            Session("root", idle: idle, viewed: null),
            Session(
                "waiting-child",
                parent: "root",
                outcome: null,
                idle: null,
                status: AgentStatus.Idle,
                requests: Array.Empty<PendingRequest>())));

        Assert.Equal(NotificationPriority.Green, yellowCleared.Priority);
        Assert.Equal(NotificationPriority.None, yellowCleared.PulseKind);
        Assert.Equal(1, yellowCleared.UnreadCount);
        Assert.Equal(both.PulseToken, yellowCleared.PulseToken);
    }

    [Fact]
    public void DisconnectedSnapshotPreservesLastKnownAlerts()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));
        var request = new PendingRequest("frm_1", PendingInputKind.Question);
        tracker.Update(Snapshot(
            Now.AddMinutes(1),
            Session("root", idle: Now.AddMinutes(1), viewed: null),
            Session(
                "waiting-child",
                parent: "root",
                outcome: null,
                idle: null,
                status: AgentStatus.AwaitingAttention,
                requests: new[] { request })));

        var disconnected = new AgentSnapshot
        {
            Sessions = Array.Empty<AgentSession>(),
            Connection = ConnectionState.Disconnected,
            ObservedAt = Now.AddMinutes(2),
            LastSuccessAt = Now.AddMinutes(1),
            Source = "Test",
            Detail = "offline",
            Coverage = Coverage(Now.AddMinutes(2), 0),
        };

        var state = tracker.Update(disconnected);

        Assert.Equal(NotificationPriority.Yellow, state.Priority);
        Assert.Equal(1, state.UnreadCount);
        Assert.Equal(1, state.PendingSessionCount);
        Assert.True(state.IsUnverified);
        Assert.Equal(NotificationPriority.None, state.PulseKind);
    }

    [Fact]
    public void RestartWithHistoricalUnreadDoesNotFlood()
    {
        var tracker = new AgentNotificationTracker();
        var state = tracker.Update(Snapshot(
            Now,
            Session("root-a", idle: Now.AddMinutes(-5), viewed: null),
            Session("root-b", idle: Now.AddHours(-2), viewed: null)));

        Assert.Equal(2, state.UnreadCount);
        Assert.Equal(NotificationPriority.None, state.PulseKind);
        Assert.Equal(0, state.PulseToken);
    }

    [Fact]
    public void MissingSessionOnACompleteSnapshotClearsGreen()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));
        tracker.Update(Snapshot(Now.AddMinutes(1), Session("root", idle: Now.AddMinutes(1), viewed: null)));

        var state = tracker.Update(Snapshot(Now.AddMinutes(2)));

        Assert.Equal(0, state.UnreadCount);
        Assert.Equal(NotificationPriority.None, state.Priority);
    }

    [Fact]
    public void UnverifiedPendingQueueRetainsYellowInsteadOfClearing()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(Snapshot(Now));
        var request = new PendingRequest("per_1", PendingInputKind.Permission);
        tracker.Update(Snapshot(
            Now.AddMinutes(1),
            Session(
                "waiting",
                outcome: null,
                idle: null,
                status: AgentStatus.AwaitingAttention,
                requests: new[] { request })));

        var state = tracker.Update(Snapshot(
            Now.AddMinutes(2),
            Session(
                "waiting",
                outcome: null,
                idle: null,
                status: AgentStatus.AwaitingAttention,
                requests: Array.Empty<PendingRequest>(),
                pendingVerified: false)));

        Assert.Equal(NotificationPriority.Yellow, state.Priority);
        Assert.Equal(1, state.PendingSessionCount);
        Assert.True(state.IsUnverified);
    }

    [Fact]
    public void PendingRequestRetainsOnlyIdentityAndKind()
    {
        var names = typeof(PendingRequest)
            .GetProperties()
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("Id", names);
        Assert.Contains("Kind", names);
        Assert.DoesNotContain(names, name =>
            name.Contains("Title", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Field", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Answer", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Resource", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Action", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Text", StringComparison.OrdinalIgnoreCase));
    }

    private static AgentSession Session(
        string id,
        string? parent = null,
        string? outcome = "succeeded",
        DateTimeOffset? idle = null,
        DateTimeOffset? viewed = null,
        DateTimeOffset? busy = null,
        AgentStatus status = AgentStatus.Completed,
        bool archived = false,
        IReadOnlyList<PendingRequest>? requests = null,
        bool pendingVerified = true,
        string project = "AgentPulse")
    {
        requests ??= Array.Empty<PendingRequest>();
        var resolvedIdle = idle ?? (outcome is null ? null : Now.AddMinutes(-1));
        var kind = requests.Any(request => request.Kind == PendingInputKind.Question)
            ? PendingInputKind.Question
            : requests.Any(request => request.Kind == PendingInputKind.Permission)
                ? PendingInputKind.Permission
                : requests.Count > 0
                    ? PendingInputKind.Form
                    : PendingInputKind.None;

        return new AgentSession
        {
            Id = id,
            ParentId = parent,
            Title = id,
            ProjectName = project,
            ProjectPath = $@"C:\synthetic\{project}",
            Status = status,
            LastActivity = resolvedIdle ?? Now.AddMinutes(-1),
            PendingInput = kind,
            PendingRequests = requests,
            PendingVerified = pendingVerified,
            IdleAt = resolvedIdle,
            ViewedAt = viewed,
            BusyAt = busy,
            Outcome = outcome,
            CompletedAt = string.Equals(outcome, "succeeded", StringComparison.OrdinalIgnoreCase)
                ? resolvedIdle
                : null,
            IsArchived = archived,
        };
    }

    private static AgentSnapshot Snapshot(DateTimeOffset now, params AgentSession[] sessions) => new()
    {
        Sessions = sessions,
        Connection = ConnectionState.Connected,
        ObservedAt = now,
        LastSuccessAt = now,
        Source = "Test",
        Coverage = Coverage(now, sessions.Length),
    };

    private static AgentSnapshotCoverage Coverage(DateTimeOffset now, int sessions) => new()
    {
        SessionScope = CoverageScope.Global,
        SessionsComplete = true,
        SessionsFetched = sessions,
        SessionPages = 1,
        SessionPageSize = 100,
        LiveStatusAvailable = true,
        AttentionScope = CoverageScope.PerSession,
        AttentionCandidates = sessions,
        AttentionChecked = sessions,
        PermissionApiAvailable = true,
        FormApiAvailable = true,
    };
}
