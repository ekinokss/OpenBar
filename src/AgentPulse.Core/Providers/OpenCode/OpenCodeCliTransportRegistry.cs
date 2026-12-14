namespace AgentPulse.Core.Providers.OpenCode;

/// <summary>
/// Process-wide reference counting for the cache-warmed CLI transport. The
/// stable native cache is shared across instances and processes; the bounded
/// process gate is shared by all widgets in this process.
/// </summary>
public sealed class OpenCodeCliTransportRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Func<string?, OpenCodeCliTransportOptions, Action<string>?, OpenCodeCliTransport> _factory;

    public OpenCodeCliTransportRegistry(
        Func<string?, OpenCodeCliTransportOptions, Action<string>?, OpenCodeCliTransport>? factory = null)
    {
        _factory = factory ?? ((path, options, log) =>
            new OpenCodeCliTransport(path, options, log));
    }

    public static OpenCodeCliTransportRegistry Shared { get; } = new();

    public int TransportCount
    {
        get
        {
            lock (_sync)
            {
                return _entries.Count;
            }
        }
    }

    public OpenCodeCliTransportLease Acquire(
        string? configuredCliPath,
        OpenCodeCliTransportOptions? options = null,
        Action<string>? log = null)
    {
        var normalized = (options ?? new OpenCodeCliTransportOptions()).Normalized();
        var key = KeyFor(configuredCliPath);

        OpenCodeCliTransport transport;
        lock (_sync)
        {
            if (!_entries.TryGetValue(key, out var entry))
            {
                entry = new Entry(_factory(configuredCliPath, normalized, log));
                _entries[key] = entry;
            }

            entry.Leases++;
            transport = entry.Transport;
        }

        return new OpenCodeCliTransportLease(this, key, transport);
    }

    public static string KeyFor(string? configuredCliPath)
    {
        var resolved = OpenCodeCliLocator.Find(configuredCliPath);
        if (!string.IsNullOrWhiteSpace(resolved))
        {
            return "opencode-cli|path=" + resolved.ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(configuredCliPath))
        {
            var expanded = Environment.ExpandEnvironmentVariables(configuredCliPath.Trim());
            return "opencode-cli|path=" + expanded.ToLowerInvariant();
        }

        return "opencode-cli|default";
    }

    internal async ValueTask ReleaseAsync(string key, OpenCodeCliTransport transport)
    {
        bool dispose = false;
        lock (_sync)
        {
            if (_entries.TryGetValue(key, out var entry)
                && ReferenceEquals(entry.Transport, transport))
            {
                entry.Leases--;
                if (entry.Leases <= 0)
                {
                    _entries.Remove(key);
                    dispose = true;
                }
            }
        }

        if (dispose)
        {
            await transport.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class Entry
    {
        public Entry(OpenCodeCliTransport transport)
        {
            Transport = transport;
        }

        public OpenCodeCliTransport Transport { get; }

        public int Leases { get; set; }
    }
}

/// <summary>One widget/service reference to the shared cache-warmed CLI transport.</summary>
public sealed class OpenCodeCliTransportLease : IAsyncDisposable, IOpenCodeCommandRunner, IOpenCodeSessionViewWriter
{
    private readonly OpenCodeCliTransportRegistry _registry;
    private readonly string _key;
    private int _disposed;

    internal OpenCodeCliTransportLease(
        OpenCodeCliTransportRegistry registry,
        string key,
        OpenCodeCliTransport transport)
    {
        _registry = registry;
        _key = key;
        Transport = transport;
    }

    public OpenCodeCliTransport Transport { get; }

    public Task<string> RunAsync(string endpoint, CancellationToken cancellationToken) =>
        Transport.RunAsync(endpoint, cancellationToken);

    public Task WriteAsync(
        string sessionId,
        long idleEpochMilliseconds,
        CancellationToken cancellationToken = default) =>
        Transport.WriteAsync(sessionId, idleEpochMilliseconds, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _registry.ReleaseAsync(_key, Transport).ConfigureAwait(false);
    }
}
