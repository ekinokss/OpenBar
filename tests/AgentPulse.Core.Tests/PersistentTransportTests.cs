using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using AgentPulse.Core.Models;
using AgentPulse.Core.Providers;
using AgentPulse.Core.Providers.OpenCode;

namespace AgentPulse.Core.Tests;

public sealed class PersistentTransportTests
{
    [Fact]
    public async Task ConcurrentRequestsShareOneServerProcess()
    {
        using var scope = new TransportScope();
        var transport = scope.CreateTransport(async (_, token) =>
        {
            await Task.Delay(50, token);
            return await Ok("{\"data\":[]}");
        });

        var results = await Task.WhenAll(
            Enumerable.Range(0, 10).Select(_ =>
                transport.RunAsync("/api/info", CancellationToken.None)));

        Assert.All(results, result => Assert.Equal("{\"data\":[]}", result));
        Assert.Equal(1, scope.Factory.StartCount);
        Assert.True(scope.HandlerCount >= 1);

        var diagnostics = transport.GetTransportDiagnostics();
        Assert.Equal(1, diagnostics.ServerStarts);
        Assert.Equal(10, diagnostics.Requests);
        Assert.True(diagnostics.PeakConcurrentRequests > 1);
        Assert.Equal(0, diagnostics.CleanupFailures);
    }

    [Fact]
    public async Task RepeatedRequestsDoNotCreateAdditionalRuntimeFiles()
    {
        using var scope = new TransportScope();
        scope.Factory.OnStart = request =>
            File.WriteAllBytes(Path.Combine(request.BunTempPath, ".bun-test.dll"), new byte[64]);
        var transport = scope.CreateTransport((_, _) => Ok("{}"));

        for (var index = 0; index < 50; index++)
        {
            await transport.RunAsync("/api/info", CancellationToken.None);
        }

        var diagnostics = transport.GetTransportDiagnostics();
        Assert.Equal(1, diagnostics.ServerStarts);
        Assert.Equal(50, diagnostics.Requests);
        Assert.Equal(2, diagnostics.RuntimeFiles);
        Assert.Equal(65, diagnostics.RuntimeBytes);
    }

    [Fact]
    public async Task UnexpectedServerExitStartsANewGeneration()
    {
        using var scope = new TransportScope();
        var transport = scope.CreateTransport((_, _) => Ok("{}"));

        await transport.RunAsync("/api/info", CancellationToken.None);
        Assert.Equal(1, scope.Factory.StartCount);

        scope.Factory.Processes[0].Exit();
        await WaitForAsync(() => transport.GetTransportDiagnostics().ServerProcessId is null);

        await transport.RunAsync("/api/info", CancellationToken.None);

        Assert.Equal(2, scope.Factory.StartCount);
        var diagnostics = transport.GetTransportDiagnostics();
        Assert.Equal(2, diagnostics.ServerStarts);
        Assert.Equal(1, diagnostics.ServerRestarts);
    }

    [Fact]
    public async Task StartFailureIsBoundedAndBackedOff()
    {
        using var scope = new TransportScope();
        var transport = scope.CreateTransport(
            (_, _) => Ok("{}"),
            configureFactory: factory => factory.ThrowOnStart = true,
            configureOptions: options => options with
            {
                RestartBackoffBase = TimeSpan.FromMilliseconds(250),
                RestartBackoffMax = TimeSpan.FromMilliseconds(250),
            });

        await Assert.ThrowsAnyAsync<Exception>(
            () => transport.RunAsync("/api/info", CancellationToken.None));
        Assert.Equal(1, scope.Factory.StartCount);

        await Assert.ThrowsAsync<OpenCodeTransportUnavailableException>(
            () => transport.RunAsync("/api/info", CancellationToken.None));
        Assert.Equal(1, scope.Factory.StartCount);
    }

    [Fact]
    public async Task ChildOnlyEnvironmentCarriesBunTempAndGeneratedPassword()
    {
        using var scope = new TransportScope();
        var parentBunTemp = Environment.GetEnvironmentVariable("BUN_TMPDIR");
        var transport = scope.CreateTransport((_, _) => Ok("{}"));

        await transport.RunAsync("/api/info", CancellationToken.None);

        var request = Assert.Single(scope.Factory.Requests);
        Assert.StartsWith(scope.Root, request.BunTempPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(request.BunTempPath));
        Assert.False(string.IsNullOrWhiteSpace(request.Password));
        Assert.True(request.DisableAutoUpdate);
        Assert.Equal(parentBunTemp, Environment.GetEnvironmentVariable("BUN_TMPDIR"));
    }

    [Fact]
    public async Task ViewWriteUsesOnlyTheExactSessionViewEndpoint()
    {
        using var scope = new TransportScope();
        var transport = scope.CreateTransport((_, _) => Ok(string.Empty));

        await transport.WriteAsync("ses_abc123", 1234567890, CancellationToken.None);

        var request = Assert.Single(scope.Handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/session/ses_abc123/view", request.PathAndQuery);
        Assert.Equal("{\"idle\":1234567890}", request.Body);
        Assert.StartsWith("Basic ", request.Authorization, StringComparison.Ordinal);
        var password = Assert.Single(scope.Factory.Requests).Password;
        Assert.DoesNotContain(password, scope.Log.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/api/../secret")]
    [InlineData("/api/session#fragment")]
    [InlineData("http://example.com/api/info")]
    [InlineData("/not-api/info")]
    public async Task UnsafeReadEndpointsAreRejectedBeforeAnyProcessStarts(string endpoint)
    {
        using var scope = new TransportScope();
        var transport = scope.CreateTransport((_, _) => Ok("{}"));

        await Assert.ThrowsAsync<ArgumentException>(
            () => transport.RunAsync(endpoint, CancellationToken.None));
        Assert.Equal(0, scope.Factory.StartCount);
    }

    [Fact]
    public async Task SessionNotFoundStatusIsClassified()
    {
        using var scope = new TransportScope();
        var transport = scope.CreateTransport((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent("{\"error\":\"not found\"}"),
        }));

        var exception = await Assert.ThrowsAsync<OpenCodeCommandException>(
            () => transport.RunAsync("/api/session/ses_missing", CancellationToken.None));

        Assert.True(exception.IsSessionNotFound);
        Assert.Equal(404, exception.ExitCode);
    }

    [Fact]
    public async Task CallerCancellationDoesNotRestartTheServer()
    {
        using var scope = new TransportScope();
        var calls = 0;
        using var cts = new CancellationTokenSource();
        var transport = scope.CreateTransport(async (_, token) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }

            return await Ok("{}");
        });

        var request = transport.RunAsync("/api/info", cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        await transport.RunAsync("/api/info", CancellationToken.None);
        Assert.Equal(1, scope.Factory.StartCount);
    }

    [Fact]
    public async Task RequestTimeoutInvalidatesTheServerGeneration()
    {
        using var scope = new TransportScope();
        var calls = 0;
        var transport = scope.CreateTransport(
            async (_, token) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), token);
                }

                return await Ok("{}");
            },
            configureOptions: options => options with
            {
                RequestTimeout = TimeSpan.FromMilliseconds(100),
                RestartBackoffBase = TimeSpan.FromMilliseconds(10),
                RestartBackoffMax = TimeSpan.FromMilliseconds(10),
            });

        await Assert.ThrowsAsync<TimeoutException>(
            () => transport.RunAsync("/api/info", CancellationToken.None));

        await transport.RunAsync("/api/info", CancellationToken.None);
        Assert.Equal(2, scope.Factory.StartCount);
    }

    [Fact]
    public async Task AuthenticationFailureIsReportedWithoutLeakingTheCredential()
    {
        using var scope = new TransportScope();
        var transport = scope.CreateTransport((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));

        await Assert.ThrowsAsync<OpenCodeAuthenticationException>(
            () => transport.RunAsync("/api/info", CancellationToken.None));

        var password = Assert.Single(scope.Factory.Requests).Password;
        Assert.DoesNotContain(password, scope.Log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OversizedResponsesAreRejected()
    {
        using var scope = new TransportScope();
        var transport = scope.CreateTransport(
            (_, _) => Ok(new string('x', 256)),
            configureOptions: options => options with { MaxOutputBytes = 32 });

        await Assert.ThrowsAsync<OpenCodeResponseTooLargeException>(
            () => transport.RunAsync("/api/session", CancellationToken.None));
    }

    [Fact]
    public async Task RecycleStopsTheCurrentServerAndTheNextRequestStartsANewOne()
    {
        using var scope = new TransportScope();
        var transport = scope.CreateTransport((_, _) => Ok("{}"));

        await transport.RunAsync("/api/info", CancellationToken.None);
        Assert.Equal(1, scope.Factory.StartCount);

        await transport.RecycleAsync();
        Assert.True(scope.Factory.Processes[0].HasExited);
        Assert.Equal(1, transport.GetTransportDiagnostics().Recycles);

        await transport.RunAsync("/api/info", CancellationToken.None);
        Assert.Equal(2, scope.Factory.StartCount);
    }

    [Fact]
    public async Task DisposalStopsTheServerAndRemovesItsRuntimeDirectory()
    {
        using var scope = new TransportScope();
        var transport = scope.CreateTransport((_, _) => Ok("{}"));

        await transport.RunAsync("/api/info", CancellationToken.None);
        var runtimeDirectory = Assert.Single(scope.Factory.Requests).BunTempPath;
        File.WriteAllBytes(Path.Combine(runtimeDirectory, ".bun-test.dll"), new byte[16]);

        await transport.DisposeAsync();

        Assert.True(transport.IsDisposed);
        Assert.True(scope.Factory.Processes[0].HasExited);
        Assert.False(Directory.Exists(runtimeDirectory));
    }

    [Fact]
    public async Task SharedRegistryUsesOneTransportForTwoLeases()
    {
        using var scope = new TransportScope();
        var registry = new OpenCodeTransportRegistry((path, options, log) =>
            scope.CreateTransport((_, _) => Ok("{}"), path: path, log: log));

        await using var first = registry.Acquire(scope.Launcher);
        await using var second = registry.Acquire(scope.Launcher);

        Assert.Same(first.Transport, second.Transport);
        Assert.Equal(1, registry.TransportCount);

        await first.Transport.RunAsync("/api/info", CancellationToken.None);
        Assert.Equal(1, scope.Factory.StartCount);

        await first.DisposeAsync();
        Assert.False(second.Transport.IsDisposed);

        await second.DisposeAsync();
        Assert.True(second.Transport.IsDisposed);
        Assert.Equal(0, registry.TransportCount);
    }

    [Fact]
    public async Task ProviderDisposesItsTransportLease()
    {
        var owner = new FakeOwner();
        await using (var provider = new OpenCodeCliProvider(
                         TimeSpan.FromSeconds(30),
                         new StaticRunner("{}"),
                         owner: owner))
        {
            Assert.NotNull(provider);
        }

        Assert.True(owner.Disposed);
    }

    [Fact]
    public void ProviderExposesTransportDiagnostics()
    {
        var runner = new DiagnosticsRunner();
        var provider = new OpenCodeCliProvider(TimeSpan.FromSeconds(30), runner);
        Assert.NotNull(provider.TransportDiagnostics);
        Assert.Equal("persistent", provider.TransportDiagnostics!.Mode);
    }

    private static Task<HttpResponseMessage> Ok(string body) =>
        Task.FromResult<HttpResponseMessage>(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        });

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var timeout = Stopwatch.StartNew();
        while (!condition() && timeout.Elapsed < TimeSpan.FromSeconds(2))
        {
            await Task.Delay(20);
        }

        Assert.True(condition());
    }

    private sealed class TransportScope : IDisposable
    {
        private readonly List<StubHandler> _handlers = new();
        private readonly List<OpenCodeServerTransport> _transports = new();

        public TransportScope()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "AgentPulseTests",
                "transport-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Launcher = Path.Combine(Root, "opencode.exe");
            File.WriteAllText(Launcher, string.Empty);
            Factory = new FakeServerFactory();
            Log = new ConcurrentQueue<string>();
        }

        public string Root { get; }

        public string Launcher { get; }

        public FakeServerFactory Factory { get; }

        public ConcurrentQueue<string> Log { get; }

        public StubHandler Handler => _handlers[^1];

        public int HandlerCount => _handlers.Count;

        public OpenCodeServerTransport CreateTransport(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder,
            Action<FakeServerFactory>? configureFactory = null,
            Func<OpenCodeTransportOptions, OpenCodeTransportOptions>? configureOptions = null,
            string? path = null,
            OpenCodeTransportOptions? options = null,
            Action<string>? log = null)
        {
            configureFactory?.Invoke(Factory);

            var transportOptions = options ?? new OpenCodeTransportOptions
            {
                RuntimeRoot = Root,
                StartupTimeout = TimeSpan.FromSeconds(2),
                RequestTimeout = TimeSpan.FromSeconds(2),
                MaxConcurrentRequests = 8,
                RestartBackoffBase = TimeSpan.FromMilliseconds(25),
                RestartBackoffMax = TimeSpan.FromMilliseconds(100),
                MaxStartsPerWindow = 6,
                StartWindow = TimeSpan.FromMinutes(1),
                ShutdownTimeout = TimeSpan.FromMilliseconds(500),
                HttpMessageHandlerFactory = () =>
                {
                    var handler = new StubHandler(responder);
                    _handlers.Add(handler);
                    return handler;
                },
            };

            if (configureOptions is not null)
            {
                transportOptions = configureOptions(transportOptions);
            }

            var transport = new OpenCodeServerTransport(
                path ?? Launcher,
                transportOptions,
                message => Log.Enqueue(message),
                Factory,
                new OpenCodeRuntimeDirectory(Root));
            _transports.Add(transport);
            return transport;
        }

        public void Dispose()
        {
            foreach (var transport in _transports)
            {
                try
                {
                    transport.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch
                {
                }
            }

            foreach (var handler in _handlers)
            {
                handler.Dispose();
            }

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

    private sealed class FakeServerFactory : IOpenCodeServerProcessFactory
    {
        private readonly List<FakeServerProcess> _processes = new();

        public List<OpenCodeServerStartRequest> Requests { get; } = new();

        public IReadOnlyList<FakeServerProcess> Processes => _processes;

        public int StartCount => Requests.Count;

        public bool ThrowOnStart { get; set; }

        public Action<OpenCodeServerStartRequest>? OnStart { get; set; }

        public IOpenCodeServerProcess Start(OpenCodeServerStartRequest request)
        {
            Requests.Add(request);
            if (ThrowOnStart)
            {
                throw new InvalidOperationException("fake start failure");
            }

            OnStart?.Invoke(request);
            var process = new FakeServerProcess();
            _processes.Add(process);
            return process;
        }
    }

    private sealed class FakeServerProcess : IOpenCodeServerProcess
    {
        private readonly TaskCompletionSource<bool> _exit = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly StreamWriter _input = new(new MemoryStream());
        private readonly StreamReader _output;
        private readonly StreamReader _error = new(new MemoryStream());

        public FakeServerProcess()
        {
            var line = Encoding.UTF8.GetBytes("{\"url\":\"http://127.0.0.1:9/\"}\n");
            _output = new StreamReader(new MemoryStream(line));
        }

        public int Id => 4321;

        public bool HasExited { get; private set; }

        public int? ExitCode => HasExited ? 0 : null;

        public StreamWriter StandardInput => _input;

        public StreamReader StandardOutput => _output;

        public StreamReader StandardError => _error;

        public TimeSpan TotalProcessorTime => TimeSpan.Zero;

        public long WorkingSetBytes => 0;

        public long PrivateMemoryBytes => 0;

        public Task WaitForExitAsync(CancellationToken cancellationToken) =>
            _exit.Task.WaitAsync(cancellationToken);

        public void Kill() => Exit();

        public void Exit()
        {
            HasExited = true;
            _exit.TrySetResult(true);
        }

        public ValueTask DisposeAsync()
        {
            Exit();
            _input.Dispose();
            _output.Dispose();
            _error.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        public List<RecordedRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri?.PathAndQuery ?? string.Empty,
                body,
                request.Headers.Authorization?.ToString()));
            return await _responder(request, cancellationToken);
        }
    }

    private sealed record RecordedRequest(
        HttpMethod Method,
        string PathAndQuery,
        string? Body,
        string? Authorization);

    private sealed class FakeOwner : IAsyncDisposable
    {
        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class StaticRunner : IOpenCodeCommandRunner
    {
        private readonly string _response;

        public StaticRunner(string response)
        {
            _response = response;
        }

        public Task<string> RunAsync(string endpoint, CancellationToken cancellationToken) =>
            Task.FromResult(_response);
    }

    private sealed class DiagnosticsRunner : IOpenCodeCommandRunner, IOpenCodeTransportDiagnosticsSource
    {
        public Task<string> RunAsync(string endpoint, CancellationToken cancellationToken) =>
            Task.FromResult("{}");

        public OpenCodeTransportDiagnostics GetTransportDiagnostics() =>
            new(
                "persistent",
                1,
                0,
                0,
                1,
                0,
                0,
                1,
                2,
                1024,
                0,
                123,
                1,
                1,
                1,
                1,
                1,
                null);
    }
}


