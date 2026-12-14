using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPulse.Core.Diagnostics;

namespace AgentPulse.Core.Providers.OpenCode;

/// <summary>
/// A single authenticated loopback connection to an official
/// <c>opencode serve --stdio</c> child. The child keeps the OpenTUI/Bun native
/// extraction in one Agent Pulse-owned session directory for its whole
/// lifetime, so polling no longer starts a new CLI process (and a new DLL
/// extraction) for every request.
///
/// The transport is shared by the polling provider and the mark-read/discovery
/// operations through <see cref="OpenCodeTransportRegistry"/>. It never reads
/// OpenCode credentials; the private server password is generated locally and
/// passed only in the child environment.
/// </summary>
public sealed class OpenCodeServerTransport :
    IOpenCodeCommandRunner,
    IOpenCodeSessionViewWriter,
    IOpenCodeTransportDiagnosticsSource,
    IOpenCodeTransportLifecycle,
    IAsyncDisposable
{
    private static readonly Regex ViewEndpointPattern = new(
        @"^/api/session/ses_[A-Za-z0-9]+/view$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string? _configuredCliPath;
    private readonly OpenCodeTransportOptions _options;
    private readonly Action<string>? _log;
    private readonly IOpenCodeServerProcessFactory _processFactory;
    private readonly OpenCodeRuntimeDirectory _runtime;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly SemaphoreSlim _requestGate;
    private readonly object _sync = new();
    private readonly Queue<DateTimeOffset> _recentStarts = new();

    private ServerHandle? _handle;
    private Task _stopTail = Task.CompletedTask;
    private DateTimeOffset _nextStartAllowed = DateTimeOffset.MinValue;
    private int _startFailures;
    private bool _disposed;
    private bool _disposedGate;

    private long _serverStarts;
    private long _serverRestarts;
    private long _recycles;
    private long _requests;
    private long _failedRequests;
    private long _activeRequests;
    private int _peakConcurrentRequests;
    private long _totalRequestMilliseconds;
    private long _maxRequestMilliseconds;
    private long _totalServerCpuMilliseconds;
    private long _peakServerWorkingSetBytes;
    private long _peakServerPrivateBytes;
    private string? _lastError;

    public OpenCodeServerTransport(
        string? configuredCliPath,
        OpenCodeTransportOptions? options = null,
        Action<string>? log = null,
        IOpenCodeServerProcessFactory? processFactory = null,
        OpenCodeRuntimeDirectory? runtime = null)
    {
        _configuredCliPath = configuredCliPath;
        _options = (options ?? new OpenCodeTransportOptions()).Normalized();
        _log = log;
        _processFactory = processFactory ?? new SystemOpenCodeServerProcessFactory();
        _runtime = runtime ?? new OpenCodeRuntimeDirectory(_options.RuntimeRoot, log);
        _requestGate = new SemaphoreSlim(
            _options.MaxConcurrentRequests,
            _options.MaxConcurrentRequests);
    }

    public string Mode => "persistent";

    /// <summary>Exposed for lifecycle tests and diagnostics.</summary>
    public bool IsDisposed => _disposed;

    public Task<string> RunAsync(string endpoint, CancellationToken cancellationToken)
    {
        ValidateReadEndpoint(endpoint);
        return SendAsync(
            HttpMethod.Get,
            endpoint,
            payload: null,
            maxOutputBytes: _options.MaxOutputBytes,
            cancellationToken);
    }

    public async Task WriteAsync(
        string sessionId,
        long idleEpochMilliseconds,
        CancellationToken cancellationToken = default)
    {
        if (!IsSessionId(sessionId))
        {
            throw new ArgumentException("A valid OpenCode session id is required.", nameof(sessionId));
        }

        if (idleEpochMilliseconds <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(idleEpochMilliseconds),
                "The idle watermark must be an observed epoch-millisecond value.");
        }

        var endpoint = "/api/session/" + Uri.EscapeDataString(sessionId) + "/view";
        if (!ViewEndpointPattern.IsMatch(endpoint))
        {
            throw new ArgumentException("Only the exact session view endpoint is allowed.", nameof(sessionId));
        }

        var payload = "{\"idle\":"
            + idleEpochMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "}";

        await SendAsync(
                HttpMethod.Post,
                endpoint,
                payload,
                maxOutputBytes: 64 * 1024,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public OpenCodeTransportDiagnostics GetTransportDiagnostics()
    {
        var handle = Volatile.Read(ref _handle);
        var usage = _runtime.Measure();
        var requests = Interlocked.Read(ref _requests);
        var totalMilliseconds = Interlocked.Read(ref _totalRequestMilliseconds);
        var currentCpu = handle?.Process.TotalProcessorTime.TotalMilliseconds ?? 0;
        var currentWorkingSet = handle?.Process.WorkingSetBytes ?? 0;
        var currentPrivate = handle?.Process.PrivateMemoryBytes ?? 0;
        var totalCpu = Interlocked.Read(ref _totalServerCpuMilliseconds) + (long)currentCpu;
        var peakWorkingSet = Math.Max(
            Interlocked.Read(ref _peakServerWorkingSetBytes),
            currentWorkingSet);
        var peakPrivate = Math.Max(
            Interlocked.Read(ref _peakServerPrivateBytes),
            currentPrivate);

        return new OpenCodeTransportDiagnostics(
            Mode,
            Interlocked.Read(ref _serverStarts),
            Interlocked.Read(ref _serverRestarts),
            Interlocked.Read(ref _recycles),
            requests,
            Interlocked.Read(ref _failedRequests),
            (int)Interlocked.Read(ref _activeRequests),
            Volatile.Read(ref _peakConcurrentRequests),
            usage.FileCount,
            usage.TotalBytes,
            _runtime.CleanupFailures,
            handle?.Process.Id,
            peakWorkingSet,
            peakPrivate,
            totalCpu,
            requests == 0 ? 0 : totalMilliseconds / (double)requests,
            Interlocked.Read(ref _maxRequestMilliseconds),
            _lastError);
    }

    public async Task RecycleAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        for (var attempt = 0; attempt < 50 && Volatile.Read(ref _activeRequests) > 0; attempt++)
        {
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }

        if (Volatile.Read(ref _activeRequests) > 0)
        {
            Log("OpenCode server recycle skipped because requests are still active.");
            return;
        }

        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ServerHandle? handle;
            lock (_sync)
            {
                handle = _handle;
                _handle = null;
            }

            if (handle is null)
            {
                return;
            }

            Interlocked.Increment(ref _recycles);
            Log(
                "Recycling the persistent OpenCode server after the one-time startup scan "
                + "to release its session working set.");
            await StopHandleAsync(handle).ConfigureAwait(false);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Let requests that were already inside the transport finish before
        // the server is stopped. New requests are rejected by SendAsync.
        for (var attempt = 0; attempt < 50 && Volatile.Read(ref _activeRequests) > 0; attempt++)
        {
            await Task.Delay(100).ConfigureAwait(false);
        }

        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            ServerHandle? handle;
            lock (_sync)
            {
                handle = _handle;
                _handle = null;
            }

            if (handle is not null)
            {
                await StopHandleAsync(handle).ConfigureAwait(false);
            }
        }
        finally
        {
            _lifecycle.Release();
        }

        Task stopTail;
        lock (_sync)
        {
            stopTail = _stopTail;
        }

        try
        {
            await stopTail.ConfigureAwait(false);
        }
        catch
        {
        }

        _runtime.Prune(_options.MaxRuntimeAge, _options.MaxRuntimeBytes);

        if (!_disposedGate)
        {
            _disposedGate = true;
            _lifecycle.Dispose();
            _requestGate.Dispose();
        }

        Log("Persistent OpenCode transport stopped; " + GetTransportDiagnostics().Describe());
    }

    private async Task<string> SendAsync(
        HttpMethod method,
        string endpoint,
        string? payload,
        int maxOutputBytes,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _requestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var active = Interlocked.Increment(ref _activeRequests);
        UpdatePeakConcurrency((int)active);

        var failed = false;
        try
        {
            var handle = await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_options.RequestTimeout);

            using var request = new HttpRequestMessage(method, endpoint);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (payload is not null)
            {
                request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            }

            var stopwatch = Stopwatch.StartNew();
            try
            {
                using var response = await handle.Client
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                    .ConfigureAwait(false);

                var body = response.Content is null
                    ? string.Empty
                    : await ReadLimitedAsync(response.Content, maxOutputBytes, timeoutCts.Token)
                        .ConfigureAwait(false);

                stopwatch.Stop();
                Interlocked.Increment(ref _requests);
                RecordRequestTiming(stopwatch.ElapsedMilliseconds);

                if (!response.IsSuccessStatusCode)
                {
                    var status = (int)response.StatusCode;
                    if (status is not 404)
                    {
                        failed = true;
                    }

                    if (status is 401 or 403)
                    {
                        Invalidate(handle, "authentication rejected");
                        throw new OpenCodeAuthenticationException();
                    }

                    if (status >= 500)
                    {
                        Invalidate(handle, "server returned HTTP " + status);
                    }

                    throw new OpenCodeCommandException(endpoint, status, body);
                }

                return body;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                failed = true;
                Invalidate(handle, "request timed out");
                throw new TimeoutException(
                    $"The OpenCode server did not answer within {_options.RequestTimeout.TotalSeconds:0} seconds.");
            }
            catch (OperationCanceledException)
            {
                failed = true;
                throw;
            }
            catch (HttpRequestException exception)
            {
                failed = true;
                Invalidate(handle, "request transport failed");
                throw new OpenCodeTransportException(
                    "The private OpenCode server could not be reached.",
                    exception);
            }
            catch (IOException exception)
            {
                failed = true;
                Invalidate(handle, "request stream failed");
                throw new OpenCodeTransportException(
                    "The private OpenCode server closed the response unexpectedly.",
                    exception);
            }
            catch (OpenCodeResponseTooLargeException)
            {
                failed = true;
                throw;
            }
            finally
            {
                if (failed)
                {
                    Interlocked.Increment(ref _failedRequests);
                }
            }
        }
        finally
        {
            Interlocked.Decrement(ref _activeRequests);
            _requestGate.Release();
        }
    }

    private async Task<ServerHandle> EnsureStartedAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var handle = Volatile.Read(ref _handle);
        if (handle is { IsUsable: true })
        {
            return handle;
        }

        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            handle = Volatile.Read(ref _handle);
            if (handle is { IsUsable: true })
            {
                return handle;
            }

            if (handle is not null)
            {
                await StopHandleAsync(handle).ConfigureAwait(false);
            }

            Task stopTail;
            lock (_sync)
            {
                stopTail = _stopTail;
            }

            try
            {
                await stopTail.ConfigureAwait(false);
            }
            catch
            {
            }

            var now = DateTimeOffset.UtcNow;
            PruneStartHistory(now);

            if (now < _nextStartAllowed)
            {
                throw new OpenCodeTransportUnavailableException(
                    $"The private OpenCode server is restarting; next attempt in "
                    + $"{Math.Max(0, (_nextStartAllowed - now).TotalSeconds):0} seconds.");
            }

            if (_recentStarts.Count >= _options.MaxStartsPerWindow)
            {
                var retryAt = _recentStarts.Peek() + _options.StartWindow;
                _nextStartAllowed = retryAt;
                throw new OpenCodeTransportUnavailableException(
                    "The private OpenCode server exceeded its restart budget; "
                    + $"next attempt in {Math.Max(0, (retryAt - now).TotalSeconds):0} seconds.");
            }

            _recentStarts.Enqueue(now);
            try
            {
                handle = await StartHandleAsync(cancellationToken).ConfigureAwait(false);
                Volatile.Write(ref _handle, handle);
                _startFailures = 0;
                _nextStartAllowed = DateTimeOffset.MinValue;
                _lastError = null;
                return handle;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _startFailures++;
                var delay = ComputeStartBackoff(_startFailures);
                _nextStartAllowed = DateTimeOffset.UtcNow + delay;
                _lastError = DiagnosticsRedaction.SafeException(exception);
                Log(
                    $"Private OpenCode server could not start; retry in {delay.TotalSeconds:0}s: "
                    + _lastError);
                throw;
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task<ServerHandle> StartHandleAsync(CancellationToken cancellationToken)
    {
        var launcher = OpenCodeCliLocator.Find(_configuredCliPath)
            ?? throw new OpenCodeCliNotFoundException();
        launcher = OpenCodeCliLocator.PreferDirectLauncher(launcher);

        OpenCodeRuntimeSession? session = _runtime.CreateSession();
        var password = OpenCodeProcessEnvironment.CreatePassword();
        IOpenCodeServerProcess? process = null;
        try
        {
            process = _processFactory.Start(new OpenCodeServerStartRequest(
                launcher,
                session.DirectoryPath,
                session.BunTempPath,
                password,
                _options.DisableAutoUpdate));

            var errorTail = new BoundedTextBuffer(8 * 1024);
            var errorDrain = DrainStandardErrorAsync(process, errorTail);

            string url;
            try
            {
                url = await ReadServerUrlAsync(process, _options.StartupTimeout, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                process.Kill();
                try
                {
                    await errorDrain.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
                }
                catch
                {
                }

                throw;
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var baseAddress)
                || baseAddress.Scheme != Uri.UriSchemeHttp
                || !baseAddress.IsLoopback)
            {
                throw new OpenCodeServerStartException(
                    "The OpenCode server did not report a loopback HTTP address.",
                    process.ExitCode);
            }

            var handler = _options.HttpMessageHandlerFactory?.Invoke() ?? CreateHandler();
            var client = new HttpClient(handler, disposeHandler: true)
            {
                BaseAddress = baseAddress,
                Timeout = Timeout.InfiniteTimeSpan,
            };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + password)));

            var outputDrain = DrainStandardOutputAsync(process);
            var metricsCts = new CancellationTokenSource();
            var metricsTask = SampleServerMetricsAsync(process, metricsCts.Token);
            var handle = new ServerHandle(
                process!,
                client,
                session!,
                errorTail,
                errorDrain,
                outputDrain,
                metricsCts,
                metricsTask);
            process = null;
            session = null;

            var starts = Interlocked.Increment(ref _serverStarts);
            if (starts > 1)
            {
                Interlocked.Increment(ref _serverRestarts);
            }

            _ = MonitorExitAsync(handle);
            Log(
                $"Persistent OpenCode server started (pid {handle.Process.Id}, generation {starts}); "
                + "native extraction is isolated in the Agent Pulse runtime directory.");
            return handle;
        }
        catch
        {
            if (process is not null)
            {
                process.Kill();
                await process.DisposeAsync().ConfigureAwait(false);
            }

            if (session is not null)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }
    }

    private async Task<string> ReadServerUrlAsync(
        IOpenCodeServerProcess process,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        for (var lineNumber = 0; lineNumber < 20; lineNumber++)
        {
            string? line;
            try
            {
                line = await process.StandardOutput.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"The OpenCode server did not report an address within {timeout.TotalSeconds:0} seconds.");
            }

            if (line is null)
            {
                break;
            }

            if (TryReadServerUrl(line, out var url))
            {
                return url;
            }
        }

        throw new OpenCodeServerStartException(
            "The OpenCode server exited before reporting a loopback address.",
            process.ExitCode);
    }

    private static bool TryReadServerUrl(string line, out string url)
    {
        url = string.Empty;
        var trimmed = line.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            url = trimmed;
            return true;
        }

        if (!trimmed.StartsWith('{'))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("url", out var value)
                && value.ValueKind == JsonValueKind.String)
            {
                url = value.GetString() ?? string.Empty;
                return url.Length > 0;
            }
        }
        catch (JsonException)
        {
        }

        return false;
    }

    private async Task MonitorExitAsync(ServerHandle handle)
    {
        try
        {
            await handle.Process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
        }

        handle.MarkExited();
        lock (_sync)
        {
            if (ReferenceEquals(_handle, handle))
            {
                _handle = null;
            }
        }

        if (!handle.WasStopped && !_disposed)
        {
            Log(
                "Persistent OpenCode server exited unexpectedly; the next refresh will start a new generation.");
        }

        AccountServerMetrics(handle);
        await handle.DisposeAsync().ConfigureAwait(false);
    }

    private async Task StopHandleAsync(ServerHandle handle)
    {
        handle.MarkStopped();
        AccountServerMetrics(handle);
        lock (_sync)
        {
            if (ReferenceEquals(_handle, handle))
            {
                _handle = null;
            }

            _stopTail = StopAfterAsync(_stopTail, handle);
        }

        await _stopTail.ConfigureAwait(false);
    }

    private async Task StopAfterAsync(Task previous, ServerHandle handle)
    {
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch
        {
        }

        try
        {
            handle.Process.StandardInput.Close();
        }
        catch
        {
        }

        using var timeoutCts = new CancellationTokenSource(_options.ShutdownTimeout);
        try
        {
            await handle.Process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch
        {
            handle.Process.Kill();
        }

        AccountServerMetrics(handle);
        await handle.DisposeAsync().ConfigureAwait(false);
    }

    private void AccountServerMetrics(ServerHandle handle)
    {
        if (Interlocked.Exchange(ref handle.MetricsAccounted, 1) != 0)
        {
            return;
        }

        try
        {
            Interlocked.Add(
                ref _totalServerCpuMilliseconds,
                (long)handle.Process.TotalProcessorTime.TotalMilliseconds);
        }
        catch
        {
        }

        UpdateMax(ref _peakServerWorkingSetBytes, handle.Process.WorkingSetBytes);
        UpdateMax(ref _peakServerPrivateBytes, handle.Process.PrivateMemoryBytes);
    }

    private static void UpdateMax(ref long target, long value)
    {
        while (true)
        {
            var current = Interlocked.Read(ref target);
            if (value <= current
                || Interlocked.CompareExchange(ref target, value, current) == current)
            {
                return;
            }
        }
    }

    private void Invalidate(ServerHandle handle, string reason)
    {
        handle.MarkInvalid();
        AccountServerMetrics(handle);
        lock (_sync)
        {
            if (ReferenceEquals(_handle, handle))
            {
                _handle = null;
            }

            _lastError = reason;
            _stopTail = StopAfterAsync(_stopTail, handle);
        }
    }

    private async Task SampleServerMetricsAsync(
        IOpenCodeServerProcess process,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (process.HasExited)
                {
                    break;
                }

                UpdateMax(ref _peakServerWorkingSetBytes, process.WorkingSetBytes);
                UpdateMax(ref _peakServerPrivateBytes, process.PrivateMemoryBytes);
            }
            catch
            {
                break;
            }

            try
            {
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task DrainStandardOutputAsync(IOpenCodeServerProcess process)
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is not null)
            {
                // The URL line has already been consumed. Discard any later
                // stdout so a future verbose server cannot block on a full pipe.
            }
        }
        catch
        {
            // A closed pipe during shutdown is normal.
        }
    }

    private async Task DrainStandardErrorAsync(
        IOpenCodeServerProcess process,
        BoundedTextBuffer buffer)
    {
        try
        {
            while (true)
            {
                var line = await process.StandardError.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    return;
                }

                buffer.Append(line);
            }
        }
        catch
        {
            // stderr is diagnostic only; a closed pipe during shutdown is normal.
        }
    }

    private SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
        MaxConnectionsPerServer = _options.MaxConcurrentRequests,
    };

    private async Task<string> ReadLimitedAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];

        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > maxBytes)
            {
                throw new OpenCodeResponseTooLargeException();
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private void RecordRequestTiming(long milliseconds)
    {
        Interlocked.Add(ref _totalRequestMilliseconds, milliseconds);
        while (true)
        {
            var current = Interlocked.Read(ref _maxRequestMilliseconds);
            if (milliseconds <= current
                || Interlocked.CompareExchange(ref _maxRequestMilliseconds, milliseconds, current) == current)
            {
                return;
            }
        }
    }

    private void UpdatePeakConcurrency(int active)
    {
        while (true)
        {
            var current = Volatile.Read(ref _peakConcurrentRequests);
            if (active <= current
                || Interlocked.CompareExchange(ref _peakConcurrentRequests, active, current) == current)
            {
                return;
            }
        }
    }

    private void PruneStartHistory(DateTimeOffset now)
    {
        while (_recentStarts.Count > 0 && now - _recentStarts.Peek() > _options.StartWindow)
        {
            _recentStarts.Dequeue();
        }
    }

    private TimeSpan ComputeStartBackoff(int failures)
    {
        var exponent = Math.Clamp(failures - 1, 0, 6);
        var delay = TimeSpan.FromTicks(_options.RestartBackoffBase.Ticks * (1L << exponent));
        return delay > _options.RestartBackoffMax ? _options.RestartBackoffMax : delay;
    }

    private static void ValidateReadEndpoint(string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint)
            || !endpoint.StartsWith("/api/", StringComparison.Ordinal)
            || endpoint.Contains("..", StringComparison.Ordinal)
            || endpoint.Contains('#')
            || endpoint.Contains('\r')
            || endpoint.Contains('\n'))
        {
            throw new ArgumentException("Only read-only /api/ endpoints are allowed.", nameof(endpoint));
        }
    }

    private static bool IsSessionId(string value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.StartsWith("ses_", StringComparison.Ordinal)
        && value.Length > 4
        && value.Skip(4).All(char.IsLetterOrDigit);

    private void Log(string message)
    {
        try
        {
            _log?.Invoke(message);
        }
        catch
        {
            // Diagnostic logging must never affect the transport.
        }
    }
    private sealed class ServerHandle
    {
        private int _disposed;
        private int _invalidated;
        private int _stopped;
        private int _exited;
        public int MetricsAccounted;

        public ServerHandle(
            IOpenCodeServerProcess process,
            HttpClient client,
            OpenCodeRuntimeSession session,
            BoundedTextBuffer errorTail,
            Task errorDrain,
            Task outputDrain,
            CancellationTokenSource metricsCts,
            Task metricsTask)
        {
            Process = process;
            Client = client;
            Session = session;
            ErrorTail = errorTail;
            ErrorDrain = errorDrain;
            OutputDrain = outputDrain;
            MetricsCts = metricsCts;
            MetricsTask = metricsTask;
        }

        public IOpenCodeServerProcess Process { get; }

        public HttpClient Client { get; }

        public OpenCodeRuntimeSession Session { get; }

        public BoundedTextBuffer ErrorTail { get; }

        public Task ErrorDrain { get; }

        public Task OutputDrain { get; }

        public CancellationTokenSource MetricsCts { get; }

        public Task MetricsTask { get; }

        public bool IsUsable =>
            Volatile.Read(ref _invalidated) == 0
            && Volatile.Read(ref _exited) == 0
            && !Process.HasExited;

        public bool WasStopped => Volatile.Read(ref _stopped) != 0;

        public void MarkInvalid() => Interlocked.Exchange(ref _invalidated, 1);

        public void MarkStopped() => Interlocked.Exchange(ref _stopped, 1);

        public void MarkExited() => Interlocked.Exchange(ref _exited, 1);

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                Process.StandardInput.Close();
            }
            catch
            {
            }

            if (!Process.HasExited)
            {
                Process.Kill();
            }

            try { MetricsCts.Cancel(); } catch { }
            Client.Dispose();
            await Process.DisposeAsync().ConfigureAwait(false);
            await Session.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class BoundedTextBuffer
    {
        private readonly int _maxCharacters;
        private readonly StringBuilder _builder = new();

        public BoundedTextBuffer(int maxCharacters)
        {
            _maxCharacters = Math.Max(256, maxCharacters);
        }

        public void Append(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            if (_builder.Length + value.Length + 1 > _maxCharacters)
            {
                var keep = Math.Max(0, _maxCharacters - value.Length - 1);
                if (keep == 0)
                {
                    _builder.Clear();
                }
                else if (_builder.Length > keep)
                {
                    _builder.Remove(0, _builder.Length - keep);
                }
            }

            _builder.AppendLine(value);
        }

        public override string ToString() => _builder.ToString();
    }
}
