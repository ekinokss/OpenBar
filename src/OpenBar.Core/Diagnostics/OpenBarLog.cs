using System.Diagnostics;

namespace OpenBar.Core.Diagnostics;

/// <summary>Trace-only diagnostics. WidBar surfaces these lines in its developer console.</summary>
public static class OpenBarLog
{
    public static void Write(string message)
    {
        var safe = DiagnosticsRedaction.Redact(message);
        Trace.WriteLine("[OpenBar] " + safe);
    }
}
