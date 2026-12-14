using AgentPulse.Core.Diagnostics;
using AgentPulse.Core.Models;

namespace AgentPulse.Core.Providers;

/// <summary>
/// Shared lifecycle, serialized refresh, cancellation and failure handling for
/// polling providers. Fetch failures become a disconnected snapshot instead of
/// an exception escaping into the widget host.
/// </summary>
public abstract class ActivityProviderBase : IActivityProvider
{
    private readonly object _sync = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly TimeSpan _interval;
    private readonly Action<string>? _log;

    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private AgentSnapshot? _current;
    private string? _lastDetail;
    private bool _active = true;
    private bool _started;
    private bool _disposed;
    private int _consecutiveFailures;

    protected ActivityProviderBase(TimeSpan interval, string source, Action<string>? log = null)
    {
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval));
        }

        _interval = interval;
        Source = source;
        _log = log;
    }

    public string Source { get; }

    public virtual bool SupportsEventStream => false;

    /// <summary>Exposed for diagnostics and deterministic lifecycle tests.</summary>
    public int ConsecutiveFailures
    {
        get
        {
            lock (_sync)
            {
                return _consecutiveFailures;
            }
        }
    }

    public AgentSnapshot? Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public event EventHandler<AgentSnapshot>? SnapshotChanged;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                return;
            }

            _started = true;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        _log?.Invoke($"Provider '{Source}' starting; interval {_interval.TotalSeconds:0}s.");
        var token = _cts.Token;
        await RefreshAsync(token).ConfigureAwait(false);
        _loop = Task.Run(() => LoopAsync(token), CancellationToken.None);
        _log?.Invoke($"Provider '{Source}' started.");
    }

    public async Task<AgentSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            AgentSnapshot snapshot;
            try
            {
                snapshot = await FetchAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                var detail = DiagnosticsRedaction.SafeException(exception);
                AgentSnapshot? previous;
                lock (_sync)
                {
                    previous = _current;
                }

                snapshot = AgentSnapshot.Disconnected(
                    Source,
                    detail,
                    previous?.Sessions,
                    DateTimeOffset.UtcNow,
                    previous?.Coverage,
                    previous?.LastSuccessAt);
            }

            if (snapshot.Connection == ConnectionState.Connected
                && snapshot.LastSuccessAt is null)
            {
                snapshot = snapshot with { LastSuccessAt = snapshot.ObservedAt };
            }

            lock (_sync)
            {
                _consecutiveFailures = snapshot.Connection == ConnectionState.Connected
                    ? 0
                    : Math.Min(_consecutiveFailures + 1, 10);
            }

            Publish(snapshot);
            return snapshot;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public void SetActive(bool active)
    {
        bool changed;
        lock (_sync)
        {
            changed = _active != active;
            _active = active;
            if (!changed || _disposed)
            {
                return;
            }
        }

        _log?.Invoke(active ? $"Provider '{Source}' resumed." : $"Provider '{Source}' paused.");
        if (active)
        {
            CancellationToken token;
            lock (_sync)
            {
                token = _cts?.Token ?? CancellationToken.None;
            }

            _ = SafeRefreshAsync(token);
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? loop;
        lock (_sync)
        {
            cts = _cts;
            loop = _loop;
            _cts = null;
            _loop = null;
            _started = false;
        }

        if (cts is null)
        {
            return;
        }

        cts.Cancel();
        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        cts.Dispose();
        _log?.Invoke($"Provider '{Source}' stopped.");
    }

    public virtual async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _refreshGate.Dispose();
    }

    protected abstract Task<AgentSnapshot> FetchAsync(CancellationToken cancellationToken);

    protected void Log(string message) => _log?.Invoke(message);

    /// <summary>
    /// Exponential failure backoff with a five-minute ceiling. Exposed as a
    /// pure function so the schedule is unit-testable without real timers.
    /// </summary>
    public static TimeSpan ComputeBackoff(TimeSpan interval, int consecutiveFailures)
    {
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval));
        }

        var exponent = Math.Clamp(consecutiveFailures, 0, 5);
        var delay = TimeSpan.FromTicks(interval.Ticks * (1L << exponent));
        return delay > MaxBackoff ? MaxBackoff : delay;
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                TimeSpan delay;
                lock (_sync)
                {
                    delay = ComputeBackoff(_interval, _consecutiveFailures);
                }

                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);

                bool active;
                lock (_sync)
                {
                    active = _active;
                }

                if (active)
                {
                    await SafeRefreshAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task SafeRefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RefreshAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _log?.Invoke("Refresh failed: " + DiagnosticsRedaction.SafeException(exception));
        }
    }

    private void Publish(AgentSnapshot snapshot)
    {
        string? previousDetail;
        ConnectionState? previousConnection;
        lock (_sync)
        {
            previousConnection = _current?.Connection;
            previousDetail = _lastDetail;
            _current = snapshot;
            _lastDetail = snapshot.Detail;
        }

        if (previousConnection != snapshot.Connection
            || !string.Equals(previousDetail, snapshot.Detail, StringComparison.Ordinal))
        {
            var suffix = string.IsNullOrWhiteSpace(snapshot.Detail) ? string.Empty : " (" + snapshot.Detail + ")";
            _log?.Invoke($"Provider '{Source}' is {snapshot.Connection}{suffix}; sessions={snapshot.Sessions.Count}.");
        }

        try
        {
            SnapshotChanged?.Invoke(this, snapshot);
        }
        catch (Exception exception)
        {
            _log?.Invoke("Snapshot subscriber failed: " + DiagnosticsRedaction.SafeException(exception));
        }
    }
}
