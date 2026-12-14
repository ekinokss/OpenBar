using AgentPulse.Core.Models;
using AgentPulse.Core.Providers;

namespace AgentPulse.Core.Tests;

public sealed class ProviderLifecycleTests
{
    [Fact]
    public void BackoffGrowsExponentiallyAndCapsAtFiveMinutes()
    {
        var interval = TimeSpan.FromSeconds(30);

        Assert.Equal(TimeSpan.FromSeconds(30), ActivityProviderBase.ComputeBackoff(interval, 0));
        Assert.Equal(TimeSpan.FromSeconds(60), ActivityProviderBase.ComputeBackoff(interval, 1));
        Assert.Equal(TimeSpan.FromSeconds(120), ActivityProviderBase.ComputeBackoff(interval, 2));
        Assert.Equal(TimeSpan.FromSeconds(240), ActivityProviderBase.ComputeBackoff(interval, 3));
        Assert.Equal(TimeSpan.FromMinutes(5), ActivityProviderBase.ComputeBackoff(interval, 4));
        Assert.Equal(TimeSpan.FromMinutes(5), ActivityProviderBase.ComputeBackoff(interval, 10));
    }

    [Fact]
    public void BackoffRejectsNonPositiveIntervals()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ActivityProviderBase.ComputeBackoff(TimeSpan.Zero, 0));
    }

    [Fact]
    public async Task FailureCountResetsAfterASuccessfulRefresh()
    {
        await using var provider = new SequencedProvider();

        await provider.RefreshAsync();
        Assert.Equal(0, provider.ConsecutiveFailures);

        provider.Fail = true;
        await provider.RefreshAsync();
        Assert.Equal(1, provider.ConsecutiveFailures);

        await provider.RefreshAsync();
        Assert.Equal(2, provider.ConsecutiveFailures);

        provider.Fail = false;
        await provider.RefreshAsync();
        Assert.Equal(0, provider.ConsecutiveFailures);
    }

    [Fact]
    public async Task ResumingAHiddenProviderTriggersAnImmediateRefresh()
    {
        await using var provider = new CountingProvider(TimeSpan.FromHours(1));

        await provider.StartAsync();
        Assert.True(await provider.Fetches.WaitAsync(TimeSpan.FromSeconds(2)));

        provider.SetActive(false);
        provider.SetActive(true);

        Assert.True(await provider.Fetches.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task ConcurrentRefreshesAreSerialized()
    {
        await using var provider = new ConcurrencyProvider();

        await Task.WhenAll(provider.RefreshAsync(), provider.RefreshAsync());

        Assert.Equal(1, provider.MaxConcurrency);
    }

    [Fact]
    public async Task ManualRefreshBurstsNeverOverlap()
    {
        await using var provider = new ConcurrencyProvider();

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => provider.RefreshAsync()));

        Assert.Equal(1, provider.MaxConcurrency);
    }

    [Fact]
    public async Task DisposalStopsTheLoopAndReleasesResources()
    {
        var provider = new CountingProvider(TimeSpan.FromHours(1));
        await provider.StartAsync();
        Assert.True(await provider.Fetches.WaitAsync(TimeSpan.FromSeconds(2)));

        await provider.DisposeAsync();
        await provider.DisposeAsync();

        Assert.NotNull(provider.Current);
    }

    private sealed class SequencedProvider : ActivityProviderBase
    {
        public SequencedProvider() : base(TimeSpan.FromHours(1), "sequenced")
        {
        }

        public bool Fail { get; set; }

        protected override Task<AgentSnapshot> FetchAsync(CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new InvalidOperationException("boom");
            }

            return Task.FromResult(Connected("sequenced"));
        }
    }

    private sealed class ConcurrencyProvider : ActivityProviderBase
    {
        private int _active;
        private int _maxConcurrency;

        public ConcurrencyProvider() : base(TimeSpan.FromHours(1), "concurrency")
        {
        }

        public int MaxConcurrency => Volatile.Read(ref _maxConcurrency);

        protected override async Task<AgentSnapshot> FetchAsync(CancellationToken cancellationToken)
        {
            var current = Interlocked.Increment(ref _active);
            UpdateMax(current);
            try
            {
                await Task.Delay(100, cancellationToken);
                return Connected("concurrency");
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        private void UpdateMax(int current)
        {
            while (true)
            {
                var observed = Volatile.Read(ref _maxConcurrency);
                if (current <= observed
                    || Interlocked.CompareExchange(ref _maxConcurrency, current, observed) == observed)
                {
                    return;
                }
            }
        }
    }

    private sealed class CountingProvider : ActivityProviderBase
    {
        public CountingProvider(TimeSpan interval) : base(interval, "counting")
        {
        }

        public SemaphoreSlim Fetches { get; } = new(0, int.MaxValue);

        protected override Task<AgentSnapshot> FetchAsync(CancellationToken cancellationToken)
        {
            Fetches.Release();
            return Task.FromResult(Connected("counting"));
        }
    }

    private static AgentSnapshot Connected(string source) => new()
    {
        Sessions = Array.Empty<AgentSession>(),
        Connection = ConnectionState.Connected,
        ObservedAt = DateTimeOffset.UtcNow,
        LastSuccessAt = DateTimeOffset.UtcNow,
        Source = source,
        Coverage = new AgentSnapshotCoverage
        {
            SessionScope = CoverageScope.Global,
            SessionsComplete = true,
            LiveStatusAvailable = true,
            AttentionScope = CoverageScope.Global,
        },
    };
}
