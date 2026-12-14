using System.Collections.Concurrent;
using AgentPulse.Core.Models;
using AgentPulse.Core.Providers;
using AgentPulse.Core.Providers.OpenCode;
using AgentPulse.Core.Settings;
using AgentPulse.Core.State;

namespace AgentPulse.Core.Tests;

/// <summary>
/// Passive-attention contract tests. These tests use the real
/// <see cref="OpenCodeCliProvider"/> against a recording
/// <see cref="IOpenCodeCommandRunner"/> and assert the actual permission/form
/// endpoint set for each refresh, not only session counts.
///
/// The central invariant is that /api/session/{id}/permission boots a dormant
/// OpenCode location. It may only be requested for a session admitted by a
/// fresh, successfully parsed active map. Forms are passive and remain polled.
/// </summary>
public sealed class PassiveAttentionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task InactiveRecentSessionUsesFormOnly()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_recent", outcome: "succeeded", ageMinutes: 2)),
            ActiveJson(),
            EmptyForm("ses_recent"));

        await using var provider = NewProvider(runner);
        var snapshot = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { "/api/session/ses_recent/form" }, FormEndpoints(runner));
        Assert.Equal(0, snapshot.Coverage.PermissionCandidates);
        Assert.Equal(1, snapshot.Coverage.FormOnlyCandidates);

        var session = SessionById(snapshot, "ses_recent");
        Assert.Equal(AttentionVerification.Unknown, session.AttentionState);
        Assert.False(session.PendingVerified);
        Assert.False(session.NeedsAttention);
    }

    [Fact]
    public async Task OldUnfinishedSessionUsesFormOnly()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_unfinished", outcome: null, ageMinutes: 60 * 24 * 30)),
            ActiveJson(),
            EmptyForm("ses_unfinished"));

        await using var provider = NewProvider(runner);
        var snapshot = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { "/api/session/ses_unfinished/form" }, FormEndpoints(runner));
        Assert.Equal(0, snapshot.Coverage.PermissionCandidates);

        var session = SessionById(snapshot, "ses_unfinished");
        Assert.Equal(AttentionVerification.Unknown, session.AttentionState);
        Assert.Equal(AgentStatus.Idle, session.Status);
    }

    [Fact]
    public async Task StartupRecoveryAloneUsesFormOnly()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_recovery", outcome: "succeeded", ageMinutes: 60 * 24 * 3)),
            ActiveJson(),
            EmptyForm("ses_recovery"));

        await using var provider = NewProvider(runner);
        var snapshot = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { "/api/session/ses_recovery/form" }, FormEndpoints(runner));
        Assert.Equal(1, snapshot.Coverage.AttentionCandidates);
        Assert.Equal(0, snapshot.Coverage.PermissionCandidates);
        Assert.Equal(AttentionVerification.Unknown,
            SessionById(snapshot, "ses_recovery").AttentionState);
    }

    [Fact]
    public async Task KnownPendingHistoryAloneDoesNotAdmitPermission()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_wait", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_wait"),
            EmptyForm("ses_wait"));
        runner.SetResponse("/api/session/ses_wait/permission", PermissionJson("ses_wait", "perm_1"));

        await using var provider = NewProvider(runner);
        var first = await provider.RefreshAsync();

        Assert.Equal(new[] { "/api/session/ses_wait/permission" }, PermissionEndpoints(runner));
        Assert.Equal(AttentionVerification.VerifiedPending,
            SessionById(first, "ses_wait").AttentionState);
        Assert.Equal(1, first.Coverage.AttentionPending);

        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());
        var second = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { "/api/session/ses_wait/form" }, FormEndpoints(runner));
        Assert.Equal(0, second.Coverage.PermissionCandidates);
        Assert.Equal(1, second.Coverage.FormOnlyCandidates);
        Assert.Equal(0, second.Coverage.AttentionPending);

        var retained = SessionById(second, "ses_wait");
        Assert.Equal(AttentionVerification.UnverifiedPending, retained.AttentionState);
        Assert.Equal(PendingInputKind.Permission, retained.PendingInput);
        Assert.Equal("perm_1", Assert.Single(retained.PendingRequests).Id);
        Assert.False(retained.PendingVerified);
        Assert.False(retained.NeedsAttention);
        Assert.True(retained.HasUnverifiedAttention);
    }

    [Theory]
    [InlineData("failure")]
    [InlineData("malformed")]
    public async Task ActiveMapFailureOrMalformedPayloadBlocksPermissionAdmission(string mode)
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_unknown", outcome: null, ageMinutes: 2)),
            ActiveJson(),
            EmptyForm("ses_unknown"));

        if (mode == "failure")
        {
            runner.Failure = endpoint => endpoint == OpenCodeCliProvider.ActiveEndpoint
                ? new TimeoutException("active map unavailable")
                : null;
        }
        else
        {
            runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, "{\"data\":\"not-a-map\"}");
        }

        await using var provider = NewProvider(runner);
        var snapshot = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { "/api/session/ses_unknown/form" }, FormEndpoints(runner));
        Assert.False(snapshot.Coverage.LiveStatusAvailable);
        Assert.True(snapshot.Coverage.PermissionAdmissionBlocked);
        Assert.True(snapshot.Coverage.AttentionIncomplete);
        Assert.Equal(0, snapshot.Coverage.PermissionCandidates);
    }

    [Fact]
    public async Task GenuineActiveRootGetsPermissionRequest()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_root", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_root"),
            EmptyForm("ses_root"));
        runner.SetResponse("/api/session/ses_root/permission", PermissionJson("ses_root", "perm_root"));

        await using var provider = NewProvider(runner);
        var snapshot = await provider.RefreshAsync();

        Assert.Equal(new[] { "/api/session/ses_root/permission" }, PermissionEndpoints(runner));
        Assert.Equal(new[] { "/api/session/ses_root/form" }, FormEndpoints(runner));
        Assert.Equal(1, snapshot.Coverage.PermissionCandidates);
        Assert.Equal(0, snapshot.Coverage.FormOnlyCandidates);

        var session = SessionById(snapshot, "ses_root");
        Assert.Equal(AttentionVerification.VerifiedPending, session.AttentionState);
        Assert.Equal(PendingInputKind.Permission, session.PendingInput);
        Assert.Equal(AgentStatus.AwaitingAttention, session.Status);
        Assert.True(session.NeedsAttention);
    }

    [Fact]
    public async Task GenuineActiveSubagentGetsPermissionWhileInactiveParentUsesFormOnly()
    {
        var runner = NewRunner(
            SessionsJson(
                Session("ses_parent", outcome: null, ageMinutes: 5),
                Session("ses_child", parentId: "ses_parent", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_child"),
            EmptyForm("ses_parent"),
            EmptyForm("ses_child"));
        runner.SetResponse("/api/session/ses_child/permission", PermissionJson("ses_child", "perm_child"));

        await using var provider = NewProvider(runner);
        var snapshot = await provider.RefreshAsync();

        Assert.Equal(new[] { "/api/session/ses_child/permission" }, PermissionEndpoints(runner));
        Assert.Equal(
            new[] { "/api/session/ses_child/form", "/api/session/ses_parent/form" },
            FormEndpoints(runner).OrderBy(endpoint => endpoint, StringComparer.Ordinal).ToArray());
        Assert.Equal(1, snapshot.Coverage.PermissionCandidates);
        Assert.Equal(1, snapshot.Coverage.FormOnlyCandidates);

        Assert.Equal(AttentionVerification.VerifiedPending,
            SessionById(snapshot, "ses_child").AttentionState);
        Assert.Equal(AttentionVerification.Unknown,
            SessionById(snapshot, "ses_parent").AttentionState);
    }

    [Fact]
    public async Task ActiveSessionOutsideMetadataWindowGetsPermissionAfterDetailFetch()
    {
        var detailEndpoint = "/api/session/ses_outside";
        var runner = NewRunner(
            SessionsJson(Session("ses_done", outcome: "succeeded", ageMinutes: 5)),
            ActiveJson("ses_outside"),
            EmptyForm("ses_done"),
            EmptyForm("ses_outside"));
        runner.SetResponse(detailEndpoint, OutsideDetailJson("ses_outside"));
        runner.SetResponse("/api/session/ses_outside/permission", PermissionJson("ses_outside", "perm_outside"));

        await using var provider = NewProvider(runner);
        var snapshot = await provider.RefreshAsync();

        Assert.Equal(new[] { "/api/session/ses_outside/permission" }, PermissionEndpoints(runner));
        Assert.DoesNotContain("/api/session/ses_done/permission", runner.Calls);
        var calls = runner.Calls.ToList();
        Assert.True(calls.IndexOf(detailEndpoint) >= 0);
        Assert.True(calls.IndexOf(detailEndpoint) < calls.IndexOf("/api/session/ses_outside/permission"));
        Assert.Equal(1, snapshot.Coverage.ActiveSessionsOutsideWindow);
        Assert.Equal(1, snapshot.Coverage.ActiveSessionDetailsFetched);
    }

    [Fact]
    public async Task FormPollingIsPreservedForInactiveCandidates()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_form", outcome: "succeeded", ageMinutes: 3)),
            ActiveJson(),
            QuestionForm("ses_form", "frm_1"));

        await using var provider = NewProvider(runner);
        var snapshot = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { "/api/session/ses_form/form" }, FormEndpoints(runner));

        var session = SessionById(snapshot, "ses_form");
        Assert.Equal(PendingInputKind.Question, session.PendingInput);
        Assert.Equal(AttentionVerification.VerifiedPending, session.AttentionState);
        Assert.True(session.NeedsAttention);
        Assert.Equal(1, snapshot.Coverage.AttentionPending);
    }

    [Fact]
    public async Task AmbiguousInactiveFormEmptyResultIsNotVerifiedAbsence()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_cold", outcome: "succeeded", ageMinutes: 4)),
            ActiveJson(),
            EmptyForm("ses_cold"));

        await using var provider = NewProvider(runner);
        var snapshot = await provider.RefreshAsync();

        var session = SessionById(snapshot, "ses_cold");
        Assert.Empty(PermissionEndpoints(runner));
        Assert.NotEqual(AttentionVerification.VerifiedClear, session.AttentionState);
        Assert.Equal(AttentionVerification.Unknown, session.AttentionState);
        Assert.False(session.PendingVerified);
        Assert.Equal(PendingInputKind.None, session.PendingInput);
        Assert.Equal(0, snapshot.Coverage.AttentionPending);
        Assert.Equal(1, snapshot.Coverage.FormOnlyUnverified);
        Assert.Equal(1, snapshot.Coverage.AttentionUnverified);
        Assert.True(snapshot.Coverage.AttentionPartial);
    }

    [Fact]
    public async Task CompletedSessionDoesNotRetainAnUnverifiedPendingRow()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_done", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_done"),
            EmptyForm("ses_done"));
        runner.SetResponse("/api/session/ses_done/permission", PermissionJson("ses_done", "perm_done"));

        await using var provider = NewProvider(runner);
        var first = await provider.RefreshAsync();
        Assert.Equal(AttentionVerification.VerifiedPending,
            SessionById(first, "ses_done").AttentionState);

        runner.SetResponse(
            OpenCodeCliProvider.SessionsEndpoint,
            SessionsJson(Session("ses_done", outcome: "succeeded", ageMinutes: 0, idleAt: Now)));
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());
        runner.SetResponse("/api/session/ses_done/form", EmptyData);
        runner.ClearCalls();

        var second = await provider.RefreshAsync();
        var session = SessionById(second, "ses_done");

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(PendingInputKind.None, session.PendingInput);
        Assert.Empty(session.PendingRequests);
        Assert.Equal(AttentionVerification.Unknown, session.AttentionState);

        var view = AgentPulseStateBuilder.Build(second, new AgentPulseSettings(), DateTimeOffset.UtcNow);
        Assert.Equal(0, view.AttentionCount);
        Assert.Equal(0, view.UnverifiedAttentionCount);
    }

    [Fact]
    public async Task NegativeCacheDoesNotVerifyAnInactiveFormOnlyCandidate()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_cached", outcome: "succeeded", ageMinutes: 1)),
            ActiveJson("ses_cached"),
            EmptyForm("ses_cached"));
        runner.SetResponse("/api/session/ses_cached/permission", EmptyData);

        await using var provider = NewProvider(runner, attentionCacheDuration: TimeSpan.FromSeconds(30));
        var first = await provider.RefreshAsync();
        Assert.Equal(AttentionVerification.VerifiedClear,
            SessionById(first, "ses_cached").AttentionState);

        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());
        runner.ClearCalls();
        var second = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { "/api/session/ses_cached/form" }, FormEndpoints(runner));
        Assert.Equal(AttentionVerification.Unknown,
            SessionById(second, "ses_cached").AttentionState);
    }

    [Fact]
    public void TerminalOutcomeNewerThanConfirmedRequestClearsPending()
    {
        var tracker = new AgentNotificationTracker();
        var observed = Now;
        var request = new PendingRequest("per_1", PendingInputKind.Permission);

        AgentSnapshot Snapshot(
            AttentionVerification state,
            string? outcome,
            DateTimeOffset? idleAt,
            DateTimeOffset at) => new()
        {
            Connection = ConnectionState.Connected,
            ObservedAt = at,
            LastSuccessAt = at,
            Coverage = new AgentSnapshotCoverage
            {
                SessionScope = CoverageScope.Global,
                SessionsComplete = true,
                AttentionScope = CoverageScope.PerSession,
                AttentionChecked = 1,
            },
            Sessions = new[]
            {
                new AgentSession
                {
                    Id = "ses_wait",
                    Title = "waiting",
                    Status = outcome is null ? AgentStatus.AwaitingAttention : AgentStatus.Completed,
                    LastActivity = idleAt ?? at,
                    IdleAt = idleAt,
                    Outcome = outcome,
                    PendingInput = PendingInputKind.Permission,
                    PendingRequests = new[]
                    {
                        request with
                        {
                            Verified = state == AttentionVerification.VerifiedPending,
                        },
                    },
                    PendingVerified = state == AttentionVerification.VerifiedPending,
                    AttentionState = state,
                },
            },
        };

        var confirmed = tracker.Update(Snapshot(AttentionVerification.VerifiedPending, null, null, observed));
        Assert.True(confirmed.HasPending);
        Assert.Equal(1, confirmed.ConfirmedPendingCount);

        var terminal = tracker.Update(Snapshot(
            AttentionVerification.UnverifiedPending,
            "succeeded",
            observed.AddSeconds(5),
            observed.AddSeconds(6)));

        Assert.False(terminal.HasPending);
        Assert.Equal(0, terminal.PendingSessionCount);
    }

    [Fact]
    public async Task KnownPendingIsRetainedAcrossConsecutiveInactiveRefreshes()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_hold", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_hold"),
            EmptyForm("ses_hold"));
        runner.SetResponse("/api/session/ses_hold/permission", PermissionJson("ses_hold", "perm_hold"));

        await using var provider = NewProvider(runner);
        var first = await provider.RefreshAsync();
        Assert.Equal(AttentionVerification.VerifiedPending,
            SessionById(first, "ses_hold").AttentionState);

        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());
        for (var pass = 0; pass < 2; pass++)
        {
            runner.ClearCalls();
            var next = await provider.RefreshAsync();

            Assert.Empty(PermissionEndpoints(runner));
            Assert.Equal(new[] { "/api/session/ses_hold/form" }, FormEndpoints(runner));

            var retained = SessionById(next, "ses_hold");
            Assert.Equal(AttentionVerification.UnverifiedPending, retained.AttentionState);
            Assert.Equal(PendingInputKind.Permission, retained.PendingInput);
            Assert.Equal("perm_hold", Assert.Single(retained.PendingRequests).Id);
            Assert.False(retained.PendingVerified);
            Assert.False(retained.NeedsAttention);
        }
    }

    [Fact]
    public async Task PendingAfterMetadataWindowOmissionRemainsUnverified()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_gone", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_gone"),
            EmptyForm("ses_gone"));
        runner.SetResponse("/api/session/ses_gone/permission", PermissionJson("ses_gone", "perm_gone"));

        await using var provider = NewProvider(runner);
        var first = await provider.RefreshAsync();
        Assert.Contains(first.Sessions, session => session.Id == "ses_gone" && session.NeedsAttention);

        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.SessionsEndpoint, "{\"data\":[]}");
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());
        var second = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { "/api/session/ses_gone/form" }, FormEndpoints(runner));

        var retained = SessionById(second, "ses_gone");
        Assert.Equal(AttentionVerification.UnverifiedPending, retained.AttentionState);
        Assert.Equal(PendingInputKind.Permission, retained.PendingInput);
        Assert.Equal("perm_gone", Assert.Single(retained.PendingRequests).Id);
        Assert.False(retained.NeedsAttention);
        Assert.Equal(0, second.Coverage.AttentionPending);
    }

    [Fact]
    public async Task PendingBecomesAuthoritativeAgainWhenTheSessionIsActive()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_return", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_return"),
            EmptyForm("ses_return"));
        runner.SetResponse("/api/session/ses_return/permission", PermissionJson("ses_return", "perm_return"));

        await using var provider = NewProvider(runner);
        await provider.RefreshAsync();

        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());
        var unverified = await provider.RefreshAsync();
        Assert.Equal(AttentionVerification.UnverifiedPending,
            SessionById(unverified, "ses_return").AttentionState);

        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson("ses_return"));
        var authoritative = await provider.RefreshAsync();

        Assert.Equal(new[] { "/api/session/ses_return/permission" }, PermissionEndpoints(runner));
        var session = SessionById(authoritative, "ses_return");
        Assert.Equal(AttentionVerification.VerifiedPending, session.AttentionState);
        Assert.True(session.NeedsAttention);
        Assert.Equal(1, authoritative.Coverage.AttentionPending);
    }

    [Fact]
    public async Task ResolvedPermissionClearsRetainedPending()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_clear", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_clear"),
            EmptyForm("ses_clear"));
        runner.SetResponse("/api/session/ses_clear/permission", PermissionJson("ses_clear", "perm_clear"));

        await using var provider = NewProvider(runner);
        await provider.RefreshAsync();

        runner.ClearCalls();
        runner.SetResponse("/api/session/ses_clear/permission", EmptyData);
        var cleared = await provider.RefreshAsync();

        Assert.Equal(new[] { "/api/session/ses_clear/permission" }, PermissionEndpoints(runner));
        Assert.Equal(new[] { "/api/session/ses_clear/form" }, FormEndpoints(runner));

        var session = SessionById(cleared, "ses_clear");
        Assert.Equal(AttentionVerification.VerifiedClear, session.AttentionState);
        Assert.Equal(PendingInputKind.None, session.PendingInput);
        Assert.Empty(session.PendingRequests);
        Assert.False(session.NeedsAttention);
        Assert.Equal(0, cleared.Coverage.AttentionPending);
    }

    [Fact]
    public async Task DeletedSessionClearsRetainedPending()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_deleted", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_deleted"),
            EmptyForm("ses_deleted"));
        runner.SetResponse("/api/session/ses_deleted/permission", PermissionJson("ses_deleted", "perm_deleted"));

        await using var provider = NewProvider(runner);
        var first = await provider.RefreshAsync();
        Assert.Equal(AttentionVerification.VerifiedPending,
            SessionById(first, "ses_deleted").AttentionState);

        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.SessionsEndpoint, SessionsJson());
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());
        runner.Failure = endpoint => endpoint == "/api/session/ses_deleted/form"
            ? new OpenCodeCommandException(endpoint, 404, "SessionNotFoundError")
            : null;

        var second = await provider.RefreshAsync();

        Assert.Empty(second.Sessions);
        Assert.DoesNotContain("/api/session/ses_deleted/permission", runner.Calls);

        var tracker = new AgentNotificationTracker();
        var state = tracker.Update(second);
        Assert.False(state.HasPending);
        Assert.Equal(0, state.PendingSessionCount);
    }

    [Fact]
    public async Task CandidateLimitRotatesAcrossOversizedActiveSet()
    {
        const int activeCount = 30;
        var ids = Enumerable.Range(0, activeCount).Select(index => $"ses_active_{index:D2}").ToArray();
        var sessionsJson = SessionsJson(ids.Select((id, index) =>
            Session(id, outcome: null, ageMinutes: index + 1)).ToArray());

        var runner = NewRunner(sessionsJson, ActiveJson(ids));
        runner.SetResponse(OpenCodeCliProvider.InfoEndpoint, InfoJson);

        await using var provider = NewProvider(runner);
        var first = await provider.RefreshAsync();
        var firstPermissions = PermissionEndpoints(runner);
        Assert.Equal(OpenCodeAttentionCandidateSelector.MaxCandidates, firstPermissions.Length);
        Assert.Equal(firstPermissions.Length, firstPermissions.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(OpenCodeAttentionCandidateSelector.MaxCandidates, FormEndpoints(runner).Length);
        Assert.Equal(0, first.Coverage.FormOnlyCandidates);
        Assert.Equal(activeCount, first.Coverage.AttentionCandidates);
        Assert.Equal(activeCount - OpenCodeAttentionCandidateSelector.MaxCandidates, first.Coverage.AttentionSkipped);
        Assert.True(first.Coverage.AttentionPartial);

        runner.ClearCalls();
        var second = await provider.RefreshAsync();
        var secondPermissions = PermissionEndpoints(runner);
        Assert.Equal(OpenCodeAttentionCandidateSelector.MaxCandidates, secondPermissions.Length);
        Assert.Equal(OpenCodeAttentionCandidateSelector.MaxCandidates, FormEndpoints(runner).Length);

        var covered = firstPermissions.Concat(secondPermissions)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(activeCount, covered.Length);
        Assert.Equal(activeCount - OpenCodeAttentionCandidateSelector.MaxCandidates,
            first.Coverage.AttentionSkipped);
    }

    [Fact]
    public async Task MixedCandidateLimitGivesActivePriorityAndStillFormsInactiveSessions()
    {
        const int activeCount = 10;
        const int inactiveCount = 30;
        var activeIds = Enumerable.Range(0, activeCount).Select(index => $"ses_active_{index:D2}").ToArray();
        var inactiveIds = Enumerable.Range(0, inactiveCount).Select(index => $"ses_idle_{index:D2}").ToArray();

        var sessions = activeIds
            .Select((id, index) => Session(id, outcome: null, ageMinutes: index + 1))
            .Concat(inactiveIds.Select((id, index) => Session(id, outcome: "succeeded", ageMinutes: index + 1)))
            .ToArray();

        var runner = NewRunner(SessionsJson(sessions), ActiveJson(activeIds));

        await using var provider = NewProvider(runner);
        var snapshot = await provider.RefreshAsync();

        Assert.Equal(activeCount, PermissionEndpoints(runner).Length);
        Assert.All(PermissionEndpoints(runner), endpoint =>
            Assert.Contains(endpoint, activeIds.Select(id => $"/api/session/{id}/permission")));
        Assert.Equal(OpenCodeAttentionCandidateSelector.MaxCandidates, FormEndpoints(runner).Length);
        Assert.Equal(activeCount, snapshot.Coverage.PermissionCandidates);
        Assert.Equal(OpenCodeAttentionCandidateSelector.MaxCandidates - activeCount,
            snapshot.Coverage.FormOnlyCandidates);
        Assert.Equal(activeCount + inactiveCount, snapshot.Coverage.AttentionCandidates);
        Assert.Equal(activeCount + inactiveCount - OpenCodeAttentionCandidateSelector.MaxCandidates,
            snapshot.Coverage.AttentionSkipped);
        Assert.True(snapshot.Coverage.AttentionPartial);
    }

    [Fact]
    public async Task StaleActiveMapIsRevalidatedAndWithholdsPermissionOnFailure()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_stale", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_stale"),
            EmptyForm("ses_stale"));
        runner.Delay = endpoint => endpoint == OpenCodeCliProvider.InfoEndpoint
            ? TimeSpan.FromMilliseconds(25)
            : TimeSpan.Zero;

        var activeCalls = 0;
        runner.Failure = endpoint =>
        {
            if (endpoint != OpenCodeCliProvider.ActiveEndpoint)
            {
                return null;
            }

            return Interlocked.Increment(ref activeCalls) >= 2
                ? new TimeoutException("active map revalidation failed")
                : null;
        };

        var clockTick = 0;
        await using var provider = NewProvider(
            runner,
            activeMapFreshness: TimeSpan.FromTicks(1),
            nowProvider: () => Now.AddSeconds(Interlocked.Increment(ref clockTick)));
        var snapshot = await provider.RefreshAsync();

        Assert.Equal(2, activeCalls);
        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { "/api/session/ses_stale/form" }, FormEndpoints(runner));
        Assert.True(snapshot.Coverage.ActiveMapStale);
        Assert.True(snapshot.Coverage.PermissionAdmissionBlocked);
        Assert.True(snapshot.Coverage.AttentionIncomplete);
    }

    [Fact]
    public void UnverifiedPendingDoesNotProduceANotificationPulse()
    {
        var tracker = new AgentNotificationTracker();
        var baseline = tracker.Update(Snapshot(Array.Empty<AgentSession>()));
        Assert.Equal(NotificationPriority.None, baseline.PulseKind);

        var state = tracker.Update(Snapshot(new[] { UnverifiedPendingSession("ses_unverified", "perm_new") }));

        Assert.Equal(NotificationPriority.None, state.PulseKind);
        Assert.Equal(0, state.PulseToken);
        Assert.False(state.HasPending);
        Assert.Equal(0, state.ConfirmedPendingCount);
        Assert.Equal(1, state.UnverifiedPendingCount);
        Assert.False(Assert.Single(state.PendingInputs).IsConfirmed);
    }

    [Fact]
    public void UnknownStatePresentationDoesNotClaimNeedsYou()
    {
        var session = UnverifiedPendingSession("ses_unknown", "perm_unknown");
        var snapshot = Snapshot(new[] { session }, Coverage(attentionChecked: 1));
        var notifications = new AgentNotificationState { IsUnverified = true };

        var view = AgentPulseStateBuilder.Build(
            snapshot,
            new AgentPulseSettings(),
            Now,
            notifications);

        Assert.Equal(0, view.AttentionCount);
        Assert.True(view.NotificationsUnverified);
        Assert.False(session.NeedsAttention);
        Assert.True(session.HasUnverifiedAttention);
    }

    [Fact]
    public void UnreadAndMarkReadSemanticsRemainUnchanged()
    {
        var root = new AgentSession
        {
            Id = "ses_unread",
            Title = "Unread success",
            Status = AgentStatus.Completed,
            LastActivity = Now.AddMinutes(-1),
            IdleAt = Now.AddMinutes(-1),
            ViewedAt = null,
            Outcome = "succeeded",
            AttentionState = AttentionVerification.VerifiedClear,
        };

        Assert.True(root.IsUnread);
        Assert.True(root.IsUnreadSuccess);
        Assert.True(root.IsUnreadAlert);

        var view = AgentPulseStateBuilder.Build(
            Snapshot(new[] { root }),
            new AgentPulseSettings(),
            Now,
            AgentNotificationState.Empty);

        Assert.Equal(1, view.UnreadCount);
        Assert.False(view.HasAttention);
    }

    private static OpenCodeCliProvider NewProvider(
        RecordingRunner runner,
        TimeSpan? activeMapFreshness = null,
        TimeSpan? attentionCacheDuration = null,
        Func<DateTimeOffset>? nowProvider = null) =>
        new(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: attentionCacheDuration ?? TimeSpan.Zero,
            startupRecycle: false,
            activeMapFreshness: activeMapFreshness,
            nowProvider: nowProvider ?? (() => Now));

    private static RecordingRunner NewRunner(
        string sessionsJson,
        string activeJson,
        params string[] formResponses)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [OpenCodeCliProvider.SessionsEndpoint] = sessionsJson,
            [OpenCodeCliProvider.ActiveEndpoint] = activeJson,
            [OpenCodeCliProvider.InfoEndpoint] = InfoJson,
        };

        foreach (var formResponse in formResponses)
        {
            var separator = formResponse.IndexOf('|');
            if (separator <= 0)
            {
                continue;
            }

            var sessionId = formResponse.Substring(0, separator);
            map[$"/api/session/{sessionId}/form"] = formResponse.Substring(separator + 1);
        }

        return new RecordingRunner(map);
    }

    private static string[] PermissionEndpoints(RecordingRunner runner) =>
        runner.Calls
            .Where(call => call.StartsWith("/api/session/", StringComparison.Ordinal)
                && call.EndsWith("/permission", StringComparison.Ordinal))
            .OrderBy(call => call, StringComparer.Ordinal)
            .ToArray();

    private static string[] FormEndpoints(RecordingRunner runner) =>
        runner.Calls
            .Where(call => call.StartsWith("/api/session/", StringComparison.Ordinal)
                && call.EndsWith("/form", StringComparison.Ordinal))
            .OrderBy(call => call, StringComparer.Ordinal)
            .ToArray();

    private static AgentSession SessionById(AgentSnapshot snapshot, string id) =>
        Assert.Single(snapshot.Sessions, session => session.Id == id);

    private static string SessionsJson(params string[] sessions) =>
        "{\"data\":[" + string.Join(",", sessions) + "]}";

    private static string Session(
        string id,
        string? parentId = null,
        string? outcome = "succeeded",
        int ageMinutes = 5,
        DateTimeOffset? idleAt = null,
        DateTimeOffset? viewedAt = null,
        string directory = "C:\\synthetic\\AgentPulse")
    {
        var updated = Now.AddMinutes(-ageMinutes).ToUnixTimeMilliseconds();
        var timeParts = new List<string> { $"\"updated\":{updated}" };
        if (idleAt is { } idle)
        {
            timeParts.Add($"\"idle\":{idle.ToUnixTimeMilliseconds()}");
        }
        if (viewedAt is { } viewed)
        {
            timeParts.Add($"\"viewed\":{viewed.ToUnixTimeMilliseconds()}");
        }

        var parent = parentId is null ? string.Empty : $",\"parentID\":\"{parentId}\"";
        var outcomePart = outcome is null ? string.Empty : $",\"outcome\":\"{outcome}\"";
        var jsonDirectory = directory.Replace("\\", "\\\\");
        return $"{{\"id\":\"{id}\"{parent},\"title\":\"{id}\"," +
               $"\"time\":{{{string.Join(",", timeParts)}}}," +
               $"\"location\":{{\"directory\":\"{jsonDirectory}\"}}{outcomePart}}}";
    }

    private static string ActiveJson(params string[] ids)
    {
        if (ids.Length == 0)
        {
            return "{\"data\":{}}";
        }

        var properties = ids
            .Select(id => $"\"{id}\":{{\"type\":\"running\"}}")
            .ToArray();
        return "{\"data\":{" + string.Join(",", properties) + "}}";
    }

    private static string EmptyForm(string sessionId) =>
        sessionId + "|" + EmptyData;

    private static string QuestionForm(string sessionId, string requestId) =>
        sessionId + "|" + $"{{\"data\":[{{\"id\":\"{requestId}\",\"sessionID\":\"{sessionId}\"," +
        "\"metadata\":{\"kind\":\"question\"}}]}";

    private static string PermissionJson(string sessionId, string requestId) =>
        $"{{\"data\":[{{\"id\":\"{requestId}\",\"sessionID\":\"{sessionId}\",\"action\":\"edit\",\"resources\":[]}}]}}";

    private const string EmptyData = "{\"data\":[]}";

    private const string InfoJson = "{\"version\":\"2.5.1\",\"pid\":1234}";

    private static string OutsideDetailJson(string sessionId) =>
        $"{{\"data\":{{\"id\":\"{sessionId}\",\"title\":\"Outside\",\"time\":{{\"updated\":{Now.AddMinutes(-1).ToUnixTimeMilliseconds()}}}," +
        "\"location\":{\"directory\":\"C:/synthetic/outside\"}}}";

    private static AgentSnapshot Snapshot(
        IReadOnlyList<AgentSession> sessions,
        AgentSnapshotCoverage? coverage = null) =>
        new()
        {
            Sessions = sessions,
            Connection = ConnectionState.Connected,
            ObservedAt = Now,
            LastSuccessAt = Now,
            Source = "test",
            Coverage = coverage ?? Coverage(attentionChecked: sessions.Count),
        };

    private static AgentSnapshotCoverage Coverage(int attentionChecked) =>
        new()
        {
            SessionScope = CoverageScope.Global,
            SessionsComplete = true,
            SessionPages = 1,
            SessionPageSize = OpenCodeCliProvider.SessionPageSize,
            SessionsFetched = 1,
            LiveStatusAvailable = true,
            AttentionScope = CoverageScope.PerSession,
            AttentionCandidates = attentionChecked,
            AttentionChecked = attentionChecked,
            PermissionApiAvailable = true,
            FormApiAvailable = true,
        };

    private static AgentSession UnverifiedPendingSession(string id, string requestId) =>
        new()
        {
            Id = id,
            Title = id,
            Status = AgentStatus.Idle,
            LastActivity = Now,
            PendingInput = PendingInputKind.Permission,
            PendingRequests = new[] { new PendingRequest(requestId, PendingInputKind.Permission) },
            PendingVerified = false,
            AttentionState = AttentionVerification.UnverifiedPending,
        };

    private sealed class RecordingRunner : IOpenCodeCommandRunner
    {
        private readonly ConcurrentQueue<string> _calls = new();
        private readonly Dictionary<string, string> _responses;

        public RecordingRunner(Dictionary<string, string> responses)
        {
            _responses = new Dictionary<string, string>(responses, StringComparer.Ordinal);
        }

        public IReadOnlyList<string> Calls => _calls.ToArray();

        public Func<string, Exception?>? Failure { get; set; }

        public Func<string, CancellationToken, Task<string>>? AsyncHandler { get; set; }

        public Func<string, TimeSpan>? Delay { get; set; }

        public void SetResponse(string endpoint, string response) => _responses[endpoint] = response;

        public void ClearCalls()
        {
            while (_calls.TryDequeue(out _))
            {
            }
        }

        public async Task<string> RunAsync(string endpoint, CancellationToken cancellationToken)
        {
            _calls.Enqueue(endpoint);

            if (Delay is not null)
            {
                var delay = Delay(endpoint);
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, cancellationToken);
                }
            }

            var failure = Failure?.Invoke(endpoint);
            if (failure is not null)
            {
                throw failure;
            }

            if (AsyncHandler is not null)
            {
                return await AsyncHandler(endpoint, cancellationToken);
            }

            if (_responses.TryGetValue(endpoint, out var response))
            {
                return response;
            }

            if (endpoint.EndsWith("/permission", StringComparison.Ordinal)
                || endpoint.EndsWith("/form", StringComparison.Ordinal))
            {
                return EmptyData;
            }

            throw new InvalidOperationException("No fake response for " + endpoint);
        }
    }
}



