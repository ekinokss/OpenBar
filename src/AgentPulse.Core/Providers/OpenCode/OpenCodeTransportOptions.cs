namespace AgentPulse.Core.Providers.OpenCode;

/// <summary>
/// Bounds for the private OpenCode server transport. Defaults are deliberately
/// conservative; the provider already serializes refreshes, so the request cap
/// only protects against concurrent attention/candidate queries.
/// </summary>
public sealed record OpenCodeTransportOptions
{
    public string? RuntimeRoot { get; init; }

    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(20);

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(20);

    public int MaxOutputBytes { get; init; } = 4 * 1024 * 1024;

    public int MaxConcurrentRequests { get; init; } = 12;

    public bool DisableAutoUpdate { get; init; } = true;

    public TimeSpan RestartBackoffBase { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan RestartBackoffMax { get; init; } = TimeSpan.FromSeconds(60);

    public int MaxStartsPerWindow { get; init; } = 6;

    public TimeSpan StartWindow { get; init; } = TimeSpan.FromMinutes(10);

    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan MaxRuntimeAge { get; init; } = OpenCodeRuntimeDirectory.DefaultMaxAge;

    public long MaxRuntimeBytes { get; init; } = OpenCodeRuntimeDirectory.DefaultMaxBytes;

    /// <summary>Test seam; production uses a loopback-only SocketsHttpHandler.</summary>
    public Func<HttpMessageHandler>? HttpMessageHandlerFactory { get; init; }

    public OpenCodeTransportOptions Normalized()
    {
        return this with
        {
            StartupTimeout = PositiveOr(StartupTimeout, TimeSpan.FromSeconds(20)),
            RequestTimeout = PositiveOr(RequestTimeout, TimeSpan.FromSeconds(20)),
            MaxOutputBytes = MaxOutputBytes > 0 ? MaxOutputBytes : 4 * 1024 * 1024,
            MaxConcurrentRequests = Math.Clamp(MaxConcurrentRequests, 1, 64),
            RestartBackoffBase = PositiveOr(RestartBackoffBase, TimeSpan.FromSeconds(2)),
            RestartBackoffMax = PositiveOr(RestartBackoffMax, TimeSpan.FromSeconds(60)),
            MaxStartsPerWindow = Math.Clamp(MaxStartsPerWindow, 1, 60),
            StartWindow = PositiveOr(StartWindow, TimeSpan.FromMinutes(10)),
            ShutdownTimeout = PositiveOr(ShutdownTimeout, TimeSpan.FromSeconds(5)),
            MaxRuntimeAge = MaxRuntimeAge > TimeSpan.Zero
                ? MaxRuntimeAge
                : OpenCodeRuntimeDirectory.DefaultMaxAge,
            MaxRuntimeBytes = MaxRuntimeBytes > 0
                ? MaxRuntimeBytes
                : OpenCodeRuntimeDirectory.DefaultMaxBytes,
        };
    }

    private static TimeSpan PositiveOr(TimeSpan value, TimeSpan fallback) =>
        value > TimeSpan.Zero ? value : fallback;
}

/// <summary>Safe, aggregate transport diagnostics; never contains tokens or paths.</summary>
public sealed record OpenCodeTransportDiagnostics(
    string Mode,
    long ServerStarts,
    long ServerRestarts,
    long Recycles,
    long Requests,
    long FailedRequests,
    int ActiveRequests,
    int PeakConcurrentRequests,
    int RuntimeFiles,
    long RuntimeBytes,
    int CleanupFailures,
    int? ServerProcessId,
    long ServerWorkingSetBytes,
    long ServerPrivateBytes,
    double ServerCpuMilliseconds,
    double AverageRequestMilliseconds,
    double MaxRequestMilliseconds,
    string? LastError)
{
    public string Describe() =>
        $"mode={Mode} starts={ServerStarts} restarts={ServerRestarts} recycles={Recycles} "
        + $"requests={Requests} failed={FailedRequests} peakConcurrent={PeakConcurrentRequests} "
        + $"runtimeFiles={RuntimeFiles} runtimeBytes={RuntimeBytes} cleanupFailures={CleanupFailures} "
        + $"serverPid={(ServerProcessId?.ToString() ?? "none")} "
        + $"serverWorkingSetMb={ServerWorkingSetBytes / (1024.0 * 1024.0):0.0} "
        + $"serverPrivateMb={ServerPrivateBytes / (1024.0 * 1024.0):0.0} "
        + $"serverCpuMs={ServerCpuMilliseconds:0} "
        + $"avgRequestMs={AverageRequestMilliseconds:0} maxRequestMs={MaxRequestMilliseconds:0}"
        + (string.IsNullOrWhiteSpace(LastError) ? string.Empty : $" lastError={LastError}");
}

/// <summary>
/// Optional lifecycle hook for transports that can release one-time startup
/// caches without discarding the reusable transport object.
/// </summary>
public interface IOpenCodeTransportLifecycle
{
    Task RecycleAsync(CancellationToken cancellationToken = default);
}

public interface IOpenCodeTransportDiagnosticsSource
{
    OpenCodeTransportDiagnostics GetTransportDiagnostics();
}
