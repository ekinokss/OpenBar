namespace AgentPulse.Core.Providers.OpenCode;

/// <summary>
/// Bounds for the cache-warmed one-shot CLI transport. The cache is stable and
/// application-owned; concurrency is bounded and the first invocation is
/// serialized so a cold cache cannot race multiple extractors.
/// </summary>
public sealed record OpenCodeCliTransportOptions
{
    public string? RuntimeRoot { get; init; }

    /// <summary>Maximum concurrent CLI processes after warm-up.</summary>
    public int MaxConcurrency { get; init; } = 4;

    /// <summary>
    /// Run one serialized probe before releasing concurrency. Disable only for
    /// cold-cache experiments.
    /// </summary>
    public bool WarmupEnabled { get; init; } = true;

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(20);

    public int MaxRetries { get; init; } = 1;

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    public TimeSpan MaxCacheAge { get; init; } = OpenCodeCliCache.DefaultMaxAge;

    public long MaxCacheBytes { get; init; } = OpenCodeCliCache.DefaultMaxBytes;

    /// <summary>Test seam for the one-shot process primitive.</summary>
    public Func<IOpenCodeProcessRunner>? ProcessRunnerFactory { get; init; }

    /// <summary>Test seam for the exact session.view writer.</summary>
    public Func<IOpenCodeSessionViewWriter>? WriterFactory { get; init; }

    public OpenCodeCliTransportOptions Normalized()
    {
        return this with
        {
            MaxConcurrency = Math.Clamp(MaxConcurrency, 1, 32),
            RequestTimeout = RequestTimeout > TimeSpan.Zero
                ? RequestTimeout
                : TimeSpan.FromSeconds(20),
            MaxRetries = Math.Clamp(MaxRetries, 0, 3),
            RetryDelay = RetryDelay > TimeSpan.Zero
                ? RetryDelay
                : TimeSpan.FromMilliseconds(250),
            MaxCacheAge = MaxCacheAge > TimeSpan.Zero
                ? MaxCacheAge
                : OpenCodeCliCache.DefaultMaxAge,
            MaxCacheBytes = MaxCacheBytes > 0
                ? MaxCacheBytes
                : OpenCodeCliCache.DefaultMaxBytes,
        };
    }
}
