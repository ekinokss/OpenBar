using System.Diagnostics;

namespace AgentPulse.Core.Providers.OpenCode;

/// <summary>Metrics for one short-lived CLI invocation.</summary>
public sealed record OpenCodeProcessMetrics(
    string Endpoint,
    TimeSpan Elapsed,
    TimeSpan CpuTime,
    long PeakWorkingSetBytes,
    long PeakPrivateBytes,
    int ExitCode);

/// <summary>Test seam for the one-shot CLI execution primitive.</summary>
public interface IOpenCodeProcessRunner : IOpenCodeCommandRunner
{
}

/// <summary>
/// Legacy one-process-per-request runner. Production OpenCode polling uses
/// <see cref="OpenCodeCliTransport"/> (cache-warmed, bounded CLI) or the
/// retained <see cref="OpenCodeServerTransport"/> experiment. This class
/// routes every child through the centralized start-info factory and can
/// isolate Bun extraction with a caller-owned <c>BUN_TMPDIR</c>.
/// </summary>
public sealed class ProcessOpenCodeCommandRunner : IOpenCodeProcessRunner
{
    private const int MaxOutputCharacters = 4 * 1024 * 1024;

    private readonly string? _configuredCliPath;
    private readonly TimeSpan _timeout;
    private readonly string? _bunTempPath;
    private readonly Action<OpenCodeProcessMetrics>? _onCompleted;

    public ProcessOpenCodeCommandRunner(
        string? configuredCliPath,
        TimeSpan? timeout = null,
        string? bunTempPath = null,
        Action<OpenCodeProcessMetrics>? onCompleted = null)
    {
        _configuredCliPath = configuredCliPath;
        _timeout = timeout ?? TimeSpan.FromSeconds(20);
        _bunTempPath = string.IsNullOrWhiteSpace(bunTempPath) ? null : bunTempPath;
        _onCompleted = onCompleted;
    }

    public async Task<string> RunAsync(string endpoint, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || !endpoint.StartsWith("/api/", StringComparison.Ordinal))
        {
            throw new ArgumentException("Only read-only /api/ endpoints are allowed.", nameof(endpoint));
        }

        var launcher = OpenCodeCliLocator.Find(_configuredCliPath)
            ?? throw new OpenCodeCliNotFoundException();
        launcher = OpenCodeCliLocator.PreferDirectLauncher(launcher);

        if (_bunTempPath is not null)
        {
            Directory.CreateDirectory(_bunTempPath);
        }

        var startInfo = OpenCodeProcessStartInfoFactory.CreateApi(
            launcher,
            _bunTempPath ?? string.Empty,
            "GET",
            endpoint,
            payload: null);
        OpenCodeProcessEnvironment.ApplyClient(startInfo, _bunTempPath);

        using var process = new Process { StartInfo = startInfo };
        var stopwatch = Stopwatch.StartNew();

        if (!process.Start())
        {
            throw new InvalidOperationException("The OpenCode CLI process could not be started.");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var samplerCts = new CancellationTokenSource();
        var processSampleTask = SampleProcessAsync(process, samplerCts.Token);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            samplerCts.Cancel();
            stopwatch.Stop();
            var sample = await SafeSampleAsync(processSampleTask).ConfigureAwait(false);
            ReportMetrics(endpoint, process, stopwatch.Elapsed, sample.WorkingSet, sample.Private, exitCode: -1);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException($"The OpenCode CLI did not answer within {_timeout.TotalSeconds:0} seconds.");
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        samplerCts.Cancel();
        stopwatch.Stop();
        var sampled = await SafeSampleAsync(processSampleTask).ConfigureAwait(false);
        ReportMetrics(endpoint, process, stopwatch.Elapsed, sampled.WorkingSet, sampled.Private, process.ExitCode);

        if (stdout.Length > MaxOutputCharacters)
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

        if (string.IsNullOrWhiteSpace(stdout))
        {
            throw new InvalidDataException("The OpenCode CLI returned an empty response.");
        }

        return stdout;
    }

    private void ReportMetrics(
        string endpoint,
        Process process,
        TimeSpan elapsed,
        long peakWorkingSetBytes,
        long peakPrivateBytes,
        int exitCode)
    {
        if (_onCompleted is null)
        {
            return;
        }

        TimeSpan cpu = TimeSpan.Zero;
        try
        {
            cpu = process.TotalProcessorTime;
        }
        catch
        {
        }

        try
        {
            _onCompleted(new OpenCodeProcessMetrics(
                endpoint,
                elapsed,
                cpu,
                peakWorkingSetBytes,
                peakPrivateBytes,
                exitCode));
        }
        catch
        {
            // Diagnostics callbacks must never affect the request.
        }
    }

    private static async Task<(long WorkingSet, long Private)> SampleProcessAsync(
        Process process,
        CancellationToken cancellationToken)
    {
        long peakWorkingSet = 0;
        long peakPrivate = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (process.HasExited)
                {
                    break;
                }

                peakWorkingSet = Math.Max(peakWorkingSet, process.WorkingSet64);
                peakPrivate = Math.Max(peakPrivate, process.PrivateMemorySize64);
            }
            catch
            {
                break;
            }

            try
            {
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        return (peakWorkingSet, peakPrivate);
    }

    private static async Task<(long WorkingSet, long Private)> SafeSampleAsync(
        Task<(long WorkingSet, long Private)> task)
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch
        {
            return (0, 0);
        }
    }

    private static void TryKill(Process process)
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
            // The process may have exited between the check and the kill.
        }
    }
}
