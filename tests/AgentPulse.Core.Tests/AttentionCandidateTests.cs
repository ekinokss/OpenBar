using System.Collections.Concurrent;
using AgentPulse.Core.Models;
using AgentPulse.Core.Providers.OpenCode;

namespace AgentPulse.Core.Tests;

public sealed class AttentionCandidateTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SelectorMergesDeduplicatesAndPrioritizesSources()
    {
        var sessions = new[]
        {
            Summary("active", null, "succeeded", Now.AddMinutes(-1)),
            Summary("child", "active", outcome: null, Now.AddMinutes(-2)),
            Summary("known", null, "succeeded", Now.AddHours(-2)),
            Summary("failed", null, "failed", Now.AddMinutes(-3)),
            Summary("old", null, "succeeded", Now.AddHours(-2)),
            Summary("active", null, "succeeded", Now.AddMinutes(-1)),
        };

        var selection = OpenCodeAttentionCandidateSelector.Select(
            sessions,
            activeIds: new[] { "active" },
            knownPendingIds: new[] { "known" },
            firstRefresh: false,
            now: Now,
            permissionAdmissionAllowed: false);

        Assert.Equal(
            new[] { "active", "known", "child" },
            selection.Candidates.Select(candidate => candidate.SessionId));
        Assert.Equal(0, selection.Skipped);
        Assert.DoesNotContain(selection.Candidates, candidate => candidate.SessionId == "failed");
        Assert.DoesNotContain(selection.Candidates, candidate => candidate.SessionId == "old");
    }

    [Fact]
    public void SelectorCapsCandidatesWithoutDuplicatingIds()
    {
        var sessions = Enumerable.Range(0, 40)
            .Select(index => Summary(
                "ses_" + index,
                null,
                "succeeded",
                Now.AddSeconds(-index)))
            .ToList();

        var selection = OpenCodeAttentionCandidateSelector.Select(
            sessions,
            activeIds: Array.Empty<string>(),
            knownPendingIds: Array.Empty<string>(),
            firstRefresh: true,
            now: Now,
            permissionAdmissionAllowed: false);

        Assert.Equal(OpenCodeAttentionCandidateSelector.MaxCandidates, selection.Candidates.Count);
        Assert.Equal(16, selection.Skipped);
        Assert.Equal(
            selection.Candidates.Count,
            selection.Candidates.Select(candidate => candidate.SessionId).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void PendingSubagentAddsItsParentAsContext()
    {
        var sessions = new[]
        {
            Summary("parent", null, "succeeded", Now.AddHours(-5)),
            Summary("child", "parent", outcome: null, Now.AddMinutes(-1)),
        };

        var selection = OpenCodeAttentionCandidateSelector.Select(
            sessions,
            activeIds: new[] { "child" },
            knownPendingIds: Array.Empty<string>(),
            firstRefresh: false,
            now: Now,
            permissionAdmissionAllowed: false);

        Assert.Contains(selection.Candidates, candidate => candidate.SessionId == "parent");
        Assert.Contains(selection.Candidates, candidate => candidate.SessionId == "child");
    }

    [Fact]
    public void KnownPendingParentAddsItsDirectChildren()
    {
        var sessions = new[]
        {
            Summary("parent", null, "succeeded", Now.AddHours(-5)),
            Summary("child", "parent", "succeeded", Now.AddHours(-4)),
        };

        var selection = OpenCodeAttentionCandidateSelector.Select(
            sessions,
            activeIds: Array.Empty<string>(),
            knownPendingIds: new[] { "parent" },
            firstRefresh: false,
            now: Now,
            permissionAdmissionAllowed: false);

        Assert.Contains(selection.Candidates, candidate => candidate.SessionId == "child");
    }

    [Fact]
    public async Task MonitorTreatsSessionNotFoundAsResolved()
    {
        var monitor = new OpenCodeAttentionMonitor();
        var sessions = new[] { Summary("ses_wait", null, outcome: null, Now.AddMinutes(-1)) };
        var selection = monitor.SelectCandidates(sessions, new[] { "ses_wait" }, Now);

        var runner = new FakeRunner
        {
            ["/api/session/ses_wait/permission"] = SampleData.PermissionPendingJson,
        };
        var first = await monitor.QueryAsync(
            selection,
            runner,
            Now,
            TimeSpan.Zero,
            CancellationToken.None);
        Assert.Equal(PendingInputKind.Permission, Assert.Single(first.Pending).Value);

        var secondSelection = monitor.SelectCandidates(sessions, new[] { "ses_wait" }, Now.AddMinutes(1));
        runner.Failure = endpoint => new OpenCodeCommandException(endpoint, 1, "SessionNotFoundError");
        var second = await monitor.QueryAsync(
            secondSelection,
            runner,
            Now.AddMinutes(1),
            TimeSpan.Zero,
            CancellationToken.None);

        Assert.Empty(second.Pending);
        Assert.Equal(1, second.Checked);
        Assert.Equal(0, second.FailedSessions);
        Assert.Empty(monitor.KnownPendingIds);
    }

    [Fact]
    public async Task MonitorNegativeCacheSuppressesAnImmediateDuplicatePass()
    {
        var monitor = new OpenCodeAttentionMonitor();
        var sessions = new[] { Summary("ses_active", null, outcome: null, Now.AddMinutes(-1)) };
        var runner = new FakeRunner();

        var firstSelection = monitor.SelectCandidates(sessions, new[] { "ses_active" }, Now);
        await monitor.QueryAsync(firstSelection, runner, Now, TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.Equal(2, runner.Calls.Count);

        var secondSelection = monitor.SelectCandidates(sessions, new[] { "ses_active" }, Now.AddSeconds(5));
        var second = await monitor.QueryAsync(
            secondSelection,
            runner,
            Now.AddSeconds(5),
            TimeSpan.FromSeconds(30),
            CancellationToken.None);

        Assert.Equal(2, runner.Calls.Count);
        Assert.Equal(1, second.Cached);
        Assert.Equal(1, second.Checked);
    }

    [Fact]
    public async Task MonitorBacksOffAfterConsecutiveTotalFailures()
    {
        var monitor = new OpenCodeAttentionMonitor();
        var sessions = new[] { Summary("ses_active", null, outcome: null, Now.AddMinutes(-1)) };
        var runner = new FakeRunner
        {
            Failure = endpoint => new OpenCodeCommandException(endpoint, 2),
        };

        var firstSelection = monitor.SelectCandidates(sessions, new[] { "ses_active" }, Now);
        var first = await monitor.QueryAsync(
            firstSelection, runner, Now, TimeSpan.Zero, CancellationToken.None);
        Assert.True(first.TotalFailure);

        var secondSelection = monitor.SelectCandidates(sessions, new[] { "ses_active" }, Now.AddMinutes(1));
        var second = await monitor.QueryAsync(
            secondSelection, runner, Now.AddMinutes(1), TimeSpan.Zero, CancellationToken.None);
        Assert.True(second.TotalFailure);

        var callsAfterTwoFailures = runner.Calls.Count;
        var duringBackoff = Now.AddMinutes(1).AddSeconds(10);
        var thirdSelection = monitor.SelectCandidates(sessions, new[] { "ses_active" }, duringBackoff);
        var third = await monitor.QueryAsync(
            thirdSelection, runner, duringBackoff, TimeSpan.Zero, CancellationToken.None);

        Assert.Equal(callsAfterTwoFailures, runner.Calls.Count);
        Assert.True(third.TotalFailure);
        Assert.Equal(1, third.Skipped);
    }

    [Fact]
    public async Task MonitorReportsPartialFailureWithoutDroppingVerifiedState()
    {
        var monitor = new OpenCodeAttentionMonitor();
        var sessions = new[]
        {
            Summary("ses_wait", null, outcome: null, Now.AddMinutes(-1)),
            Summary("ses_ok", null, outcome: null, Now.AddMinutes(-2)),
        };
        var runner = new FakeRunner
        {
            ["/api/session/ses_wait/permission"] = SampleData.PermissionPendingJson,
            Failure = endpoint => endpoint == "/api/session/ses_ok/form"
                ? new OpenCodeCommandException(endpoint, 3)
                : null,
        };

        var selection = monitor.SelectCandidates(sessions, new[] { "ses_wait", "ses_ok" }, Now);
        var result = await monitor.QueryAsync(
            selection, runner, Now, TimeSpan.Zero, CancellationToken.None);

        Assert.True(result.Checked >= 1);
        Assert.True(result.FailedSessions >= 1);
        Assert.True(result.TotalFailure == false);
        Assert.Equal(PendingInputKind.Permission, result.Pending["ses_wait"]);
    }

    private static OpenCodeSessionSummary Summary(
        string id,
        string? parentId,
        string? outcome,
        DateTimeOffset lastActivity) => new(
        id,
        parentId,
        id,
        @"C:\synthetic\Test",
        outcome,
        lastActivity,
        IsArchived: false);

    private sealed class FakeRunner : IOpenCodeCommandRunner
    {
        private readonly Dictionary<string, string> _responses = new(StringComparer.Ordinal);
        private readonly ConcurrentQueue<string> _calls = new();

        public IReadOnlyList<string> Calls => _calls.ToArray();

        public Func<string, Exception?>? Failure { get; set; }

        public string this[string endpoint]
        {
            set => _responses[endpoint] = value;
        }

        public Task<string> RunAsync(string endpoint, CancellationToken cancellationToken)
        {
            _calls.Enqueue(endpoint);
            var failure = Failure?.Invoke(endpoint);
            if (failure is not null)
            {
                return Task.FromException<string>(failure);
            }

            if (_responses.TryGetValue(endpoint, out var response))
            {
                return Task.FromResult(response);
            }

            return Task.FromResult("{\"data\":[]}");
        }
    }
}
