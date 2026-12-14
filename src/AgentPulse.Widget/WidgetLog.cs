using System.Diagnostics;
using AgentPulse.Core.Diagnostics;

namespace AgentPulse.Widget;

internal static class WidgetLog
{
    public static void Write(string message) => AgentPulseLog.Write(message);

    public static void Write(Exception exception) =>
        Trace.WriteLine("[AgentPulse] " + DiagnosticsRedaction.SafeException(exception));
}
