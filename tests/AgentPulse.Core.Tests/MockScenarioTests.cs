using AgentPulse.Core.Models;
using AgentPulse.Core.Providers;
using AgentPulse.Core.Settings;
using AgentPulse.Core.State;

namespace AgentPulse.Core.Tests;

public sealed class MockScenarioTests
{
    [Theory]
    [InlineData(MockScenario.Empty, 0, 0, 0, 0, 0, 0, 0, false, false)]
    [InlineData(MockScenario.SingleRunning, 1, 1, 0, 0, 0, 0, 0, false, false)]
    [InlineData(MockScenario.MultipleRunning, 3, 3, 0, 0, 0, 0, 0, false, false)]
    [InlineData(MockScenario.ParentChild, 3, 2, 0, 0, 1, 0, 0, false, false)]
    [InlineData(MockScenario.Attention, 2, 1, 1, 0, 0, 0, 0, false, false)]
    [InlineData(MockScenario.Failed, 2, 0, 0, 1, 0, 0, 0, false, false)]
    [InlineData(MockScenario.Completed, 2, 0, 0, 0, 0, 2, 0, false, false)]
    [InlineData(MockScenario.Offline, 0, 0, 0, 0, 0, 0, 0, true, false)]
    [InlineData(MockScenario.Stale, 2, 1, 1, 0, 0, 0, 0, false, true)]
    public async Task FixedScenarioProducesExpectedState(
        MockScenario scenario,
        int sessions,
        int active,
        int attention,
        int failed,
        int idle,
        int completed,
        int unknown,
        bool disconnected,
        bool stale)
    {
        await using var provider = new MockActivityProvider(TimeSpan.FromMinutes(5), scenario: scenario);
        var snapshot = await provider.RefreshAsync();

        Assert.Equal(sessions, snapshot.Sessions.Count);

        var state = AgentPulseStateBuilder.Build(
            snapshot,
            new AgentPulseSettings { ShowIdleSessions = true, StaleAfterSeconds = 90 },
            DateTimeOffset.UtcNow);

        Assert.Equal(active, state.ActiveCount);
        Assert.Equal(attention, state.AttentionCount);
        Assert.Equal(failed, state.FailedCount);
        Assert.Equal(idle, state.IdleCount);
        Assert.Equal(completed, state.CompletedCount);
        Assert.Equal(unknown, state.UnknownCount);
        Assert.Equal(disconnected, state.IsDisconnected);
        Assert.Equal(stale, state.IsStale);

        if (disconnected)
        {
            Assert.False(state.AttentionAvailable);
            Assert.Equal(CoverageScope.Unknown, state.Coverage.AttentionScope);
            Assert.Equal(CoverageScope.Unknown, snapshot.Coverage.SessionScope);
            Assert.False(snapshot.Coverage.SessionsComplete);
            Assert.False(state.Coverage.LiveStatusAvailable);
        }
        else
        {
            Assert.True(state.AttentionAvailable);
            Assert.Equal(CoverageScope.Global, state.Coverage.AttentionScope);
            Assert.Equal(CoverageScope.Global, snapshot.Coverage.SessionScope);
            Assert.True(snapshot.Coverage.SessionsComplete);
        }
    }

    [Fact]
    public async Task CompletedScenarioProducesRecentFinishedCount()
    {
        await using var provider = new MockActivityProvider(
            TimeSpan.FromMinutes(5),
            scenario: MockScenario.Completed);
        var snapshot = await provider.RefreshAsync();
        var state = AgentPulseStateBuilder.Build(
            snapshot,
            new AgentPulseSettings { ShowIdleSessions = true, StaleAfterSeconds = 90 },
            DateTimeOffset.UtcNow);

        Assert.Equal(2, state.CompletedCount);
        Assert.Equal(2, state.FinishedCount);
        Assert.Equal(0, state.ActiveCount);
        Assert.Equal(0, state.AttentionCount);
    }

    [Fact]
    public async Task AttentionScenarioCountsOnlyTheWaitingSessionAsNeedsYou()
    {
        await using var provider = new MockActivityProvider(
            TimeSpan.FromMinutes(5),
            scenario: MockScenario.Attention);
        var snapshot = await provider.RefreshAsync();
        var state = AgentPulseStateBuilder.Build(
            snapshot,
            new AgentPulseSettings { ShowIdleSessions = true, StaleAfterSeconds = 90 },
            DateTimeOffset.UtcNow);

        Assert.Equal(1, state.ActiveCount);
        Assert.Equal(1, state.AttentionCount);
        Assert.Equal(PendingInputKind.Question,
            Assert.Single(state.Groups.SelectMany(group => new[] { group.Root }.Concat(group.Children.Select(row => row.Session))),
                session => session.NeedsAttention).PendingInput);
    }

    [Fact]
    public async Task AutoScenarioCyclesDeterministicallyOnRefresh()
    {
        await using var provider = new MockActivityProvider(
            TimeSpan.FromMinutes(5),
            scenario: MockScenario.Auto);

        var expected = new[]
        {
            (Sessions: 0, Active: 0, Completed: 0, Disconnected: false, Stale: false), // Empty
            (Sessions: 1, Active: 1, Completed: 0, Disconnected: false, Stale: false), // Single
            (Sessions: 3, Active: 3, Completed: 0, Disconnected: false, Stale: false), // Multiple
            (Sessions: 3, Active: 2, Completed: 0, Disconnected: false, Stale: false), // Parent + child
            (Sessions: 2, Active: 1, Completed: 0, Disconnected: false, Stale: false), // Attention
            (Sessions: 2, Active: 0, Completed: 0, Disconnected: false, Stale: false), // Failed
            (Sessions: 2, Active: 0, Completed: 2, Disconnected: false, Stale: false), // Completed
            (Sessions: 0, Active: 0, Completed: 0, Disconnected: true, Stale: false),  // Offline
            (Sessions: 2, Active: 1, Completed: 0, Disconnected: false, Stale: true),  // Stale
            (Sessions: 0, Active: 0, Completed: 0, Disconnected: false, Stale: false), // Empty again
        };

        for (var index = 0; index < expected.Length; index++)
        {
            var snapshot = await provider.RefreshAsync();
            var state = AgentPulseStateBuilder.Build(
                snapshot,
                new AgentPulseSettings { ShowIdleSessions = true, StaleAfterSeconds = 90 },
                DateTimeOffset.UtcNow);

            Assert.Equal(expected[index].Sessions, snapshot.Sessions.Count);
            Assert.Equal(expected[index].Active, state.ActiveCount);
            Assert.Equal(expected[index].Completed, state.CompletedCount);
            Assert.Equal(expected[index].Disconnected, state.IsDisconnected);
            Assert.Equal(expected[index].Stale, state.IsStale);
        }
    }
}

