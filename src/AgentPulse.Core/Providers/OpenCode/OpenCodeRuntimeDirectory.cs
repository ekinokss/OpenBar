using AgentPulse.Core.Diagnostics;

namespace AgentPulse.Core.Providers.OpenCode;

/// <summary>Bounded view of the application-owned OpenCode runtime directory.</summary>
public sealed record OpenCodeRuntimeUsage(int FileCount, long TotalBytes)
{
    public static OpenCodeRuntimeUsage Empty { get; } = new(0, 0);
}

/// <summary>
/// Owns the only temporary directory Agent Pulse allows OpenCode/Bun to use for
/// native-library extraction. Every OpenCode server generation gets a private
/// session directory with an exclusive owner lock. Stale unlocked sessions are
/// pruned on start; live sessions belonging to another Agent Pulse process are
/// never touched.
///
/// The directory is deliberately under the application's local data folder,
/// not the user's shared temporary directory. No host-specific drive is used.
/// </summary>
public sealed class OpenCodeRuntimeDirectory
{
    public const string SessionPrefix = "session-";
    public const string LockFileName = "owner.lock";

    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromHours(24);
    public const long DefaultMaxBytes = 256L * 1024 * 1024;

    private static readonly TimeSpan MinimumPruneAge = TimeSpan.FromMinutes(10);

    private readonly Action<string>? _log;
    private int _cleanupFailures;

    public OpenCodeRuntimeDirectory(string? root = null, Action<string>? log = null)
    {
        Root = string.IsNullOrWhiteSpace(root)
            ? DefaultRoot()
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(root.Trim()));
        _log = log;
    }

    public string Root { get; }

    public int CleanupFailures => Volatile.Read(ref _cleanupFailures);

    public static string DefaultRoot()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local))
        {
            // Full-trust Windows apps always have LocalApplicationData. This
            // fallback still stays inside an Agent Pulse-owned subdirectory so
            // the process never sweeps the user's shared temporary directory.
            local = Path.GetTempPath();
        }

        return Path.Combine(local, "AgentPulse", "opencode-runtime");
    }

    public OpenCodeRuntimeSession CreateSession()
    {
        Directory.CreateDirectory(Root);
        Prune();

        var name = SessionPrefix
            + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "-"
            + Guid.NewGuid().ToString("N");
        var directory = Path.Combine(Root, name);
        Directory.CreateDirectory(directory);

        var lockPath = Path.Combine(directory, LockFileName);
        FileStream? lockStream = null;
        try
        {
            lockStream = new FileStream(
                lockPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.WriteThrough);
            lockStream.WriteByte(0);
            lockStream.Flush(flushToDisk: true);
            return new OpenCodeRuntimeSession(this, directory, lockStream);
        }
        catch
        {
            lockStream?.Dispose();
            TryDeleteDirectory(directory);
            throw;
        }
    }

    /// <summary>
    /// Removes only Agent Pulse-owned, unlocked session directories. A session
    /// is deletable when its owner lock can be opened exclusively, or when the
    /// lock file is missing and the directory is old enough that a starting
    /// process cannot still be between directory creation and locking.
    /// </summary>
    public void Prune(TimeSpan? maxAge = null, long? maxBytes = null)
    {
        var ageLimit = maxAge is { } age && age > TimeSpan.Zero ? age : DefaultMaxAge;
        var byteLimit = maxBytes is { } bytes && bytes > 0 ? bytes : DefaultMaxBytes;

        List<SessionEntry> entries;
        try
        {
            entries = EnumerateSessions();
        }
        catch (Exception exception)
        {
            LogCleanupFailure("OpenCode runtime directory could not be enumerated", exception);
            return;
        }

        var remaining = new List<SessionEntry>(entries.Count);
        foreach (var entry in entries)
        {
            if (!entry.InUse && entry.Age >= MinimumPruneAge && entry.Age > ageLimit)
            {
                if (TryDeleteSession(entry))
                {
                    continue;
                }

                Interlocked.Increment(ref _cleanupFailures);
            }

            remaining.Add(entry);
        }

        var totalBytes = remaining.Sum(entry => entry.Usage.TotalBytes);
        if (totalBytes <= byteLimit)
        {
            return;
        }

        foreach (var entry in remaining
                     .Where(entry => !entry.InUse && entry.Age >= MinimumPruneAge)
                     .OrderBy(entry => entry.LastWriteUtc)
                     .ToList())
        {
            if (totalBytes <= byteLimit)
            {
                break;
            }

            if (TryDeleteSession(entry))
            {
                totalBytes -= entry.Usage.TotalBytes;
            }
            else
            {
                Interlocked.Increment(ref _cleanupFailures);
            }
        }

        if (totalBytes > byteLimit)
        {
            Log(
                $"OpenCode runtime directory is above its {byteLimit / (1024 * 1024)} MB limit "
                + $"({totalBytes / (1024 * 1024)} MB); active sessions were preserved.");
        }
    }

    public OpenCodeRuntimeUsage Measure()
    {
        var files = 0;
        long bytes = 0;
        try
        {
            if (!Directory.Exists(Root))
            {
                return OpenCodeRuntimeUsage.Empty;
            }

            foreach (var directory in Directory.EnumerateDirectories(Root, SessionPrefix + "*"))
            {
                try
                {
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }

                    var usage = MeasureDirectory(directory);
                    files += usage.FileCount;
                    bytes += usage.TotalBytes;
                }
                catch
                {
                    // A session can disappear while a server shuts down.
                }
            }
        }
        catch (Exception exception)
        {
            LogCleanupFailure("OpenCode runtime usage could not be measured", exception);
        }

        return new OpenCodeRuntimeUsage(files, bytes);
    }

    internal async Task DeleteSessionAsync(string directory, TimeSpan retryDelay, int retries)
    {
        var attempts = Math.Max(1, retries);
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                if (!Directory.Exists(directory))
                {
                    return;
                }

                if (TryDeleteDirectory(directory))
                {
                    return;
                }
            }
            catch
            {
            }

            if (attempt + 1 < attempts)
            {
                await Task.Delay(retryDelay).ConfigureAwait(false);
            }
        }

        Interlocked.Increment(ref _cleanupFailures);
        Log("OpenCode runtime session cleanup failed; it will be pruned after the owner lock is released.");
    }

    private List<SessionEntry> EnumerateSessions()
    {
        var entries = new List<SessionEntry>();
        foreach (var directory in Directory.EnumerateDirectories(Root, SessionPrefix + "*"))
        {
            try
            {
                var info = new DirectoryInfo(directory);
                if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                var usage = MeasureDirectory(directory);
                var lockPath = Path.Combine(directory, LockFileName);
                var lockExists = File.Exists(lockPath);
                var inUse = lockExists ? !CanLock(lockPath) : info.LastWriteTimeUtc > DateTime.UtcNow - MinimumPruneAge;
                entries.Add(new SessionEntry(directory, info.LastWriteTimeUtc, usage, inUse, lockExists));
            }
            catch (Exception exception)
            {
                LogCleanupFailure("An OpenCode runtime session could not be inspected", exception);
            }
        }

        return entries;
    }

    private bool TryDeleteSession(SessionEntry entry)
    {
        if (entry.InUse)
        {
            return false;
        }

        if (!IsOwnedSessionContent(entry.Directory))
        {
            Log("An OpenCode runtime session contains unexpected files and was preserved.");
            return false;
        }

        return TryDeleteDirectory(entry.Directory);
    }

    private bool IsOwnedSessionContent(string directory)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (name.Equals(LockFileName, StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith(".bun-", StringComparison.Ordinal))
                {
                    continue;
                }

                return false;
            }

            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                // OpenCode may create its own empty temp subdirectory below
                // BUN_TMPDIR. Only empty directories are considered owned.
                if (Directory.EnumerateFileSystemEntries(child).Any())
                {
                    return false;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static OpenCodeRuntimeUsage MeasureDirectory(string directory)
    {
        var files = 0;
        long bytes = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var info = new FileInfo(file);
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
        catch
        {
        }

        return new OpenCodeRuntimeUsage(files, bytes);
    }

    private static bool CanLock(string lockPath)
    {
        try
        {
            using var stream = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }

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
            // Diagnostic logging must never affect cleanup.
        }
    }
    private void LogCleanupFailure(string message, Exception exception)
    {
        Log(message + ": " + DiagnosticsRedaction.SafeException(exception));
    }

    private sealed record SessionEntry(
        string Directory,
        DateTime LastWriteUtc,
        OpenCodeRuntimeUsage Usage,
        bool InUse,
        bool LockExists)
    {
        public TimeSpan Age => DateTimeOffset.UtcNow - LastWriteUtc;
    }
}

/// <summary>
/// One server generation's private extraction directory. The exclusive lock is
/// held for the whole server lifetime so another Agent Pulse process can tell
/// that this directory is live and must not be pruned.
/// </summary>
public sealed class OpenCodeRuntimeSession : IDisposable, IAsyncDisposable
{
    private readonly OpenCodeRuntimeDirectory _owner;
    private readonly FileStream _lockStream;
    private int _disposed;

    internal OpenCodeRuntimeSession(
        OpenCodeRuntimeDirectory owner,
        string directoryPath,
        FileStream lockStream)
    {
        _owner = owner;
        DirectoryPath = directoryPath;
        _lockStream = lockStream;
    }

    public string DirectoryPath { get; }

    public string BunTempPath => DirectoryPath;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _lockStream.Dispose();
        _owner.DeleteSessionAsync(
                DirectoryPath,
                TimeSpan.FromMilliseconds(250),
                retries: 3)
            .GetAwaiter()
            .GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _lockStream.Dispose();
        await _owner.DeleteSessionAsync(
                DirectoryPath,
                TimeSpan.FromMilliseconds(250),
                retries: 3)
            .ConfigureAwait(false);
    }
}
