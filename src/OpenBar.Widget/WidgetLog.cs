using System.Diagnostics;
using OpenBar.Core.Diagnostics;

namespace OpenBar.Widget;

internal static class WidgetLog
{
    public static void Write(string message) => OpenBarLog.Write(message);

    public static void Write(Exception exception) =>
        Trace.WriteLine("[OpenBar] " + DiagnosticsRedaction.SafeException(exception));
}
