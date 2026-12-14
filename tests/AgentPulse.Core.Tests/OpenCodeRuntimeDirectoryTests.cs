using AgentPulse.Core.Providers.OpenCode;

namespace AgentPulse.Core.Tests;

public sealed class OpenCodeRuntimeDirectoryTests
{
    [Fact]
    public void CreateSessionLocksItsDirectoryAndCleansUpOnDispose()
    {
        using var root = new TestRoot();
        var runtime = new OpenCodeRuntimeDirectory(root.Path);

        var session = runtime.CreateSession();
        var directory = session.DirectoryPath;

        Assert.True(Directory.Exists(directory));
        Assert.True(File.Exists(Path.Combine(directory, OpenCodeRuntimeDirectory.LockFileName)));
        Assert.StartsWith(root.Path, directory, StringComparison.OrdinalIgnoreCase);

        session.Dispose();

        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void PruneRemovesOnlyStaleUnlockedAgentPulseSessions()
    {
        using var root = new TestRoot();
        var runtime = new OpenCodeRuntimeDirectory(root.Path);

        var stale = CreateStaleSession(root.Path, ".bun-stale.dll", 64);
        var live = runtime.CreateSession();
        Directory.SetLastWriteTimeUtc(live.DirectoryPath, DateTime.UtcNow.AddHours(-2));
        File.WriteAllText(Path.Combine(root.Path, "unrelated.txt"), "keep");

        runtime.Prune(TimeSpan.FromMinutes(1), 10 * 1024 * 1024);

        Assert.False(Directory.Exists(stale));
        Assert.True(Directory.Exists(live.DirectoryPath));
        Assert.True(File.Exists(Path.Combine(root.Path, "unrelated.txt")));

        live.Dispose();
    }

    [Fact]
    public void PruneEnforcesTheSizeCapByDeletingTheOldestUnlockedSessions()
    {
        using var root = new TestRoot();
        var runtime = new OpenCodeRuntimeDirectory(root.Path);

        var oldest = CreateStaleSession(root.Path, ".bun-old.dll", 200);
        var newer = CreateStaleSession(root.Path, ".bun-new.dll", 200);
        Directory.SetLastWriteTimeUtc(oldest, DateTime.UtcNow.AddHours(-3));
        Directory.SetLastWriteTimeUtc(newer, DateTime.UtcNow.AddHours(-2));

        runtime.Prune(TimeSpan.FromHours(24), 300);

        Assert.False(Directory.Exists(oldest));
        Assert.True(Directory.Exists(newer));
    }

    [Fact]
    public void PrunePreservesSessionsContainingUnexpectedFiles()
    {
        using var root = new TestRoot();
        var runtime = new OpenCodeRuntimeDirectory(root.Path);

        var session = CreateStaleSession(root.Path, "notes.txt", 32);

        runtime.Prune(TimeSpan.FromMinutes(1), 1);

        Assert.True(Directory.Exists(session));
    }

    [Fact]
    public void MeasureReportsOnlyTheApplicationOwnedRoot()
    {
        using var root = new TestRoot();
        var runtime = new OpenCodeRuntimeDirectory(root.Path);
        var stale = CreateStaleSession(root.Path, ".bun-stale.dll", 1024);
        File.WriteAllText(Path.Combine(root.Path, "outside.txt"), "not owned");

        var usage = runtime.Measure();

        Assert.Equal(1, usage.FileCount);
        Assert.Equal(1024, usage.TotalBytes);
        Assert.True(Directory.Exists(stale));
    }

    [Fact]
    public void DefaultRootIsNotTheSharedUserTemporaryDirectory()
    {
        var root = OpenCodeRuntimeDirectory.DefaultRoot();

        Assert.Contains("AgentPulse", root, StringComparison.OrdinalIgnoreCase);
        Assert.False(root.Equals(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase));
        Assert.StartsWith(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            root,
            StringComparison.OrdinalIgnoreCase);
    }

    private static string CreateStaleSession(string root, string fileName, int length)
    {
        var directory = Path.Combine(
            root,
            OpenCodeRuntimeDirectory.SessionPrefix + "999-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, fileName), new byte[length]);
        Directory.SetLastWriteTimeUtc(directory, DateTime.UtcNow.AddHours(-2));
        return directory;
    }

    private sealed class TestRoot : IDisposable
    {
        public TestRoot()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "AgentPulseTests",
                "runtime-" + Guid.NewGuid().ToString("N"));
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
