using AgentPulse.Core.Models;
using AgentPulse.Core.Providers;
using AgentPulse.Core.Settings;
using AgentPulse.Core.State;

namespace AgentPulse.Core.Tests;

/// <summary>
/// An authoritative AlreadyRead acknowledgement
/// must survive later truncated/stale polls instead of resurrecting the
/// unread row. These tests exercise the hub override pipeline directly.
/// </summary>
public sealed class MarkReadAcknowledgementTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Idle = Now.AddMinutes(1);

    [Fact]
    public async Task AcknowledgementOverridesStaleViewedAtAcrossRepeatedPublishes()
    {
        FakeProvider? provider = null;
        var registry = new AgentPulseHubRegistry((_, _) =>
        {
            provider = new FakeProvider();
            return provider;
        });

        await using var lease = await registry.AcquireAsync(LiveSettings());
        Assert.NotNull(provider);

        var events = new List<AgentPulseHubSnapshot>();
        lease.Changed += (_, snapshot) => events.Add(snapshot);

        // Stale poll: the completion is unread (no viewed watermark).
        provider!.Publish(Snapshot(Session("root", Idle, viewed: null)));
        Assert.Equal(1, events[^1].Notifications.UnreadCount);
        Assert.True(events[^1].Snapshot.Sessions[0].IsUnreadAlert);

        // Authoritative AlreadyRead acknowledgement for exactly that idle.
        lease.Hub.AcknowledgeViewed("root", Idle);

        var ackEvent = events[^1];
        var ackedSession = ackEvent.Snapshot.Sessions.Single();
        Assert.Equal(Idle, ackedSession.ViewedAt);
        Assert.False(ackedSession.IsUnreadAlert);
        Assert.Equal(0, ackEvent.Notifications.UnreadCount);
        Assert.Equal(Idle, lease.Hub.Current.Sessions.Single().ViewedAt);
        Assert.False(lease.Hub.Current.Sessions.Single().IsUnreadAlert);
        Assert.Equal(0, lease.Hub.Notifications.UnreadCount);

        // A later truncated poll resurrects the stale row at the provider;
        // the hub override must keep it read.
        events.Clear();
        provider.Publish(Snapshot(Session("root", Idle, viewed: null)));

        var republished = events[^1];
        Assert.Equal(Idle, republished.Snapshot.Sessions.Single().ViewedAt);
        Assert.False(republished.Snapshot.Sessions.Single().IsUnreadAlert);
        Assert.Equal(0, republished.Notifications.UnreadCount);

        // And a second stale publish still cannot resurrect it.
        provider.Publish(Snapshot(Session("root", Idle, viewed: null)));
        Assert.Equal(0, lease.Hub.Notifications.UnreadCount);
        Assert.False(lease.Hub.Current.Sessions.Single().IsUnreadAlert);
    }

    [Fact]
    public async Task NewerCompletionAfterAcknowledgementStaysUnread()
    {
        FakeProvider? provider = null;
        var registry = new AgentPulseHubRegistry((_, _) =>
        {
            provider = new FakeProvider();
            return provider;
        });

        await using var lease = await registry.AcquireAsync(LiveSettings());
        provider!.Publish(Snapshot(Session("root", Idle, viewed: null)));
        lease.Hub.AcknowledgeViewed("root", Idle);
        Assert.Equal(0, lease.Hub.Notifications.UnreadCount);

        // A genuinely newer completion (IdleAt > ack) is never suppressed.
        var newerIdle = Idle.AddMinutes(5);
        provider.Publish(Snapshot(Session("root", newerIdle, viewed: null)));

        var session = lease.Hub.Current.Sessions.Single();
        Assert.Null(session.ViewedAt);
        Assert.True(session.IsUnreadAlert);
        Assert.Equal(1, lease.Hub.Notifications.UnreadCount);
    }

    [Fact]
    public async Task AcknowledgementIsSharedAcrossLeasesOnTheSameHub()
    {
        FakeProvider? provider = null;
        var registry = new AgentPulseHubRegistry((_, _) =>
        {
            provider = new FakeProvider();
            return provider;
        });
        var settings = LiveSettings();

        await using var first = await registry.AcquireAsync(settings);
        await using var second = await registry.AcquireAsync(settings);
        Assert.Same(first.Hub, second.Hub);

        AgentPulseHubSnapshot? secondEvent = null;
        second.Changed += (_, snapshot) => secondEvent = snapshot;

        provider!.Publish(Snapshot(Session("root", Idle, viewed: null)));
        Assert.Equal(1, second.Hub.Notifications.UnreadCount);

        // Acknowledge through the first instance's hub reference; the
        // second instance must see the same override.
        first.Hub.AcknowledgeViewed("root", Idle);

        Assert.NotNull(secondEvent);
        Assert.Equal(Idle, secondEvent!.Snapshot.Sessions.Single().ViewedAt);
        Assert.Equal(0, second.Hub.Notifications.UnreadCount);
        Assert.Equal(Idle, second.Hub.Current.Sessions.Single().ViewedAt);
    }

    [Fact]
    public async Task BlankOrMinimumAcknowledgementsAreIgnoredAndDuplicatesDoNotRepublish()
    {
        FakeProvider? provider = null;
        var registry = new AgentPulseHubRegistry((_, _) =>
        {
            provider = new FakeProvider();
            return provider;
        });

        await using var lease = await registry.AcquireAsync(LiveSettings());
        provider!.Publish(Snapshot(Session("root", Idle, viewed: null)));

        var publishCount = 0;
        lease.Changed += (_, _) => publishCount++;

        lease.Hub.AcknowledgeViewed(" ", Idle);
        lease.Hub.AcknowledgeViewed("root", DateTimeOffset.MinValue);
        Assert.Equal(0, publishCount);
        Assert.Equal(1, lease.Hub.Notifications.UnreadCount);

        lease.Hub.AcknowledgeViewed("root", Idle);
        Assert.Equal(1, publishCount);
        Assert.Equal(0, lease.Hub.Notifications.UnreadCount);

        // Same watermark again (and a lower one): no new max, no churn.
        lease.Hub.AcknowledgeViewed("root", Idle);
        lease.Hub.AcknowledgeViewed("root", Idle.AddMinutes(-1));
        Assert.Equal(1, publishCount);
        Assert.Equal(Idle, lease.Hub.Current.Sessions.Single().ViewedAt);
    }

    [Fact]
    public async Task BulkAlreadyReadCarriesAcknowledgementAndHubApplicationClearsUnreadAcrossPublishes()
    {
        // Bulk service: an AlreadyRead per-session result must surface its
        // authoritative acknowledged idle on the BulkSessionResult row.
        var discovery = new UnreadDiscoveryResult
        {
            Candidates = new[] { new UnreadSessionCandidate("root", Idle, "Project", @"C:\work\Project") },
            Succeeded = true,
            SessionsScanned = 1,
            PagesScanned = 1,
            Projects = 1,
            IsComplete = true,
            ActiveStatusAvailable = true,
        };
        var fake = new FakeMarkReadService((sessionId, _) => new SessionMarkReadResult(
            SessionMarkReadStatus.AlreadyRead,
            "This completion is already marked read.",
            sessionId,
            Idle));
        var bulk = new BulkMarkReadService(fake, new SessionOperationCoordinator(), maxConcurrency: 1);

        var bulkResult = await bulk.MarkAllAsync(discovery);

        Assert.True(bulkResult.Started);
        Assert.Equal(1, bulkResult.AlreadyRead);
        var row = bulkResult.Results.Single();
        Assert.Equal(SessionMarkReadStatus.AlreadyRead, row.Status);
        Assert.Equal(Idle, row.AcknowledgedIdle);

        // Plugin-equivalent hub application (the WinUI plugin cannot be
        // exercised from Core.Tests; it applies the same loop before refresh).
        FakeProvider? provider = null;
        var registry = new AgentPulseHubRegistry((_, _) =>
        {
            provider = new FakeProvider();
            return provider;
        });
        await using var lease = await registry.AcquireAsync(LiveSettings());
        provider!.Publish(Snapshot(Session("root", Idle, viewed: null)));
        Assert.Equal(1, lease.Hub.Notifications.UnreadCount);

        foreach (var item in bulkResult.Results)
        {
            if (item.AcknowledgedIdle is { } ack
                && item.Status is SessionMarkReadStatus.Marked
                    or SessionMarkReadStatus.MarkedWithNewerActivity
                    or SessionMarkReadStatus.AlreadyRead)
            {
                lease.Hub.AcknowledgeViewed(item.SessionId, ack);
            }
        }

        Assert.Equal(0, lease.Hub.Notifications.UnreadCount);

        // A subsequent stale poll must not resurrect the row.
        provider.Publish(Snapshot(Session("root", Idle, viewed: null)));
        Assert.Equal(0, lease.Hub.Notifications.UnreadCount);
        Assert.False(lease.Hub.Current.Sessions.Single().IsUnreadAlert);
    }

    private static AgentPulseSettings LiveSettings() => new()
    {
        Provider = ActivityProviderKind.OpenCodeCli,
        OpenCodeCliPath = @"C:\opencode.cmd",
        RefreshSeconds = 60,
    };

    private static AgentSession Session(string id, DateTimeOffset? idle, DateTimeOffset? viewed) => new()
    {
        Id = id,
        Title = id,
        ProjectName = "AgentPulse",
        ProjectPath = @"C:\synthetic\AgentPulse",
        Status = AgentStatus.Completed,
        LastActivity = idle ?? Now,
        IdleAt = idle,
        ViewedAt = viewed,
        Outcome = "succeeded",
        CompletedAt = idle,
    };

    private static AgentSnapshot Snapshot(params AgentSession[] sessions) => new()
    {
        Sessions = sessions,
        Connection = ConnectionState.Connected,
        ObservedAt = Now,
        LastSuccessAt = Now,
        Source = "Test",
        Coverage = new AgentSnapshotCoverage
        {
            SessionScope = CoverageScope.Global,
            SessionsComplete = true,
            SessionsFetched = sessions.Length,
            SessionPages = 1,
            SessionPageSize = 100,
            LiveStatusAvailable = true,
            AttentionScope = CoverageScope.PerSession,
            AttentionCandidates = sessions.Length,
            AttentionChecked = sessions.Length,
            PermissionApiAvailable = true,
            FormApiAvailable = true,
        },
    };

    private sealed class FakeProvider : IActivityProvider
    {
        private AgentSnapshot? _current;

        public string Source => "Fake";

        public bool SupportsEventStream => false;

        public AgentSnapshot? Current => _current;

        public event EventHandler<AgentSnapshot>? SnapshotChanged;

        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            Publish(Snapshot());
            return Task.CompletedTask;
        }

        public Task<AgentSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
        {
            var snapshot = _current ?? Snapshot();
            Publish(snapshot);
            return Task.FromResult(snapshot);
        }

        public Task StopAsync() => Task.CompletedTask;

        public void SetActive(bool active)
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public void Publish(AgentSnapshot snapshot)
        {
            _current = snapshot;
            SnapshotChanged?.Invoke(this, snapshot);
        }
    }

    private sealed class FakeMarkReadService : ISessionMarkReadService
    {
        private readonly Func<string, DateTimeOffset, SessionMarkReadResult> _handler;

        public FakeMarkReadService(Func<string, DateTimeOffset, SessionMarkReadResult> handler)
        {
            _handler = handler;
        }

        public Task<SessionMarkReadResult> MarkReadAsync(
            string sessionId,
            DateTimeOffset observedIdle,
            CancellationToken cancellationToken = default) =>
            MarkReadForBulkAsync(sessionId, observedIdle, cancellationToken);

        public Task<SessionMarkReadResult> MarkReadForBulkAsync(
            string sessionId,
            DateTimeOffset observedIdle,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_handler(sessionId, observedIdle));
    }
}
