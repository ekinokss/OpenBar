namespace AgentPulse.Core.Providers.OpenCode;

/// <summary>Executes one read-only OpenCode API request.</summary>
public interface IOpenCodeCommandRunner
{
    Task<string> RunAsync(string endpoint, CancellationToken cancellationToken);
}
