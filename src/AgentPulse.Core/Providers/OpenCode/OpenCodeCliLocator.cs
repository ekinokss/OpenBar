namespace AgentPulse.Core.Providers.OpenCode;

/// <summary>Locates the official OpenCode launcher without modifying PATH.</summary>
public static class OpenCodeCliLocator
{
    private static readonly string[] LauncherNames = { "opencode.exe", "opencode.cmd", "opencode.ps1" };
    private static readonly string[] FallbackNames = { "opencode.cmd", "opencode.ps1" };

    /// <summary>
    /// Prefer a direct launcher over a PowerShell shim when both exist. The
    /// npm layout ships `opencode.ps1` and `opencode.cmd` side by side; the
    /// batch shim avoids PowerShell startup and argument-forwarding overhead
    /// for rare writes such as session.view.
    /// </summary>
    public static string PreferDirectLauncher(string launcher)
    {
        if (string.IsNullOrWhiteSpace(launcher))
        {
            return launcher;
        }

        var extension = Path.GetExtension(launcher);
        if (extension.Equals(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            var cmd = Path.ChangeExtension(launcher, ".cmd");
            if (File.Exists(cmd))
            {
                return cmd;
            }

            var exe = Path.ChangeExtension(launcher, ".exe");
            if (File.Exists(exe))
            {
                return exe;
            }
        }
        else if (extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase)
                 || extension.Equals(".bat", StringComparison.OrdinalIgnoreCase))
        {
            var exe = Path.ChangeExtension(launcher, ".exe");
            if (File.Exists(exe))
            {
                return exe;
            }
        }

        return launcher;
    }

    public static string? Find(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var explicitPath = Environment.ExpandEnvironmentVariables(configuredPath.Trim());
            if (File.Exists(explicitPath))
            {
                return explicitPath;
            }

            return null;
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

        // Prefer the real executable: batch shims need cmd.exe quoting and are
        // more fragile when the path contains spaces.
        var pathExe = FindOnPath(path, "opencode.exe");
        if (pathExe is not null)
        {
            return pathExe;
        }

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var npmExe = Path.Combine(appData, "npm", "node_modules", "@opencode", "cli", "bin", "opencode.exe");
        if (File.Exists(npmExe))
        {
            return npmExe;
        }

        foreach (var launcherName in FallbackNames)
        {
            var candidate = FindOnPath(path, launcherName);
            if (candidate is not null)
            {
                return candidate;
            }
        }

        return Path.Combine(appData, "npm", "opencode.cmd") is { } npmCmd && File.Exists(npmCmd)
            ? npmCmd
            : null;
    }

    private static string? FindOnPath(string path, string fileName)
    {
        foreach (var directory in path.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }

            var candidate = Path.Combine(directory.Trim(), fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
