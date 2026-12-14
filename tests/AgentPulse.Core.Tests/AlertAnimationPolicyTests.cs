using AgentPulse.Core.Models;
using AgentPulse.Core.Presentation;

namespace AgentPulse.Core.Tests;

public sealed class AlertAnimationPolicyTests
{
    [Fact]
    public void NewVisiblePulseRuns()
    {
        Assert.Equal(
            AlertAnimationAction.Pulse,
            AlertAnimationPolicy.Decide(
                NotificationPriority.Green,
                previewVisible: true,
                animationsEnabled: true,
                pulseApplies: true,
                pulseToken: 2,
                consumedToken: 1));
    }

    [Fact]
    public void ReducedMotionShowsTheStaticIndicator()
    {
        Assert.Equal(
            AlertAnimationAction.Static,
            AlertAnimationPolicy.Decide(
                NotificationPriority.Yellow,
                previewVisible: true,
                animationsEnabled: false,
                pulseApplies: true,
                pulseToken: 2,
                consumedToken: 1));
    }

    [Fact]
    public void HiddenPreviewConsumesThePulseAndStaysStatic()
    {
        Assert.Equal(
            AlertAnimationAction.Static,
            AlertAnimationPolicy.Decide(
                NotificationPriority.Green,
                previewVisible: false,
                animationsEnabled: true,
                pulseApplies: true,
                pulseToken: 2,
                consumedToken: 1));
    }

    [Fact]
    public void AlreadyConsumedTokenDoesNotReplay()
    {
        Assert.Equal(
            AlertAnimationAction.Static,
            AlertAnimationPolicy.Decide(
                NotificationPriority.Green,
                previewVisible: true,
                animationsEnabled: true,
                pulseApplies: true,
                pulseToken: 2,
                consumedToken: 2));
    }

    [Fact]
    public void PulseForAnotherProjectDoesNotAnimate()
    {
        Assert.Equal(
            AlertAnimationAction.Static,
            AlertAnimationPolicy.Decide(
                NotificationPriority.Green,
                previewVisible: true,
                animationsEnabled: true,
                pulseApplies: false,
                pulseToken: 3,
                consumedToken: 1));
    }

    [Fact]
    public void NoAlertHasNoIndicator()
    {
        Assert.Equal(
            AlertAnimationAction.None,
            AlertAnimationPolicy.Decide(
                NotificationPriority.None,
                previewVisible: true,
                animationsEnabled: true,
                pulseApplies: false,
                pulseToken: 0,
                consumedToken: 0));
    }
}
