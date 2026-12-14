using AgentPulse.Core.Models;

namespace AgentPulse.Core.Providers;

/// <summary>
/// Read-only feed of OpenCode activity. Implementations must never send
/// prompts, answer permissions, or write to OpenCode configuration.
/// </summary>
public interface IActivityProvider : IAsyncDisposable
{
    string Source { get; }

    bool SupportsEventStream { get; }

    AgentSnapshot? Current { get; }

    event EventHandler<AgentSnapshot>? SnapshotChanged;

    Task StartAsync(CancellationToken cancellationToken = default);

    Task<AgentSnapshot> RefreshAsync(CancellationToken cancellationToken = default);

    Task StopAsync();

    /// <summary>
    /// Pauses polling while no surface is visible and refreshes immediately when
    /// activity resumes. UI updates are still delivered when a refresh finishes.
    /// </summary>
    void SetActive(bool active);
}
