using System.Diagnostics;

namespace AgentPulse.Core.Diagnostics;

/// <summary>Trace-only diagnostics. WidBar surfaces these lines in its developer console.</summary>
public static class AgentPulseLog
{
    public static void Write(string message)
    {
        var safe = DiagnosticsRedaction.Redact(message);
        Trace.WriteLine("[AgentPulse] " + safe);
    }
}
