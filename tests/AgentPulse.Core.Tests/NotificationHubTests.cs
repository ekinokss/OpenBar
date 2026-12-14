using AgentPulse.Core.Models;
using AgentPulse.Core.Providers;
using AgentPulse.Core.Settings;

namespace AgentPulse.Core.Tests;

public sealed class NotificationHubTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CompatibleInstancesShareOneFeed()
    {
        var created = 0;
        var registry = new AgentPulseHubRegistry((_, _) =>
        {
            created++;
            return new FakeProvider();
        });
        var settings = LiveSettings();

        await using var first = await registry.AcquireAsync(settings);
        await using var second = await registry.AcquireAsync(settings);

        Assert.Same(first.Hub, second.Hub);
        Assert.Equal(1, created);
        Assert.Equal(1, registry.HubCount);
    }

    [Fact]
    public async Task IncompatibleConfigurationsUseSeparateFeeds()
    {
        var registry = new AgentPulseHubRegistry((_, _) => new FakeProvider());

        await using var first = await registry.AcquireAsync(LiveSettings(@"C:\opencode-a.cmd"));
        await using var second = await registry.AcquireAsync(LiveSettings(@"C:\opencode-b.cmd"));

        Assert.NotSame(first.Hub, second.Hub);
        Assert.Equal(2, registry.HubCount);
    }

    [Fact]
    public async Task MockAndLiveStateNeverShareAFeed()
    {
        var registry = new AgentPulseHubRegistry((_, _) => new FakeProvider());

        await using var live = await registry.AcquireAsync(LiveSettings());
        await using var mock = await registry.AcquireAsync(new AgentPulseSettings
        {
            Provider = ActivityProviderKind.Mock,
            MockScenario = MockScenario.Attention,
            RefreshSeconds = 60,
        });

        Assert.NotSame(live.Hub, mock.Hub);
        Assert.NotEqual(live.Hub.Key, mock.Hub.Key);
        Assert.Equal(2, registry.HubCount);
    }

    [Fact]
    public async Task LastLeaseDisposalStopsTheSharedProvider()
    {
        FakeProvider? provider = null;
        var registry = new AgentPulseHubRegistry((_, _) =>
        {
            provider = new FakeProvider();
            return provider;
        });
        var settings = LiveSettings();

        var first = await registry.AcquireAsync(settings);
        var second = await registry.AcquireAsync(settings);

        await first.DisposeAsync();
        Assert.NotNull(provider);
        Assert.False(provider!.Disposed);
        Assert.Equal(1, registry.HubCount);

        await second.DisposeAsync();
        Assert.True(provider.Disposed);
        Assert.Equal(0, registry.HubCount);
    }

    [Fact]
    public async Task TwoInstancesReceiveTheSameSinglePulse()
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

        AgentPulseHubSnapshot? firstEvent = null;
        AgentPulseHubSnapshot? secondEvent = null;
        first.Changed += (_, snapshot) => firstEvent = snapshot;
        second.Changed += (_, snapshot) => secondEvent = snapshot;

        provider!.Publish(Snapshot(
            Now.AddMinutes(1),
            Session("root", idle: Now.AddMinutes(1), viewed: null)));

        Assert.NotNull(firstEvent);
        Assert.NotNull(secondEvent);
        Assert.Equal(NotificationPriority.Green, firstEvent!.Notifications.PulseKind);
        Assert.Equal(firstEvent.Notifications.PulseToken, secondEvent!.Notifications.PulseToken);
        Assert.Equal(1, firstEvent.Notifications.UnreadCount);
        Assert.Equal(1, secondEvent.Notifications.UnreadCount);
    }

    [Fact]
    public async Task SharedFeedNeverPausesPollingForAHiddenPreview()
    {
        FakeProvider? provider = null;
        var registry = new AgentPulseHubRegistry((_, _) =>
        {
            provider = new FakeProvider();
            return provider;
        });

        await using var lease = await registry.AcquireAsync(LiveSettings());

        Assert.NotNull(provider);
        Assert.True(provider!.Started);
        Assert.DoesNotContain(false, provider.ActiveCalls);
    }

    private static AgentPulseSettings LiveSettings(string cli = @"C:\opencode.cmd") => new()
    {
        Provider = ActivityProviderKind.OpenCodeCli,
        OpenCodeCliPath = cli,
        RefreshSeconds = 60,
    };

    private static AgentSession Session(
        string id,
        DateTimeOffset? idle,
        DateTimeOffset? viewed) => new()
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

    private static AgentSnapshot Snapshot(DateTimeOffset now, params AgentSession[] sessions) => new()
    {
        Sessions = sessions,
        Connection = ConnectionState.Connected,
        ObservedAt = now,
        LastSuccessAt = now,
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

        public bool Started { get; private set; }

        public bool Disposed { get; private set; }

        public List<bool> ActiveCalls { get; } = new();

        public event EventHandler<AgentSnapshot>? SnapshotChanged;

        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            Started = true;
            Publish(Snapshot(Now));
            return Task.CompletedTask;
        }

        public Task<AgentSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
        {
            var snapshot = _current ?? Snapshot(Now);
            Publish(snapshot);
            return Task.FromResult(snapshot);
        }

        public Task StopAsync()
        {
            Started = false;
            return Task.CompletedTask;
        }

        public void SetActive(bool active)
        {
            ActiveCalls.Add(active);
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }

        public void Publish(AgentSnapshot snapshot)
        {
            _current = snapshot;
            SnapshotChanged?.Invoke(this, snapshot);
        }
    }
}
