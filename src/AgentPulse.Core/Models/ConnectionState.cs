namespace AgentPulse.Core.Models;

/// <summary>State of the data feed, independent of the session data itself.</summary>
public enum ConnectionState
{
    Disconnected = 0,
    Connecting = 1,
    Connected = 2,
    Stale = 3,
}
