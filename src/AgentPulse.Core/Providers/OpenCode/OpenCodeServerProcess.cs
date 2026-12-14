using System.Diagnostics;

namespace AgentPulse.Core.Providers.OpenCode;

/// <summary>Everything the transport needs to start one private server.</summary>
public sealed record OpenCodeServerStartRequest(
    string Launcher,
    string WorkingDirectory,
    string BunTempPath,
    string Password,
    bool DisableAutoUpdate);

/// <summary>Test seam for the long-lived server process.</summary>
public interface IOpenCodeServerProcess : IAsyncDisposable
{
    int Id { get; }

    bool HasExited { get; }

    int? ExitCode { get; }

    StreamWriter StandardInput { get; }

    StreamReader StandardOutput { get; }

    StreamReader StandardError { get; }

    TimeSpan TotalProcessorTime { get; }

    long WorkingSetBytes { get; }

    long PrivateMemoryBytes { get; }

    Task WaitForExitAsync(CancellationToken cancellationToken);

    void Kill();
}

public interface IOpenCodeServerProcessFactory
{
    IOpenCodeServerProcess Start(OpenCodeServerStartRequest request);
}

/// <summary>Starts the official CLI in its supported private stdio-server mode.</summary>
public sealed class SystemOpenCodeServerProcessFactory : IOpenCodeServerProcessFactory
{
    public IOpenCodeServerProcess Start(OpenCodeServerStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var startInfo = OpenCodeProcessStartInfoFactory.CreateServer(
            request.Launcher,
            request.WorkingDirectory);
        OpenCodeProcessEnvironment.ApplyServer(
            startInfo,
            request.BunTempPath,
            request.Password,
            request.DisableAutoUpdate);

        var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException("The OpenCode server process could not be started.");
            }

            return new SystemOpenCodeServerProcess(process);
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    private sealed class SystemOpenCodeServerProcess : IOpenCodeServerProcess
    {
        private readonly Process _process;

        public SystemOpenCodeServerProcess(Process process)
        {
            _process = process;
        }

        public int Id => _process.Id;

        public bool HasExited
        {
            get
            {
                try
                {
                    return _process.HasExited;
                }
                catch
                {
                    return true;
                }
            }
        }

        public int? ExitCode
        {
            get
            {
                try
                {
                    return _process.HasExited ? _process.ExitCode : null;
                }
                catch
                {
                    return null;
                }
            }
        }

        public StreamWriter StandardInput => _process.StandardInput;

        public StreamReader StandardOutput => _process.StandardOutput;

        public StreamReader StandardError => _process.StandardError;

        public TimeSpan TotalProcessorTime
        {
            get
            {
                try
                {
                    return _process.TotalProcessorTime;
                }
                catch
                {
                    return TimeSpan.Zero;
                }
            }
        }

        public long WorkingSetBytes
        {
            get
            {
                try
                {
                    return _process.WorkingSet64;
                }
                catch
                {
                    return 0;
                }
            }
        }

        public long PrivateMemoryBytes
        {
            get
            {
                try
                {
                    return _process.PrivateMemorySize64;
                }
                catch
                {
                    return 0;
                }
            }
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken) =>
            _process.WaitForExitAsync(cancellationToken);

        public void Kill()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // The process may have exited between the check and the kill.
            }
        }

        public ValueTask DisposeAsync()
        {
            try
            {
                StandardInput.Dispose();
            }
            catch
            {
            }

            try
            {
                StandardOutput.Dispose();
            }
            catch
            {
            }

            try
            {
                StandardError.Dispose();
            }
            catch
            {
            }

            _process.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
