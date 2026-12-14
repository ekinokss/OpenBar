namespace AgentPulse.Core.Providers.OpenCode;

/// <summary>
/// Performs exactly one authorized OpenCode write: acknowledging a session's
/// observed completion through <c>session.view</c>. It never sends prompts,
/// answers forms, approves permissions or changes session content.
/// </summary>
public interface IOpenCodeSessionViewWriter
{
    Task WriteAsync(
        string sessionId,
        long idleEpochMilliseconds,
        CancellationToken cancellationToken);
}

/// <summary>
/// Legacy one-process-per-write implementation. Production uses
/// <see cref="OpenCodeServerTransport"/> through the shared registry.
/// </summary>
public sealed class ProcessOpenCodeSessionViewWriter : IOpenCodeSessionViewWriter
{
    private const int MaxOutputCharacters = 64 * 1024;

    private readonly string? _configuredCliPath;
    private readonly TimeSpan _timeout;
    private readonly string? _bunTempPath;

    public ProcessOpenCodeSessionViewWriter(
        string? configuredCliPath,
        TimeSpan? timeout = null,
        string? bunTempPath = null)
    {
        _configuredCliPath = configuredCliPath;
        _timeout = timeout ?? TimeSpan.FromSeconds(20);
        _bunTempPath = string.IsNullOrWhiteSpace(bunTempPath) ? null : bunTempPath;
    }

    public async Task WriteAsync(
        string sessionId,
        long idleEpochMilliseconds,
        CancellationToken cancellationToken)
    {
        if (!IsSessionId(sessionId))
        {
            throw new ArgumentException("A valid OpenCode session id is required.", nameof(sessionId));
        }

        if (idleEpochMilliseconds <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(idleEpochMilliseconds),
                "The idle watermark must be an observed epoch-millisecond value.");
        }

        var launcher = OpenCodeCliLocator.Find(_configuredCliPath)
            ?? throw new OpenCodeCliNotFoundException();
        launcher = OpenCodeCliLocator.PreferDirectLauncher(launcher);
        var endpoint = "/api/session/" + Uri.EscapeDataString(sessionId) + "/view";
        var payload = "{\"idle\":" + idleEpochMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";

        if (_bunTempPath is not null)
        {
            Directory.CreateDirectory(_bunTempPath);
        }

        var startInfo = OpenCodeProcessStartInfoFactory.CreateApi(
            launcher,
            _bunTempPath ?? string.Empty,
            "POST",
            endpoint,
            payload);
        OpenCodeProcessEnvironment.ApplyClient(startInfo, _bunTempPath);

        using var process = new System.Diagnostics.Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException("The OpenCode CLI process could not be started.");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException(
                $"The OpenCode CLI did not answer within {_timeout.TotalSeconds:0} seconds.");
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (stdout.Length > MaxOutputCharacters || stderr.Length > MaxOutputCharacters)
        {
            throw new OpenCodeResponseTooLargeException();
        }

        if (process.ExitCode != 0)
        {
            throw new OpenCodeCommandException(
                endpoint,
                process.ExitCode,
                stdout + Environment.NewLine + stderr);
        }

        // A successful write returns no body. The caller must fetch the session
        // again and verify time.viewed; this method deliberately proves nothing
        // beyond the CLI exiting successfully.
    }

    private static bool IsSessionId(string value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.StartsWith("ses_", StringComparison.Ordinal)
        && value.Length > 4
        && value.Skip(4).All(char.IsLetterOrDigit);

    private static void TryKill(System.Diagnostics.Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
    }
}
