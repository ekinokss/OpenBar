using AgentPulse.Core.Models;
using AgentPulse.Core.Settings;

namespace AgentPulse.Core.Presentation;

/// <summary>
/// Pure presentation model for the taskbar preview. Keeps state-to-text rules
/// out of the WinUI view and makes density behavior explicit. The indicator
/// carries a distinct shape and color for Active, Needs you and Finished; the
/// green/yellow notification border remains a separate priority layer.
/// </summary>
public sealed record PreviewPresentation(
    string Primary,
    string Secondary,
    string DotBrushKey,
    string SecondaryBrushKey,
    string AutomationName)
{
    public StatusIndicatorKind IndicatorKind { get; init; } = StatusIndicatorKind.Dot;

    public string IndicatorGlyph { get; init; } = string.Empty;

    public static PreviewPresentation From(PulseViewState state, DisplayDensity density)
    {
        ArgumentNullException.ThrowIfNull(state);
        var comfortable = density == DisplayDensity.Comfortable;
        var countSuffix = state.SessionsTruncated || state.MissingActiveSessions > 0 ? "+" : string.Empty;
        var attentionQualified = state.AttentionPartial
            || !state.AttentionAvailable
            || state.UnverifiedAttentionCount > 0
            || state.HasExpiredAttention;
        var attentionSuffix = attentionQualified ? "*" : string.Empty;
        var partialNote = state.SessionsTruncated
            ? ", partial session list"
            : state.MissingActiveSessions > 0
                ? ", active sessions outside window"
                : string.Empty;
        var attentionNote = attentionQualified ? ", attention coverage partial" : string.Empty;
        var unverifiedCount = Math.Max(state.UnverifiedSessionCount, state.AttentionUnverified);
        var unverifiedNote = unverifiedCount > 0 ? $", {unverifiedCount} unverified" : string.Empty;
        var expiredNote = state.HasExpiredAttention
            ? $", {state.ExpiredAttention} retained request(s) expired"
            : string.Empty;

        if (state.IsDisconnected)
        {
            return Create(
                "offline",
                "OpenCode not reachable",
                "TextFillColorDisabledBrush",
                "TextFillColorSecondaryBrush",
                "Agent Pulse, OpenCode offline",
                StatusIndicatorKind.Dot);
        }

        if (state.IsStale)
        {
            if (state.ActiveCount > 0)
            {
                var active = Count(state.ActiveCount, countSuffix, "active", "active");
                return Create(
                    "stale",
                    comfortable ? $"{active} (last known)" : active,
                    "TextFillColorTertiaryBrush",
                    "TextFillColorSecondaryBrush",
                    $"Agent Pulse, stale data, {active}{unverifiedNote}{expiredNote}{attentionNote}{partialNote}",
                    StatusIndicatorKind.Dot);
            }

            if (state.HasAttention)
            {
                var attention = AttentionCountText(state.AttentionCount, countSuffix + attentionSuffix);
                return Create(
                    "stale",
                    comfortable ? $"{attention} (last known)" : attention,
                    "SystemFillColorCautionBrush",
                    "SystemFillColorCautionBrush",
                    $"Agent Pulse, stale data, {attention}{unverifiedNote}{expiredNote}{attentionNote}{partialNote}",
                    StatusIndicatorKind.Clock,
                    StatusVisualPolicy.ClockGlyph);
            }

            return Create(
                "stale",
                comfortable ? "last known activity" : "OpenCode",
                "TextFillColorTertiaryBrush",
                "TextFillColorSecondaryBrush",
                $"Agent Pulse, stale data{unverifiedNote}{expiredNote}{attentionNote}{partialNote}",
                StatusIndicatorKind.Dot);
        }

        if (state.HasAttention)
        {
            var attention = AttentionCountText(state.AttentionCount, countSuffix + attentionSuffix);
            if (state.ActiveCount > 0)
            {
                var active = Count(state.ActiveCount, countSuffix, "active", "active");
                var secondary = attention;
                var subagentNote = state.SubagentCount > 0
                    ? $", {Count(state.SubagentCount, countSuffix, "subagent", "subagents")}"
                    : string.Empty;
                return Create(
                    active,
                    secondary,
                    "SystemFillColorCautionBrush",
                    "SystemFillColorCautionBrush",
                    $"Agent Pulse, {active}, {attention}{subagentNote}{unverifiedNote}{expiredNote}{attentionNote}{partialNote}",
                    StatusIndicatorKind.Clock,
                    StatusVisualPolicy.ClockGlyph);
            }

            return Create(
                attention,
                comfortable ? "waiting for input" : "OpenCode",
                "SystemFillColorCautionBrush",
                "SystemFillColorCautionBrush",
                $"Agent Pulse, {attention}{unverifiedNote}{expiredNote}{attentionNote}{partialNote}",
                StatusIndicatorKind.Clock,
                StatusVisualPolicy.ClockGlyph);
        }

        if (state.UnreadCount > 0)
        {
            var unread = Count(state.UnreadCount, countSuffix, "unread", "unread");
            var active = state.ActiveCount > 0
                ? Count(state.ActiveCount, countSuffix, "active", "active")
                : null;
            var secondary = active ?? (comfortable ? "successful, not viewed" : "OpenCode");
            return Create(
                unread,
                secondary,
                "SystemFillColorSuccessBrush",
                "TextFillColorSecondaryBrush",
                $"Agent Pulse, {unread}{unverifiedNote}{expiredNote}{attentionNote}{partialNote}{(active is null ? string.Empty : ", " + active)}",
                StatusIndicatorKind.Check,
                StatusVisualPolicy.CheckGlyph);
        }

        if (!state.LiveStatusAvailable && state.UnknownCount > 0 && state.ActiveCount == 0)
        {
            return Create(
                "status ?",
                comfortable ? "live status unavailable" : "status limited",
                "TextFillColorTertiaryBrush",
                "TextFillColorSecondaryBrush",
                $"Agent Pulse, live status unavailable, {state.UnknownCount} unknown sessions{unverifiedNote}{expiredNote}{partialNote}",
                StatusIndicatorKind.Dot);
        }

        if (state.ActiveCount > 0)
        {
            var active = Count(state.ActiveCount, countSuffix, "active", "active");
            var secondary = state.SubagentCount > 0
                ? (comfortable
                    ? Count(state.SubagentCount, countSuffix, "subagent", "subagents")
                    : $"{state.SubagentCount} sub")
                : "OpenCode";
            return Create(
                active,
                secondary,
                StatusVisualPolicy.ActiveBrushKey,
                "TextFillColorSecondaryBrush",
                $"Agent Pulse, {active}, {secondary}{unverifiedNote}{expiredNote}{attentionNote}{partialNote}",
                StatusIndicatorKind.Spinner,
                ActivitySpinner.Frames[0]);
        }

        if (state.MissingActiveSessions > 0 && state.ActiveCount == 0)
        {
            return Create(
                "active ?",
                comfortable ? "active sessions outside window" : "outside window",
                "TextFillColorTertiaryBrush",
                "TextFillColorSecondaryBrush",
                $"Agent Pulse, {state.MissingActiveSessions} active sessions outside the fetched window",
                StatusIndicatorKind.Dot);
        }

        if (state.FinishedCount > 0 && state.IdleCount == 0)
        {
            var finished = Count(state.FinishedCount, countSuffix, "done", "done");
            return Create(
                finished,
                comfortable ? "finished recently" : "OpenCode",
                StatusVisualPolicy.FinishedBrushKey,
                "TextFillColorSecondaryBrush",
                $"Agent Pulse, {finished}, finished in the last 30 minutes{unverifiedNote}{expiredNote}{attentionNote}{partialNote}",
                StatusIndicatorKind.Check,
                StatusVisualPolicy.CheckGlyph);
        }

        // Unknown attention must never fall through to a plain idle claim.
        // Aggregate-only unverified observations have no session row; the
        // preview says so explicitly instead of fabricating one.
        if (unverifiedCount > 0 || !state.AttentionAvailable || state.HasExpiredAttention)
        {
            var primary = unverifiedCount > 0
                ? Count(unverifiedCount, countSuffix, "unverified", "unverified")
                : !state.AttentionAvailable
                    ? "attention ?"
                    : Count(state.ExpiredAttention, countSuffix, "expired", "expired");
            return Create(
                primary,
                comfortable ? "attention not verified" : "OpenCode",
                "TextFillColorSecondaryBrush",
                "TextFillColorSecondaryBrush",
                $"Agent Pulse, {primary}, attention unverified{expiredNote}{partialNote}",
                StatusIndicatorKind.Dot);
        }

        return Create(
            "idle",
            "OpenCode",
            "TextFillColorTertiaryBrush",
            "TextFillColorSecondaryBrush",
            $"Agent Pulse, idle{partialNote}",
            StatusIndicatorKind.Dot);
    }

    private static PreviewPresentation Create(
        string primary,
        string secondary,
        string dotBrushKey,
        string secondaryBrushKey,
        string automationName,
        StatusIndicatorKind indicatorKind,
        string indicatorGlyph = "") => new(
            primary,
            secondary,
            dotBrushKey,
            secondaryBrushKey,
            automationName)
        {
            IndicatorKind = indicatorKind,
            IndicatorGlyph = indicatorGlyph,
        };

    private static string Count(int value, string suffix, string singular, string plural) =>
        value == 1 ? $"1{suffix} {singular}" : $"{value}{suffix} {plural}";

    private static string AttentionCountText(int value, string suffix) =>
        value == 1 ? $"1{suffix} needs you" : $"{value}{suffix} need you";
}
