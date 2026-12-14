using AgentPulse.Core.Models;
using AgentPulse.Core.Providers;
using AgentPulse.Core.Providers.OpenCode;
using AgentPulse.Core.State;

namespace AgentPulse.Core.Tests;

public sealed class TemporarySessionRegressionTests
{
    private static readonly DateTimeOffset Idle = DateTimeOffset.FromUnixTimeMilliseconds(1800000000000);
    private static readonly AgentSession Temporary = new()
    {
        Id = "ses_temp_gone",
        Title = "Temporary conversation",
        LastActivity = Idle,
        IdleAt = Idle,
        CompletedAt = Idle,
        Outcome = "succeeded",
        Status = AgentStatus.Completed,
    };

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void OnlyIncompleteListingsCarryPreviouslyUnreadSessions(bool complete, bool expectedCarried)
    {
        var snapshot = OpenCodeSnapshotMapper.Map(
            new[] { "{\"data\":[]}" },
            "{\"data\":{}}",
            new OpenCodeMapContext
            {
                Now = Idle.AddSeconds(5),
                SessionsComplete = complete,
                SessionsTruncated = !complete,
                CarriedSessions = new[] { Temporary },
            });

        Assert.Equal(expectedCarried, snapshot.Sessions.Any(session => session.Id == Temporary.Id));
    }

    [Fact]
    public async Task ConfirmedMissingSessionIsDismissedAcrossIncompleteRefreshes()
    {
        var initial = Snapshot(Temporary);
        var provider = new FakeProvider(initial);
        await using var hub = new AgentPulseHub("temp-test", provider);
        await hub.StartAsync();

        Assert.Contains(hub.Current.Sessions, session => session.Id == Temporary.Id);
        Assert.Single(hub.Notifications.UnreadCompletions);

        hub.DismissMissingSession(Temporary.Id);
        Assert.DoesNotContain(hub.Current.Sessions, session => session.Id == Temporary.Id);
        Assert.Empty(hub.Notifications.UnreadCompletions);

        // A later partial poll may carry stale metadata from its cache.
        provider.Next = Snapshot(Temporary) with
        {
            Coverage = new AgentSnapshotCoverage
            {
                SessionsComplete = false,
                SessionsTruncated = true,
            },
        };
        await hub.RefreshAsync();
        Assert.DoesNotContain(hub.Current.Sessions, session => session.Id == Temporary.Id);
        Assert.Empty(hub.Notifications.UnreadCompletions);
    }

    [Fact]
    public void SessionNotFoundRequestsRefreshWithoutPretendingToWriteViewedState()
    {
        var result = new SessionMarkReadResult(
            SessionMarkReadStatus.SessionNotFound,
            "No longer exists",
            Temporary.Id);
        Assert.True(result.ShouldRefresh);
        Assert.False(result.IsVerified);
    }

    private static AgentSnapshot Snapshot(params AgentSession[] sessions) => new()
    {
        Sessions = sessions,
        Connection = ConnectionState.Connected,
        ObservedAt = Idle.AddMinutes(1),
        LastSuccessAt = Idle.AddMinutes(1),
        Coverage = new AgentSnapshotCoverage
        {
            SessionsComplete = true,
            SessionScope = CoverageScope.Global,
        },
    };

    private sealed class FakeProvider : ActivityProviderBase
    {
        public FakeProvider(AgentSnapshot initial) : base(TimeSpan.FromHours(1), "test")
        {
            Next = initial;
        }

        public AgentSnapshot Next { get; set; }

        protected override Task<AgentSnapshot> FetchAsync(CancellationToken cancellationToken)
            => Task.FromResult(Next);
    }
}
