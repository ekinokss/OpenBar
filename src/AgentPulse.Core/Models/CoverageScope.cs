namespace AgentPulse.Core.Models;

/// <summary>
/// How much of the OpenCode data set a query actually covered. The widget must
/// never present a location-scoped or truncated result as global/complete.
/// </summary>
public enum CoverageScope
{
    Unknown = 0,
    CurrentLocation = 1,
    KnownLocations = 2,
    Global = 3,

    /// <summary>
    /// Pending permissions and forms were queried per session id. Coverage is
    /// bounded by the monitored candidate set, not by a single directory.
    /// </summary>
    PerSession = 4,
}
