using System.Collections.Concurrent;
using AgentPulse.Core.Providers.OpenCode;

namespace AgentPulse.Core.Tests;

public sealed class OpenCodeCliTransportTests
{
    [Fact]
    public async Task WarmupRunsOneSerializedProbeThenRequestsUseTheBoundedGate()
    {
        using var scope = new CliScope();
        var runner = new FakeProcessRunner
        {
            OnCall = async (_, _, token) => await Task.Delay(20, token),
        };
        var transport = scope.Create(runner, maxConcurrency: 2);
        runner.CachePath = transport.CacheDirectory;

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            transport.RunAsync("/api/session", CancellationToken.None)));

        Assert.Equal(11, runner.Calls.Count); // warmup + 10 requests
        Assert.Equal("/api/info", runner.Calls.ToArray()[0]);
        Assert.True(runner.PeakConcurrency <= 2);
        var diagnostics = transport.GetTransportDiagnostics();
        Assert.Equal("cli", diagnostics.Mode);
        Assert.Equal(11, diagnostics.ServerStarts);
        Assert.Equal(10, diagnostics.Requests);
        Assert.Equal(0, diagnostics.FailedRequests);
        Assert.True(diagnostics.PeakConcurrentRequests <= 2);
    }

    [Fact]
    public async Task WarmupInfoIsReusedWithoutASecondProcess()
    {
        using var scope = new CliScope();
        var runner = new FakeProcessRunner();
        var transport = scope.Create(runner, maxConcurrency: 2);

        var info = await transport.RunAsync("/api/info", CancellationToken.None);

        Assert.Equal("{}", info);
        Assert.Single(runner.Calls);
        Assert.Equal("/api/info", runner.Calls.ToArray()[0]);
    }

    [Fact]
    public async Task DisposalDuringWarmupDoesNotBreakTheInFlightCall()
    {
        using var scope = new CliScope();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeProcessRunner
        {
            OnCall = async (endpoint, _, _) =>
            {
                if (endpoint != "/api/info")
                {
                    return;
                }

                entered.SetResult();
                await release.Task;
            },
        };
        var transport = scope.Create(runner);

        var request = transport.RunAsync("/api/session", CancellationToken.None);
        await entered.Task;
        await transport.DisposeAsync();
        release.SetResult();

        Assert.Equal("{}", await request);
    }

    [Fact]
    public async Task CacheIsStableAndSurvivesDisposal()
    {
        using var scope = new CliScope();
        var runner = new FakeProcessRunner
        {
            OnCall = (_, path, _) =>
            {
                File.WriteAllBytes(Path.Combine(path, ".bun-test.dll"), new byte[64]);
                return Task.CompletedTask;
            },
        };
        var transport = scope.Create(runner);
        runner.CachePath = transport.CacheDirectory;

        await transport.RunAsync("/api/session", CancellationToken.None);
        var cache = transport.CacheDirectory;
        Assert.True(File.Exists(Path.Combine(cache, ".bun-test.dll")));

        await transport.DisposeAsync();

        Assert.True(Directory.Exists(cache));
        Assert.True(File.Exists(Path.Combine(cache, ".bun-test.dll")));
    }

    [Fact]
    public async Task TimeoutIsRetriedOnce()
    {
        using var scope = new CliScope();
        var targetCalls = 0;
        var runner = new FakeProcessRunner
        {
            OnCall = (endpoint, _, _) =>
            {
                if (endpoint == "/api/info")
                {
                    return Task.CompletedTask;
                }

                targetCalls++;
                return targetCalls == 1
                    ? Task.FromException(new TimeoutException("transient"))
                    : Task.CompletedTask;
            },
        };
        var transport = scope.Create(runner, maxRetries: 1);

        var result = await transport.RunAsync("/api/session", CancellationToken.None);

        Assert.Equal("{}", result);
        Assert.Equal(2, targetCalls);
        var diagnostics = transport.GetTransportDiagnostics();
        Assert.Equal(0, diagnostics.FailedRequests);
        Assert.Equal(3, diagnostics.ServerStarts); // warmup + failed + retry
    }

    [Fact]
    public async Task CallerCancellationPropagatesAndIsNotRetried()
    {
        using var scope = new CliScope();
        var runner = new FakeProcessRunner
        {
            OnCall = async (endpoint, _, token) =>
            {
                if (endpoint == "/api/info")
                {
                    return;
                }

                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            },
        };
        var transport = scope.Create(runner);
        using var cts = new CancellationTokenSource();

        var request = transport.RunAsync("/api/session", cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.Equal(1, transport.GetTransportDiagnostics().FailedRequests);
    }

    [Fact]
    public async Task WriteUsesTheInjectedExactWriter()
    {
        using var scope = new CliScope();
        var runner = new FakeProcessRunner();
        var writer = new FakeWriter();
        var transport = scope.Create(runner, writer: writer);

        await transport.WriteAsync("ses_abc123", 1234567890, CancellationToken.None);

        Assert.Equal("ses_abc123", writer.SessionId);
        Assert.Equal(1234567890, writer.Idle);
    }

    private sealed class CliScope : IDisposable
    {
        public CliScope()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "AgentPulseTests",
                "cli-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Launcher = Path.Combine(Root, "opencode.exe");
            File.WriteAllText(Launcher, string.Empty);
        }

        public string Root { get; }

        public string Launcher { get; }

        public OpenCodeCliTransport Create(
            FakeProcessRunner runner,
            int maxConcurrency = 4,
            int maxRetries = 1,
            FakeWriter? writer = null)
        {
            return new OpenCodeCliTransport(
                Launcher,
                new OpenCodeCliTransportOptions
                {
                    RuntimeRoot = Root,
                    MaxConcurrency = maxConcurrency,
                    MaxRetries = maxRetries,
                    RetryDelay = TimeSpan.FromMilliseconds(10),
                    RequestTimeout = TimeSpan.FromSeconds(2),
                    ProcessRunnerFactory = () => runner,
                    WriterFactory = () => writer ?? new FakeWriter(),
                });
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    private sealed class FakeProcessRunner : IOpenCodeProcessRunner
    {
        private int _active;
        private int _peakConcurrency;

        public ConcurrentQueue<string> Calls { get; } = new();

        public int PeakConcurrency => Volatile.Read(ref _peakConcurrency);

        public string CachePath { get; set; } = string.Empty;

        public Func<string, string, CancellationToken, Task>? OnCall { get; set; }

        public async Task<string> RunAsync(string endpoint, CancellationToken cancellationToken)
        {
            Calls.Enqueue(endpoint);
            var active = Interlocked.Increment(ref _active);
            UpdatePeak(active);
            try
            {
                if (OnCall is not null)
                {
                    await OnCall(endpoint, CachePath, cancellationToken);
                }

                return "{}";
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        private void UpdatePeak(int active)
        {
            while (true)
            {
                var current = Volatile.Read(ref _peakConcurrency);
                if (active <= current
                    || Interlocked.CompareExchange(ref _peakConcurrency, active, current) == current)
                {
                    return;
                }
            }
        }
    }

    private sealed class FakeWriter : IOpenCodeSessionViewWriter
    {
        public string? SessionId { get; private set; }

        public long Idle { get; private set; }

        public Task WriteAsync(
            string sessionId,
            long idleEpochMilliseconds,
            CancellationToken cancellationToken)
        {
            SessionId = sessionId;
            Idle = idleEpochMilliseconds;
            return Task.CompletedTask;
        }
    }
}
