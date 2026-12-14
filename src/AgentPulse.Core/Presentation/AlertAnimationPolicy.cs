using AgentPulse.Core.Models;

namespace AgentPulse.Core.Presentation;

/// <summary>Which finite preview animation, if any, should run for the current state.</summary>
public enum AlertAnimationAction
{
    None = 0,
    Static = 1,
    Pulse = 2,
}

/// <summary>
/// Pure animation decision. A pulse requires a visible preview, animations
/// enabled by the system, an alert that applies to this instance, and a pulse
/// token that has not been consumed yet. Hidden previews consume the token and
/// only show the persistent indicator on reveal.
/// </summary>
public static class AlertAnimationPolicy
{
    public static AlertAnimationAction Decide(
        NotificationPriority alert,
        bool previewVisible,
        bool animationsEnabled,
        bool pulseApplies,
        long pulseToken,
        long consumedToken)
    {
        if (alert == NotificationPriority.None)
        {
            return AlertAnimationAction.None;
        }

        if (!previewVisible || !animationsEnabled || !pulseApplies)
        {
            return AlertAnimationAction.Static;
        }

        return pulseToken > consumedToken
            ? AlertAnimationAction.Pulse
            : AlertAnimationAction.Static;
    }
}
