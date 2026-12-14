using AgentPulse.Core.State;

namespace AgentPulse.Core.Tests;

public sealed class BulkMarkReadServiceTests
{
    private static readonly DateTimeOffset BaseIdle =
        DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);

    [Fact]
    public async Task CountsEveryOutcomeAndWritesTheDiscoveryWatermarks()
    {
        var discovery = Discovery(("a", 0), ("b", 1), ("c", 2), ("d", 3));
        var fake = new FakeMarkReadService((sessionId, _) => sessionId switch
        {
            "a" => Result(sessionId, SessionMarkReadStatus.Marked),
            "b" => Result(sessionId, SessionMarkReadStatus.AlreadyRead),
            "c" => Result(sessionId, SessionMarkReadStatus.StaleCompletion),
            _ => Result(sessionId, SessionMarkReadStatus.WriteFailed),
        });
        var service = new BulkMarkReadService(fake, new SessionOperationCoordinator(), maxConcurrency: 1);

        var result = await service.MarkAllAsync(discovery);

        Assert.True(result.Started);
        Assert.False(result.Cancelled);
        Assert.Equal(4, result.Total);
        Assert.Equal(4, result.Processed);
        Assert.Equal(1, result.Marked);
        Assert.Equal(1, result.AlreadyRead);
        Assert.Equal(1, result.SkippedNewer);
        Assert.Equal(1, result.Failed);
        Assert.Equal(0, result.Remaining);
        Assert.Equal(4, result.Results.Count);
        Assert.Equal(
            discovery.Candidates.Select(candidate => candidate.Idle).OrderBy(value => value).ToArray(),
            fake.Calls.Select(call => call.Idle).OrderBy(value => value).ToArray());
    }

    [Fact]
    public async Task MarkedWithNewerActivityCountsAsMarkedButKeepsTheQualification()
    {
        var discovery = Discovery(("a", 0));
        var fake = new FakeMarkReadService((sessionId, _) =>
            Result(sessionId, SessionMarkReadStatus.MarkedWithNewerActivity));
        var service = new BulkMarkReadService(fake, new SessionOperationCoordinator());

        var result = await service.MarkAllAsync(discovery);

        Assert.Equal(1, result.Marked);
        Assert.Equal(0, result.SkippedNewer);
        Assert.Contains("Marked 1 of 1", result.Message);
    }

    [Fact]
    public async Task AcknowledgedIdleIsCarriedFromEachPerSessionResult()
    {
        var discovery = Discovery(("a", 0), ("b", 1), ("c", 2), ("d", 3));
        var fake = new FakeMarkReadService((sessionId, idle) => sessionId switch
        {
            "a" => Result(sessionId, SessionMarkReadStatus.Marked, idle),
            "b" => Result(sessionId, SessionMarkReadStatus.AlreadyRead, idle),
            "c" => Result(sessionId, SessionMarkReadStatus.MarkedWithNewerActivity, idle),
            _ => Result(sessionId, SessionMarkReadStatus.WriteFailed),
        });
        var service = new BulkMarkReadService(fake, new SessionOperationCoordinator(), maxConcurrency: 1);

        var result = await service.MarkAllAsync(discovery);

        Assert.True(result.Started);
        Assert.Equal(4, result.Results.Count);
        var byId = result.Results.ToDictionary(row => row.SessionId);
        Assert.Equal(BaseIdle, byId["a"].AcknowledgedIdle);
        Assert.Equal(BaseIdle.AddMilliseconds(1), byId["b"].AcknowledgedIdle);
        Assert.Equal(BaseIdle.AddMilliseconds(2), byId["c"].AcknowledgedIdle);
        Assert.Null(byId["d"].AcknowledgedIdle);
        // Positional members are unchanged.
        Assert.Equal(BaseIdle.AddMilliseconds(1), byId["b"].Idle);
        Assert.Equal(SessionMarkReadStatus.AlreadyRead, byId["b"].Status);
    }

    [Fact]
    public async Task PartialDiscoveryNeverClaimsGlobalCompletion()
    {
        var discovery = Discovery(("a", 0), ("b", 1)) with
        {
            IsComplete = false,
            StopReason = "page limit (50)",
        };
        var fake = new FakeMarkReadService((sessionId, _) =>
            Result(sessionId, SessionMarkReadStatus.Marked));
        var service = new BulkMarkReadService(fake, new SessionOperationCoordinator(), maxConcurrency: 1);

        var result = await service.MarkAllAsync(discovery);

        Assert.False(result.CoverageComplete);
        Assert.Contains("coverage was incomplete", result.Message);
        Assert.Contains("additional unread completions may remain", result.Message);
        Assert.Equal(2, result.Marked);
    }

    [Fact]
    public async Task CancellationStopsBeforeTheNextSessionAndReportsRemaining()
    {
        var discovery = Discovery(("a", 0), ("b", 1), ("c", 2));
        using var cts = new CancellationTokenSource();
        var fake = new FakeMarkReadService((sessionId, _) =>
        {
            cts.Cancel();
            return Result(sessionId, SessionMarkReadStatus.Marked);
        });
        var service = new BulkMarkReadService(fake, new SessionOperationCoordinator(), maxConcurrency: 1);

        var result = await service.MarkAllAsync(discovery, cancellationToken: cts.Token);

        Assert.True(result.Cancelled);
        Assert.Equal(1, result.Processed);
        Assert.Equal(1, result.Marked);
        Assert.Equal(2, result.Remaining);
        Assert.Contains("Cancelled after 1 of 3", result.Message);
        Assert.Contains("not rolled back", result.Message);
    }

    [Fact]
    public async Task DuplicateBulkOperationIsRejected()
    {
        var discovery = Discovery(("a", 0), ("b", 1));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new FakeMarkReadService(async (sessionId, _) =>
        {
            entered.TrySetResult();
            await gate.Task;
            return Result(sessionId, SessionMarkReadStatus.Marked);
        });
        var coordinator = new SessionOperationCoordinator();
        var service = new BulkMarkReadService(fake, coordinator, maxConcurrency: 1);

        var first = service.MarkAllAsync(discovery);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = await service.MarkAllAsync(discovery);
        gate.SetResult();
        var firstResult = await first;

        Assert.True(firstResult.Started);
        Assert.False(second.Started);
        Assert.Contains("Another bulk", second.Message);
        Assert.Equal(2, fake.Calls.Count);
    }

    [Fact]
    public async Task IndividualInFlightOperationBlocksBulk()
    {
        var discovery = Discovery(("a", 0));
        var coordinator = new SessionOperationCoordinator();
        Assert.True(coordinator.TryEnterIndividual("in-flight", out _));
        var fake = new FakeMarkReadService((sessionId, _) =>
            Result(sessionId, SessionMarkReadStatus.Marked));
        var service = new BulkMarkReadService(fake, coordinator);

        var result = await service.MarkAllAsync(discovery);

        Assert.False(result.Started);
        Assert.Contains("Individual", result.Message);
        Assert.Empty(fake.Calls);
        coordinator.ExitIndividual("in-flight");
    }

    [Fact]
    public async Task ConcurrencyIsBounded()
    {
        var candidates = Enumerable.Range(0, 12)
            .Select(index => ($"s{index}", index))
            .ToArray();
        var discovery = Discovery(candidates);
        var active = 0;
        var maxActive = 0;
        var fake = new FakeMarkReadService(async (sessionId, _) =>
        {
            var current = Interlocked.Increment(ref active);
            InterlockedExtensions.Max(ref maxActive, current);
            await Task.Delay(30);
            Interlocked.Decrement(ref active);
            return Result(sessionId, SessionMarkReadStatus.Marked);
        });
        var service = new BulkMarkReadService(fake, new SessionOperationCoordinator(), maxConcurrency: 3);

        var result = await service.MarkAllAsync(discovery);

        Assert.Equal(12, result.Marked);
        Assert.InRange(maxActive, 2, 3);
    }

    [Fact]
    public async Task UnexpectedServiceFailureIsCountedWithoutAbortingTheRest()
    {
        var discovery = Discovery(("a", 0), ("b", 1), ("c", 2));
        var fake = new FakeMarkReadService((sessionId, _) =>
            sessionId == "b"
                ? throw new InvalidOperationException("synthetic")
                : Result(sessionId, SessionMarkReadStatus.Marked));
        var service = new BulkMarkReadService(fake, new SessionOperationCoordinator(), maxConcurrency: 1);

        var result = await service.MarkAllAsync(discovery);

        Assert.Equal(2, result.Marked);
        Assert.Equal(1, result.Failed);
        Assert.Equal(3, result.Processed);
    }

    [Fact]
    public async Task EmptyDiscoveryDoesNotWrite()
    {
        var fake = new FakeMarkReadService((sessionId, _) =>
            Result(sessionId, SessionMarkReadStatus.Marked));
        var service = new BulkMarkReadService(fake, new SessionOperationCoordinator());

        var result = await service.MarkAllAsync(Discovery());

        Assert.True(result.Started);
        Assert.Equal(0, result.Total);
        Assert.Equal(0, result.Marked);
        Assert.Empty(fake.Calls);
    }

    private static UnreadDiscoveryResult Discovery(params (string Id, int Offset)[] candidates) => new()
    {
        Candidates = candidates
            .Select(candidate => new UnreadSessionCandidate(
                candidate.Id,
                BaseIdle.AddMilliseconds(candidate.Offset),
                "Project",
                @"C:\work\Project"))
            .ToArray(),
        Succeeded = true,
        SessionsScanned = candidates.Length,
        PagesScanned = 1,
        Projects = 1,
        IsComplete = true,
        ActiveStatusAvailable = true,
    };

    private static SessionMarkReadResult Result(string sessionId, SessionMarkReadStatus status) =>
        new(status, status.ToString(), sessionId);

    private static SessionMarkReadResult Result(
        string sessionId,
        SessionMarkReadStatus status,
        DateTimeOffset acknowledgedIdle) =>
        new(status, status.ToString(), sessionId, acknowledgedIdle);

    private sealed class FakeMarkReadService : ISessionMarkReadService
    {
        private readonly Func<string, DateTimeOffset, Task<SessionMarkReadResult>> _handler;

        public FakeMarkReadService(Func<string, DateTimeOffset, SessionMarkReadResult> handler)
        {
            _handler = (sessionId, idle) => Task.FromResult(handler(sessionId, idle));
        }

        public FakeMarkReadService(Func<string, DateTimeOffset, Task<SessionMarkReadResult>> handler)
        {
            _handler = handler;
        }

        public List<(string Id, DateTimeOffset Idle)> Calls { get; } = new();

        public Task<SessionMarkReadResult> MarkReadAsync(
            string sessionId,
            DateTimeOffset observedIdle,
            CancellationToken cancellationToken = default) =>
            MarkReadForBulkAsync(sessionId, observedIdle, cancellationToken);

        public Task<SessionMarkReadResult> MarkReadForBulkAsync(
            string sessionId,
            DateTimeOffset observedIdle,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((sessionId, observedIdle));
            return _handler(sessionId, observedIdle);
        }
    }

    private static class InterlockedExtensions
    {
        public static void Max(ref int location, int value)
        {
            int current;
            do
            {
                current = Volatile.Read(ref location);
                if (current >= value)
                {
                    return;
                }
            }
            while (Interlocked.CompareExchange(ref location, value, current) != current);
        }
    }
}
