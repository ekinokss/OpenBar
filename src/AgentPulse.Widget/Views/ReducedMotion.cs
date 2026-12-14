using System.Runtime.InteropServices;

namespace AgentPulse.Widget.Views;

/// <summary>
/// Reads the Windows client-area animation setting directly. WinRT's
/// UISettings value is cached and did not reliably reflect a runtime change;
/// the documented SystemParametersInfo query does.
/// </summary>
internal static class ReducedMotion
{
    private const uint SpiGetClientAreaAnimation = 0x1042;

    public static bool AnimationsEnabled
    {
        get
        {
            try
            {
                var value = false;
                // Fail closed: if the animation setting cannot be read, prefer
                // static glyphs/borders over continuous animation.
                return SystemParametersInfo(SpiGetClientAreaAnimation, 0, ref value, 0)
                    ? value
                    : false;
            }
            catch
            {
                return false;
            }
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(
        uint action,
        uint parameter,
        ref bool value,
        uint winIni);
}
