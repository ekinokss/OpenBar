using System.Collections.Concurrent;
using AgentPulse.Core.Models;
using AgentPulse.Core.Providers.OpenCode;
using AgentPulse.Core.Settings;
using AgentPulse.Core.State;

namespace AgentPulse.Core.Tests;

/// <summary>
/// M2-R1 acceptance tests for per-request attention verification.
///
/// These tests encode the final M2-R2 contract: a retained request keeps its
/// identity but is <c>Verified=false</c>, a request observed by an authoritative
/// endpoint in the current pass is <c>Verified=true</c>, and one session may
/// carry both. Only verified requests may contribute the confirmed count or a
/// notification pulse. Every provider-level case asserts the actual endpoint
/// set, and the unverified horizon is exercised through the provider's injected
/// clock so no wall-clock sleep is needed.
/// </summary>
public sealed class PassiveAttentionM2R1Tests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    // ---------------------------------------------------------------------
    // 1. Retained permission + newly observed question in one session.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task RetainedPermissionAndInactiveFormQuestionProduceMixedSession()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_mixed", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_mixed"),
            EmptyForm("ses_mixed"));
        runner.SetResponse(PermissionEndpoint("ses_mixed"), PermissionJson("ses_mixed", "perm_retained"));

        await using var provider = NewProvider(runner);
        var first = await provider.RefreshAsync();
        var initial = SessionById(first, "ses_mixed");
        Assert.Equal(AttentionVerification.VerifiedPending, initial.AttentionState);
        Assert.True(Assert.Single(initial.PendingRequests).Verified);

        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());
        runner.SetResponse(FormEndpoint("ses_mixed"), QuestionBody("ses_mixed", "q_current"));

        var second = await provider.RefreshAsync();

        // Requirement 8: the inactive session must not reach the permission
        // endpoint at all, while the form endpoint is still polled.
        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_mixed") }, FormEndpoints(runner));

        var session = SessionById(second, "ses_mixed");
        Assert.Equal(
            new[] { "perm_retained", "q_current" },
            session.PendingRequests.Select(request => request.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray());

        var retained = Assert.Single(session.PendingRequests, request => request.Id == "perm_retained");
        var current = Assert.Single(session.PendingRequests, request => request.Id == "q_current");

        Assert.Equal(PendingInputKind.Permission, retained.Kind);
        Assert.False(retained.Verified);
        Assert.Equal(PendingInputKind.Question, current.Kind);
        Assert.True(current.Verified);

        Assert.True(session.HasConfirmedAttention);
        Assert.True(session.HasUnverifiedAttention);
        Assert.True(session.HasMixedAttention);
        Assert.Equal(AttentionVerification.VerifiedPending, session.AttentionState);
        Assert.Equal(PendingInputKind.Question, session.PendingInput);
        Assert.True(session.NeedsAttention);
        Assert.Equal(1, session.ConfirmedPendingRequestCount);
        Assert.Equal(1, session.UnverifiedPendingRequestCount);
        Assert.Equal(1, second.Coverage.AttentionPending);
    }

    // ---------------------------------------------------------------------
    // 2. Positive permission survives a form failure.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task ActivePermissionPositiveWithFormFailureKeepsPermissionVerified()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_permission", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_permission"));
        runner.SetResponse(
            PermissionEndpoint("ses_permission"),
            PermissionJson("ses_permission", "perm_live"));
        runner.Failure = endpoint => endpoint == FormEndpoint("ses_permission")
            ? new TimeoutException("form endpoint unavailable")
            : null;

        await using var provider = NewProvider(runner);
        var snapshot = await provider.RefreshAsync();

        Assert.Equal(new[] { PermissionEndpoint("ses_permission") }, PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_permission") }, FormEndpoints(runner));

        var session = SessionById(snapshot, "ses_permission");
        var request = Assert.Single(session.PendingRequests);
        Assert.Equal("perm_live", request.Id);
        Assert.Equal(PendingInputKind.Permission, request.Kind);
        Assert.True(request.Verified);

        Assert.True(session.HasConfirmedAttention);
        Assert.True(session.NeedsAttention);
        Assert.Equal(AttentionVerification.VerifiedPending, session.AttentionState);
        Assert.NotEqual(AttentionVerification.VerifiedClear, session.AttentionState);
        Assert.Equal(1, snapshot.Coverage.AttentionPending);
        Assert.True(snapshot.Coverage.AttentionIncomplete);
        Assert.Equal(1, snapshot.Coverage.AttentionFailedSessions);
        Assert.False(snapshot.Coverage.FormApiAvailable);
    }

    // ---------------------------------------------------------------------
    // 3. Positive form question survives a permission failure.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task ActiveFormQuestionPositiveWithPermissionFailureKeepsQuestionVerified()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_question", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_question"),
            QuestionForm("ses_question", "q_live"));
        runner.Failure = endpoint => endpoint == PermissionEndpoint("ses_question")
            ? new TimeoutException("permission endpoint unavailable")
            : null;

        await using var provider = NewProvider(runner);
        var snapshot = await provider.RefreshAsync();

        Assert.Equal(new[] { PermissionEndpoint("ses_question") }, PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_question") }, FormEndpoints(runner));

        var session = SessionById(snapshot, "ses_question");
        var request = Assert.Single(session.PendingRequests);
        Assert.Equal("q_live", request.Id);
        Assert.Equal(PendingInputKind.Question, request.Kind);
        Assert.True(request.Verified);

        Assert.True(session.HasConfirmedAttention);
        Assert.True(session.NeedsAttention);
        Assert.Equal(AttentionVerification.VerifiedPending, session.AttentionState);
        Assert.NotEqual(AttentionVerification.VerifiedClear, session.AttentionState);
        Assert.Equal(1, snapshot.Coverage.AttentionPending);
        Assert.True(snapshot.Coverage.AttentionIncomplete);
        Assert.Equal(1, snapshot.Coverage.AttentionFailedSessions);
        Assert.False(snapshot.Coverage.PermissionApiAvailable);
    }

    // ---------------------------------------------------------------------
    // 4. Authoritative empty permission clears only the permission request.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task AuthoritativeEmptyPermissionClearsPermissionWhileFormFailureRetainsFormUnverified()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_partial", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_partial"),
            EmptyForm("ses_partial"));
        runner.SetResponse(
            PermissionEndpoint("ses_partial"),
            PermissionJson("ses_partial", "perm_known"));
        runner.SetResponse(FormEndpoint("ses_partial"), QuestionBody("ses_partial", "q_known"));

        await using var provider = NewProvider(runner);
        var first = await provider.RefreshAsync();
        var initial = SessionById(first, "ses_partial");
        Assert.Equal(2, initial.PendingRequests.Count);
        Assert.All(initial.PendingRequests, request => Assert.True(request.Verified));

        runner.ClearCalls();
        runner.SetResponse(PermissionEndpoint("ses_partial"), EmptyData);
        runner.Failure = endpoint => endpoint == FormEndpoint("ses_partial")
            ? new TimeoutException("form endpoint unavailable")
            : null;

        var second = await provider.RefreshAsync();

        Assert.Equal(new[] { PermissionEndpoint("ses_partial") }, PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_partial") }, FormEndpoints(runner));

        var session = SessionById(second, "ses_partial");
        var retainedForm = Assert.Single(session.PendingRequests);
        Assert.Equal("q_known", retainedForm.Id);
        Assert.Equal(PendingInputKind.Question, retainedForm.Kind);
        Assert.False(retainedForm.Verified);
        Assert.DoesNotContain(session.PendingRequests, request => request.Id == "perm_known");

        Assert.True(session.HasUnverifiedAttention);
        Assert.False(session.HasConfirmedAttention);
        Assert.False(session.NeedsAttention);
        Assert.Equal(AttentionVerification.UnverifiedPending, session.AttentionState);
        Assert.NotEqual(AttentionVerification.VerifiedClear, session.AttentionState);
        Assert.Equal(PendingInputKind.Question, session.PendingInput);

        Assert.Equal(0, second.Coverage.AttentionPending);
        Assert.True(second.Coverage.PermissionApiAvailable);
        Assert.False(second.Coverage.FormApiAvailable);
        Assert.Equal(1, second.Coverage.AttentionFailedSessions);
        Assert.True(second.Coverage.AttentionIncomplete);
    }

    // ---------------------------------------------------------------------
    // 5. Mixed-session counts and pulse attribution.
    // ---------------------------------------------------------------------

    [Fact]
    public void MixedSessionCountsOnlyVerifiedRequestsForConfirmationAndPulse()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(TrackerSnapshot(Now, Array.Empty<AgentSession>()));

        var mixed = MixedSession("ses_mixed", retainedId: "perm_old", verifiedId: "q_current");
        var state = tracker.Update(TrackerSnapshot(Now.AddMinutes(1), mixed));

        Assert.Equal(1, state.PendingSessionCount);
        Assert.Equal(1, state.ConfirmedPendingCount);
        Assert.True(state.HasPending);

        // Requirement 10: a mixed session contributes to the unverified count
        // as well as the confirmed count.
        Assert.Equal(1, state.UnverifiedPendingCount);
        Assert.True(state.HasUnverifiedPending);

        var pending = Assert.Single(state.PendingInputs);
        Assert.Equal(1, pending.ConfirmedRequestCount);
        Assert.Equal(1, pending.UnverifiedRequestCount);
        Assert.Equal(PendingInputKind.Question, pending.ConfirmedKind);
        Assert.Equal(PendingInputKind.Question, pending.Kind);

        Assert.Equal(NotificationPriority.Yellow, state.PulseKind);
        Assert.Equal(1, state.PulseToken);
        Assert.Contains("ses_mixed", state.PulseSessionIds);

        var repeated = tracker.Update(TrackerSnapshot(Now.AddMinutes(2), mixed));

        Assert.Equal(NotificationPriority.None, repeated.PulseKind);
        Assert.Equal(state.PulseToken, repeated.PulseToken);
        Assert.Equal(1, repeated.PendingSessionCount);
        Assert.Equal(1, repeated.ConfirmedPendingCount);
        Assert.Equal(1, repeated.UnverifiedPendingCount);
    }

    [Fact]
    public async Task DuplicateObservedRequestIdsAreDeduplicatedBeforeCounting()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_duplicate", outcome: "succeeded", ageMinutes: 2)),
            ActiveJson(),
            "ses_duplicate|" + QuestionCollectionJson("q_duplicate", "q_duplicate"));

        await using var provider = NewProvider(runner);
        var snapshot = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_duplicate") }, FormEndpoints(runner));

        var session = SessionById(snapshot, "ses_duplicate");
        var request = Assert.Single(session.PendingRequests);
        Assert.Equal("q_duplicate", request.Id);
        Assert.True(request.Verified);
        Assert.Equal(1, snapshot.Coverage.AttentionPending);

        var tracker = new AgentNotificationTracker();
        var baseline = tracker.Update(TrackerSnapshot(Now, Array.Empty<AgentSession>()));
        Assert.Equal(NotificationPriority.None, baseline.PulseKind);

        var observed = tracker.Update(snapshot);
        Assert.Equal(1, observed.ConfirmedPendingCount);
        Assert.Single(Assert.Single(observed.PendingInputs).Requests);

        var repeated = tracker.Update(snapshot with { ObservedAt = Now.AddMinutes(1) });
        Assert.Equal(NotificationPriority.None, repeated.PulseKind);
        Assert.Equal(observed.PulseToken, repeated.PulseToken);
    }

    // ---------------------------------------------------------------------
    // 6. End-to-end unverified horizon through the provider clock.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task UnverifiedHorizonExpiresRetainedRequestAndRecoveryPulsesOnce()
    {
        var clock = Now;
        var runner = NewRunner(
            SessionsJson(Session("ses_horizon", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_horizon"),
            EmptyForm("ses_horizon"));
        runner.SetResponse(
            PermissionEndpoint("ses_horizon"),
            PermissionJson("ses_horizon", "perm_horizon"));

        await using var provider = NewProvider(runner, () => clock);
        var tracker = new AgentNotificationTracker();

        var confirmed = await provider.RefreshAsync();
        var trackerBaseline = tracker.Update(confirmed);
        Assert.Equal(AttentionVerification.VerifiedPending,
            SessionById(confirmed, "ses_horizon").AttentionState);
        Assert.Equal(1, trackerBaseline.ConfirmedPendingCount);
        Assert.Equal(0, trackerBaseline.PulseToken);

        // The session leaves the active map. The permission request is retained
        // unverified; the form endpoint is empty and cannot prove absence.
        clock = Now.AddMinutes(1);
        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());

        var unverified = await provider.RefreshAsync();
        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_horizon") }, FormEndpoints(runner));

        var unverifiedSession = SessionById(unverified, "ses_horizon");
        Assert.Equal(AttentionVerification.UnverifiedPending, unverifiedSession.AttentionState);
        var retained = Assert.Single(unverifiedSession.PendingRequests);
        Assert.Equal("perm_horizon", retained.Id);
        Assert.False(retained.Verified);

        var trackerUnverified = tracker.Update(unverified);
        Assert.Equal(0, trackerUnverified.ConfirmedPendingCount);
        Assert.Equal(1, trackerUnverified.UnverifiedPendingCount);
        Assert.Equal(NotificationPriority.None, trackerUnverified.PulseKind);

        // Repeated empty form-only polls must never reach the permission
        // endpoint nor pulse, and must retain the request until the horizon.
        for (var step = 1; step <= 5; step++)
        {
            clock = Now.AddMinutes(step * 5);
            runner.ClearCalls();
            var polled = await provider.RefreshAsync();

            Assert.Empty(PermissionEndpoints(runner));
            Assert.Equal(new[] { FormEndpoint("ses_horizon") }, FormEndpoints(runner));

            var polledSession = SessionById(polled, "ses_horizon");
            Assert.Equal(AttentionVerification.UnverifiedPending, polledSession.AttentionState);
            Assert.False(Assert.Single(polledSession.PendingRequests).Verified);

            var trackerPolled = tracker.Update(polled);
            Assert.Equal(NotificationPriority.None, trackerPolled.PulseKind);
            Assert.Equal(1, trackerPolled.UnverifiedPendingCount);
        }

        // Advance beyond the 30-minute unverified horizon.
        clock = Now.AddMinutes(32);
        runner.ClearCalls();
        var expired = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_horizon") }, FormEndpoints(runner));

        var expiredSession = SessionById(expired, "ses_horizon");
        Assert.Empty(expiredSession.PendingRequests);
        Assert.Equal(PendingInputKind.None, expiredSession.PendingInput);
        Assert.NotEqual(AttentionVerification.UnverifiedPending, expiredSession.AttentionState);
        Assert.True(expiredSession.AttentionExpired);
        Assert.DoesNotContain(expired.Sessions, session =>
            session.Id == "ses_horizon" && session.HasUnverifiedAttention);
        Assert.Equal(1, expired.Coverage.ExpiredAttention);

        var trackerExpired = tracker.Update(expired);
        Assert.Equal(0, trackerExpired.PendingSessionCount);
        Assert.Equal(0, trackerExpired.ConfirmedPendingCount);
        Assert.Equal(0, trackerExpired.UnverifiedPendingCount);

        var expiredView = AgentPulseStateBuilder.Build(
            expired,
            new AgentPulseSettings(),
            clock,
            trackerExpired);
        Assert.Equal(0, expiredView.AttentionCount);
        Assert.Equal(0, expiredView.UnverifiedAttentionCount);

        // One more empty form-only pass proves the expired row is not
        // resurrected by ordinary polling.
        clock = Now.AddMinutes(33);
        runner.ClearCalls();
        var afterExpiry = await provider.RefreshAsync();
        Assert.Empty(PermissionEndpoints(runner));
        Assert.DoesNotContain(afterExpiry.Sessions, session =>
            session.Id == "ses_horizon" && session.HasUnverifiedAttention);
        Assert.Equal(
            PendingInputKind.None,
            Assert.Single(afterExpiry.Sessions, session => session.Id == "ses_horizon").PendingInput);

        // Genuinely confirmed evidence reappears: the session is active again
        // and the permission endpoint confirms a new request.
        clock = Now.AddMinutes(34);
        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson("ses_horizon"));
        runner.SetResponse(
            PermissionEndpoint("ses_horizon"),
            PermissionJson("ses_horizon", "perm_reappeared"));

        var recovered = await provider.RefreshAsync();
        Assert.Equal(new[] { PermissionEndpoint("ses_horizon") }, PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_horizon") }, FormEndpoints(runner));

        var recoveredSession = SessionById(recovered, "ses_horizon");
        Assert.Equal(AttentionVerification.VerifiedPending, recoveredSession.AttentionState);
        var recoveredRequest = Assert.Single(recoveredSession.PendingRequests);
        Assert.Equal("perm_reappeared", recoveredRequest.Id);
        Assert.True(recoveredRequest.Verified);
        Assert.False(recoveredSession.AttentionExpired);

        var trackerRecovered = tracker.Update(recovered);
        Assert.Equal(NotificationPriority.Yellow, trackerRecovered.PulseKind);
        Assert.Equal(1, trackerRecovered.PulseToken);
        Assert.Equal(1, trackerRecovered.ConfirmedPendingCount);
        Assert.Contains("ses_horizon", trackerRecovered.PulseSessionIds);

        // Re-polling the same confirmation is deduplicated: no second pulse.
        clock = Now.AddMinutes(35);
        runner.ClearCalls();
        var reconfirmed = await provider.RefreshAsync();
        var trackerReconfirmed = tracker.Update(reconfirmed);
        Assert.Equal(NotificationPriority.None, trackerReconfirmed.PulseKind);
        Assert.Equal(trackerRecovered.PulseToken, trackerReconfirmed.PulseToken);
        Assert.Equal(1, trackerReconfirmed.ConfirmedPendingCount);
    }

    // ---------------------------------------------------------------------
    // 7. Older terminal outcomes must not suppress current confirmed input.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task OlderTerminalOutcomeDoesNotSuppressNewlyConfirmedFormQuestion()
    {
        var runner = NewRunner(
            SessionsJson(Session(
                "ses_resumed",
                outcome: "succeeded",
                ageMinutes: 20,
                idleAt: Now.AddMinutes(-20))),
            ActiveJson(),
            QuestionForm("ses_resumed", "q_new"));

        await using var provider = NewProvider(runner);
        var snapshot = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_resumed") }, FormEndpoints(runner));

        var session = SessionById(snapshot, "ses_resumed");
        var request = Assert.Single(session.PendingRequests);
        Assert.Equal("q_new", request.Id);
        Assert.True(request.Verified);
        Assert.Equal(AttentionVerification.VerifiedPending, session.AttentionState);
        Assert.Equal(PendingInputKind.Question, session.PendingInput);
        Assert.True(session.NeedsAttention);
    }

    [Fact]
    public void OlderTerminalOutcomeWithActiveVerifiedRequestStaysConfirmed()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(TrackerSnapshot(Now, Array.Empty<AgentSession>()));

        var active = MixedSession(
            "ses_active",
            retainedId: "perm_old",
            verifiedId: "q_verified",
            outcome: null,
            idleAt: null,
            status: AgentStatus.Running);

        var confirmed = tracker.Update(TrackerSnapshot(Now.AddMinutes(1), active));
        Assert.Equal(NotificationPriority.Yellow, confirmed.PulseKind);
        Assert.Equal(1, confirmed.ConfirmedPendingCount);

        // The terminal watermark is older than the confirmed observation and
        // the session is active again with a verified request. It must remain
        // confirmed rather than being treated as a completed resolution.
        var resumed = active with
        {
            Outcome = "succeeded",
            IdleAt = Now.AddMinutes(-10),
            ViewedAt = Now,
            CompletedAt = Now.AddMinutes(-10),
            Status = AgentStatus.AwaitingAttention,
        };

        var state = tracker.Update(TrackerSnapshot(Now.AddMinutes(5), resumed));

        Assert.Equal(1, state.ConfirmedPendingCount);
        Assert.Equal(1, state.PendingSessionCount);
        Assert.Equal(NotificationPriority.None, state.PulseKind);
        Assert.Equal(confirmed.PulseToken, state.PulseToken);
        var pending = Assert.Single(state.PendingInputs);
        Assert.True(pending.IsConfirmed);
        Assert.Equal(1, pending.ConfirmedRequestCount);
    }

    // ---------------------------------------------------------------------
    // 9. Metadata-window omission beyond the 300-session page cap.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task MetadataWindowOmissionBeyondThreeHundredSessionsRetainsThenRecovers()
    {
        var runner = NewRunner(
            SessionsJson(Session("ses_outside", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_outside"),
            EmptyForm("ses_outside"));
        runner.SetResponse(
            PermissionEndpoint("ses_outside"),
            PermissionJson("ses_outside", "perm_outside"));

        await using var provider = NewProvider(runner);
        var first = await provider.RefreshAsync();
        Assert.Equal(AttentionVerification.VerifiedPending,
            SessionById(first, "ses_outside").AttentionState);

        // 300 newest rows fill the three-page cap and the cursor still points
        // to another page, so ses_outside is outside the metadata window.
        var fillers = Enumerable.Range(0, 300)
            .Select(index => Session(
                $"ses_filler_{index:D3}",
                outcome: "succeeded",
                ageMinutes: 120 + index))
            .ToArray();

        runner.ClearCalls();
        runner.SetResponse(
            OpenCodeCliProvider.SessionsEndpoint,
            SessionsPage(fillers.Take(100), nextCursor: "page2"));
        runner.SetResponse(
            OpenCodeCliProvider.SessionsEndpointForCursor("page2"),
            SessionsPage(fillers.Skip(100).Take(100), nextCursor: "page3"));
        runner.SetResponse(
            OpenCodeCliProvider.SessionsEndpointForCursor("page3"),
            SessionsPage(fillers.Skip(200).Take(100), nextCursor: "page4"));
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());

        var omitted = await provider.RefreshAsync();

        Assert.Equal(300, omitted.Coverage.SessionsFetched);
        Assert.Equal(3, omitted.Coverage.SessionPages);
        Assert.False(omitted.Coverage.SessionsComplete);
        Assert.True(omitted.Coverage.SessionsTruncated);
        Assert.DoesNotContain(
            OpenCodeCliProvider.SessionsEndpointForCursor("page4"),
            runner.Calls);

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_outside") }, FormEndpoints(runner));

        var retained = SessionById(omitted, "ses_outside");
        Assert.Equal(AttentionVerification.UnverifiedPending, retained.AttentionState);
        var retainedRequest = Assert.Single(retained.PendingRequests);
        Assert.Equal("perm_outside", retainedRequest.Id);
        Assert.False(retainedRequest.Verified);
        Assert.False(retained.NeedsAttention);

        // Recovery: the session becomes active again and is admitted through
        // the bounded detail fetch before the permission request.
        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson("ses_outside"));
        runner.SetResponse(
            $"/api/session/ses_outside",
            OutsideDetailJson("ses_outside"));
        runner.SetResponse(
            PermissionEndpoint("ses_outside"),
            PermissionJson("ses_outside", "perm_recovered"));

        var recovered = await provider.RefreshAsync();

        var recoveredCalls = runner.Calls.ToList();
        Assert.True(recoveredCalls.IndexOf("/api/session/ses_outside") >= 0);
        Assert.True(
            recoveredCalls.IndexOf("/api/session/ses_outside")
            < recoveredCalls.IndexOf(PermissionEndpoint("ses_outside")));
        Assert.Equal(new[] { PermissionEndpoint("ses_outside") }, PermissionEndpoints(runner));
        Assert.Equal(1, recovered.Coverage.ActiveSessionDetailsFetched);

        var recoveredSession = SessionById(recovered, "ses_outside");
        Assert.Equal(AttentionVerification.VerifiedPending, recoveredSession.AttentionState);
        var recoveredRequest = Assert.Single(recoveredSession.PendingRequests);
        Assert.Equal("perm_recovered", recoveredRequest.Id);
        Assert.True(recoveredRequest.Verified);
        Assert.True(recoveredSession.NeedsAttention);
    }

    // ---------------------------------------------------------------------
    // 10. Mixed notification counts and retained-id pulse suppression.
    // ---------------------------------------------------------------------

    [Fact]
    public void MixedNotificationCountsIncludeUnverifiedAndRetainedIdsDoNotPulse()
    {
        var tracker = new AgentNotificationTracker();
        tracker.Update(TrackerSnapshot(Now, Array.Empty<AgentSession>()));

        var first = tracker.Update(TrackerSnapshot(
            Now.AddMinutes(1),
            ConfirmedSession("ses_mixed", "q_first")));
        Assert.Equal(NotificationPriority.Yellow, first.PulseKind);
        Assert.Equal(1, first.ConfirmedPendingCount);
        Assert.Equal(1, first.PulseToken);

        // q_first stays confirmed. perm_retained is a newly retained, never
        // confirmed identity. ses_unverified has only an unverified request.
        var mixed = MixedSession(
            "ses_mixed",
            retainedId: "perm_retained",
            verifiedId: "q_first");
        var unverifiedOnly = UnverifiedSession("ses_unverified", "perm_never_confirmed");

        var state = tracker.Update(TrackerSnapshot(Now.AddMinutes(2), mixed, unverifiedOnly));

        Assert.Equal(2, state.PendingSessionCount);
        Assert.Equal(1, state.ConfirmedPendingCount);
        Assert.Equal(2, state.UnverifiedPendingCount);
        Assert.True(state.HasPending);
        Assert.True(state.HasUnverifiedPending);

        // A retained unverified id must not produce a new pulse.
        Assert.Equal(NotificationPriority.None, state.PulseKind);
        Assert.Equal(first.PulseToken, state.PulseToken);
        Assert.DoesNotContain("ses_unverified", state.PulseSessionIds);

        var mixedState = Assert.Single(state.PendingInputs, pending => pending.SessionId == "ses_mixed");
        Assert.Equal(1, mixedState.ConfirmedRequestCount);
        Assert.Equal(1, mixedState.UnverifiedRequestCount);
        Assert.Equal(PendingInputKind.Question, mixedState.Kind);

        var unverifiedState = Assert.Single(state.PendingInputs, pending => pending.SessionId == "ses_unverified");
        Assert.Equal(0, unverifiedState.ConfirmedRequestCount);
        Assert.Equal(1, unverifiedState.UnverifiedRequestCount);
        Assert.Equal(PendingInputKind.Permission, unverifiedState.Kind);
    }

    // ---------------------------------------------------------------------
    // Fixtures.
    // ---------------------------------------------------------------------

    private static OpenCodeCliProvider NewProvider(
        RecordingRunner runner,
        Func<DateTimeOffset>? nowProvider = null,
        TimeSpan? activeMapFreshness = null,
        TimeSpan? attentionCacheDuration = null) =>
        new(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: attentionCacheDuration ?? TimeSpan.Zero,
            startupRecycle: false,
            activeMapFreshness: activeMapFreshness,
            nowProvider: nowProvider);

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
            map[FormEndpoint(sessionId)] = formResponse.Substring(separator + 1);
        }

        return new RecordingRunner(map);
    }

    private static string PermissionEndpoint(string sessionId) => $"/api/session/{sessionId}/permission";

    private static string FormEndpoint(string sessionId) => $"/api/session/{sessionId}/form";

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

    private static string SessionsPage(IEnumerable<string> sessions, string? nextCursor = null)
    {
        var json = "{\"data\":[" + string.Join(",", sessions) + "]";
        if (!string.IsNullOrWhiteSpace(nextCursor))
        {
            json += ",\"cursor\":{\"next\":\"" + nextCursor + "\"}";
        }

        return json + "}";
    }

    private static string Session(
        string id,
        string? parentId = null,
        string? outcome = "succeeded",
        int ageMinutes = 5,
        DateTimeOffset? idleAt = null,
        string directory = "C:\\synthetic\\AgentPulse")
    {
        var updated = Now.AddMinutes(-ageMinutes).ToUnixTimeMilliseconds();
        var timeParts = new List<string> { $"\"updated\":{updated}" };
        if (idleAt is { } idle)
        {
            timeParts.Add($"\"idle\":{idle.ToUnixTimeMilliseconds()}");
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

    private static string EmptyForm(string sessionId) => sessionId + "|" + EmptyData;

    private static string QuestionForm(string sessionId, string requestId) =>
        sessionId + "|" + QuestionBody(sessionId, requestId);

    private static string QuestionBody(string sessionId, string requestId) =>
        QuestionCollectionJson(sessionId, requestId);

    private static string QuestionCollectionJson(string sessionId, params string[] requestIds) =>
        "{\"data\":[" + string.Join(",", requestIds.Select(requestId =>
            $"{{\"id\":\"{requestId}\",\"sessionID\":\"{sessionId}\"," +
            "\"metadata\":{\"kind\":\"question\"}}")) + "]}";

    private static string PermissionJson(string sessionId, string requestId) =>
        $"{{\"data\":[{{\"id\":\"{requestId}\",\"sessionID\":\"{sessionId}\",\"action\":\"edit\",\"resources\":[]}}]}}";

    private const string EmptyData = "{\"data\":[]}";

    private const string InfoJson = "{\"version\":\"2.5.1\",\"pid\":1234}";

    private static string OutsideDetailJson(string sessionId) =>
        $"{{\"data\":{{\"id\":\"{sessionId}\",\"title\":\"Outside\",\"time\":{{\"updated\":{Now.AddMinutes(-1).ToUnixTimeMilliseconds()}}}," +
        "\"location\":{\"directory\":\"C:/synthetic/outside\"}}}";

    private static AgentSnapshot TrackerSnapshot(
        DateTimeOffset observedAt,
        params AgentSession[] sessions) =>
        new()
        {
            Sessions = sessions,
            Connection = ConnectionState.Connected,
            ObservedAt = observedAt,
            LastSuccessAt = observedAt,
            Source = "test",
            Coverage = new AgentSnapshotCoverage
            {
                SessionScope = CoverageScope.Global,
                SessionsComplete = true,
                SessionPages = 1,
                SessionPageSize = 100,
                SessionsFetched = sessions.Length,
                LiveStatusAvailable = true,
                AttentionScope = CoverageScope.PerSession,
                AttentionCandidates = sessions.Length,
                AttentionChecked = sessions.Length,
                PermissionApiAvailable = true,
                FormApiAvailable = true,
            },
        };

    private static AgentSession MixedSession(
        string id,
        string retainedId,
        string verifiedId,
        string? outcome = null,
        DateTimeOffset? idleAt = null,
        AgentStatus status = AgentStatus.AwaitingAttention) =>
        new()
        {
            Id = id,
            Title = id,
            Status = status,
            LastActivity = Now,
            Outcome = outcome,
            IdleAt = idleAt,
            CompletedAt = string.Equals(outcome, "succeeded", StringComparison.OrdinalIgnoreCase)
                ? idleAt
                : null,
            PendingInput = PendingInputKind.Question,
            PendingRequests = new[]
            {
                new PendingRequest(retainedId, PendingInputKind.Permission) { Verified = false },
                new PendingRequest(verifiedId, PendingInputKind.Question),
            },
            PendingVerified = true,
            AttentionState = AttentionVerification.VerifiedPending,
        };

    private static AgentSession ConfirmedSession(string id, string requestId) =>
        new()
        {
            Id = id,
            Title = id,
            Status = AgentStatus.AwaitingAttention,
            LastActivity = Now,
            PendingInput = PendingInputKind.Question,
            PendingRequests = new[] { new PendingRequest(requestId, PendingInputKind.Question) },
            PendingVerified = true,
            AttentionState = AttentionVerification.VerifiedPending,
        };

    private static AgentSession UnverifiedSession(string id, string requestId) =>
        new()
        {
            Id = id,
            Title = id,
            Status = AgentStatus.AwaitingAttention,
            LastActivity = Now,
            PendingInput = PendingInputKind.Permission,
            PendingRequests = new[]
            {
                new PendingRequest(requestId, PendingInputKind.Permission) { Verified = false },
            },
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

        public void SetResponse(string endpoint, string response) => _responses[endpoint] = response;

        public void ClearCalls()
        {
            while (_calls.TryDequeue(out _))
            {
            }
        }

        public Task<string> RunAsync(string endpoint, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _calls.Enqueue(endpoint);

            var failure = Failure?.Invoke(endpoint);
            if (failure is not null)
            {
                return Task.FromException<string>(failure);
            }

            if (_responses.TryGetValue(endpoint, out var response))
            {
                return Task.FromResult(response);
            }

            if (endpoint.EndsWith("/permission", StringComparison.Ordinal)
                || endpoint.EndsWith("/form", StringComparison.Ordinal))
            {
                return Task.FromResult(EmptyData);
            }

            return Task.FromException<string>(
                new InvalidOperationException("No fake response for " + endpoint));
        }
    }
}
