using System.Collections.Concurrent;
using AgentPulse.Core.Models;
using AgentPulse.Core.Providers.OpenCode;
using AgentPulse.Core.State;

namespace AgentPulse.Core.Tests;

/// <summary>
/// M2-R2 acceptance tests for form-only authority.
///
/// An empty form-only response is not evidence that a known form/question
/// resolved: OpenCode returns 200 with an empty list for a location that is not
/// loaded. A previously observed form identity stays unverified until the form
/// endpoint proves the location was live (positive forms), the session is gone
/// (404), both endpoints authoritatively answer empty, or the 30-minute
/// unverified horizon expires.
/// </summary>
public sealed class PassiveAttentionM2R2Tests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    // ---------------------------------------------------------------------
    // 1. A verified question survives an inactive empty form-only poll.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task VerifiedQuestionIsRetainedUnverifiedByInactiveEmptyFormOnly()
    {
        var clock = Now;
        var runner = NewRunner(
            SessionsJson(Session("ses_question", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_question"),
            QuestionForm("ses_question", "q_known"));

        await using var provider = NewProvider(runner, () => clock);
        var tracker = new AgentNotificationTracker();

        var first = await provider.RefreshAsync();
        var initial = SessionById(first, "ses_question");
        Assert.Equal(AttentionVerification.VerifiedPending, initial.AttentionState);
        Assert.True(Assert.Single(initial.PendingRequests).Verified);
        Assert.Equal(1, tracker.Update(first).ConfirmedPendingCount);

        clock = Now.AddMinutes(1);
        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());
        runner.SetResponse(FormEndpoint("ses_question"), EmptyData);

        var second = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_question") }, FormEndpoints(runner));

        var session = SessionById(second, "ses_question");
        var retained = Assert.Single(session.PendingRequests);
        Assert.Equal("q_known", retained.Id);
        Assert.Equal(PendingInputKind.Question, retained.Kind);
        Assert.False(retained.Verified);
        Assert.Equal(AttentionVerification.UnverifiedPending, session.AttentionState);
        Assert.Equal(PendingInputKind.Question, session.PendingInput);
        Assert.False(session.NeedsAttention);
        Assert.True(session.HasUnverifiedAttention);
        Assert.Equal(1, second.Coverage.FormOnlyUnverified);
        Assert.True(second.Coverage.AttentionIncomplete);

        var trackerUnverified = tracker.Update(second);
        Assert.Equal(0, trackerUnverified.ConfirmedPendingCount);
        Assert.Equal(1, trackerUnverified.UnverifiedPendingCount);
        Assert.Equal(NotificationPriority.None, trackerUnverified.PulseKind);
    }

    // ---------------------------------------------------------------------
    // 2. The same rule applies to a non-question interactive form.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task VerifiedGenericFormIsRetainedUnverifiedByInactiveEmptyFormOnly()
    {
        var clock = Now;
        var runner = NewRunner(
            SessionsJson(Session("ses_form", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_form"),
            GenericForm("ses_form", "form_known"));

        await using var provider = NewProvider(runner, () => clock);

        var first = await provider.RefreshAsync();
        var initial = SessionById(first, "ses_form");
        Assert.Equal(PendingInputKind.Form, initial.PendingInput);
        Assert.Equal(AttentionVerification.VerifiedPending, initial.AttentionState);
        Assert.True(Assert.Single(initial.PendingRequests).Verified);

        clock = Now.AddMinutes(1);
        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());
        runner.SetResponse(FormEndpoint("ses_form"), EmptyData);

        var second = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_form") }, FormEndpoints(runner));

        var session = SessionById(second, "ses_form");
        var retained = Assert.Single(session.PendingRequests);
        Assert.Equal("form_known", retained.Id);
        Assert.Equal(PendingInputKind.Form, retained.Kind);
        Assert.False(retained.Verified);
        Assert.Equal(PendingInputKind.Form, session.PendingInput);
        Assert.Equal(AttentionVerification.UnverifiedPending, session.AttentionState);
        Assert.Equal(1, second.Coverage.FormOnlyUnverified);
    }

    // ---------------------------------------------------------------------
    // 3. The retained form expires exactly at the 30-minute horizon and the
    //    expired identity is not resurrected by later empty form-only polls.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task InactiveEmptyFormOnlyRetainedFormExpiresAtHorizonAndDoesNotResurrect()
    {
        var clock = Now;
        var runner = NewRunner(
            SessionsJson(Session("ses_horizon", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_horizon"),
            QuestionForm("ses_horizon", "q_horizon"));

        await using var provider = NewProvider(runner, () => clock);
        var tracker = new AgentNotificationTracker();

        var first = await provider.RefreshAsync();
        Assert.Equal(
            AttentionVerification.VerifiedPending,
            SessionById(first, "ses_horizon").AttentionState);
        tracker.Update(first);

        // First unverified retention starts at Now+1.
        clock = Now.AddMinutes(1);
        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());
        runner.SetResponse(FormEndpoint("ses_horizon"), EmptyData);

        var unverified = await provider.RefreshAsync();
        Assert.Equal(
            AttentionVerification.UnverifiedPending,
            SessionById(unverified, "ses_horizon").AttentionState);
        Assert.Equal(1, tracker.Update(unverified).UnverifiedPendingCount);

        // 29 minutes after retention began: still inside the horizon.
        clock = Now.AddMinutes(30);
        runner.ClearCalls();
        var beforeExpiry = await provider.RefreshAsync();
        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_horizon") }, FormEndpoints(runner));
        Assert.Equal(
            AttentionVerification.UnverifiedPending,
            SessionById(beforeExpiry, "ses_horizon").AttentionState);
        Assert.Equal(0, beforeExpiry.Coverage.ExpiredAttention);

        // Exactly 30 minutes after retention began: the request expires.
        clock = Now.AddMinutes(31);
        runner.ClearCalls();
        var expired = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_horizon") }, FormEndpoints(runner));

        var expiredSession = SessionById(expired, "ses_horizon");
        Assert.Empty(expiredSession.PendingRequests);
        Assert.Equal(PendingInputKind.None, expiredSession.PendingInput);
        Assert.NotEqual(AttentionVerification.UnverifiedPending, expiredSession.AttentionState);
        Assert.True(expiredSession.AttentionExpired);
        Assert.Equal(1, expired.Coverage.ExpiredAttention);

        var trackerExpired = tracker.Update(expired);
        Assert.Equal(0, trackerExpired.PendingSessionCount);
        Assert.Equal(0, trackerExpired.UnverifiedPendingCount);

        // A later empty form-only poll must not restore the expired identity.
        clock = Now.AddMinutes(32);
        runner.ClearCalls();
        var afterExpiry = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        var afterExpirySession = SessionById(afterExpiry, "ses_horizon");
        Assert.Empty(afterExpirySession.PendingRequests);
        Assert.Equal(PendingInputKind.None, afterExpirySession.PendingInput);
        Assert.False(afterExpirySession.HasUnverifiedAttention);
        Assert.Equal(0, afterExpiry.Coverage.ExpiredAttention);

        var trackerAfterExpiry = tracker.Update(afterExpiry);
        Assert.Equal(0, trackerAfterExpiry.PendingSessionCount);
        Assert.Equal(0, trackerAfterExpiry.UnverifiedPendingCount);

        // Genuine evidence can still reappear and pulse once.
        clock = Now.AddMinutes(33);
        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson("ses_horizon"));
        runner.SetResponse(FormEndpoint("ses_horizon"), QuestionBody("ses_horizon", "q_reappeared"));

        var recovered = await provider.RefreshAsync();
        var recoveredSession = SessionById(recovered, "ses_horizon");
        Assert.Equal(AttentionVerification.VerifiedPending, recoveredSession.AttentionState);
        Assert.True(Assert.Single(recoveredSession.PendingRequests).Verified);

        var trackerRecovered = tracker.Update(recovered);
        Assert.Equal(NotificationPriority.Yellow, trackerRecovered.PulseKind);
        Assert.Equal(1, trackerRecovered.ConfirmedPendingCount);
    }

    // ---------------------------------------------------------------------
    // 4. A 404 from the form endpoint authoritatively resolves the form queue
    //    and carried rows must not resurrect it.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task AuthoritativeFormNotFoundClearsKnownQuestionWithoutResurrection()
    {
        var clock = Now;
        var runner = NewRunner(
            SessionsJson(Session("ses_missing", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_missing"),
            QuestionForm("ses_missing", "q_known"));

        await using var provider = NewProvider(runner, () => clock);
        var tracker = new AgentNotificationTracker();

        var first = await provider.RefreshAsync();
        Assert.Equal(
            AttentionVerification.VerifiedPending,
            SessionById(first, "ses_missing").AttentionState);
        tracker.Update(first);

        clock = Now.AddMinutes(1);
        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());
        runner.Failure = endpoint => endpoint == FormEndpoint("ses_missing")
            ? new OpenCodeCommandException(endpoint, 404)
            : null;

        var resolved = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_missing") }, FormEndpoints(runner));

        var resolvedSession = SessionById(resolved, "ses_missing");
        Assert.Empty(resolvedSession.PendingRequests);
        Assert.Equal(PendingInputKind.None, resolvedSession.PendingInput);
        Assert.Equal(AttentionVerification.VerifiedClear, resolvedSession.AttentionState);
        Assert.Equal(0, resolved.Coverage.FormOnlyUnverified);
        Assert.False(resolved.Coverage.AttentionIncomplete);

        var trackerResolved = tracker.Update(resolved);
        Assert.Equal(0, trackerResolved.PendingSessionCount);
        Assert.Equal(0, trackerResolved.UnverifiedPendingCount);

        // The next pass is a cold empty form-only response. The resolved
        // identity must not be restored from the carried row.
        clock = Now.AddMinutes(2);
        runner.ClearCalls();
        runner.Failure = null;
        runner.SetResponse(FormEndpoint("ses_missing"), EmptyData);

        var afterResolution = await provider.RefreshAsync();
        Assert.Empty(PermissionEndpoints(runner));

        var afterSession = SessionById(afterResolution, "ses_missing");
        Assert.Empty(afterSession.PendingRequests);
        Assert.Equal(PendingInputKind.None, afterSession.PendingInput);
        Assert.False(afterSession.HasUnverifiedAttention);
        Assert.False(afterSession.AttentionExpired);
    }

    // ---------------------------------------------------------------------
    // 5. Both endpoints answering empty is authoritative whole-session
    //    absence and clears a known question immediately.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task AuthoritativeBothEndpointEmptyClearsKnownQuestion()
    {
        var clock = Now;
        var runner = NewRunner(
            SessionsJson(Session("ses_clear", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_clear"),
            QuestionForm("ses_clear", "q_known"));

        await using var provider = NewProvider(runner, () => clock);

        var first = await provider.RefreshAsync();
        Assert.Equal(
            AttentionVerification.VerifiedPending,
            SessionById(first, "ses_clear").AttentionState);

        clock = Now.AddMinutes(1);
        runner.ClearCalls();
        runner.SetResponse(PermissionEndpoint("ses_clear"), EmptyData);
        runner.SetResponse(FormEndpoint("ses_clear"), EmptyData);

        var cleared = await provider.RefreshAsync();

        Assert.Equal(new[] { PermissionEndpoint("ses_clear") }, PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_clear") }, FormEndpoints(runner));

        var session = SessionById(cleared, "ses_clear");
        Assert.Empty(session.PendingRequests);
        Assert.Equal(PendingInputKind.None, session.PendingInput);
        Assert.Equal(AttentionVerification.VerifiedClear, session.AttentionState);
        Assert.False(cleared.Coverage.AttentionIncomplete);
    }

    // ---------------------------------------------------------------------
    // 6. Positive form evidence is authoritative while the session is
    //    inactive; it confirms the new form and resolves the old question.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task PositiveFormWhileInactiveConfirmsNewFormAndClearsResolvedQuestion()
    {
        var clock = Now;
        var runner = NewRunner(
            SessionsJson(Session("ses_positive", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_positive"),
            QuestionForm("ses_positive", "q_old"));

        await using var provider = NewProvider(runner, () => clock);

        var first = await provider.RefreshAsync();
        Assert.Equal(
            AttentionVerification.VerifiedPending,
            SessionById(first, "ses_positive").AttentionState);

        clock = Now.AddMinutes(1);
        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());
        runner.SetResponse(FormEndpoint("ses_positive"), QuestionBody("ses_positive", "q_new"));

        var positive = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_positive") }, FormEndpoints(runner));

        var positiveSession = SessionById(positive, "ses_positive");
        var confirmed = Assert.Single(positiveSession.PendingRequests);
        Assert.Equal("q_new", confirmed.Id);
        Assert.True(confirmed.Verified);
        Assert.DoesNotContain(positiveSession.PendingRequests, request => request.Id == "q_old");
        Assert.Equal(AttentionVerification.VerifiedPending, positiveSession.AttentionState);

        // A later cold empty form-only response retains q_new unverified and
        // still does not resurrect q_old.
        clock = Now.AddMinutes(2);
        runner.ClearCalls();
        runner.SetResponse(FormEndpoint("ses_positive"), EmptyData);

        var retained = await provider.RefreshAsync();
        Assert.Empty(PermissionEndpoints(runner));

        var retainedSession = SessionById(retained, "ses_positive");
        var unverified = Assert.Single(retainedSession.PendingRequests);
        Assert.Equal("q_new", unverified.Id);
        Assert.False(unverified.Verified);
        Assert.DoesNotContain(retainedSession.PendingRequests, request => request.Id == "q_old");
        Assert.Equal(AttentionVerification.UnverifiedPending, retainedSession.AttentionState);
    }

    // ---------------------------------------------------------------------
    // 7. A retained permission and a retained question keep both identities
    //    when an inactive empty form-only poll cannot prove resolution.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task MixedPermissionAndQuestionRetainedUnverifiedByInactiveEmptyFormOnly()
    {
        var clock = Now;
        var runner = NewRunner(
            SessionsJson(Session("ses_mixed", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_mixed"),
            QuestionForm("ses_mixed", "q_known"));
        runner.SetResponse(PermissionEndpoint("ses_mixed"), PermissionJson("ses_mixed", "perm_known"));

        await using var provider = NewProvider(runner, () => clock);
        var tracker = new AgentNotificationTracker();

        var first = await provider.RefreshAsync();
        var initial = SessionById(first, "ses_mixed");
        Assert.Equal(2, initial.PendingRequests.Count);
        Assert.All(initial.PendingRequests, request => Assert.True(request.Verified));
        tracker.Update(first);

        clock = Now.AddMinutes(1);
        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());
        runner.SetResponse(FormEndpoint("ses_mixed"), EmptyData);

        var second = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_mixed") }, FormEndpoints(runner));

        var session = SessionById(second, "ses_mixed");
        Assert.Equal(
            new[] { "perm_known", "q_known" },
            session.PendingRequests.Select(request => request.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray());
        Assert.All(session.PendingRequests, request => Assert.False(request.Verified));

        var retainedPermission = Assert.Single(
            session.PendingRequests,
            request => request.Id == "perm_known");
        var retainedQuestion = Assert.Single(
            session.PendingRequests,
            request => request.Id == "q_known");
        Assert.Equal(PendingInputKind.Permission, retainedPermission.Kind);
        Assert.Equal(PendingInputKind.Question, retainedQuestion.Kind);
        Assert.Equal(PendingInputKind.Question, session.PendingInput);
        Assert.Equal(AttentionVerification.UnverifiedPending, session.AttentionState);
        Assert.Equal(0, session.ConfirmedPendingRequestCount);
        Assert.Equal(2, session.UnverifiedPendingRequestCount);
        Assert.False(session.NeedsAttention);
        Assert.Equal(1, second.Coverage.FormOnlyUnverified);

        var trackerUnverified = tracker.Update(second);
        Assert.Equal(0, trackerUnverified.ConfirmedPendingCount);
        Assert.Equal(1, trackerUnverified.UnverifiedPendingCount);
        Assert.Equal(NotificationPriority.None, trackerUnverified.PulseKind);
        var pending = Assert.Single(trackerUnverified.PendingInputs);
        Assert.Equal(2, pending.UnverifiedRequestCount);
    }

    // ---------------------------------------------------------------------
    // 8. Inactive form-only polling never issues a historical permission
    //    request; the permission identity stays unverified across passes.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task InactiveFormOnlyPollingNeverIssuesHistoricalPermissionRequests()
    {
        var clock = Now;
        var runner = NewRunner(
            SessionsJson(Session("ses_no_history", outcome: null, ageMinutes: 1)),
            ActiveJson("ses_no_history"));
        runner.SetResponse(
            PermissionEndpoint("ses_no_history"),
            PermissionJson("ses_no_history", "perm_known"));

        await using var provider = NewProvider(runner, () => clock);

        var first = await provider.RefreshAsync();
        var initial = SessionById(first, "ses_no_history");
        var permission = Assert.Single(initial.PendingRequests);
        Assert.Equal("perm_known", permission.Id);
        Assert.True(permission.Verified);
        Assert.Equal(AttentionVerification.VerifiedPending, initial.AttentionState);

        clock = Now.AddMinutes(1);
        runner.ClearCalls();
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, ActiveJson());
        runner.SetResponse(
            FormEndpoint("ses_no_history"),
            QuestionBody("ses_no_history", "q_new"));

        var mixed = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_no_history") }, FormEndpoints(runner));

        var mixedSession = SessionById(mixed, "ses_no_history");
        var retainedPermission = Assert.Single(
            mixedSession.PendingRequests,
            request => request.Id == "perm_known");
        var confirmedQuestion = Assert.Single(
            mixedSession.PendingRequests,
            request => request.Id == "q_new");
        Assert.False(retainedPermission.Verified);
        Assert.True(confirmedQuestion.Verified);
        Assert.Equal(AttentionVerification.VerifiedPending, mixedSession.AttentionState);

        clock = Now.AddMinutes(2);
        runner.ClearCalls();
        runner.SetResponse(FormEndpoint("ses_no_history"), EmptyData);

        var unverified = await provider.RefreshAsync();

        Assert.Empty(PermissionEndpoints(runner));
        Assert.Equal(new[] { FormEndpoint("ses_no_history") }, FormEndpoints(runner));

        var unverifiedSession = SessionById(unverified, "ses_no_history");
        Assert.Equal(2, unverifiedSession.PendingRequests.Count);
        Assert.All(unverifiedSession.PendingRequests, request => Assert.False(request.Verified));
        Assert.Equal(AttentionVerification.UnverifiedPending, unverifiedSession.AttentionState);
        Assert.Equal(PendingInputKind.Question, unverifiedSession.PendingInput);
        Assert.Equal(2, unverifiedSession.UnverifiedPendingRequestCount);
        Assert.Equal(1, unverified.Coverage.FormOnlyUnverified);
    }

    // ---------------------------------------------------------------------
    // Fixtures.
    // ---------------------------------------------------------------------

    private static OpenCodeCliProvider NewProvider(
        RecordingRunner runner,
        Func<DateTimeOffset>? nowProvider = null) =>
        new(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero,
            startupRecycle: false,
            activeMapFreshness: TimeSpan.FromSeconds(2),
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

    private static string PermissionEndpoint(string sessionId) =>
        $"/api/session/{sessionId}/permission";

    private static string FormEndpoint(string sessionId) =>
        $"/api/session/{sessionId}/form";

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

    private static string QuestionForm(string sessionId, string requestId) =>
        sessionId + "|" + QuestionBody(sessionId, requestId);

    private static string GenericForm(string sessionId, string requestId) =>
        sessionId + "|" + FormCollectionJson(sessionId, requestId);

    private static string QuestionBody(string sessionId, string requestId) =>
        QuestionCollectionJson(sessionId, requestId);

    private static string QuestionCollectionJson(string sessionId, params string[] requestIds) =>
        "{\"data\":[" + string.Join(",", requestIds.Select(requestId =>
            $"{{\"id\":\"{requestId}\",\"sessionID\":\"{sessionId}\"," +
            "\"metadata\":{\"kind\":\"question\"}}")) + "]}";

    private static string FormCollectionJson(string sessionId, params string[] requestIds) =>
        "{\"data\":[" + string.Join(",", requestIds.Select(requestId =>
            $"{{\"id\":\"{requestId}\",\"sessionID\":\"{sessionId}\"}}")) + "]}";

    private static string PermissionJson(string sessionId, string requestId) =>
        $"{{\"data\":[{{\"id\":\"{requestId}\",\"sessionID\":\"{sessionId}\",\"action\":\"edit\",\"resources\":[]}}]}}";

    private const string EmptyData = "{\"data\":[]}";

    private const string InfoJson = "{\"version\":\"2.5.1\",\"pid\":1234}";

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
