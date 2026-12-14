namespace AgentPulse.Core.State;

/// <summary>
/// Process-wide arbitration between individual Mark read actions and one bulk
/// operation. The default shared instance is used by every compatible widget
/// instance in the same process.
/// </summary>
public sealed class SessionOperationCoordinator
{
    public static SessionOperationCoordinator Shared { get; } = new();

    private readonly object _sync = new();
    private readonly HashSet<string> _sessions = new(StringComparer.Ordinal);
    private bool _bulk;

    public bool IsBulkActive
    {
        get
        {
            lock (_sync)
            {
                return _bulk;
            }
        }
    }

    public bool TryEnterIndividual(string sessionId, out string? conflict)
    {
        lock (_sync)
        {
            if (_bulk)
            {
                conflict = "bulk";
                return false;
            }

            if (!_sessions.Add(sessionId))
            {
                conflict = "session";
                return false;
            }

            conflict = null;
            return true;
        }
    }

    public void ExitIndividual(string sessionId)
    {
        lock (_sync)
        {
            _sessions.Remove(sessionId);
        }
    }

    public bool TryBeginBulk(out string? conflict)
    {
        lock (_sync)
        {
            if (_bulk)
            {
                conflict = "bulk";
                return false;
            }

            if (_sessions.Count > 0)
            {
                conflict = "session";
                return false;
            }

            _bulk = true;
            conflict = null;
            return true;
        }
    }

    public void EndBulk()
    {
        lock (_sync)
        {
            _bulk = false;
        }
    }

    public bool TryEnterBulkSession(string sessionId)
    {
        lock (_sync)
        {
            return _bulk && _sessions.Add(sessionId);
        }
    }

    public void ExitBulkSession(string sessionId)
    {
        lock (_sync)
        {
            _sessions.Remove(sessionId);
        }
    }
}
