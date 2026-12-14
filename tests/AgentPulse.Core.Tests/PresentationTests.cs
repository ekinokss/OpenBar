using AgentPulse.Core.Models;
using AgentPulse.Core.Presentation;
using AgentPulse.Core.Settings;

namespace AgentPulse.Core.Tests;

public sealed class PresentationTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [Fact]
    public void UnreadPreviewUsesTheUnreadCountAndGreenDot()
    {
        var state = State(unread: 2, alert: NotificationPriority.Green);
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Equal("2 unread", preview.Primary);
        Assert.Equal("OpenCode", preview.Secondary);
        Assert.Equal("SystemFillColorSuccessBrush", preview.DotBrushKey);
        Assert.Contains("2 unread", preview.AutomationName);
    }

    [Fact]
    public void YellowAttentionTakesPriorityOverUnread()
    {
        var state = State(attention: 1, unread: 2, alert: NotificationPriority.Yellow);
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Equal("1 needs you", preview.Primary);
        Assert.Equal("SystemFillColorCautionBrush", preview.DotBrushKey);
    }

    [Fact]
    public void FlyoutFooterMentionsUnreadWithoutAddingACard()
    {
        var state = State(unread: 2, alert: NotificationPriority.Green);
        var flyout = FlyoutPresentation.From(state);

        Assert.Contains("2 unread", flyout.Footer);
        Assert.Equal("0", flyout.FinishedText);
    }

    [Fact]
    public void FinishedSessionsProduceAFinishedPreview()
    {
        var state = State(finished: 2);
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Equal("2 done", preview.Primary);
        Assert.Equal("OpenCode", preview.Secondary);
        Assert.Contains("2 done", preview.AutomationName);
    }

    [Fact]
    public void StaleActiveStateDoesNotExposeARunningSpinner()
    {
        var state = State(active: 3) with
        {
            IsStale = true,
            Connection = ConnectionState.Stale,
        };

        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Equal(StatusIndicatorKind.Dot, preview.IndicatorKind);
        Assert.Contains("stale", preview.AutomationName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OfflineActiveStateDoesNotExposeARunningSpinner()
    {
        var state = State(active: 3) with
        {
            Connection = ConnectionState.Disconnected,
        };

        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Equal(StatusIndicatorKind.Dot, preview.IndicatorKind);
        Assert.Contains("offline", preview.AutomationName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PartialAttentionIsMarkedWithAnAsterisk()
    {
        var state = State(
            active: 1,
            attention: 1,
            attentionCandidates: 2,
            attentionChecked: 1,
            attentionFailedSessions: 1);
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Equal("1 active", preview.Primary);
        Assert.Equal("1* needs you", preview.Secondary);
        Assert.Contains("attention coverage partial", preview.AutomationName);
    }

    [Fact]
    public void AttentionOnlyPreviewUsesTheNeedsYouCount()
    {
        var state = State(attention: 1, attentionCandidates: 1, attentionChecked: 1);
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Equal("1 needs you", preview.Primary);
        Assert.Equal("OpenCode", preview.Secondary);
    }

    [Fact]
    public void TruncatedEnumerationMarksCountsAsLowerBounds()
    {
        var state = State(active: 3, complete: false, truncated: true);
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Equal("3+ active", preview.Primary);
        Assert.Contains("partial session list", preview.AutomationName);
    }

    [Fact]
    public void MissingLiveStatusProducesAnExplicitStatusPreview()
    {
        var state = State(unknown: 2, liveStatusAvailable: false);
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Equal("status ?", preview.Primary);
        Assert.Equal("status limited", preview.Secondary);
    }

    [Fact]
    public void FailedSessionsDoNotProduceAFailedPreview()
    {
        var state = State(failed: 5);
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Equal("idle", preview.Primary);
        Assert.DoesNotContain("failed", preview.AutomationName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PartialAttentionUsesCompactUnverifiedIndicatorWithoutABanner()
    {
        var state = State(
            active: 1,
            attention: 1,
            attentionCandidates: 2,
            attentionChecked: 1,
            attentionFailedSessions: 1);
        var flyout = FlyoutPresentation.From(state);

        Assert.Null(flyout.Banner);
        Assert.Equal("1", flyout.AttentionText);
        Assert.Equal("1 unverified", flyout.UnverifiedText);
        Assert.Equal(1, flyout.UnverifiedCount);
        Assert.Contains("Attention: 1 of 2 checked", flyout.DiagnosticsText);
        Assert.Contains("1 unverified", flyout.DiagnosticsText);
        Assert.Contains("attention: 1 of 2 checked", flyout.Footer, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"C:\Users\SyntheticUser", flyout.DiagnosticsText);
        Assert.Equal("Live", flyout.ConnectionLabel);
    }

    [Fact]
    public void UnavailableAttentionIsNotReportedAsZero()
    {
        var state = State(
            attentionCandidates: 2,
            attentionChecked: 0,
            attentionFailedSessions: 2,
            attentionFailed: true,
            permissionAvailable: false,
            formAvailable: false);
        var flyout = FlyoutPresentation.From(state);

        Assert.NotNull(flyout.Banner);
        Assert.Equal("Attention checks unavailable", flyout.Banner!.Title);
        Assert.Equal("?", flyout.AttentionText);
        Assert.Equal("2 unverified", flyout.UnverifiedText);
        Assert.Contains("Attention: not checked", flyout.DiagnosticsText);
    }

    [Fact]
    public void HealthyAttentionUsesAConciseScopeNoteWithoutABanner()
    {
        var state = State(
            active: 1,
            attention: 1,
            attentionCandidates: 3,
            attentionChecked: 3,
            attentionProjects: 2);
        var flyout = FlyoutPresentation.From(state);
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Null(flyout.Banner);
        Assert.Null(flyout.UnverifiedText);
        Assert.Equal("1", flyout.AttentionText);
        Assert.Contains("Attention: 3 checked · 2 projects", flyout.DiagnosticsText);
        Assert.DoesNotContain("partial", preview.AutomationName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TruncatedSessionsAddADiagnosticsNoteWithoutAPermanentBanner()
    {
        var state = State(
            complete: false,
            truncated: true,
            fetched: 300,
            attentionScope: CoverageScope.PerSession);
        var flyout = FlyoutPresentation.From(state);

        Assert.Null(flyout.Banner);
        Assert.Contains("Newest 300 sessions fetched", flyout.DiagnosticsText);
        Assert.Contains("0+ sessions", flyout.DiagnosticsText);
    }

    [Fact]
    public void DisconnectedStateUsesTheOfflineBannerAndLastSuccessLabel()
    {
        var state = State() with
        {
            Connection = ConnectionState.Disconnected,
            LastSuccessAt = null,
            Detail = "offline detail",
        };
        var flyout = FlyoutPresentation.From(state);

        Assert.Equal("Offline", flyout.ConnectionLabel);
        Assert.NotNull(flyout.Banner);
        Assert.Equal("OpenCode offline", flyout.Banner!.Title);
        Assert.Contains("no data yet", flyout.Footer);
    }

    [Fact]
    public void StaleStateUsesTheStaleBanner()
    {
        var state = State() with
        {
            Connection = ConnectionState.Stale,
            IsStale = true,
            LastSuccessAt = Now.AddMinutes(-10),
        };
        var flyout = FlyoutPresentation.From(state);

        Assert.Equal("Stale", flyout.ConnectionLabel);
        Assert.NotNull(flyout.Banner);
        Assert.Equal("Activity is stale", flyout.Banner!.Title);
    }

    [Fact]
    public void DisconnectedStateTakesPrecedenceOverStale()
    {
        var state = State() with
        {
            Connection = ConnectionState.Disconnected,
            IsStale = true,
            LastSuccessAt = Now.AddMinutes(-10),
        };
        var flyout = FlyoutPresentation.From(state);

        Assert.Equal("OpenCode offline", flyout.Banner!.Title);
    }

    [Fact]
    public void MockCoverageIsNotReportedAsLimited()
    {
        var state = State(attentionScope: CoverageScope.Global) with { Source = "Mock data" };
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);
        var flyout = FlyoutPresentation.From(state);

        Assert.Equal("Mock", flyout.ConnectionLabel);
        Assert.DoesNotContain("attention:", flyout.Footer);
        Assert.DoesNotContain("partial", preview.AutomationName);
        Assert.Null(flyout.Banner);
    }

    private static PulseViewState State(
        int active = 0,
        int attention = 0,
        int unverifiedAttention = 0,
        int mixedAttention = 0,
        int subagents = 0,
        int failed = 0,
        int idle = 0,
        int completed = 0,
        int finished = 0,
        int unknown = 0,
        CoverageScope attentionScope = CoverageScope.PerSession,
        string? attentionLocation = null,
        bool attentionFailed = false,
        bool permissionAvailable = true,
        bool formAvailable = true,
        int attentionCandidates = 0,
        int attentionChecked = 0,
        int attentionFailedSessions = 0,
        int attentionSkipped = 0,
        int formOnlyUnverified = 0,
        int expiredAttention = 0,
        int attentionProjects = 0,
        bool liveStatusAvailable = true,
        bool complete = true,
        bool truncated = false,
        int fetched = 0,
        int unread = 0,
        NotificationPriority alert = NotificationPriority.None) => new()
    {
        Groups = Array.Empty<SessionGroup>(),
        ActiveCount = active,
        RunningCount = active,
        SubagentCount = subagents,
        AttentionCount = attention,
        UnverifiedAttentionCount = unverifiedAttention,
        MixedAttentionCount = mixedAttention,
        FailedCount = failed,
        IdleCount = idle,
        CompletedCount = completed,
        FinishedCount = finished,
        UnreadCount = unread,
        AlertKind = alert,
        UnknownCount = unknown,
        Connection = ConnectionState.Connected,
        ObservedAt = Now,
        LastSuccessAt = Now,
        Source = "OpenCode CLI",
        Coverage = new AgentSnapshotCoverage
        {
            SessionScope = CoverageScope.Global,
            SessionsComplete = complete,
            SessionsTruncated = truncated,
            SessionsFetched = fetched,
            SessionPages = 1,
            SessionPageSize = 100,
            LiveStatusAvailable = liveStatusAvailable,
            AttentionScope = attentionScope,
            AttentionLocations = attentionLocation is null ? Array.Empty<string>() : new[] { attentionLocation },
            AttentionFailed = attentionFailed,
            AttentionCandidates = attentionCandidates,
            AttentionChecked = attentionChecked,
            AttentionFailedSessions = attentionFailedSessions,
            AttentionSkipped = attentionSkipped,
            FormOnlyUnverified = formOnlyUnverified,
            ExpiredAttention = expiredAttention,
            AttentionProjects = attentionProjects,
            PermissionApiAvailable = permissionAvailable,
            FormApiAvailable = formAvailable,
        },
    };
}
