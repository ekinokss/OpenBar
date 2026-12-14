using AgentPulse.Core.Diagnostics;

namespace AgentPulse.Core.Providers.OpenCode;

/// <summary>
/// Cache-warmed, bounded one-shot CLI transport. Every request queries the
/// official background service, so process-local active/permission/form state
/// remains visible. A stable application-owned BUN_TMPDIR keeps Bun's native
/// extraction content-addressed and reusable; the first invocation is
/// serialized to avoid cold-cache creation races, then bounded concurrency is
/// allowed. This is the functionally correct default for Agent Pulse.
/// </summary>
public sealed class OpenCodeCliTransport :
    IOpenCodeCommandRunner,
    IOpenCodeSessionViewWriter,
    IOpenCodeTransportDiagnosticsSource,
    IAsyncDisposable
{
    private readonly string? _configuredCliPath;
    private readonly OpenCodeCliTransportOptions _options;
    private readonly Action<string>? _log;
    private readonly OpenCodeCliCache _cache;
    private readonly IOpenCodeProcessRunner _processRunner;
    private readonly IOpenCodeSessionViewWriter _writer;
    private readonly SemaphoreSlim _gate;
    private readonly SemaphoreSlim _warmupGate = new(1, 1);

    private long _processStarts;
    private long _requests;
    private long _failedRequests;
    private long _retries;
    private long _activeRequests;
    private int _peakConcurrentRequests;
    private long _totalCpuMilliseconds;
    private long _peakWorkingSetBytes;
    private long _peakPrivateBytes;
    private long _totalRequestMilliseconds;
    private long _maxRequestMilliseconds;
    private string? _warmupInfoJson;
    private string? _lastError;
    private bool _warmed;
    private bool _disposed;

    public OpenCodeCliTransport(
        string? configuredCliPath,
        OpenCodeCliTransportOptions? options = null,
        Action<string>? log = null)
    {
        _configuredCliPath = configuredCliPath;
        _options = (options ?? new OpenCodeCliTransportOptions()).Normalized();
        _log = log;

        var runtimeRoot = string.IsNullOrWhiteSpace(_options.RuntimeRoot)
            ? OpenCodeRuntimeDirectory.DefaultRoot()
            : Path.GetFullPath(_options.RuntimeRoot);
        _cache = new OpenCodeCliCache(runtimeRoot, log);
        _processRunner = _options.ProcessRunnerFactory?.Invoke()
            ?? new ProcessOpenCodeCommandRunner(
                configuredCliPath,
                _options.RequestTimeout,
                _cache.DirectoryPath,
                OnProcessCompleted);
        _writer = _options.WriterFactory?.Invoke()
            ?? new ProcessOpenCodeSessionViewWriter(
                configuredCliPath,
                _options.RequestTimeout,
                _cache.DirectoryPath);
        _gate = new SemaphoreSlim(_options.MaxConcurrency, _options.MaxConcurrency);
    }

    public string Mode => "cli";

    public bool IsDisposed => _disposed;

    public string CacheDirectory => _cache.DirectoryPath;

    public async Task<string> RunAsync(string endpoint, CancellationToken cancellationToken)
    {
        ValidateReadEndpoint(endpoint);
        ObjectDisposedException.ThrowIf(_disposed, this);

        await EnsureWarmAsync(cancellationToken).ConfigureAwait(false);
        if (endpoint == "/api/info" && _warmupInfoJson is not null)
        {
            return _warmupInfoJson;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var active = Interlocked.Increment(ref _activeRequests);
        UpdatePeak((int)active);
        Interlocked.Increment(ref _requests);

        try
        {
            return await RunWithRetryAsync(endpoint, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Interlocked.Increment(ref _failedRequests);
            throw;
        }
        finally
        {
            Interlocked.Decrement(ref _activeRequests);
            _gate.Release();
        }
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

        ObjectDisposedException.ThrowIf(_disposed, this);
        await EnsureWarmAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var active = Interlocked.Increment(ref _activeRequests);
        UpdatePeak((int)active);
        Interlocked.Increment(ref _requests);

        try
        {
            await _writer
                .WriteAsync(sessionId, idleEpochMilliseconds, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            Interlocked.Increment(ref _failedRequests);
            throw;
        }
        finally
        {
            Interlocked.Decrement(ref _activeRequests);
            _gate.Release();
        }
    }

    public OpenCodeTransportDiagnostics GetTransportDiagnostics()
    {
        var usage = _cache.Measure();
        var requests = Interlocked.Read(ref _requests);
        var total = Interlocked.Read(ref _totalRequestMilliseconds);

        return new OpenCodeTransportDiagnostics(
            Mode,
            Interlocked.Read(ref _processStarts),
            ServerRestarts: 0,
            Recycles: 0,
            requests,
            Interlocked.Read(ref _failedRequests),
            (int)Interlocked.Read(ref _activeRequests),
            Volatile.Read(ref _peakConcurrentRequests),
            usage.FileCount,
            usage.TotalBytes,
            _cache.CleanupFailures,
            ServerProcessId: null,
            Interlocked.Read(ref _peakWorkingSetBytes),
            Interlocked.Read(ref _peakPrivateBytes),
            Interlocked.Read(ref _totalCpuMilliseconds),
            requests == 0 ? 0 : total / (double)requests,
            Interlocked.Read(ref _maxRequestMilliseconds),
            _lastError);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        for (var attempt = 0; attempt < 50 && Volatile.Read(ref _activeRequests) > 0; attempt++)
        {
            await Task.Delay(100).ConfigureAwait(false);
        }

        _cache.Prune(_options.MaxCacheAge, _options.MaxCacheBytes);

        // SemaphoreSlim holds no unmanaged handle unless AvailableWaitHandle is
        // used, which this transport never does. Disposing the gates here could
        // race an in-flight warm-up or request that passed the disposed check
        // before _disposed was set, turning its finally/release into
        // ObjectDisposedException. Let the gates be collected with the
        // transport instead.
        Log("Cache-warmed CLI transport stopped; " + GetTransportDiagnostics().Describe());
    }

    private async Task EnsureWarmAsync(CancellationToken cancellationToken)
    {
        if (_warmed)
        {
            return;
        }

        if (!_options.WarmupEnabled)
        {
            _warmed = true;
            return;
        }

        await _warmupGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_warmed)
            {
                return;
            }

            _cache.Prepare();

            // Always run one serialized probe for the current executable. This
            // both warms the content-addressed cache and detects a changed CLI
            // even when an older cached native file is present.
            Interlocked.Increment(ref _processStarts);
            _warmupInfoJson = await _processRunner
                .RunAsync("/api/info", cancellationToken)
                .ConfigureAwait(false);
            _warmed = true;
            var usage = _cache.Measure();
            Log(
                $"Cache-warmed CLI transport ready; cache files={usage.FileCount} "
                + $"bytes={usage.TotalBytes}.");
        }
        finally
        {
            _warmupGate.Release();
        }
    }

    private async Task<string> RunWithRetryAsync(
        string endpoint,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            Interlocked.Increment(ref _processStarts);
            try
            {
                return await _processRunner.RunAsync(endpoint, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (attempt < _options.MaxRetries && IsRetryable(exception))
            {
                Interlocked.Increment(ref _retries);
                _lastError = DiagnosticsRedaction.SafeException(exception);
                Log(
                    $"CLI request will be retried ({attempt + 1}/{_options.MaxRetries}): "
                    + _lastError);
                await Task.Delay(_options.RetryDelay, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _lastError = DiagnosticsRedaction.SafeException(exception);
                throw;
            }
        }
    }

    private void OnProcessCompleted(OpenCodeProcessMetrics metrics)
    {
        Interlocked.Add(ref _totalCpuMilliseconds, (long)metrics.CpuTime.TotalMilliseconds);
        Interlocked.Add(ref _totalRequestMilliseconds, (long)metrics.Elapsed.TotalMilliseconds);
        UpdateMax(ref _peakWorkingSetBytes, metrics.PeakWorkingSetBytes);
        UpdateMax(ref _peakPrivateBytes, metrics.PeakPrivateBytes);
        UpdateMax(ref _maxRequestMilliseconds, (long)metrics.Elapsed.TotalMilliseconds);
    }

    private void UpdatePeak(int active)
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

    private static bool IsRetryable(Exception exception) =>
        exception is TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception;

    private static bool IsSessionId(string value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.StartsWith("ses_", StringComparison.Ordinal)
        && value.Length > 4
        && value.Skip(4).All(char.IsLetterOrDigit);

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

    private void Log(string message)
    {
        try
        {
            _log?.Invoke(message);
        }
        catch
        {
        }
    }
}
