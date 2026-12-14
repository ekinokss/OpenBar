using AgentPulse.Core.Models;
using AgentPulse.Core.Presentation;
using AgentPulse.Core.Settings;

namespace AgentPulse.Core.Tests;

public sealed class StatusVisualTests
{
    [Fact]
    public void ActiveFinishedWaitingAndIdleHaveDistinctShapeAndColor()
    {
        var active = StatusVisualPolicy.For(AgentStatus.Running);
        var finished = StatusVisualPolicy.For(AgentStatus.Completed);
        var waiting = StatusVisualPolicy.For(AgentStatus.AwaitingAttention);
        var idle = StatusVisualPolicy.For(AgentStatus.Idle);
        var unknown = StatusVisualPolicy.For(AgentStatus.Unknown);

        Assert.Equal(StatusIndicatorKind.Spinner, active.Kind);
        Assert.Equal(StatusVisualPolicy.ActiveBrushKey, active.BrushKey);
        Assert.True(active.Animated);
        Assert.Equal(ActivitySpinner.Frames[0], active.Glyph);

        Assert.Equal(StatusIndicatorKind.Check, finished.Kind);
        Assert.Equal(StatusVisualPolicy.FinishedBrushKey, finished.BrushKey);
        Assert.False(finished.Animated);
        Assert.Equal(StatusVisualPolicy.CheckGlyph, finished.Glyph);

        Assert.Equal(StatusIndicatorKind.Clock, waiting.Kind);
        Assert.Equal(StatusVisualPolicy.AttentionBrushKey, waiting.BrushKey);
        Assert.False(waiting.Animated);

        Assert.Equal(StatusIndicatorKind.Dot, idle.Kind);
        Assert.Equal(StatusVisualPolicy.IdleBrushKey, idle.BrushKey);
        Assert.Equal(StatusIndicatorKind.Dot, unknown.Kind);
        Assert.Equal(StatusVisualPolicy.UnknownBrushKey, unknown.BrushKey);

        Assert.Equal(4, new[]
        {
            active.BrushKey,
            finished.BrushKey,
            waiting.BrushKey,
            idle.BrushKey,
        }.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void AttentionOverridesAnOtherwiseRunningSession()
    {
        var session = new AgentSession
        {
            Id = "ses_running_waiting",
            Title = "waiting",
            Status = AgentStatus.Running,
            PendingInput = PendingInputKind.Question,
            LastActivity = DateTimeOffset.UtcNow,
        };

        var visual = StatusVisualPolicy.For(session);

        Assert.Equal(StatusIndicatorKind.Clock, visual.Kind);
        Assert.Equal(StatusVisualPolicy.AttentionBrushKey, visual.BrushKey);
        Assert.False(visual.Animated);
    }

    [Fact]
    public void StaleRunningKeepsTheShapeButIsMutedAndStatic()
    {
        Assert.Equal(StatusIndicatorKind.Spinner, StatusVisualPolicy.StaleRunning.Kind);
        Assert.Equal(StatusVisualPolicy.IdleBrushKey, StatusVisualPolicy.StaleRunning.BrushKey);
        Assert.False(StatusVisualPolicy.StaleRunning.Animated);
    }

    [Fact]
    public void SpinnerFramesMatchOpenCodeAndAdvanceAtEightyMilliseconds()
    {
        Assert.Equal(80, ActivitySpinner.FrameIntervalMilliseconds);
        Assert.Equal(
            new[] { "⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏" },
            ActivitySpinner.Frames);
        Assert.Equal("⠋", ActivitySpinner.FrameAt(0));
        Assert.Equal("⠏", ActivitySpinner.FrameAt(9));
        Assert.Equal("⠋", ActivitySpinner.FrameAt(10));
        Assert.Equal(1, ActivitySpinner.NextFrame(0));
        Assert.Equal(0, ActivitySpinner.NextFrame(9));
    }

    [Theory]
    [InlineData(true, true, 1, true)]
    [InlineData(true, true, 0, false)]
    [InlineData(true, false, 3, false)]
    [InlineData(false, true, 3, false)]
    [InlineData(false, false, 3, false)]
    public void SpinnerLifecycleRequiresVisibilityMotionAndARunningTarget(
        bool visible,
        bool animationsEnabled,
        int activeTargets,
        bool expected)
    {
        Assert.Equal(
            expected,
            SpinnerAnimationPolicy.ShouldAnimate(visible, animationsEnabled, activeTargets));
    }

    [Fact]
    public void ReducedMotionUsesTheStaticFirstFrame()
    {
        Assert.Equal(ActivitySpinner.Frames[0], SpinnerAnimationPolicy.StaticFrame);
    }

    [Fact]
    public void ActivePreviewUsesCyanSpinnerAndFinishedUsesGreenCheck()
    {
        var active = PreviewPresentation.From(State(active: 2), DisplayDensity.Compact);
        var finished = PreviewPresentation.From(State(finished: 2), DisplayDensity.Compact);
        var attention = PreviewPresentation.From(State(attention: 1), DisplayDensity.Compact);
        var unread = PreviewPresentation.From(State(unread: 2), DisplayDensity.Compact);
        var idle = PreviewPresentation.From(State(), DisplayDensity.Compact);

        Assert.Equal("2 active", active.Primary);
        Assert.Equal(StatusIndicatorKind.Spinner, active.IndicatorKind);
        Assert.Equal(StatusVisualPolicy.ActiveBrushKey, active.DotBrushKey);

        Assert.Equal("2 done", finished.Primary);
        Assert.Equal(StatusIndicatorKind.Check, finished.IndicatorKind);
        Assert.Equal(StatusVisualPolicy.FinishedBrushKey, finished.DotBrushKey);

        Assert.Equal("1 needs you", attention.Primary);
        Assert.Equal(StatusIndicatorKind.Clock, attention.IndicatorKind);
        Assert.Equal(StatusVisualPolicy.AttentionBrushKey, attention.DotBrushKey);

        Assert.Equal("2 unread", unread.Primary);
        Assert.Equal(StatusIndicatorKind.Check, unread.IndicatorKind);
        Assert.Equal(StatusVisualPolicy.FinishedBrushKey, unread.DotBrushKey);

        Assert.Equal("idle", idle.Primary);
        Assert.Equal(StatusIndicatorKind.Dot, idle.IndicatorKind);
        Assert.Equal(StatusVisualPolicy.IdleBrushKey, idle.DotBrushKey);
    }

    [Fact]
    public void CompactAndComfortableRetainTheSameActiveSpinnerSemantics()
    {
        var compact = PreviewPresentation.From(State(active: 1), DisplayDensity.Compact);
        var comfortable = PreviewPresentation.From(State(active: 1), DisplayDensity.Comfortable);

        Assert.Equal("1 active", compact.Primary);
        Assert.Equal("1 active", comfortable.Primary);
        Assert.Equal(StatusIndicatorKind.Spinner, compact.IndicatorKind);
        Assert.Equal(StatusIndicatorKind.Spinner, comfortable.IndicatorKind);
        Assert.Equal(compact.DotBrushKey, comfortable.DotBrushKey);
        Assert.Equal(compact.SecondaryBrushKey, comfortable.SecondaryBrushKey);
    }

    [Fact]
    public void StaleActivePreviewIsMutedAndDoesNotAnimate()
    {
        var preview = PreviewPresentation.From(State(active: 2, stale: true), DisplayDensity.Compact);

        Assert.Equal("stale", preview.Primary);
        Assert.Equal(StatusIndicatorKind.Dot, preview.IndicatorKind);
        Assert.Equal(StatusVisualPolicy.IdleBrushKey, preview.DotBrushKey);
        Assert.Contains("stale", preview.AutomationName);
    }

    [Fact]
    public void AttentionWinsOverActiveInThePreview()
    {
        var preview = PreviewPresentation.From(
            State(active: 2, attention: 1),
            DisplayDensity.Compact);

        Assert.Equal(StatusIndicatorKind.Clock, preview.IndicatorKind);
        Assert.Equal(StatusVisualPolicy.AttentionBrushKey, preview.DotBrushKey);
        Assert.Contains("needs you", preview.Secondary);
    }

    private static PulseViewState State(
        int active = 0,
        int attention = 0,
        int finished = 0,
        int unread = 0,
        int idle = 0,
        int unknown = 0,
        bool stale = false) => new()
    {
        Groups = Array.Empty<SessionGroup>(),
        ActiveCount = active,
        AttentionCount = attention,
        FinishedCount = finished,
        UnreadCount = unread,
        IdleCount = idle,
        UnknownCount = unknown,
        Connection = ConnectionState.Connected,
        IsStale = stale,
        ObservedAt = DateTimeOffset.UtcNow,
        LastSuccessAt = DateTimeOffset.UtcNow,
        Source = "Test",
        Coverage = new AgentSnapshotCoverage
        {
            SessionScope = CoverageScope.Global,
            SessionsComplete = true,
            LiveStatusAvailable = true,
            AttentionScope = CoverageScope.PerSession,
            AttentionCandidates = attention,
            AttentionChecked = attention,
            PermissionApiAvailable = true,
            FormApiAvailable = true,
        },
    };
}
