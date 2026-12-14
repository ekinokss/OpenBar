using AgentPulse.Core.Models;
using AgentPulse.Core.Settings;
using AgentPulse.Core.State;

namespace AgentPulse.Core.Providers;

/// <summary>One coherent snapshot plus the notification state derived from it.</summary>
public sealed record AgentPulseHubSnapshot(
    AgentSnapshot Snapshot,
    AgentNotificationState Notifications);

/// <summary>
/// One shared feed for every widget instance that uses the same provider
/// configuration. The provider polls once, the notification tracker runs once,
/// and all instances receive the same immutable result.
/// </summary>
public sealed class AgentPulseHub : IAsyncDisposable
{
    private readonly object _sync = new();
    private readonly IActivityProvider _provider;
    private readonly AgentNotificationTracker _tracker = new();
    private readonly Action<string>? _log;
    private readonly HashSet<string> _missingSessionIds = new(StringComparer.Ordinal);

    // Authoritative viewed watermarks retained locally. Guarded by _sync.
    private readonly Dictionary<string, DateTimeOffset> _acknowledgedWatermarks = new(StringComparer.Ordinal);

    private Task? _startTask;
    private int _leases;
    private bool _disposed;

    public AgentPulseHub(string key, IActivityProvider provider, Action<string>? log = null)
    {
        Key = key;
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _log = log;
    }

    public string Key { get; }

    public AgentSnapshot Current
    {
        get
        {
            lock (_sync)
            {
                return ApplyLocalOverrides(_provider.Current ?? AgentSnapshot.Empty(_provider.Source));
            }
        }
    }

    public AgentNotificationState Notifications { get; private set; } = AgentNotificationState.Empty;

    public event EventHandler<AgentPulseHubSnapshot>? Changed;

    internal int LeaseCount
    {
        get
        {
            lock (_sync)
            {
                return _leases;
            }
        }
    }

    internal void AddLease()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _leases++;
        }
    }

    internal void RemoveLease()
    {
        lock (_sync)
        {
            if (_leases > 0)
            {
                _leases--;
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _startTask ??= StartCoreAsync(cancellationToken);
            return _startTask;
        }
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        await _provider.RefreshAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Hide a missing session locally after the single-session API definitively
    /// returned 404. Do not write viewed state to a session that no longer exists.
    /// Suppression is shared across all widget instances and survives partial polls.
    /// </summary>
    public void DismissMissingSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        AgentPulseHubSnapshot updated;
        lock (_sync)
        {
            if (!_missingSessionIds.Add(sessionId))
            {
                return;
            }

            _tracker.ForgetSession(sessionId);
            var snapshot = ApplyLocalOverrides(_provider.Current ?? AgentSnapshot.Empty(_provider.Source));
            Notifications = _tracker.Update(snapshot);
            updated = new AgentPulseHubSnapshot(snapshot, Notifications);
        }

        NotifyChanged(updated);
    }

    /// <summary>
    /// Retain an authoritative viewed watermark for a session locally, shared
    /// across all widget instances on this hub. A later truncated or stale poll
    /// that resurrects the unread row (provider session cache carry-forward)
    /// is overridden back to viewed; a newer completion
    /// (<c>IdleAt &gt; acknowledgedIdle</c>) is never suppressed.
    /// Publishes only when the watermark advances to a new maximum for the
    /// session, so restore/duplicate acknowledgements do not churn subscribers.
    /// </summary>
    public void AcknowledgeViewed(string sessionId, DateTimeOffset acknowledgedIdle)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || acknowledgedIdle == DateTimeOffset.MinValue)
        {
            return;
        }

        AgentPulseHubSnapshot updated;
        lock (_sync)
        {
            if (_acknowledgedWatermarks.TryGetValue(sessionId, out var existing)
                && existing >= acknowledgedIdle)
            {
                return;
            }

            _acknowledgedWatermarks[sessionId] = acknowledgedIdle;
            var snapshot = ApplyLocalOverrides(_provider.Current ?? AgentSnapshot.Empty(_provider.Source));
            Notifications = _tracker.Update(snapshot);
            updated = new AgentPulseHubSnapshot(snapshot, Notifications);
        }

        NotifyChanged(updated);
    }

    /// <summary>
    /// Applies hub-local state to a provider snapshot before the tracker or
    /// subscribers see it: (a) missing-session (404) suppression and
    /// (b) authoritative viewed-watermark overrides. Overrides are applied
    /// before <c>_tracker.Update</c> in every publish path so notification
    /// state agrees with the visible snapshot.
    /// </summary>
    private AgentSnapshot ApplyLocalOverrides(AgentSnapshot snapshot)
    {
        if (_missingSessionIds.Count == 0 && _acknowledgedWatermarks.Count == 0)
        {
            return snapshot;
        }

        var sessions = snapshot.Sessions
            .Where(session => !_missingSessionIds.Contains(session.Id))
            .Select(session =>
            {
                if (_acknowledgedWatermarks.TryGetValue(session.Id, out var acknowledged)
                    && session.IdleAt is { } idle
                    && idle <= acknowledged
                    && (session.ViewedAt is null || session.ViewedAt < acknowledged))
                {
                    var viewed = session.ViewedAt is { } current && current > acknowledged
                        ? current
                        : acknowledged;
                    return session with { ViewedAt = viewed };
                }

                return session;
            })
            .ToList();

        return snapshot with { Sessions = sessions };
    }

    public async ValueTask DisposeAsync()
    {
        Task? startTask;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            startTask = _startTask;
        }

        _provider.SnapshotChanged -= OnSnapshotChanged;

        if (startTask is not null)
        {
            try
            {
                await startTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                _log?.Invoke("Shared feed start failed during shutdown: " + exception.GetType().Name);
            }
        }

        await _provider.DisposeAsync().ConfigureAwait(false);
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        _provider.SnapshotChanged += OnSnapshotChanged;
        try
        {
            await _provider.StartAsync(cancellationToken).ConfigureAwait(false);
            _log?.Invoke($"Shared feed '{Key}' started.");
        }
        catch
        {
            _provider.SnapshotChanged -= OnSnapshotChanged;
            throw;
        }
    }

    private void OnSnapshotChanged(object? sender, AgentSnapshot snapshot)
    {
        AgentPulseHubSnapshot updated;
        lock (_sync)
        {
            snapshot = ApplyLocalOverrides(snapshot);
            AgentNotificationState notifications;
            try
            {
                notifications = _tracker.Update(snapshot);
            }
            catch (Exception exception)
            {
                _log?.Invoke("Notification tracker failed: " + exception.GetType().Name);
                notifications = Notifications;
            }

            Notifications = notifications;
            updated = new AgentPulseHubSnapshot(snapshot, notifications);
        }

        NotifyChanged(updated);
    }

    private void NotifyChanged(AgentPulseHubSnapshot updated)
    {
        try
        {
            Changed?.Invoke(this, updated);
        }
        catch (Exception exception)
        {
            _log?.Invoke("Shared feed subscriber failed: " + exception.GetType().Name);
        }
    }
}

/// <summary>
/// Process-wide registry of compatible shared feeds. Incompatible provider
/// configurations get separate hubs; mock and live state can never mix.
/// </summary>
public sealed class AgentPulseHubRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<string, AgentPulseHub> _hubs = new(StringComparer.Ordinal);
    private readonly Func<AgentPulseSettings, Action<string>?, IActivityProvider> _factory;

    public AgentPulseHubRegistry(
        Func<AgentPulseSettings, Action<string>?, IActivityProvider>? factory = null)
    {
        _factory = factory ?? ActivityProviderFactory.Create;
    }

    public static AgentPulseHubRegistry Shared { get; } = new();

    public int HubCount
    {
        get
        {
            lock (_sync)
            {
                return _hubs.Count;
            }
        }
    }

    public async Task<AgentPulseLease> AcquireAsync(
        AgentPulseSettings settings,
        Action<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = settings.Normalized();
        var key = KeyFor(normalized);

        AgentPulseHub hub;
        lock (_sync)
        {
            if (!_hubs.TryGetValue(key, out hub!))
            {
                hub = new AgentPulseHub(key, _factory(normalized, log), log);
                _hubs[key] = hub;
            }

            hub.AddLease();
        }

        try
        {
            await hub.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await ReleaseAsync(hub, key).ConfigureAwait(false);
            throw;
        }

        return new AgentPulseLease(this, hub, key);
    }

    public static string KeyFor(AgentPulseSettings settings)
    {
        var normalized = settings.Normalized();
        return normalized.Provider switch
        {
            ActivityProviderKind.OpenCodeCli =>
                "opencode|cli=" + (string.IsNullOrWhiteSpace(normalized.OpenCodeCliPath)
                    ? "default"
                    : normalized.OpenCodeCliPath.Trim().ToLowerInvariant())
                + "|refresh=" + normalized.RefreshSeconds,
            _ => "mock|scenario=" + normalized.MockScenario + "|refresh=" + normalized.RefreshSeconds,
        };
    }

    internal async ValueTask ReleaseAsync(AgentPulseHub hub, string key)
    {
        bool remove;
        lock (_sync)
        {
            hub.RemoveLease();
            remove = hub.LeaseCount == 0
                && _hubs.TryGetValue(key, out var current)
                && ReferenceEquals(current, hub);
            if (remove)
            {
                _hubs.Remove(key);
            }
        }

        if (remove)
        {
            await hub.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>One widget instance's reference-counted subscription to a shared feed.</summary>
public sealed class AgentPulseLease : IAsyncDisposable
{
    private readonly AgentPulseHubRegistry _registry;
    private readonly string _key;
    private int _disposed;

    internal AgentPulseLease(AgentPulseHubRegistry registry, AgentPulseHub hub, string key)
    {
        _registry = registry;
        Hub = hub;
        _key = key;
    }

    public AgentPulseHub Hub { get; }

    public event EventHandler<AgentPulseHubSnapshot>? Changed
    {
        add => Hub.Changed += value;
        remove => Hub.Changed -= value;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _registry.ReleaseAsync(Hub, _key).ConfigureAwait(false);
    }
}
