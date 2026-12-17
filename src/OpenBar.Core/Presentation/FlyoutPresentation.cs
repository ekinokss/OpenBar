using OpenBar.Core.Models;
using OpenBar.Core.State;

namespace OpenBar.Core.Presentation;

public sealed record FlyoutBanner(BannerSeverity Severity, string Title, string Message);

/// <summary>
/// Pure presentation model for the flyout header, aggregate counts, genuine
/// health banner and secondary diagnostics. The session tree itself remains a
/// direct render of the immutable `PulseViewState`.
///
/// Confirmed attention is always reported separately from unverified
/// observations: <see cref="UnverifiedCount"/> is a secondary indicator, never
/// added to the confirmed Needs you count, and unknown attention is shown as
/// "?" rather than a verified zero. Detailed coverage lives in
/// <see cref="DiagnosticsText"/> (tooltip/diagnostics surface); the flyout does
/// not render a persistent diagnostic footer.
/// </summary>
public sealed record FlyoutPresentation(
    string ConnectionLabel,
    string ConnectionBrushKey,
    string ActiveText,
    string AttentionText,
    string FinishedText,
    string? UnverifiedText,
    string DiagnosticsText,
    FlyoutBanner? Banner)
{
    public const int MaxRenderedSessions = 60;

    /// <summary>Sessions that could not be verified this pass (secondary indicator count).</summary>
    public int UnverifiedCount { get; init; }

    /// <summary>Sessions currently hidden locally in OpenBar for this instance.</summary>
    public int HiddenCount { get; init; }

    /// <summary>Single-line diagnostics for automation/help text and legacy callers.</summary>
    public string Footer => DiagnosticsText.Replace("\n", " · ", StringComparison.Ordinal);

    public static FlyoutPresentation From(PulseViewState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        // Genuine health problems stay visible. Coverage shortfalls that are
        // not total outages (partial checks, form-only unknowns, expired
        // retentions) are communicated by the compact unverified indicator
        // plus DiagnosticsText instead of a persistent paragraph banner.
        FlyoutBanner? banner = null;
        if (state.IsDisconnected)
        {
            banner = new FlyoutBanner(
                BannerSeverity.Error,
                "OpenCode offline",
                string.IsNullOrWhiteSpace(state.Detail)
                    ? "Start OpenCode or choose its CLI path in settings."
                    : state.Detail);
        }
        else if (state.IsStale)
        {
            banner = new FlyoutBanner(
                BannerSeverity.Warning,
                "Activity is stale",
                "Showing last known activity.");
        }
        else if (!state.LiveStatusAvailable)
        {
            banner = new FlyoutBanner(
                BannerSeverity.Warning,
                "Live status unavailable",
                "Running and idle state could not be checked.");
        }
        else if (!state.AttentionAvailable && state.AttentionCandidates > 0)
        {
            banner = new FlyoutBanner(
                BannerSeverity.Warning,
                "Attention checks unavailable",
                "Pending permissions and questions could not be checked.");
        }
        else if (state.MissingActiveSessions > 0)
        {
            banner = new FlyoutBanner(
                BannerSeverity.Warning,
                "Active sessions incomplete",
                $"{state.MissingActiveSessions} active session(s) were outside the fetched window.");
        }

        var unverifiedCount = Math.Max(state.UnverifiedSessionCount, state.AttentionUnverified);
        var unverifiedText = unverifiedCount > 0
            ? (unverifiedCount == 1 ? "1 unverified" : $"{unverifiedCount} unverified")
            : null;

        var attentionText = !state.AttentionAvailable
            && state.Coverage.AttentionScope == CoverageScope.PerSession
            ? "?"
            : state.AttentionCount.ToString();

        var lowerBoundSuffix = state.SessionsTruncated || state.MissingActiveSessions > 0 ? "+" : string.Empty;

        return new FlyoutPresentation(
            ConnectionLabel: Label(state),
            ConnectionBrushKey: BrushKey(state),
            ActiveText: state.ActiveCount + lowerBoundSuffix,
            AttentionText: attentionText,
            FinishedText: state.FinishedCount + lowerBoundSuffix,
            UnverifiedText: unverifiedText,
            DiagnosticsText: BuildDiagnostics(state, unverifiedCount),
            Banner: banner)
        {
            UnverifiedCount = unverifiedCount,
            HiddenCount = state.HiddenSessionCount,
        };
    }

    private static string BuildDiagnostics(PulseViewState state, int unverifiedCount)
    {
        var total = state.Groups.Sum(group => 1 + group.Children.Count);
        var totalLabel = state.SessionsTruncated ? $"{total}+ sessions" : $"{total} sessions";
        var updated = state.LastUpdated == DateTimeOffset.MinValue
            ? "no data yet"
            : TimeAgo.Format(state.LastUpdated, DateTimeOffset.UtcNow);
        var truncation = total > MaxRenderedSessions ? $" · showing first {MaxRenderedSessions}" : string.Empty;

        var lines = new List<string>
        {
            $"{totalLabel} · {state.Source} · updated {updated}{truncation}",
        };

        if (state.Coverage.AttentionScope == CoverageScope.PerSession)
        {
            if (!state.AttentionAvailable)
            {
                lines.Add(state.AttentionCandidates > 0
                    ? $"Attention: not checked ({state.AttentionCandidates} monitored)"
                    : "Attention: not checked");
            }
            else if (state.AttentionCandidates > 0)
            {
                lines.Add(state.AttentionIncomplete
                    ? $"Attention: {state.AttentionChecked} of {state.AttentionCandidates} checked"
                    : $"Attention: {state.AttentionChecked} checked · {Plural(state.AttentionProjects, "project")}");
            }
        }
        else if (state.AttentionPartial && state.AttentionAvailable)
        {
            var attentionLocation = state.Coverage.AttentionLocation;
            lines.Add(string.IsNullOrWhiteSpace(attentionLocation)
                ? "Attention: scope unknown"
                : $"Attention: {attentionLocation} only");
        }

        if (unverifiedCount > 0)
        {
            var parts = new List<string> { $"{unverifiedCount} unverified" };
            if (state.Coverage.AttentionFailedSessions > 0)
            {
                parts.Add($"{state.Coverage.AttentionFailedSessions} failed");
            }

            if (state.Coverage.AttentionSkipped > 0)
            {
                parts.Add($"{state.Coverage.AttentionSkipped} skipped");
            }

            if (state.Coverage.FormOnlyUnverified > 0)
            {
                parts.Add($"{state.Coverage.FormOnlyUnverified} form-only");
            }

            lines.Add(string.Join(" · ", parts));
        }

        if (state.UnverifiedAttentionCount > 0)
        {
            lines.Add(state.UnverifiedAttentionCount == 1
                ? "1 session shows a retained unverified request"
                : $"{state.UnverifiedAttentionCount} sessions show retained unverified requests");
        }

        if (state.MixedAttentionCount > 0)
        {
            lines.Add(state.MixedAttentionCount == 1
                ? "1 waiting session also has an unverified request"
                : $"{state.MixedAttentionCount} waiting sessions also have unverified requests");
        }

        if (state.HasExpiredAttention)
        {
            lines.Add(state.ExpiredAttention == 1
                ? "1 retained request expired"
                : $"{state.ExpiredAttention} retained requests expired");
        }

        if (!state.LiveStatusAvailable)
        {
            lines.Add("Live status unavailable");
        }

        if (state.SessionsTruncated)
        {
            lines.Add($"Newest {state.Coverage.SessionsFetched} sessions fetched");
        }

        if (state.MissingActiveSessions > 0)
        {
            lines.Add($"{state.MissingActiveSessions} active session(s) outside the fetched window");
        }

        if (state.UnreadCount > 0)
        {
            lines.Add(state.UnreadCount == 1 ? "1 unread completion" : $"{state.UnreadCount} unread completions");
        }

        if (state.HiddenSessionCount > 0)
        {
            lines.Add(state.HiddenSessionCount == 1
                ? "1 session hidden in OpenBar"
                : $"{state.HiddenSessionCount} sessions hidden in OpenBar");
        }

        if (state.NotificationsUnverified)
        {
            lines.Add("Alerts unverified");
        }

        if (state.HasDepthTruncation)
        {
            lines.Add($"Tree depth capped at {OpenBarStateBuilder.MaxTreeDepth}");
        }

        return string.Join("\n", lines);
    }

    private static string Plural(int count, string noun) =>
        count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    private static string Label(PulseViewState state)
    {
        if (state.IsDisconnected)
        {
            return "Offline";
        }

        if (state.IsStale)
        {
            return "Stale";
        }

        if (string.Equals(state.Source, "Mock data", StringComparison.OrdinalIgnoreCase))
        {
            return "Mock";
        }

        return "Live";
    }

    private static string BrushKey(PulseViewState state)
    {
        if (state.IsDisconnected)
        {
            return "SystemFillColorCriticalBrush";
        }

        if (state.IsStale)
        {
            return "SystemFillColorCautionBrush";
        }

        if (string.Equals(state.Source, "Mock data", StringComparison.OrdinalIgnoreCase))
        {
            return "AccentTextFillColorPrimaryBrush";
        }

        return "SystemFillColorSuccessBrush";
    }
}
