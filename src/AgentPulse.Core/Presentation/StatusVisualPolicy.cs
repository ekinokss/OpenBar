using AgentPulse.Core.Models;

namespace AgentPulse.Core.Presentation;

public enum StatusIndicatorKind
{
    Dot = 0,
    Spinner = 1,
    Check = 2,
    Clock = 3,
}

/// <summary>
/// Shape, color and animation semantics for one session status. The glyph and
/// brush keys are shared by the flyout, summary cards and taskbar preview so
/// Active, Needs you and Finished cannot collapse into the same appearance.
/// </summary>
public sealed record StatusVisual(
    StatusIndicatorKind Kind,
    string BrushKey,
    string Glyph,
    string Label,
    bool Animated);

public static class StatusVisualPolicy
{
    public const string ActiveBrushKey = "AccentTextFillColorPrimaryBrush";
    public const string FinishedBrushKey = "SystemFillColorSuccessBrush";
    public const string AttentionBrushKey = "SystemFillColorCautionBrush";
    public const string IdleBrushKey = "TextFillColorTertiaryBrush";
    public const string UnknownBrushKey = "TextFillColorDisabledBrush";
    public const string FailureBrushKey = "SystemFillColorCriticalBrush";

    public const string CheckGlyph = "\uE73E";
    public const string ClockGlyph = "\uE823";

    public static StatusVisual For(AgentSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (session.NeedsAttention || session.Status == AgentStatus.AwaitingAttention)
        {
            return Waiting;
        }

        return For(session.Status);
    }

    public static StatusVisual For(AgentStatus status) => status switch
    {
        AgentStatus.Running => Active,
        AgentStatus.Completed => Finished,
        AgentStatus.AwaitingAttention => Waiting,
        AgentStatus.Failed => Failed,
        AgentStatus.Idle => Idle,
        _ => Unknown,
    };

    public static StatusVisual Active { get; } = new(
        StatusIndicatorKind.Spinner,
        ActiveBrushKey,
        ActivitySpinner.Frames[0],
        "Running",
        Animated: true);

    public static StatusVisual Finished { get; } = new(
        StatusIndicatorKind.Check,
        FinishedBrushKey,
        CheckGlyph,
        "Finished",
        Animated: false);

    public static StatusVisual Waiting { get; } = new(
        StatusIndicatorKind.Clock,
        AttentionBrushKey,
        ClockGlyph,
        "Needs you",
        Animated: false);

    public static StatusVisual Idle { get; } = new(
        StatusIndicatorKind.Dot,
        IdleBrushKey,
        string.Empty,
        "Idle",
        Animated: false);

    public static StatusVisual Unknown { get; } = new(
        StatusIndicatorKind.Dot,
        UnknownBrushKey,
        string.Empty,
        "Unknown",
        Animated: false);

    public static StatusVisual Failed { get; } = new(
        StatusIndicatorKind.Dot,
        FailureBrushKey,
        string.Empty,
        "Failed",
        Animated: false);

    /// <summary>Stale/last-known running state: keep the running shape, but muted and static.</summary>
    public static StatusVisual StaleRunning { get; } = new(
        StatusIndicatorKind.Spinner,
        IdleBrushKey,
        ActivitySpinner.Frames[0],
        "Running, last known",
        Animated: false);
}
