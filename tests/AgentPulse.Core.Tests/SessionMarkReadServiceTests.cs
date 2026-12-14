using System.Text.Json;
using AgentPulse.Core.Providers.OpenCode;
using AgentPulse.Core.State;

namespace AgentPulse.Core.Tests;

public sealed class SessionMarkReadServiceTests
{
    private const string RootId = "ses_synthetic_root";
    private const string ChildId = "ses_synthetic_child";
    private static readonly DateTimeOffset ObservedIdle =
        DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);

    [Fact]
    public async Task MarksTheExactObservedCompletionOnlyAfterVerification()
    {
        var store = new FakeSessionStore(RootId, ObservedIdle);
        var writer = new FakeWriter(store);
        var service = Create(store, writer);

        var result = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.Marked, result.Status);
        Assert.True(result.IsVerified);
        Assert.Equal(ObservedIdle, result.AcknowledgedIdle);
        Assert.Equal(new[] { ObservedIdle.ToUnixTimeMilliseconds() }, writer.Writes);
        Assert.Equal(ObservedIdle, store.Viewed);
        Assert.Equal(1, writer.Calls);
    }

    [Fact]
    public async Task AlreadyReadCompletionIsNotWrittenAgain()
    {
        var store = new FakeSessionStore(RootId, ObservedIdle) { Viewed = ObservedIdle };
        var writer = new FakeWriter(store);
        var service = Create(store, writer);

        var result = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.AlreadyRead, result.Status);
        Assert.False(result.IsVerified);
        Assert.Equal(ObservedIdle, result.AcknowledgedIdle);
        Assert.True(result.HasAuthoritativeAcknowledgement);
        Assert.Equal(0, writer.Calls);
        Assert.Empty(writer.Writes);
        Assert.True(result.ShouldRefresh);
    }

    [Fact]
    public async Task SubagentUnreadStateIsNeverAcknowledgedIndependently()
    {
        var store = new FakeSessionStore(ChildId, ObservedIdle) { ParentId = RootId };
        var writer = new FakeWriter(store);
        var service = Create(store, writer);

        var result = await service.MarkReadAsync(ChildId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.NotRoot, result.Status);
        Assert.Equal(0, writer.Calls);
        Assert.Null(store.Viewed);
    }

    [Fact]
    public async Task FailedOutcomeCannotBeMarkedRead()
    {
        var store = new FakeSessionStore(RootId, ObservedIdle) { Outcome = "failed" };
        var writer = new FakeWriter(store);
        var service = Create(store, writer);

        var result = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.NotSuccessful, result.Status);
        Assert.Equal(0, writer.Calls);
        Assert.Null(store.Viewed);
    }

    [Fact]
    public async Task InterruptedOutcomeCannotBeMarkedRead()
    {
        var store = new FakeSessionStore(RootId, ObservedIdle) { Outcome = "interrupted" };
        var writer = new FakeWriter(store);
        var service = Create(store, writer);

        var result = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.NotSuccessful, result.Status);
        Assert.Equal(0, writer.Calls);
    }

    [Fact]
    public async Task NewerRunningExecutionKeepsTheEarlierCompletionUnread()
    {
        var store = new FakeSessionStore(RootId, ObservedIdle)
        {
            Busy = ObservedIdle.AddSeconds(5),
        };
        var writer = new FakeWriter(store);
        var service = Create(store, writer);

        var result = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.NewerExecution, result.Status);
        Assert.Equal(0, writer.Calls);
        Assert.Null(store.Viewed);
    }

    [Fact]
    public async Task StaleObservedWatermarkCannotAcknowledgeANewerCompletion()
    {
        var newerIdle = ObservedIdle.AddSeconds(30);
        var store = new FakeSessionStore(RootId, newerIdle);
        var writer = new FakeWriter(store);
        var service = Create(store, writer);

        var result = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.StaleCompletion, result.Status);
        Assert.False(result.IsVerified);
        Assert.Equal(0, writer.Calls);
        Assert.Null(store.Viewed);
        Assert.True(result.ShouldRefresh);
    }

    [Fact]
    public async Task CompletionWithoutAnIdleWatermarkIsRejected()
    {
        var store = new FakeSessionStore(RootId, idle: null);
        var writer = new FakeWriter(store);
        var service = Create(store, writer);

        var result = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.NoCompletion, result.Status);
        Assert.Equal(0, writer.Calls);
    }

    [Fact]
    public async Task MissingSessionIsReportedWithoutWriting()
    {
        var writer = new FakeWriter(null);
        var reader = new FakeReader(() => throw new OpenCodeCommandException(
            "/api/session/" + RootId,
            1,
            "{\"_tag\":\"SessionNotFoundError\"}\r\nHTTP 404 Not Found"));
        var service = new SessionMarkReadService(() => reader, () => writer);

        var result = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.SessionNotFound, result.Status);
        Assert.Equal(0, writer.Calls);
    }

    [Fact]
    public async Task ReadOutageLeavesUnreadStateUntouched()
    {
        var writer = new FakeWriter(null);
        var reader = new FakeReader(() => throw new TimeoutException("no answer"));
        var service = new SessionMarkReadService(() => reader, () => writer);

        var result = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.ReadFailed, result.Status);
        Assert.False(result.IsVerified);
        Assert.Equal(0, writer.Calls);
    }

    [Fact]
    public async Task WriteFailureIsNotReportedAsSuccess()
    {
        var store = new FakeSessionStore(RootId, ObservedIdle);
        var writer = new FakeWriter(store) { ThrowOnWrite = new TimeoutException("timed out") };
        var service = Create(store, writer);

        var result = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.WriteFailed, result.Status);
        Assert.False(result.IsVerified);
        Assert.Null(store.Viewed);
        Assert.True(writer.Calls == 1);
    }

    [Fact]
    public async Task HttpSuccessWithoutViewedAdvanceIsVerificationFailure()
    {
        var store = new FakeSessionStore(RootId, ObservedIdle);
        var writer = new FakeWriter(store) { ApplyView = false };
        var service = Create(store, writer);

        var result = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.VerificationFailed, result.Status);
        Assert.False(result.IsVerified);
        Assert.Null(store.Viewed);
    }

    [Fact]
    public async Task VerificationReadFailureIsNotTreatedAsSuccess()
    {
        var store = new FakeSessionStore(RootId, ObservedIdle);
        var writer = new FakeWriter(store);
        var calls = 0;
        var reader = new FakeReader(() =>
        {
            calls++;
            if (calls >= 2)
            {
                throw new TimeoutException("verification read failed");
            }

            return store.Json();
        });
        var service = new SessionMarkReadService(() => reader, () => writer);

        var result = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.VerificationFailed, result.Status);
        Assert.False(result.IsVerified);
        Assert.Equal(1, writer.Calls);
        Assert.Equal(ObservedIdle, store.Viewed);
    }

    [Fact]
    public async Task NewerCompletionAfterWriteIsAcknowledgedButRemainsUnread()
    {
        var newerIdle = ObservedIdle.AddSeconds(20);
        var store = new FakeSessionStore(RootId, ObservedIdle);
        var writer = new FakeWriter(store)
        {
            AfterWrite = () =>
            {
                store.Idle = newerIdle;
                store.Viewed = ObservedIdle;
            },
        };
        var service = Create(store, writer);

        var result = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.MarkedWithNewerActivity, result.Status);
        Assert.True(result.IsVerified);
        Assert.Equal(ObservedIdle, result.AcknowledgedIdle);
        Assert.Equal(newerIdle, result.NewerIdle);
        Assert.Equal(1, writer.Calls);
    }

    [Fact]
    public async Task SequentialDuplicateIsHarmless()
    {
        var store = new FakeSessionStore(RootId, ObservedIdle);
        var writer = new FakeWriter(store);
        var service = Create(store, writer);

        var first = await service.MarkReadAsync(RootId, ObservedIdle);
        var second = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.Marked, first.Status);
        Assert.True(first.HasAuthoritativeAcknowledgement);
        Assert.Equal(SessionMarkReadStatus.AlreadyRead, second.Status);
        Assert.Equal(ObservedIdle, second.AcknowledgedIdle);
        Assert.True(second.HasAuthoritativeAcknowledgement);
        Assert.False(second.IsVerified);
        Assert.Equal(1, writer.Calls);
        Assert.Equal(ObservedIdle, store.Viewed);
    }

    [Fact]
    public async Task ConcurrentRequestForTheSameSessionIsRejected()
    {
        var store = new FakeSessionStore(RootId, ObservedIdle);
        var writer = new FakeWriter(store) { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var service = Create(store, writer);

        var first = service.MarkReadAsync(RootId, ObservedIdle);
        await writer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = await service.MarkReadAsync(RootId, ObservedIdle);
        writer.Gate.SetResult();
        var firstResult = await first;

        Assert.Equal(SessionMarkReadStatus.AlreadyInProgress, second.Status);
        Assert.Equal(SessionMarkReadStatus.Marked, firstResult.Status);
        Assert.Equal(1, writer.Calls);
    }

    [Fact]
    public async Task ArchivedSessionIsRejected()
    {
        var store = new FakeSessionStore(RootId, ObservedIdle) { Archived = true };
        var writer = new FakeWriter(store);
        var service = Create(store, writer);

        var result = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.Archived, result.Status);
        Assert.Equal(0, writer.Calls);
    }

    [Fact]
    public async Task IndividualRequestDuringBulkIsRejectedWithoutWriting()
    {
        var store = new FakeSessionStore(RootId, ObservedIdle);
        var writer = new FakeWriter(store);
        var coordinator = new SessionOperationCoordinator();
        var service = Create(store, writer, coordinator);
        Assert.True(coordinator.TryBeginBulk(out _));

        var result = await service.MarkReadAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.AlreadyInProgress, result.Status);
        Assert.Contains("bulk", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, writer.Calls);
        coordinator.EndBulk();
    }

    [Fact]
    public async Task BulkRequestRequiresTheBulkGate()
    {
        var store = new FakeSessionStore(RootId, ObservedIdle);
        var writer = new FakeWriter(store);
        var service = Create(store, writer, new SessionOperationCoordinator());

        var result = await service.MarkReadForBulkAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.AlreadyInProgress, result.Status);
        Assert.Equal(0, writer.Calls);
    }

    [Fact]
    public async Task BulkRequestUsesTheBulkGateAndExactWatermark()
    {
        var store = new FakeSessionStore(RootId, ObservedIdle);
        var writer = new FakeWriter(store);
        var coordinator = new SessionOperationCoordinator();
        var service = Create(store, writer, coordinator);
        Assert.True(coordinator.TryBeginBulk(out _));

        var result = await service.MarkReadForBulkAsync(RootId, ObservedIdle);

        Assert.Equal(SessionMarkReadStatus.Marked, result.Status);
        Assert.Equal(ObservedIdle, store.Viewed);
        Assert.Equal(new[] { ObservedIdle.ToUnixTimeMilliseconds() }, writer.Writes);
        coordinator.EndBulk();
    }

    private static SessionMarkReadService Create(FakeSessionStore store, FakeWriter writer)
    {
        var reader = new FakeReader(store.Json);
        return new SessionMarkReadService(() => reader, () => writer);
    }

    private static SessionMarkReadService Create(
        FakeSessionStore store,
        FakeWriter writer,
        SessionOperationCoordinator coordinator)
    {
        var reader = new FakeReader(store.Json);
        return new SessionMarkReadService(
            () => reader,
            () => writer,
            coordinator: coordinator);
    }

    private sealed class FakeReader : IOpenCodeCommandRunner
    {
        private readonly Func<string> _respond;

        public FakeReader(Func<string> respond)
        {
            _respond = respond;
        }

        public Task<string> RunAsync(string endpoint, CancellationToken cancellationToken) =>
            Task.FromResult(_respond());
    }

    private sealed class FakeWriter : IOpenCodeSessionViewWriter
    {
        private readonly FakeSessionStore? _store;

        public FakeWriter(FakeSessionStore? store)
        {
            _store = store;
        }

        public int Calls { get; private set; }

        public List<long> Writes { get; } = new();

        public Exception? ThrowOnWrite { get; init; }

        public bool ApplyView { get; init; } = true;

        public Action? AfterWrite { get; init; }

        public TaskCompletionSource? Gate { get; init; }

        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task WriteAsync(
            string sessionId,
            long idleEpochMilliseconds,
            CancellationToken cancellationToken)
        {
            Calls++;
            Writes.Add(idleEpochMilliseconds);
            Entered.TrySetResult();

            if (Gate is not null)
            {
                await Gate.Task.WaitAsync(cancellationToken);
            }

            if (ThrowOnWrite is not null)
            {
                throw ThrowOnWrite;
            }

            if (ApplyView && _store is not null)
            {
                _store.Viewed = DateTimeOffset.FromUnixTimeMilliseconds(idleEpochMilliseconds);
            }

            AfterWrite?.Invoke();
        }
    }

    private sealed class FakeSessionStore
    {
        public FakeSessionStore(string id, DateTimeOffset? idle)
        {
            Id = id;
            Idle = idle;
        }

        public string Id { get; }

        public DateTimeOffset? Idle { get; set; }

        public DateTimeOffset? Viewed { get; set; }

        public DateTimeOffset? Busy { get; set; }

        public string Outcome { get; set; } = "succeeded";

        public string? ParentId { get; set; }

        public bool Archived { get; set; }

        public string Json()
        {
            var time = new Dictionary<string, object?>
            {
                ["idle"] = Idle?.ToUnixTimeMilliseconds(),
                ["busy"] = Busy?.ToUnixTimeMilliseconds(),
                ["viewed"] = Viewed?.ToUnixTimeMilliseconds(),
            };

            var data = new Dictionary<string, object?>
            {
                ["id"] = Id,
                ["parentID"] = ParentId,
                ["title"] = "Synthetic session",
                ["outcome"] = Outcome,
                ["time"] = time,
                ["location"] = new Dictionary<string, object?> { ["directory"] = @"C:\synthetic" },
            };

            if (Archived)
            {
                time["archived"] = 1L;
            }

            return JsonSerializer.Serialize(new Dictionary<string, object?> { ["data"] = data });
        }
    }
}
