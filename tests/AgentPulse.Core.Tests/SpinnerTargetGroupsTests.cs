using AgentPulse.Core.Presentation;

namespace AgentPulse.Core.Tests;

public sealed class SpinnerTargetGroupsTests
{
    [Fact]
    public void VisiblePreviewWithClosedFlyoutAnimates()
    {
        var groups = new SpinnerTargetGroups();
        groups.SetTargets("preview", 1);
        groups.SetVisible("preview", true);
        groups.SetTargets("flyout", 3);
        groups.SetVisible("flyout", false);

        Assert.Equal(1, groups.ActiveTargetCount);
        Assert.True(groups.ShouldAnimate(animationsEnabled: true));
    }

    [Fact]
    public void VisiblePreviewAndVisibleFlyoutAnimateBoth()
    {
        var groups = new SpinnerTargetGroups();
        groups.SetTargets("preview", 1);
        groups.SetVisible("preview", true);
        groups.SetTargets("flyout", 3);
        groups.SetVisible("flyout", true);

        Assert.Equal(4, groups.ActiveTargetCount);
        Assert.True(groups.ShouldAnimate(animationsEnabled: true));
    }

    [Fact]
    public void HiddenPreviewWithVisibleFlyoutAnimatesFlyout()
    {
        var groups = new SpinnerTargetGroups();
        groups.SetTargets("preview", 1);
        groups.SetVisible("preview", false);
        groups.SetTargets("flyout", 3);
        groups.SetVisible("flyout", true);

        Assert.Equal(3, groups.ActiveTargetCount);
        Assert.True(groups.ShouldAnimate(animationsEnabled: true));
    }

    [Fact]
    public void BothHiddenStops()
    {
        var groups = new SpinnerTargetGroups();
        groups.SetTargets("preview", 1);
        groups.SetVisible("preview", false);
        groups.SetTargets("flyout", 3);
        groups.SetVisible("flyout", false);

        Assert.Equal(0, groups.ActiveTargetCount);
        Assert.False(groups.ShouldAnimate(animationsEnabled: true));
    }

    [Fact]
    public void UnloadedFlyoutDoesNotGloballyPauseThePreview()
    {
        var groups = new SpinnerTargetGroups();
        groups.SetTargets("preview", 1);
        groups.SetVisible("preview", true);
        groups.SetTargets("flyout", 3);
        groups.SetVisible("flyout", true);

        groups.RemoveGroup("flyout");

        Assert.Equal(1, groups.ActiveTargetCount);
        Assert.True(groups.ShouldAnimate(animationsEnabled: true));
    }

    [Fact]
    public void UnloadedPreviewLeavesTheFlyoutAnimating()
    {
        var groups = new SpinnerTargetGroups();
        groups.SetTargets("preview", 1);
        groups.SetVisible("preview", true);
        groups.SetTargets("flyout", 2);
        groups.SetVisible("flyout", true);

        groups.RemoveGroup("preview");

        Assert.Equal(2, groups.ActiveTargetCount);
        Assert.True(groups.ShouldAnimate(animationsEnabled: true));
    }

    [Fact]
    public void StatusTransitionUnregistersThePreviewTarget()
    {
        var groups = new SpinnerTargetGroups();
        groups.SetTargets("preview", 1);
        groups.SetVisible("preview", true);
        Assert.True(groups.ShouldAnimate(animationsEnabled: true));

        // Running finished or became a waiting/check icon.
        groups.SetTargets("preview", 0);

        Assert.Equal(0, groups.ActiveTargetCount);
        Assert.False(groups.ShouldAnimate(animationsEnabled: true));
    }

    [Fact]
    public void NoActiveSessionsStops()
    {
        var groups = new SpinnerTargetGroups();
        groups.SetTargets("preview", 0);
        groups.SetVisible("preview", true);
        groups.SetTargets("flyout", 0);
        groups.SetVisible("flyout", true);

        Assert.False(groups.ShouldAnimate(animationsEnabled: true));
    }

    [Fact]
    public void ReducedMotionStopsEvenWithVisibleTargets()
    {
        var groups = new SpinnerTargetGroups();
        groups.SetTargets("preview", 1);
        groups.SetVisible("preview", true);
        groups.SetTargets("flyout", 3);
        groups.SetVisible("flyout", true);

        Assert.False(groups.ShouldAnimate(animationsEnabled: false));
    }

    [Fact]
    public void ClearRemovesAllTargetsAndStops()
    {
        var groups = new SpinnerTargetGroups();
        groups.SetTargets("preview", 1);
        groups.SetVisible("preview", true);
        groups.SetTargets("flyout", 3);
        groups.SetVisible("flyout", true);

        groups.Clear();

        Assert.Equal(0, groups.ActiveTargetCount);
        Assert.False(groups.HasAnyTarget);
        Assert.False(groups.ShouldAnimate(animationsEnabled: true));
    }
}
