using AgentPulse.Core.Providers.OpenCode;

namespace AgentPulse.Core.Tests;

public sealed class OpenCodeCliCacheTests
{
    [Fact]
    public void PruneDeletesOnlyOldBunFilesAndPreservesUnrelatedFiles()
    {
        using var root = new TestRoot();
        var cache = new OpenCodeCliCache(root.Path);
        cache.Prepare();
        var old = Write(cache.DirectoryPath, ".bun-old.dll", 100, DateTime.UtcNow.AddHours(-3));
        var recent = Write(cache.DirectoryPath, ".bun-new.dll", 100, DateTime.UtcNow);
        var unrelated = Write(cache.DirectoryPath, "keep.txt", 100, DateTime.UtcNow.AddHours(-3));

        cache.Prune(TimeSpan.FromHours(1), 1024);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(unrelated));
    }

    [Fact]
    public void PruneEnforcesTheSizeCapOldestFirst()
    {
        using var root = new TestRoot();
        var cache = new OpenCodeCliCache(root.Path);
        cache.Prepare();
        var oldest = Write(cache.DirectoryPath, ".bun-a.dll", 100, DateTime.UtcNow.AddHours(-3));
        var newer = Write(cache.DirectoryPath, ".bun-b.dll", 100, DateTime.UtcNow.AddHours(-2));

        cache.Prune(TimeSpan.FromHours(24), 100);

        Assert.False(File.Exists(oldest));
        Assert.True(File.Exists(newer));
    }

    [Fact]
    public void PruneSkipsFilesHeldOpenByAnotherProcess()
    {
        using var root = new TestRoot();
        var cache = new OpenCodeCliCache(root.Path);
        cache.Prepare();
        var locked = Write(cache.DirectoryPath, ".bun-locked.dll", 100, DateTime.UtcNow.AddHours(-3));

        using (var stream = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            cache.Prune(TimeSpan.FromHours(1), 1);
        }

        Assert.True(File.Exists(locked));
        Assert.True(cache.CleanupFailures >= 1);
    }

    [Fact]
    public void PruneRemovesFailedZeroByteExtraction()
    {
        using var root = new TestRoot();
        var cache = new OpenCodeCliCache(root.Path);
        cache.Prepare();
        var failed = Write(cache.DirectoryPath, ".bun-failed.dll", 0, DateTime.UtcNow.AddMinutes(-2));

        cache.Prune(TimeSpan.FromHours(24), 1024);

        Assert.False(File.Exists(failed));
    }

    private static string Write(string directory, string name, int length, DateTime lastWriteUtc)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, new byte[length]);
        File.SetLastWriteTimeUtc(path, lastWriteUtc);
        return path;
    }

    private sealed class TestRoot : IDisposable
    {
        public TestRoot()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "AgentPulseTests",
                "cli-cache-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch
            {
            }
        }
    }
}
