using AgentPulse.Core.Models;
using AgentPulse.Core.Presentation;
using AgentPulse.Core.Settings;
using AgentPulse.Core.State;

namespace AgentPulse.Core.Tests;

/// <summary>
/// Minimalist presentation contract: confirmed counts stay separate from
/// unverified observations, coverage shortfalls use a compact indicator plus
/// diagnostics instead of a persistent banner/footer, and settings remain
/// backward compatible. View-level rendering is qualified by screenshots;
/// this suite locks the pure presentation model.
/// </summary>
public sealed class MinimalistPresentationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FormOnlyUnverifiedShowsCompactIndicatorWithoutBanner()
    {
        var state = State(
            active: 2,
            attentionCandidates: 6,
            attentionChecked: 6,
            formOnlyUnverified: 3);
        var flyout = FlyoutPresentation.From(state);

        Assert.Null(flyout.Banner);
        Assert.Equal("0", flyout.AttentionText);
        Assert.Equal(3, flyout.UnverifiedCount);
        Assert.Equal("3 unverified", flyout.UnverifiedText);
        Assert.Contains("Attention: 6 of 6 checked", flyout.DiagnosticsText);
        Assert.Contains("3 unverified · 3 form-only", flyout.DiagnosticsText);
    }

    [Fact]
    public void RetainedUnverifiedAndMixedRequestsStaySeparateFromConfirmed()
    {
        var state = State(
            attention: 1,
            unverifiedAttention: 2,
            mixedAttention: 1,
            attentionCandidates: 2,
            attentionChecked: 2) with
        {
            UnverifiedSessionCount = 2,
        };
        var flyout = FlyoutPresentation.From(state);

        Assert.Null(flyout.Banner);
        Assert.Equal("1", flyout.AttentionText);
        Assert.Equal(2, flyout.UnverifiedCount);
        Assert.Equal("2 unverified", flyout.UnverifiedText);
        Assert.Contains("2 sessions show retained unverified requests", flyout.DiagnosticsText);
        Assert.Contains("1 waiting session also has an unverified request", flyout.DiagnosticsText);
    }

    [Fact]
    public void MixedSessionCountsAsBothConfirmedAndUnverified()
    {
        var state = State(
            attention: 1,
            unverifiedAttention: 1,
            mixedAttention: 1,
            attentionCandidates: 1,
            attentionChecked: 1) with
        {
            UnverifiedSessionCount = 1,
        };
        var flyout = FlyoutPresentation.From(state);

        Assert.Equal("1", flyout.AttentionText);
        Assert.Equal("1 unverified", flyout.UnverifiedText);
        Assert.Contains("waiting session also has an unverified request", flyout.DiagnosticsText);
    }

    [Fact]
    public void ExpiredRetentionsAreDiagnosticsOnly()
    {
        var state = State(
            attentionCandidates: 4,
            attentionChecked: 4,
            expiredAttention: 2);
        var flyout = FlyoutPresentation.From(state);

        Assert.Null(flyout.Banner);
        Assert.Null(flyout.UnverifiedText);
        Assert.Contains("2 retained requests expired", flyout.DiagnosticsText);
    }

    [Fact]
    public void UnverifiedIndicatorUsesTheLargerDistinctSignalWithoutDoubleCounting()
    {
        // Retained unverified sessions are also form-only candidates; summing
        // both signals would double-count them. The indicator takes the max.
        var state = State(
            unverifiedAttention: 2,
            attentionCandidates: 5,
            attentionChecked: 5,
            formOnlyUnverified: 2);
        var flyout = FlyoutPresentation.From(state);

        Assert.Equal(2, flyout.UnverifiedCount);
        Assert.Equal("2 unverified", flyout.UnverifiedText);
    }

    [Fact]
    public void OfflineAndStaleKeepVisibleBanners()
    {
        var offline = FlyoutPresentation.From(State() with
        {
            Connection = ConnectionState.Disconnected,
            LastSuccessAt = null,
            Detail = "offline detail",
        });
        Assert.Equal("OpenCode offline", offline.Banner!.Title);
        Assert.Equal(BannerSeverity.Error, offline.Banner.Severity);

        var stale = FlyoutPresentation.From(State() with
        {
            Connection = ConnectionState.Stale,
            IsStale = true,
            LastSuccessAt = Now.AddMinutes(-10),
        });
        Assert.Equal("Activity is stale", stale.Banner!.Title);
        Assert.Equal(BannerSeverity.Warning, stale.Banner.Severity);
    }

    [Fact]
    public void MissingActiveSessionsKeepAWarningBanner()
    {
        var state = State(
            complete: false,
            truncated: true,
            fetched: 300) with
        {
            Coverage = new AgentSnapshotCoverage
            {
                SessionsComplete = false,
                SessionsTruncated = true,
                SessionsFetched = 300,
                LiveStatusAvailable = true,
                AttentionScope = CoverageScope.PerSession,
                ActiveSessionsMissing = 2,
            },
        };
        var flyout = FlyoutPresentation.From(state);

        Assert.NotNull(flyout.Banner);
        Assert.Equal("Active sessions incomplete", flyout.Banner!.Title);
    }

    [Fact]
    public void PreviewKeepsAsteriskForPartialCoverageInCompactSpace()
    {
        var state = State(
            active: 2,
            attention: 1,
            attentionCandidates: 6,
            attentionChecked: 6,
            formOnlyUnverified: 3);
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Equal("2 active", preview.Primary);
        Assert.Equal("1* needs you", preview.Secondary);
        Assert.Contains("attention coverage partial", preview.AutomationName);
    }

    [Fact]
    public void PreviewActiveWithSubagentsAndAttentionUsesClearSecondaryText()
    {
        var state = State(
            active: 2,
            subagents: 1,
            attention: 1,
            attentionCandidates: 3,
            attentionChecked: 3);
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Equal("2 active", preview.Primary);
        Assert.Equal("1 needs you", preview.Secondary);
        Assert.Contains("1 subagent", preview.AutomationName);
        Assert.DoesNotContain("!", preview.Secondary);
    }

    [Fact]
    public void PreviewComfortableShowsAttentionSecondary()
    {
        var state = State(active: 1, attention: 2, attentionCandidates: 3, attentionChecked: 3);
        var preview = PreviewPresentation.From(state, DisplayDensity.Comfortable);

        Assert.Equal("1 active", preview.Primary);
        Assert.Equal("2 need you", preview.Secondary);
    }

    [Fact]
    public void DiagnosticsNeverContainSessionTitlesOrPaths()
    {
        var longTitle = "A very long session title that keeps going and going with project detail " +
                        "TraderJoeSessionName-0123456789-ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var session = new AgentSession
        {
            Id = "ses_long",
            Title = longTitle,
            ProjectName = "SecretProject",
            ProjectPath = @"C:\synthetic\SecretProject",
            Status = AgentStatus.Running,
            LastActivity = Now,
        };
        var state = State(active: 1) with
        {
            Groups = new[] { new SessionGroup(session, Array.Empty<SessionRow>()) },
        };
        var flyout = FlyoutPresentation.From(state);

        Assert.DoesNotContain("SecretProject", flyout.DiagnosticsText);
        Assert.DoesNotContain("TraderJoe", flyout.DiagnosticsText);
        Assert.DoesNotContain(@"\", flyout.DiagnosticsText.Replace(" · ", string.Empty).Replace("\n", string.Empty));
    }

    [Fact]
    public void SettingsPreserveEventPreferenceAndDefaults()
    {
        var json = """
            {"SchemaVersion":1,"Provider":"OpenCodeCli","MockScenario":"ParentChild","OpenCodeCliPath":"","RefreshSeconds":30,"StaleAfterSeconds":90,"PreferEventStream":true,"ShowIdleSessions":true,"Density":"Compact","ProjectFilter":"","RefreshInterval":"00:00:30","StaleAfter":"00:01:30"}
            """;
        var settings = AgentPulseSettings.FromJson(json);

        Assert.True(settings.PreferEventStream);
        Assert.Equal(ActivityProviderKind.OpenCodeCli, settings.Provider);
        Assert.Equal(30, settings.RefreshSeconds);
        Assert.Contains("\"PreferEventStream\":true", settings.ToJson());
    }

    [Fact]
    public void SettingsDefaultsAreUnchanged()
    {
        var settings = new AgentPulseSettings().Normalized();

        Assert.Equal(ActivityProviderKind.Mock, settings.Provider);
        Assert.Equal(MockScenario.ParentChild, settings.MockScenario);
        Assert.Equal(30, settings.RefreshSeconds);
        Assert.Equal(90, settings.StaleAfterSeconds);
        Assert.False(settings.PreferEventStream);
        Assert.True(settings.ShowIdleSessions);
        Assert.Equal(DisplayDensity.Compact, settings.Density);
        Assert.Equal(string.Empty, settings.ProjectFilter);
        Assert.Equal(string.Empty, settings.OpenCodeCliPath);
    }

    [Fact]
    public void DesignTokensKeepTouchableTargets()
    {
        Assert.True(DesignTokens.IconButtonSize >= 40);
        Assert.True(DesignTokens.ButtonMinHeight >= 40);
        Assert.True(DesignTokens.PageHorizontalMargin >= 16);
        Assert.True(DesignTokens.HairlineThickness >= 1);
        Assert.True(DesignTokens.RadiusCard >= DesignTokens.RadiusSmall);
    }

    [Theory]
    [InlineData(true, "SystemFillColorCautionBrush")]
    [InlineData(true, "SystemFillColorSuccessBrush")]
    [InlineData(true, "AccentTextFillColorPrimaryBrush")]
    [InlineData(false, "SystemFillColorCautionBrush")]
    [InlineData(false, "SystemFillColorSuccessBrush")]
    [InlineData(false, "AccentTextFillColorPrimaryBrush")]
    public void StatusBrushesHaveUsableContrastOnThemeSurfaces(bool dark, string key)
    {
        var foreground = ThemeColors.For(dark, key);
        // Approximate Flyout surfaces: near-black in dark, white in light.
        var background = dark
            ? new ThemeColor(0xFF, 0x20, 0x20, 0x20)
            : new ThemeColor(0xFF, 0xFB, 0xFB, 0xFB);

        Assert.True(ContrastRatio(foreground, background) >= 3.0,
            $"{key} on {(dark ? "dark" : "light")} surface must stay legible for large/status text.");
    }

    private static double ContrastRatio(ThemeColor a, ThemeColor b)
    {
        var luminanceA = RelativeLuminance(a);
        var luminanceB = RelativeLuminance(b);
        var lighter = Math.Max(luminanceA, luminanceB);
        var darker = Math.Min(luminanceA, luminanceB);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(ThemeColor color)
    {
        double Channel(byte value)
        {
            var c = value / 255.0;
            // Account for theme alpha by blending over mid-gray.
            var alpha = color.A / 255.0;
            c = c * alpha + 0.5 * (1 - alpha);
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    [Fact]
    public void PreviewUnverifiedOnlyDoesNotClaimIdleOrActive()
    {
        var state = State(
            attentionCandidates: 4,
            attentionChecked: 4,
            formOnlyUnverified: 2) with
        {
            UnverifiedSessionCount = 2,
        };
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Equal("2 unverified", preview.Primary);
        Assert.Contains("unverified", preview.AutomationName);
        Assert.DoesNotContain("idle", preview.AutomationName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PreviewUnverifiedWithActiveMentionsBoth()
    {
        var state = State(
            active: 2,
            attentionCandidates: 5,
            attentionChecked: 5,
            formOnlyUnverified: 2) with
        {
            UnverifiedSessionCount = 2,
        };
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Equal("2 active", preview.Primary);
        Assert.Contains("2 unverified", preview.AutomationName);
    }

    [Fact]
    public void PreviewAttentionUnavailableWithZeroCandidatesDoesNotClaimIdle()
    {
        var state = State(attentionCandidates: 0, attentionChecked: 0, attentionFailedSessions: 0) with
        {
            Coverage = new AgentSnapshotCoverage
            {
                SessionScope = CoverageScope.Global,
                SessionsComplete = true,
                LiveStatusAvailable = true,
                AttentionScope = CoverageScope.PerSession,
                AttentionCandidates = 0,
                AttentionChecked = 0,
                AttentionFailed = true,
            },
        };
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Equal("attention ?", preview.Primary);
        Assert.Contains("unverified", preview.AutomationName);
        Assert.NotEqual("idle", preview.Primary);
    }

    [Fact]
    public void PreviewMixedAttentionAutomationStatesBothHalves()
    {
        var state = State(
            attention: 1,
            unverifiedAttention: 1,
            mixedAttention: 1,
            attentionCandidates: 1,
            attentionChecked: 1) with
        {
            UnverifiedSessionCount = 1,
        };
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Contains("needs you", preview.AutomationName);
        Assert.Contains("1 unverified", preview.AutomationName);
    }

    [Fact]
    public void PreviewExpiredAttentionIsQualified()
    {
        var state = State(
            attention: 1,
            attentionCandidates: 2,
            attentionChecked: 2,
            expiredAttention: 1);
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Contains("expired", preview.AutomationName);
    }

    [Fact]
    public void PreviewStaleWithUnverifiedKeepsBothQualifiers()
    {
        var state = State(
            active: 2,
            attentionCandidates: 4,
            attentionChecked: 4,
            formOnlyUnverified: 2) with
        {
            IsStale = true,
            Connection = ConnectionState.Stale,
            UnverifiedSessionCount = 2,
        };
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);

        Assert.Contains("stale", preview.AutomationName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("unverified", preview.AutomationName);
        Assert.Equal(StatusIndicatorKind.Dot, preview.IndicatorKind);
    }

    [Fact]
    public void BuilderDistinctUnverifiedUnionDoesNotDoubleCountRetainedFormOnly()
    {
        var retained = new AgentSession
        {
            Id = "ses_retained",
            Title = "Retained",
            ProjectName = "ProjA",
            ProjectPath = @"C:\synthetic\ProjA",
            Status = AgentStatus.Idle,
            LastActivity = Now,
            PendingInput = PendingInputKind.Question,
            PendingRequests = new[] { new PendingRequest("q1", PendingInputKind.Question) { Verified = false } },
            PendingVerified = false,
            AttentionState = AttentionVerification.UnverifiedPending,
        };
        var formOnlyOnly = new AgentSession
        {
            Id = "ses_formonly",
            Title = "Form only",
            ProjectName = "ProjB",
            ProjectPath = @"C:\synthetic\ProjB",
            Status = AgentStatus.Idle,
            LastActivity = Now,
            PendingInput = PendingInputKind.None,
            PendingVerified = false,
            AttentionState = AttentionVerification.Unknown,
        };
        var snapshot = new AgentSnapshot
        {
            Sessions = new[] { retained, formOnlyOnly },
            Connection = ConnectionState.Connected,
            ObservedAt = Now,
            LastSuccessAt = Now,
            Source = "OpenCode CLI",
            Coverage = new AgentSnapshotCoverage
            {
                SessionScope = CoverageScope.Global,
                SessionsComplete = true,
                SessionsFetched = 2,
                LiveStatusAvailable = true,
                AttentionScope = CoverageScope.PerSession,
                AttentionCandidates = 2,
                AttentionChecked = 2,
                FormOnlyUnverified = 2,
                FormOnlyUnverifiedSessionIds = new HashSet<string>(StringComparer.Ordinal) { "ses_retained", "ses_formonly" },
            },
        };

        var state = AgentPulseStateBuilder.Build(snapshot, new AgentPulseSettings(), Now);

        Assert.Equal(1, state.UnverifiedAttentionCount);
        Assert.Equal(2, state.UnverifiedSessionCount);

        var flyout = FlyoutPresentation.From(state);
        Assert.Equal(2, flyout.UnverifiedCount);
        Assert.Equal("2 unverified", flyout.UnverifiedText);
    }

    [Fact]
    public void SettingsEventPreferenceSurvivesUnrelatedChange()
    {
        var json = """
            {"SchemaVersion":1,"Provider":"OpenCodeCli","MockScenario":"ParentChild","OpenCodeCliPath":"","RefreshSeconds":30,"StaleAfterSeconds":90,"PreferEventStream":true,"ShowIdleSessions":true,"Density":"Compact","ProjectFilter":"","RefreshInterval":"00:00:30","StaleAfter":"00:01:30"}
            """;
        var settings = AgentPulseSettings.FromJson(json);
        settings.Density = DisplayDensity.Comfortable;
        var roundTripped = AgentPulseSettings.FromJson(settings.ToJson());

        Assert.True(roundTripped.PreferEventStream);
        Assert.Equal(DisplayDensity.Comfortable, roundTripped.Density);
    }

    private static PulseViewState State(
        int active = 0,
        int subagents = 0,
        int attention = 0,
        int unverifiedAttention = 0,
        int mixedAttention = 0,
        int attentionCandidates = 0,
        int attentionChecked = 0,
        int attentionFailedSessions = 0,
        int attentionSkipped = 0,
        int formOnlyUnverified = 0,
        int expiredAttention = 0,
        int attentionProjects = 0,
        bool complete = true,
        bool truncated = false,
        int fetched = 0,
        int unread = 0) => new()
    {
        Groups = Array.Empty<SessionGroup>(),
        ActiveCount = active,
        RunningCount = active,
        SubagentCount = subagents,
        AttentionCount = attention,
        UnverifiedAttentionCount = unverifiedAttention,
        MixedAttentionCount = mixedAttention,
        UnreadCount = unread,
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
            LiveStatusAvailable = true,
            AttentionScope = CoverageScope.PerSession,
            AttentionCandidates = attentionCandidates,
            AttentionChecked = attentionChecked,
            AttentionFailedSessions = attentionFailedSessions,
            AttentionSkipped = attentionSkipped,
            FormOnlyUnverified = formOnlyUnverified,
            ExpiredAttention = expiredAttention,
            AttentionProjects = attentionProjects,
        },
    };
}
