using System.Diagnostics;
using System.Text;

namespace AgentPulse.Core.Providers.OpenCode;

/// <summary>
/// Central construction of every OpenCode child process. Launcher variants
/// (.exe, .cmd/.bat, .ps1) are handled in one place so lifecycle, quoting and
/// environment rules cannot drift between polling and mark-read paths.
/// </summary>
public static class OpenCodeProcessStartInfoFactory
{
    public static ProcessStartInfo CreateServer(string launcher, string workingDirectory) =>
        Create(
            launcher,
            workingDirectory,
            new[] { "serve", "--stdio", "--port", "0", "--hostname", "127.0.0.1" });

    public static ProcessStartInfo CreateApi(
        string launcher,
        string workingDirectory,
        string method,
        string endpoint,
        string? payload)
    {
        var arguments = new List<string> { "api", method, endpoint };
        if (!string.IsNullOrWhiteSpace(payload))
        {
            arguments.Add("--data");
            arguments.Add(payload);
        }

        return Create(launcher, workingDirectory, arguments);
    }

    private static ProcessStartInfo Create(
        string launcher,
        string workingDirectory,
        IReadOnlyList<string> arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(launcher);
        ArgumentNullException.ThrowIfNull(arguments);

        var extension = Path.GetExtension(launcher);
        ProcessStartInfo startInfo;

        if (extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".bat", StringComparison.OrdinalIgnoreCase))
        {
            // cmd.exe needs its own outer quote pair around the whole command.
            // Every argument is quoted individually so paths with spaces and
            // URL-encoded cursor characters are passed literally.
            var command = "\"" + launcher + "\" "
                + string.Join(" ", arguments.Select(QuoteForCmd));
            startInfo = new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                Arguments = "/d /s /c \"" + command + "\"",
            };
        }
        else if (extension.Equals(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            var shell = FindOnPath("pwsh.exe") ?? "powershell.exe";
            startInfo = new ProcessStartInfo { FileName = shell };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-ExecutionPolicy");
            startInfo.ArgumentList.Add("Bypass");
            startInfo.ArgumentList.Add("-File");
            startInfo.ArgumentList.Add(launcher);
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
        }
        else
        {
            startInfo = new ProcessStartInfo { FileName = launcher };
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
        }

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.RedirectStandardInput = true;
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        startInfo.StandardErrorEncoding = Encoding.UTF8;
        return startInfo;
    }

    private static string QuoteForCmd(string argument) =>
        "\"" + argument.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static string? FindOnPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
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
