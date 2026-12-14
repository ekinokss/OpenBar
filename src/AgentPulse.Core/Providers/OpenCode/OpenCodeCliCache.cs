using AgentPulse.Core.Diagnostics;

namespace AgentPulse.Core.Providers.OpenCode;

/// <summary>
/// Stable, application-owned Bun extraction cache for the cache-warmed CLI
/// transport. Unlike the persistent server's per-generation session directory,
/// this cache is intentionally reused across CLI processes and widget restarts:
/// a warm content-addressed native library is the containment mechanism.
///
/// Only files matching Bun's <c>.bun-*</c> extraction naming pattern are
/// pruned. The application never touches the user's shared temporary
/// directory, and a file held open by another process is skipped.
/// </summary>
public sealed class OpenCodeCliCache
{
    public const string CacheDirectoryName = "cli-cache";

    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromHours(24);
    public const long DefaultMaxBytes = 256L * 1024 * 1024;

    private static readonly TimeSpan MinimumDeleteAge = TimeSpan.FromMinutes(10);

    private readonly Action<string>? _log;
    private int _cleanupFailures;

    public OpenCodeCliCache(string runtimeRoot, Action<string>? log = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeRoot);
        DirectoryPath = Path.Combine(runtimeRoot, CacheDirectoryName);
        _log = log;
    }

    public string DirectoryPath { get; }

    public int CleanupFailures => Volatile.Read(ref _cleanupFailures);

    public void Prepare()
    {
        Directory.CreateDirectory(DirectoryPath);
        Prune();
    }

    public bool HasWarmNativeLibrary()
    {
        try
        {
            if (!Directory.Exists(DirectoryPath))
            {
                return false;
            }

            return Directory
                .EnumerateFiles(DirectoryPath, ".bun-*", SearchOption.AllDirectories)
                .Any(path =>
                {
                    try
                    {
                        return new FileInfo(path).Length > 0;
                    }
                    catch
                    {
                        return false;
                    }
                });
        }
        catch
        {
            return false;
        }
    }

    public OpenCodeRuntimeUsage Measure()
    {
        var files = 0;
        long bytes = 0;
        try
        {
            if (!Directory.Exists(DirectoryPath))
            {
                return OpenCodeRuntimeUsage.Empty;
            }

            foreach (var path in Directory.EnumerateFiles(
                         DirectoryPath,
                         "*",
                         SearchOption.AllDirectories))
            {
                try
                {
                    var info = new FileInfo(path);
                    if (info.Exists)
                    {
                        files++;
                        bytes += info.Length;
                    }
                }
                catch
                {
                }
            }
        }
        catch (Exception exception)
        {
            Log("CLI cache usage could not be measured: " + DiagnosticsRedaction.SafeException(exception));
        }

        return new OpenCodeRuntimeUsage(files, bytes);
    }

    public void Prune(TimeSpan? maxAge = null, long? maxBytes = null)
    {
        var ageLimit = maxAge is { } ageOption && ageOption > TimeSpan.Zero
            ? ageOption
            : DefaultMaxAge;
        var byteLimit = maxBytes is { } bytes && bytes > 0 ? bytes : DefaultMaxBytes;

        List<FileInfo> files;
        try
        {
            if (!Directory.Exists(DirectoryPath))
            {
                return;
            }

            files = Directory
                .EnumerateFiles(DirectoryPath, ".bun-*", SearchOption.AllDirectories)
                .Select(path =>
                {
                    try
                    {
                        return new FileInfo(path);
                    }
                    catch
                    {
                        return null;
                    }
                })
                .Where(info => info is { Exists: true })
                .Select(info => info!)
                .OrderBy(info => info.LastWriteTimeUtc)
                .ToList();
        }
        catch (Exception exception)
        {
            Log("CLI cache could not be enumerated: " + DiagnosticsRedaction.SafeException(exception));
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var kept = new List<FileInfo>(files.Count);
        foreach (var file in files)
        {
            var age = now - file.LastWriteTimeUtc;
            var length = SafeLength(file);

            // A zero-byte extraction is a failed cold-cache attempt. Remove it
            // promptly so the next warm-up can create the canonical file.
            if (length == 0 && age >= TimeSpan.FromMinutes(1))
            {
                if (TryDelete(file.FullName))
                {
                    continue;
                }

                Interlocked.Increment(ref _cleanupFailures);
                kept.Add(file);
                continue;
            }

            if (age >= MinimumDeleteAge && age > ageLimit)
            {
                if (TryDelete(file.FullName))
                {
                    continue;
                }

                Interlocked.Increment(ref _cleanupFailures);
            }

            kept.Add(file);
        }

        var totalBytes = kept.Sum(file => SafeLength(file));
        foreach (var file in kept)
        {
            if (totalBytes <= byteLimit)
            {
                break;
            }

            if (TryDelete(file.FullName))
            {
                totalBytes -= SafeLength(file);
            }
            else
            {
                Interlocked.Increment(ref _cleanupFailures);
            }
        }

        if (totalBytes > byteLimit)
        {
            Log(
                $"CLI cache is above its {byteLimit / (1024 * 1024)} MB limit "
                + $"({totalBytes / (1024 * 1024)} MB); files still in use were preserved.");
        }
    }

    private static long SafeLength(FileInfo file)
    {
        try
        {
            return file.Exists ? file.Length : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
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
            // Diagnostic logging must never affect the cache.
        }
    }
}
