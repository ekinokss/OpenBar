using System.Collections.Concurrent;
using OpenBar.Core.Models;

namespace OpenBar.Core.Providers.OpenCode;

/// <summary>
/// Minimal session metadata used only for candidate discovery. It contains no
/// prompt, transcript, tool output or permission payload.
/// </summary>
public sealed record OpenCodeSessionSummary(
    string Id,
    string? ParentId,
    string Title,
    string? ProjectPath,
    string? Outcome,
    DateTimeOffset LastActivity,
    bool IsArchived)
{
    public DateTimeOffset? IdleAt { get; init; }

    public DateTimeOffset? ViewedAt { get; init; }

    public DateTimeOffset? BusyAt { get; init; }
}

public sealed record AttentionCandidate(
    string SessionId,
    string? ParentId,
    string? ProjectPath,
    DateTimeOffset LastActivity,
    bool IsActive,
    bool IsKnownPending,
    bool PermissionEligible,
    bool FormEligible);

public sealed record AttentionCandidateSelection(
    IReadOnlyList<AttentionCandidate> Candidates,
    int Skipped)
{
    /// <summary>Number of active candidates discovered before the bound was applied.</summary>
    public int ActiveCandidates { get; init; }

    /// <summary>
    /// Normalized rotation actually applied to the active candidate list. Zero
    /// when the active set fit inside the bound and no rotation was needed.
    /// </summary>
    public int ActiveRotation { get; init; }

    /// <summary>
    /// Sessions whose retained unverified requests were dropped by the
    /// unverified retention horizon during selection. Such sessions may still
    /// be selected from metadata sources; no expired request is retained.
    /// </summary>
    public IReadOnlySet<string> ExpiredSessionIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// Session ids not selected for checking because of the candidate bound.
    /// They are counted as skipped without querying them.
    /// </summary>
    public IReadOnlySet<string> SkippedSessionIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>
/// Result of one bounded per-session pending-input pass.
/// </summary>
public sealed record OpenCodeAttentionQueryResult(
    CoverageScope Scope,
    IReadOnlyDictionary<string, PendingInputKind> Pending,
    int Candidates,
    int Checked,
    int FailedSessions,
    int Skipped,
    int Cached,
    int ProjectsChecked,
    int PendingProjects,
    bool PermissionApiAvailable,
    bool FormApiAvailable,
    bool TotalFailure)
{
    /// <summary>Stable request identities per session; ids and kinds only.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<PendingRequest>> Requests { get; init; } =
        new Dictionary<string, IReadOnlyList<PendingRequest>>(StringComparer.Ordinal);

    /// <summary>
    /// Compatibility alias for <see cref="VerifiedAbsenceSessionIds"/>. New
    /// callers should read the explicit structured sets.
    /// </summary>
    public IReadOnlySet<string> VerifiedSessionIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Sessions whose empty queues were authoritatively verified.</summary>
    public IReadOnlySet<string> VerifiedAbsenceSessionIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Sessions with a positive pending request confirmed this pass.</summary>
    public IReadOnlySet<string> VerifiedPendingSessionIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Form-only candidates whose empty result could not prove absence.</summary>
    public IReadOnlySet<string> UnverifiedFormOnlySessionIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// Sessions whose form endpoint authoritatively reported no pending forms.
    /// This is narrower than verified absence: an inactive session's permission
    /// queue was not queried, so only its form identities are resolved.
    /// </summary>
    public IReadOnlySet<string> FormResolvedSessionIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Sessions whose retained requests expired under the unverified horizon.</summary>
    public IReadOnlySet<string> ExpiredSessionIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Distinct session ids whose attention check failed this pass.</summary>
    public IReadOnlySet<string> FailedSessionIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Session ids skipped because of the candidate bound or backoff.</summary>
    public IReadOnlySet<string> SkippedSessionIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    /// <summary>True when this result carries structured verification sets.</summary>
    public bool UsesStructuredVerification { get; init; }

    /// <summary>Sessions eligible for a permission request this pass.</summary>
    public int PermissionCandidates { get; init; }

    /// <summary>Sessions checked for forms only this pass.</summary>
    public int FormOnlyCandidates { get; init; }

    /// <summary>True when permission admission was withheld because the active map was not trustworthy.</summary>
    public bool PermissionAdmissionBlocked { get; init; }

    /// <summary>True when the active map was stale or re-read for admission.</summary>
    public bool ActiveMapStale { get; init; }
}

/// <summary>
/// Selects a bounded, deduplicated set of sessions whose pending permissions
/// and forms should be checked. Active ids, previously pending ids, recently
/// updated sessions, unfinished sessions and direct parent/child context are
/// merged by session id. Active ids are selected first and are the only source
/// of permission eligibility; every candidate remains eligible for a form
/// check.
/// </summary>
public static class OpenCodeAttentionCandidateSelector
{
    public const int MaxCandidates = 24;

    public const int StartupNewestScan = 20;

    public static readonly TimeSpan StartupWindow = TimeSpan.FromHours(1);

    public static readonly TimeSpan SteadyWindow = TimeSpan.FromMinutes(10);

    private const int PriorityKnownPending = 0;
    private const int PriorityActive = 1;
    private const int PriorityUnfinished = 2;
    private const int PriorityRecent = 3;
    private const int PriorityContext = 4;

    public static AttentionCandidateSelection Select(
        IReadOnlyList<OpenCodeSessionSummary> sessions,
        IReadOnlyCollection<string> activeIds,
        IReadOnlyCollection<string> knownPendingIds,
        bool firstRefresh,
        DateTimeOffset now,
        bool permissionAdmissionAllowed,
        int activeRotation = 0)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(activeIds);
        ArgumentNullException.ThrowIfNull(knownPendingIds);

        var byId = sessions
            .Where(session => !session.IsArchived && !string.IsNullOrWhiteSpace(session.Id))
            .GroupBy(session => session.Id, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(session => session.LastActivity).First(),
                StringComparer.Ordinal);

        var candidates = new Dictionary<string, CandidateAccumulator>(StringComparer.Ordinal);

        void Add(
            string id,
            int priority,
            bool isActive,
            bool isKnownPending,
            OpenCodeSessionSummary? summary)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return;
            }

            if (!candidates.TryGetValue(id, out var current))
            {
                candidates[id] = new CandidateAccumulator(
                    id,
                    priority,
                    isActive,
                    isKnownPending,
                    summary ?? (byId.TryGetValue(id, out var known) ? known : null));
                return;
            }

            current.Priority = Math.Min(current.Priority, priority);
            current.IsActive |= isActive;
            current.IsKnownPending |= isKnownPending;
            if (current.Summary is null && summary is not null)
            {
                current.Summary = summary;
            }
        }

        foreach (var id in knownPendingIds)
        {
            Add(id, PriorityKnownPending, isActive: false, isKnownPending: true, summary: null);
        }

        foreach (var id in activeIds)
        {
            Add(id, PriorityActive, isActive: true, isKnownPending: false, summary: null);
        }

        var recentWindow = firstRefresh ? StartupWindow : SteadyWindow;
        foreach (var summary in byId.Values)
        {
            var unfinished = string.IsNullOrWhiteSpace(summary.Outcome);
            if (unfinished)
            {
                // A session blocked on input can stay unfinished for a long time.
                Add(summary.Id, PriorityUnfinished, isActive: false, isKnownPending: false, summary);
                continue;
            }

            if (IsTerminalFailure(summary.Outcome))
            {
                continue;
            }

            if (summary.LastActivity != DateTimeOffset.MinValue
                && now - summary.LastActivity <= recentWindow)
            {
                Add(summary.Id, PriorityRecent, isActive: false, isKnownPending: false, summary);
            }
        }

        if (firstRefresh)
        {
            // A bounded recovery pass for older pending forms that are neither
            // active nor recently updated.
            foreach (var summary in byId.Values
                         .Where(summary => !IsTerminalFailure(summary.Outcome))
                         .OrderByDescending(summary => summary.LastActivity)
                         .Take(StartupNewestScan))
            {
                Add(summary.Id, PriorityRecent, isActive: false, isKnownPending: false, summary);
            }
        }

        // Add the direct parent of a candidate so a blocked subagent keeps its
        // parent context. Do not expand every child of an active parent: that
        // can turn one active parent into dozens of unnecessary queries.
        foreach (var accumulator in candidates.Values.ToList())
        {
            var parentId = accumulator.Summary?.ParentId;
            if (!string.IsNullOrWhiteSpace(parentId)
                && byId.TryGetValue(parentId, out var parent)
                && !IsTerminalFailure(parent.Outcome))
            {
                Add(parentId, PriorityContext, isActive: false, isKnownPending: false, parent);
            }
        }

        // If a parent is already known to be waiting, check its direct
        // subagents too. This stays bounded because known pending is small.
        var knownPendingParents = candidates.Values
            .Where(candidate => candidate.IsKnownPending)
            .Select(candidate => candidate.SessionId)
            .ToHashSet(StringComparer.Ordinal);
        if (knownPendingParents.Count > 0)
        {
            foreach (var summary in byId.Values)
            {
                if (!string.IsNullOrWhiteSpace(summary.ParentId)
                    && knownPendingParents.Contains(summary.ParentId)
                    && !IsTerminalFailure(summary.Outcome))
                {
                    Add(summary.Id, PriorityContext, isActive: false, isKnownPending: false, summary);
                }
            }
        }

        var activeOrdered = candidates.Values
            .Where(candidate => candidate.IsActive)
            .OrderByDescending(candidate => candidate.Summary?.LastActivity ?? DateTimeOffset.MinValue)
            .ThenBy(candidate => candidate.SessionId, StringComparer.Ordinal)
            .ToList();

        var inactiveOrdered = candidates.Values
            .Where(candidate => !candidate.IsActive)
            .OrderBy(candidate => candidate.Priority)
            .ThenByDescending(candidate => candidate.Summary?.LastActivity ?? DateTimeOffset.MinValue)
            .ThenBy(candidate => candidate.SessionId, StringComparer.Ordinal)
            .ToList();

        // Active permission candidates get the whole bound before any inactive
        // form candidate. When active sessions exceed the bound the start index
        // rotates so consecutive refreshes cover the rest of them.
        var selectedAccumulators = new List<CandidateAccumulator>(MaxCandidates);
        var effectiveRotation = 0;
        if (activeOrdered.Count > MaxCandidates)
        {
            effectiveRotation = NormalizeRotation(activeRotation, activeOrdered.Count);
            for (var offset = 0; offset < MaxCandidates; offset++)
            {
                selectedAccumulators.Add(
                    activeOrdered[(effectiveRotation + offset) % activeOrdered.Count]);
            }
        }
        else
        {
            selectedAccumulators.AddRange(activeOrdered);
            var remaining = MaxCandidates - selectedAccumulators.Count;
            if (remaining > 0)
            {
                selectedAccumulators.AddRange(inactiveOrdered.Take(remaining));
            }
        }

        var skipped = Math.Max(0, candidates.Count - selectedAccumulators.Count);
        var selectedIdSet = selectedAccumulators
            .Select(candidate => candidate.SessionId)
            .ToHashSet(StringComparer.Ordinal);
        var skippedIds = candidates.Values
            .Select(candidate => candidate.SessionId)
            .Where(id => !selectedIdSet.Contains(id))
            .ToHashSet(StringComparer.Ordinal);
        var selected = selectedAccumulators
            .Select(candidate => new AttentionCandidate(
                candidate.SessionId,
                candidate.Summary?.ParentId,
                candidate.Summary?.ProjectPath,
                candidate.Summary?.LastActivity ?? DateTimeOffset.MinValue,
                candidate.IsActive,
                candidate.IsKnownPending,
                PermissionEligible: candidate.IsActive && permissionAdmissionAllowed,
                FormEligible: true))
            .ToList();

        return new AttentionCandidateSelection(selected, skipped)
        {
            ActiveCandidates = activeOrdered.Count,
            ActiveRotation = effectiveRotation,
            SkippedSessionIds = skippedIds,
        };
    }

    private static int NormalizeRotation(int rotation, int count)
    {
        if (count <= 0)
        {
            return 0;
        }

        var normalized = rotation % count;
        return normalized < 0 ? normalized + count : normalized;
    }

    private static bool IsTerminalFailure(string? outcome) =>
        outcome?.Trim().ToLowerInvariant() is "failed" or "failure" or "interrupted" or "cancelled" or "canceled";

    private sealed class CandidateAccumulator
    {
        public CandidateAccumulator(
            string sessionId,
            int priority,
            bool isActive,
            bool isKnownPending,
            OpenCodeSessionSummary? summary)
        {
            SessionId = sessionId;
            Priority = priority;
            IsActive = isActive;
            IsKnownPending = isKnownPending;
            Summary = summary;
        }

        public string SessionId { get; }

        public int Priority { get; set; }

        public bool IsActive { get; set; }

        public bool IsKnownPending { get; set; }

        public OpenCodeSessionSummary? Summary { get; set; }
    }
}

/// <summary>
/// Queries pending permissions and interactive forms per session id with a
/// bounded concurrency, a per-query timeout, a short negative cache and a
/// global outage backoff. Known pending sessions are retained until a
/// successful check proves they resolved.
/// </summary>
public sealed class OpenCodeAttentionMonitor
{
    public const int MaxConcurrency = 8;

    public static readonly TimeSpan DefaultQueryTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long an unverified retained request is kept before it is dropped
    /// unless an authoritative endpoint observes or clears it again.
    /// </summary>
    public static readonly TimeSpan UnverifiedRetention = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan GlobalBackoffBase = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan GlobalBackoffMax = TimeSpan.FromMinutes(5);

    private readonly object _sync = new();
    private readonly Dictionary<string, IReadOnlyList<PendingRequest>> _knownPending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _unverifiedSince = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _negativeCache = new(StringComparer.Ordinal);
    private readonly TimeSpan _queryTimeout;

    private DateTimeOffset _globalBackoffUntil;
    private int _globalFailures;
    private bool _firstRefresh = true;
    private int _activeRotation;

    public OpenCodeAttentionMonitor(TimeSpan? queryTimeout = null)
    {
        _queryTimeout = queryTimeout ?? DefaultQueryTimeout;
        if (_queryTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(queryTimeout));
        }
    }

    public IReadOnlyCollection<string> KnownPendingIds
    {
        get
        {
            lock (_sync)
            {
                return _knownPending.Keys.ToArray();
            }
        }
    }

    public AttentionCandidateSelection SelectCandidates(
        IReadOnlyList<OpenCodeSessionSummary> sessions,
        IReadOnlyCollection<string> activeIds,
        DateTimeOffset now,
        bool permissionAdmissionAllowed = true)
    {
        bool firstRefresh;
        string[] knownPending;
        int activeRotation;
        HashSet<string> expired;
        lock (_sync)
        {
            expired = PruneUnverifiedLocked(now);
            firstRefresh = _firstRefresh;
            knownPending = _knownPending.Keys.ToArray();
            activeRotation = _activeRotation;
        }

        var selection = OpenCodeAttentionCandidateSelector.Select(
            sessions,
            activeIds,
            knownPending,
            firstRefresh,
            now,
            permissionAdmissionAllowed,
            activeRotation);

        lock (_sync)
        {
            _activeRotation = selection.ActiveCandidates > 0
                ? (selection.ActiveRotation + OpenCodeAttentionCandidateSelector.MaxCandidates)
                    % selection.ActiveCandidates
                : 0;
        }

        return expired.Count == 0
            ? selection
            : selection with { ExpiredSessionIds = expired };
    }

    /// <summary>
    /// Next rotation offset for an oversized active set, advanced by the bound
    /// after each selection. Diagnostic/test hook.
    /// </summary>
    public int ActiveRotation
    {
        get
        {
            lock (_sync)
            {
                return _activeRotation;
            }
        }
    }

    public async Task<OpenCodeAttentionQueryResult> QueryAsync(
        AttentionCandidateSelection selection,
        IOpenCodeCommandRunner runner,
        DateTimeOffset now,
        TimeSpan negativeCacheDuration,
        CancellationToken cancellationToken,
        bool permissionAdmissionBlocked = false,
        bool activeMapStale = false)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(runner);

        var totalCandidates = selection.Candidates.Count + selection.Skipped;

        Dictionary<string, IReadOnlyList<PendingRequest>> knownSnapshot;
        DateTimeOffset backoffUntil;
        HashSet<string> expired;
        lock (_sync)
        {
            expired = PruneUnverifiedLocked(now);
            knownSnapshot = _knownPending.ToDictionary(
                entry => entry.Key,
                entry => entry.Value,
                StringComparer.Ordinal);
            backoffUntil = _globalBackoffUntil;
        }

        expired.UnionWith(selection.ExpiredSessionIds);

        if (now < backoffUntil)
        {
            return BackoffResult(
                selection,
                knownSnapshot,
                expired,
                totalCandidates,
                permissionAdmissionBlocked,
                activeMapStale);
        }

        var checks = new ConcurrentBag<CandidateCheck>();
        using var gate = new SemaphoreSlim(MaxConcurrency, MaxConcurrency);
        var tasks = selection.Candidates.Select(async candidate =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                checks.Add(await CheckCandidateAsync(
                        candidate,
                        knownSnapshot,
                        runner,
                        now,
                        negativeCacheDuration,
                        cancellationToken)
                    .ConfigureAwait(false));
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);

        var results = checks.ToList();
        var requests = new Dictionary<string, IReadOnlyList<PendingRequest>>(StringComparer.Ordinal);
        foreach (var check in results.Where(check => check.Requests.Count > 0))
        {
            requests[check.Candidate.SessionId] = check.Requests;
        }

        // Candidates outside the bound were not queried; retain their known
        // requests as unverified instead of dropping them silently. A retained
        // request must never inherit verification from an earlier pass.
        var attemptedIds = results
            .Select(check => check.Candidate.SessionId)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var known in knownSnapshot)
        {
            if (!attemptedIds.Contains(known.Key))
            {
                requests[known.Key] = known.Value
                    .Select(request => request with { Verified = false })
                    .ToList();
            }
        }

        var pending = requests.ToDictionary(
            entry => entry.Key,
            entry => PendingKindFor(entry.Value),
            StringComparer.Ordinal);

        var checkedCount = results.Count(check => check.Complete);
        var failedSessions = results.Count(check => !check.Complete);
        var cached = results.Count(check => check.Cached);
        var attemptedUncached = results.Where(check => !check.Cached).ToList();
        var permissionAttempts = attemptedUncached.Count(check => check.Candidate.PermissionEligible);
        var formAttempts = attemptedUncached.Count;
        var permissionSuccesses = attemptedUncached.Count(
            check => check.Candidate.PermissionEligible && check.PermissionSuccess);
        var formSuccesses = attemptedUncached.Count(check => check.FormSuccess);

        var permissionAvailable = permissionAttempts == 0 || permissionSuccesses > 0;
        var formAvailable = formAttempts == 0 || formSuccesses > 0;

        var projectsChecked = results
            .Where(check => check.Complete && !string.IsNullOrWhiteSpace(check.Candidate.ProjectPath))
            .Select(check => check.Candidate.ProjectPath!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        var pendingProjects = results
            .Where(check => check.Requests.Count > 0
                && !string.IsNullOrWhiteSpace(check.Candidate.ProjectPath))
            .Select(check => check.Candidate.ProjectPath!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        var verifiedAbsenceIds = results
            .Where(check => check.VerifiedAbsence)
            .Select(check => check.Candidate.SessionId)
            .ToHashSet(StringComparer.Ordinal);

        var verifiedPendingIds = results
            .Where(check => check.VerifiedPending)
            .Select(check => check.Candidate.SessionId)
            .ToHashSet(StringComparer.Ordinal);
        verifiedPendingIds.UnionWith(
            requests
                .Where(entry => entry.Value.Any(request => request.Verified))
                .Select(entry => entry.Key));

        // A form endpoint that answered from a live location with no forms
        // resolves the form identities even when the permission queue was not
        // queried. This is deliberately separate from verified absence.
        var formResolvedIds = results
            .Where(check => check.FormAuthoritative && check.Requests.Count == 0)
            .Select(check => check.Candidate.SessionId)
            .ToHashSet(StringComparer.Ordinal);

        var permissionCandidates = results.Count(check => check.Candidate.PermissionEligible);
        var formOnlyCandidates = results.Count(check => !check.Candidate.PermissionEligible);
        var unverifiedFormOnly = results
            .Where(check => !check.Candidate.PermissionEligible
                && !check.VerifiedAbsence
                && !check.VerifiedPending
                && !formResolvedIds.Contains(check.Candidate.SessionId))
            .Select(check => check.Candidate.SessionId)
            .ToHashSet(StringComparer.Ordinal);

        var failedSessionIds = results
            .Where(check => !check.Complete)
            .Select(check => check.Candidate.SessionId)
            .ToHashSet(StringComparer.Ordinal);

        UpdateCaches(results, requests, now, negativeCacheDuration);

        var totalFailure = totalCandidates > 0 && checkedCount == 0;
        UpdateGlobalBackoff(attemptedUncached.Count, checkedCount, now);

        if (checkedCount > 0 || totalCandidates == 0)
        {
            lock (_sync)
            {
                _firstRefresh = false;
            }
        }

        return new OpenCodeAttentionQueryResult(
            CoverageScope.PerSession,
            pending,
            totalCandidates,
            checkedCount,
            failedSessions,
            selection.Skipped,
            cached,
            projectsChecked,
            pendingProjects,
            permissionAvailable,
            formAvailable,
            totalFailure)
        {
            Requests = requests,
            VerifiedSessionIds = verifiedAbsenceIds,
            VerifiedAbsenceSessionIds = verifiedAbsenceIds,
            VerifiedPendingSessionIds = verifiedPendingIds,
            UnverifiedFormOnlySessionIds = unverifiedFormOnly,
            FormResolvedSessionIds = formResolvedIds,
            ExpiredSessionIds = expired,
            FailedSessionIds = failedSessionIds,
            SkippedSessionIds = selection.SkippedSessionIds,
            PermissionCandidates = permissionCandidates,
            FormOnlyCandidates = formOnlyCandidates,
            PermissionAdmissionBlocked = permissionAdmissionBlocked,
            ActiveMapStale = activeMapStale,
            UsesStructuredVerification = true,
        };
    }

    private async Task<CandidateCheck> CheckCandidateAsync(
        AttentionCandidate candidate,
        IReadOnlyDictionary<string, IReadOnlyList<PendingRequest>> knownSnapshot,
        IOpenCodeCommandRunner runner,
        DateTimeOffset now,
        TimeSpan negativeCacheDuration,
        CancellationToken cancellationToken)
    {
        var isKnownPending = knownSnapshot.TryGetValue(candidate.SessionId, out var knownRequests);
        if (!isKnownPending
            && candidate.PermissionEligible
            && negativeCacheDuration > TimeSpan.Zero
            && _negativeCache.TryGetValue(candidate.SessionId, out var cacheUntil)
            && cacheUntil > now)
        {
            return new CandidateCheck(
                candidate,
                Array.Empty<PendingRequest>(),
                PermissionSuccess: true,
                FormSuccess: true,
                FormAuthoritative: true,
                Complete: true,
                Cached: true,
                VerifiedAbsence: true,
                VerifiedPending: false);
        }

        // Forms are always polled. The permission endpoint boots a dormant
        // session on OpenCode 2.5.1, so it is only issued when this candidate
        // was admitted by a fresh, successful active-session map.
        var permissionTask = candidate.PermissionEligible
            ? QueryEndpointAsync(candidate.SessionId, "permission", runner, cancellationToken)
            : null;
        var formTask = QueryEndpointAsync(
            candidate.SessionId,
            "form",
            runner,
            cancellationToken);

        if (permissionTask is not null)
        {
            await Task.WhenAll(permissionTask, formTask).ConfigureAwait(false);
        }
        else
        {
            await formTask.ConfigureAwait(false);
        }

        var permission = permissionTask is null
            ? null
            : await permissionTask.ConfigureAwait(false);
        var form = await formTask.ConfigureAwait(false);

        bool permissionSuccess;
        bool formSuccess;
        if (permission is not null)
        {
            var bothNotFound = permission.NotFound && form.NotFound;
            permissionSuccess = permission.Success || bothNotFound;
            formSuccess = form.Success || bothNotFound;
        }
        else
        {
            permissionSuccess = false;
            formSuccess = form.Success || form.NotFound;
        }

        // Each endpoint carries its own authority. A permission 404 paired with
        // a form 404 means the whole session is gone and both endpoints are
        // authoritative; otherwise only the endpoint that answered owns its
        // request kinds.
        var permissionAuthoritative = candidate.PermissionEligible && permissionSuccess;
        var sessionMissing = form.NotFound || permission?.NotFound == true;

        // An empty form-only response is ambiguous: OpenCode returns 200 with
        // an empty list for a location that is not loaded. A positive form
        // response proves the location was live, an active candidate is live by
        // admission, and a 404 proves the session is gone. Only those cases may
        // establish form authority; otherwise a known form/question identity is
        // retained unverified instead of being cleared.
        var formAuthoritative = formSuccess
            && (candidate.PermissionEligible
                || form.Requests.Count > 0
                || sessionMissing);
        var complete = formSuccess && (!candidate.PermissionEligible || permissionSuccess);

        // Only requests returned by an authoritative endpoint are current
        // evidence and therefore verified. A failed endpoint contributes no
        // observations at all.
        var observedById = new Dictionary<string, PendingRequest>(StringComparer.Ordinal);
        if (permissionAuthoritative && permission is not null)
        {
            foreach (var request in permission.Requests)
            {
                observedById[request.Id] = request with { Verified = true };
            }
        }

        if (formAuthoritative)
        {
            foreach (var request in form.Requests)
            {
                // The same id may be reported by both endpoints. Either
                // authoritative observation confirms it.
                observedById[request.Id] = request with { Verified = true };
            }
        }

        // Retain known requests only for an endpoint that could not speak this
        // pass. An authoritative endpoint, including an empty success, proves
        // its own kinds resolved. A missing session has no queue left at all.
        // Retained requests never inherit verification from an earlier pass.
        var requests = observedById.Values.ToList();
        if (!sessionMissing && knownRequests is { Count: > 0 })
        {
            foreach (var known in knownRequests)
            {
                if (observedById.ContainsKey(known.Id))
                {
                    continue;
                }

                var endpointAuthoritative = known.Kind == PendingInputKind.Permission
                    ? permissionAuthoritative
                    : formAuthoritative;
                if (!endpointAuthoritative)
                {
                    requests.Add(known with { Verified = false });
                }
            }
        }

        // Verified absence needs both endpoints to be authoritative and no
        // request, current or retained, left in the queue.
        var verifiedAbsence = permissionAuthoritative
            && formAuthoritative
            && requests.Count == 0;
        var verifiedPending = requests.Any(request => request.Verified);

        return new CandidateCheck(
            candidate,
            requests,
            permissionSuccess,
            formSuccess,
            formAuthoritative,
            complete,
            Cached: false,
            verifiedAbsence,
            verifiedPending);
    }

    private async Task<EndpointCheck> QueryEndpointAsync(
        string sessionId,
        string suffix,
        IOpenCodeCommandRunner runner,
        CancellationToken cancellationToken)
    {
        var endpoint = "/api/session/"
            + Uri.EscapeDataString(sessionId)
            + "/"
            + suffix;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_queryTimeout);

        try
        {
            var json = await runner.RunAsync(endpoint, timeoutCts.Token).ConfigureAwait(false);
            return suffix == "permission"
                ? new EndpointCheck(
                    Success: true,
                    NotFound: false,
                    Requests: OpenCodeSnapshotMapper.ReadPendingPermissionRequests(json))
                : new EndpointCheck(
                    Success: true,
                    NotFound: false,
                    Requests: OpenCodeSnapshotMapper.ReadPendingFormRequests(json));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return EndpointCheck.Failure;
        }
        catch (OpenCodeCommandException exception) when (exception.IsSessionNotFound)
        {
            return EndpointCheck.NotFoundResult;
        }
        catch (Exception)
        {
            return EndpointCheck.Failure;
        }
    }

    private void UpdateCaches(
        IReadOnlyList<CandidateCheck> results,
        IReadOnlyDictionary<string, IReadOnlyList<PendingRequest>> requests,
        DateTimeOffset now,
        TimeSpan negativeCacheDuration)
    {
        foreach (var check in results)
        {
            if (check.Cached)
            {
                // The cached entry was created by a verified-absence pass and
                // remains valid until it expires.
                continue;
            }

            if (negativeCacheDuration > TimeSpan.Zero && check.VerifiedAbsence)
            {
                _negativeCache[check.Candidate.SessionId] = now + negativeCacheDuration;
            }
            else
            {
                _negativeCache.TryRemove(check.Candidate.SessionId, out _);
            }
        }

        if (_negativeCache.Count > 256)
        {
            foreach (var entry in _negativeCache)
            {
                if (entry.Value <= now)
                {
                    _negativeCache.TryRemove(entry.Key, out _);
                }
            }
        }

        lock (_sync)
        {
            _knownPending.Clear();
            foreach (var entry in requests)
            {
                if (entry.Value.Count > 0)
                {
                    _knownPending[entry.Key] = entry.Value;
                }
            }

            // Track when each retained unverified request was first retained.
            // A verified observation or removal ends its retention clock.
            var current = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in _knownPending)
            {
                foreach (var request in entry.Value)
                {
                    var key = RequestKey(entry.Key, request.Id);
                    current.Add(key);
                    if (request.Verified)
                    {
                        _unverifiedSince.Remove(key);
                    }
                    else
                    {
                        _unverifiedSince.TryAdd(key, now);
                    }
                }
            }

            foreach (var key in _unverifiedSince.Keys.ToList())
            {
                if (!current.Contains(key))
                {
                    _unverifiedSince.Remove(key);
                }
            }
        }
    }

    /// <summary>
    /// Drops retained unverified requests that outlived
    /// <see cref="UnverifiedRetention"/>. A session is reported as expired only
    /// when no requests remain for it and its entry is removed. Callers must
    /// hold <see cref="_sync"/>.
    /// </summary>
    private HashSet<string> PruneUnverifiedLocked(DateTimeOffset now)
    {
        var expired = new HashSet<string>(StringComparer.Ordinal);

        foreach (var sessionId in _knownPending.Keys.ToList())
        {
            var known = _knownPending[sessionId];
            List<PendingRequest>? kept = null;
            for (var index = 0; index < known.Count; index++)
            {
                var request = known[index];
                if (request.Verified)
                {
                    kept?.Add(request);
                    continue;
                }

                var key = RequestKey(sessionId, request.Id);
                if (!_unverifiedSince.TryGetValue(key, out var since))
                {
                    // A newly retained request starts its horizon now.
                    _unverifiedSince[key] = now;
                    kept?.Add(request);
                    continue;
                }

                if (now - since >= UnverifiedRetention)
                {
                    kept ??= known.Take(index).ToList();
                    _unverifiedSince.Remove(key);
                    continue;
                }

                kept?.Add(request);
            }

            if (kept is null)
            {
                continue;
            }

            if (kept.Count == 0)
            {
                _knownPending.Remove(sessionId);
                expired.Add(sessionId);
            }
            else
            {
                _knownPending[sessionId] = kept;
            }
        }

        if (_unverifiedSince.Count > 0)
        {
            var current = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in _knownPending)
            {
                foreach (var request in entry.Value)
                {
                    if (!request.Verified)
                    {
                        current.Add(RequestKey(entry.Key, request.Id));
                    }
                }
            }

            foreach (var key in _unverifiedSince.Keys.ToList())
            {
                if (!current.Contains(key))
                {
                    _unverifiedSince.Remove(key);
                }
            }
        }

        return expired;
    }

    private static string RequestKey(string sessionId, string requestId) =>
        sessionId + "\u001f" + requestId;

    private void UpdateGlobalBackoff(int attemptedUncached, int checkedCount, DateTimeOffset now)
    {
        lock (_sync)
        {
            if (attemptedUncached > 0 && checkedCount == 0)
            {
                _globalFailures = Math.Min(_globalFailures + 1, 5);

                // One failed pass is retried on the next refresh. Consecutive
                // total failures trigger an outage backoff so a broken API is
                // not hammered by every poll.
                if (_globalFailures >= 2)
                {
                    var exponent = Math.Clamp(_globalFailures - 2, 0, 5);
                    var delay = TimeSpan.FromTicks(GlobalBackoffBase.Ticks * (1L << exponent));
                    if (delay > GlobalBackoffMax)
                    {
                        delay = GlobalBackoffMax;
                    }

                    _globalBackoffUntil = now + delay;
                }
            }
            else if (checkedCount > 0)
            {
                _globalFailures = 0;
                _globalBackoffUntil = DateTimeOffset.MinValue;
            }
        }
    }

    private OpenCodeAttentionQueryResult BackoffResult(
        AttentionCandidateSelection selection,
        IReadOnlyDictionary<string, IReadOnlyList<PendingRequest>> knownSnapshot,
        IReadOnlySet<string> expired,
        int totalCandidates,
        bool permissionAdmissionBlocked,
        bool activeMapStale)
    {
        var requests = knownSnapshot.ToDictionary(
            entry => entry.Key,
            entry => (IReadOnlyList<PendingRequest>)entry.Value
                .Select(request => request with { Verified = false })
                .ToList(),
            StringComparer.Ordinal);
        var pending = requests.ToDictionary(
            entry => entry.Key,
            entry => PendingKindFor(entry.Value),
            StringComparer.Ordinal);
        var pendingProjects = selection.Candidates
            .Where(candidate => pending.ContainsKey(candidate.SessionId)
                && !string.IsNullOrWhiteSpace(candidate.ProjectPath))
            .Select(candidate => candidate.ProjectPath!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        if (totalCandidates == 0)
        {
            lock (_sync)
            {
                _firstRefresh = false;
            }
        }

        return new OpenCodeAttentionQueryResult(
            CoverageScope.PerSession,
            pending,
            totalCandidates,
            Checked: 0,
            FailedSessions: 0,
            Skipped: totalCandidates,
            Cached: 0,
            ProjectsChecked: 0,
            PendingProjects: pendingProjects,
            PermissionApiAvailable: totalCandidates == 0,
            FormApiAvailable: totalCandidates == 0,
            TotalFailure: totalCandidates > 0)
        {
            Requests = requests,
            VerifiedSessionIds = new HashSet<string>(StringComparer.Ordinal),
            VerifiedAbsenceSessionIds = new HashSet<string>(StringComparer.Ordinal),
            VerifiedPendingSessionIds = new HashSet<string>(StringComparer.Ordinal),
            FormResolvedSessionIds = new HashSet<string>(StringComparer.Ordinal),
            ExpiredSessionIds = expired,
            SkippedSessionIds = selection.SkippedSessionIds
                .Concat(selection.Candidates.Select(candidate => candidate.SessionId))
                .ToHashSet(StringComparer.Ordinal),
            PermissionCandidates = selection.Candidates.Count(
                candidate => candidate.PermissionEligible),
            FormOnlyCandidates = selection.Candidates.Count(
                candidate => !candidate.PermissionEligible),
            PermissionAdmissionBlocked = permissionAdmissionBlocked,
            ActiveMapStale = activeMapStale,
            UsesStructuredVerification = true,
        };
    }

    private static PendingInputKind PendingKindFor(IReadOnlyList<PendingRequest> requests)
    {
        if (requests.Any(request => request.Kind == PendingInputKind.Question))
        {
            return PendingInputKind.Question;
        }

        if (requests.Any(request => request.Kind == PendingInputKind.Permission))
        {
            return PendingInputKind.Permission;
        }

        return requests.Count > 0 ? PendingInputKind.Form : PendingInputKind.None;
    }

    private sealed record EndpointCheck(
        bool Success,
        bool NotFound,
        IReadOnlyList<PendingRequest> Requests)
    {
        public static EndpointCheck Failure { get; } =
            new(false, false, Array.Empty<PendingRequest>());

        public static EndpointCheck NotFoundResult { get; } =
            new(true, true, Array.Empty<PendingRequest>());
    }

    private sealed record CandidateCheck(
        AttentionCandidate Candidate,
        IReadOnlyList<PendingRequest> Requests,
        bool PermissionSuccess,
        bool FormSuccess,
        bool FormAuthoritative,
        bool Complete,
        bool Cached,
        bool VerifiedAbsence,
        bool VerifiedPending);
}