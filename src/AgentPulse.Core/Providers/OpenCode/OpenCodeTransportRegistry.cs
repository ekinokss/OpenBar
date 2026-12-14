namespace AgentPulse.Core.Providers.OpenCode;

/// <summary>
/// Process-wide reference counting for the private OpenCode transport. Every
/// widget instance and every mark-read/discovery service acquires a lease for
/// the same CLI path; one server is shared until the last lease is released.
/// Incompatible CLI paths deliberately get separate servers.
/// </summary>
public sealed class OpenCodeTransportRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Func<string?, OpenCodeTransportOptions, Action<string>?, OpenCodeServerTransport> _factory;

    public OpenCodeTransportRegistry(
        Func<string?, OpenCodeTransportOptions, Action<string>?, OpenCodeServerTransport>? factory = null)
    {
        _factory = factory ?? ((path, options, log) =>
            new OpenCodeServerTransport(path, options, log));
    }

    public static OpenCodeTransportRegistry Shared { get; } = new();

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

    public OpenCodeTransportLease Acquire(
        string? configuredCliPath,
        OpenCodeTransportOptions? options = null,
        Action<string>? log = null)
    {
        var normalizedOptions = (options ?? new OpenCodeTransportOptions()).Normalized();
        var key = KeyFor(configuredCliPath);

        OpenCodeServerTransport transport;
        lock (_sync)
        {
            if (!_entries.TryGetValue(key, out var entry))
            {
                entry = new Entry(_factory(configuredCliPath, normalizedOptions, log));
                _entries[key] = entry;
            }

            entry.Leases++;
            transport = entry.Transport;
        }

        return new OpenCodeTransportLease(this, key, transport);
    }

    public static string KeyFor(string? configuredCliPath)
    {
        var resolved = OpenCodeCliLocator.Find(configuredCliPath);
        if (!string.IsNullOrWhiteSpace(resolved))
        {
            return "opencode|path=" + resolved.ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(configuredCliPath))
        {
            var expanded = Environment.ExpandEnvironmentVariables(configuredCliPath.Trim());
            return "opencode|path=" + expanded.ToLowerInvariant();
        }

        return "opencode|default";
    }

    internal async ValueTask ReleaseAsync(string key, OpenCodeServerTransport transport)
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
        public Entry(OpenCodeServerTransport transport)
        {
            Transport = transport;
        }

        public OpenCodeServerTransport Transport { get; }

        public int Leases { get; set; }
    }
}

/// <summary>One widget/service reference to the shared private transport.</summary>
public sealed class OpenCodeTransportLease : IAsyncDisposable, IOpenCodeCommandRunner, IOpenCodeSessionViewWriter
{
    private readonly OpenCodeTransportRegistry _registry;
    private readonly string _key;
    private int _disposed;

    internal OpenCodeTransportLease(
        OpenCodeTransportRegistry registry,
        string key,
        OpenCodeServerTransport transport)
    {
        _registry = registry;
        _key = key;
        Transport = transport;
    }

    public OpenCodeServerTransport Transport { get; }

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
