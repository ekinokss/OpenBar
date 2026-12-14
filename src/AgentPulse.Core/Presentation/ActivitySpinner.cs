namespace AgentPulse.Core.Presentation;

/// <summary>
/// OpenCode 2.2.7's default TUI spinner. The frame set and cadence match
/// <c>packages/tui/src/component/spinner-frames.ts</c> and
/// <c>spinner.tsx</c>; Agent Pulse renders the same glyphs instead of a
/// generic Windows progress ring.
/// </summary>
public static class ActivitySpinner
{
    public const int FrameIntervalMilliseconds = 80;

    public static readonly IReadOnlyList<string> Frames = new[]
    {
        "\u280B", // ⠋
        "\u2819", // ⠙
        "\u2839", // ⠹
        "\u2838", // ⠸
        "\u283C", // ⠼
        "\u2834", // ⠴
        "\u2826", // ⠦
        "\u2827", // ⠧
        "\u2807", // ⠇
        "\u280F", // ⠏
    };

    public static string FrameAt(int index)
    {
        var count = Frames.Count;
        var normalized = ((index % count) + count) % count;
        return Frames[normalized];
    }

    public static int NextFrame(int index) => (index + 1) % Frames.Count;
}

/// <summary>
/// Pure lifecycle decision for the spinner driver. A spinner is only animated
/// while at least one visible target group has an eligible running target and
/// the system permits animation. Preview and flyout visibility are independent.
/// </summary>
public static class SpinnerAnimationPolicy
{
    public static bool ShouldAnimate(
        bool visible,
        bool animationsEnabled,
        int activeTargets) =>
        visible && animationsEnabled && activeTargets > 0;

    public static string StaticFrame => ActivitySpinner.Frames[0];
}
