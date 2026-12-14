using AgentPulse.Core.Models;

namespace AgentPulse.Core.State;

/// <summary>
/// Process-wide, pure notification state machine. It observes immutable
/// snapshots and decides which root sessions remain unread, which sessions have
/// verified pending input, and whether this observation produced a new finite
/// pulse. It performs no I/O and every transition is deterministic.
///
/// Pending input is tracked by <see cref="AttentionVerification"/> rather than
/// an empty queue alone: a failed, skipped or cold check cannot prove that a
/// previous request resolved. Such a request is retained as unverified for a
/// bounded time and never produces a waiting (yellow) claim.
/// </summary>
public sealed class AgentNotificationTracker
{
    private const int MaxRootDepth = 24;

    /// <summary>
    /// A request that could not be re-verified is retained for at most this
    /// long. Afterward it is dropped and reported as a coverage gap instead of
    /// keeping a session waiting forever.
    /// </summary>
    public static readonly TimeSpan UnverifiedHorizon = TimeSpan.FromMinutes(30);

    private readonly Dictionary<string, GreenState> _green = new(StringComparer.Ordinal);
    private readonly Dictionary<string, YellowState> _yellow = new(StringComparer.Ordinal);

    private bool _baselineEstablished;
    private long _pulseToken;

    /// <summary>Forget alerts for a session independently verified as deleted.</summary>
    public void ForgetSession(string sessionId)
    {
        _green.Remove(sessionId);
        _yellow.Remove(sessionId);
    }

    public AgentNotificationState Update(AgentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var now = snapshot.ObservedAt;
        var connected = snapshot.Connection == ConnectionState.Connected;
        var sessions = snapshot.Sessions
            .Where(session => !session.IsArchived && !string.IsNullOrWhiteSpace(session.Id))
            .GroupBy(session => session.Id, StringComparer.Ordinal)
            .Select(group => group
                .OrderByDescending(session => session.LastActivity)
                .ThenByDescending(session => session.Status)
                .First())
            .ToList();

        var byId = sessions.ToDictionary(session => session.Id, StringComparer.Ordinal);

        var nextGreen = new Dictionary<string, GreenState>(StringComparer.Ordinal);
        var newGreenRoots = new List<string>();

        foreach (var root in sessions.Where(session => string.IsNullOrWhiteSpace(session.ParentId)))
        {
            var previous = _green.TryGetValue(root.Id, out var known) ? known : null;

            if (root.IdleAt is null || root.Outcome is null)
            {
                // No terminal metadata. A connected complete snapshot proves
                // there is no completion to show; an outage or truncation must
                // not silently clear a previously verified alert.
                if ((!connected || !snapshot.Coverage.SessionsComplete) && previous is not null)
                {
                    nextGreen[root.Id] = previous;
                }

                continue;
            }

            var succeeded = IsSucceeded(root.Outcome);
            var active = root.Status == AgentStatus.Running || root.HasNewerExecution;

            // A newer active execution, failure or interruption supersedes a
            // previous successful completion. Viewed/acked successes clear.
            if (active || !succeeded || !root.IsUnreadSuccess)
            {
                continue;
            }

            var idle = root.IdleAt.Value;
            nextGreen[root.Id] = new GreenState(idle);

            if (_baselineEstablished && (previous is null || idle > previous.IdleAt))
            {
                newGreenRoots.Add(root.Id);
            }
        }

        if (!connected || !snapshot.Coverage.SessionsComplete)
        {
            foreach (var previous in _green)
            {
                nextGreen.TryAdd(previous.Key, previous.Value);
            }
        }

        var nextYellow = new Dictionary<string, YellowState>(StringComparer.Ordinal);
        var newYellowSessions = new List<string>();
        var unverified = !connected
            || !snapshot.Coverage.AttentionAvailable
            || snapshot.Coverage.AttentionIncomplete;

        foreach (var session in sessions)
        {
            var rootId = ResolveRoot(session, byId);
            var current = session.PendingRequests ?? Array.Empty<PendingRequest>();
            var knownPrevious = _yellow.TryGetValue(session.Id, out var known) ? known : null;
            var previous = session.AttentionExpired ? null : knownPrevious;

            // A retained request that reached the unverified horizon must not
            // be resurrected from the tracker's last-known state.
            if (session.AttentionExpired && !current.Any(request => request.Verified))
            {
                continue;
            }

            // A terminal outcome newer than the confirmed request proves the
            // execution advanced past the wait; do not retain it as pending.
            if (previous is not null
                && !current.Any(request => request.Verified)
                && session.Outcome is not null)
            {
                // The mapper already clears inactive terminal rows; clear the
                // tracker's last-known state for the same outcome. Current
                // verified input is exempt above.
                continue;
            }

            var verified = current.Where(request => request.Verified).ToList();
            var aggregate = session.EffectiveAttentionState;

            if (aggregate == AttentionVerification.VerifiedPending && verified.Count > 0)
            {
                // Any verified request confirms the session, including a mixed
                // row. Pulse only for an identity that was never confirmed
                // before, so an unverified -> verified transition pulses once.
                var confirmedIds = ConfirmedIds(knownPrevious);
                var hasUnverified = current.Any(request => !request.Verified);
                nextYellow[session.Id] = new YellowState(
                    MergeRetainedUnverified(
                        current,
                        previous?.Requests.Where(request => !request.Verified).ToList()),
                    AttentionVerification.VerifiedPending,
                    rootId,
                    UnverifiedSince: hasUnverified ? previous?.UnverifiedSince ?? now : null,
                    ConfirmedRequestIds: Union(confirmedIds, verified),
                    ObservedAt: now);

                if (_baselineEstablished
                    && verified.Any(request => !confirmedIds.Contains(request.Id)))
                {
                    newYellowSessions.Add(session.Id);
                }

                continue;
            }

            if (aggregate is AttentionVerification.UnverifiedPending
                or AttentionVerification.VerifiedPending)
            {
                // Retain the previous/current identities as unverified. A
                // failed or skipped check cannot prove resolution, but it also
                // cannot prove a new request, so it must never pulse.
                unverified = true;
                TryRetainUnverified(
                    session.Id,
                    MergeRetainedUnverified(current, previous?.Requests),
                    rootId,
                    previous,
                    now,
                    nextYellow);
                continue;
            }

            switch (aggregate)
            {
                case AttentionVerification.VerifiedClear:
                    // Verified empty queues: the last request resolved and the
                    // yellow claim clears.
                    continue;

                default:
                    // Unknown means this pass did not authoritatively check the
                    // session. Keep a previous pending state as unverified, but
                    // do not invent a new waiting state from an unchecked row.
                    if (previous is not null)
                    {
                        unverified = true;
                        TryRetainUnverified(
                            session.Id,
                            MergeRetainedUnverified(current, previous.Requests),
                            rootId,
                            previous,
                            now,
                            nextYellow);
                    }
                    else if (current.Count > 0 || session.PendingInput != PendingInputKind.None)
                    {
                        // Unchecked pending metadata is a coverage gap, not a
                        // confirmation. A plain idle/unknown row is not.
                        unverified = true;
                    }

                    continue;
            }
        }

        if (!connected || !snapshot.Coverage.SessionsComplete)
        {
            foreach (var previous in _yellow)
            {
                if (nextYellow.ContainsKey(previous.Key) || byId.ContainsKey(previous.Key))
                {
                    continue;
                }

                // Session absent from an incomplete/truncated snapshot: retain
                // the last known request as unverified under the same horizon.
                unverified = true;
                TryRetainUnverified(
                    previous.Key,
                    previous.Value.Requests,
                    previous.Value.RootSessionId,
                    previous.Value,
                    now,
                    nextYellow);
            }
        }

        var pulseKind = NotificationPriority.None;
        if (_baselineEstablished && newYellowSessions.Count > 0)
        {
            pulseKind = NotificationPriority.Yellow;
        }
        else if (_baselineEstablished && newGreenRoots.Count > 0)
        {
            pulseKind = NotificationPriority.Green;
        }

        if (pulseKind != NotificationPriority.None)
        {
            _pulseToken++;
        }

        _green.Clear();
        foreach (var entry in nextGreen)
        {
            _green[entry.Key] = entry.Value;
        }

        _yellow.Clear();
        foreach (var entry in nextYellow)
        {
            _yellow[entry.Key] = entry.Value;
        }

        if (connected)
        {
            _baselineEstablished = true;
        }

        var unread = nextGreen
            .OrderByDescending(entry => entry.Value.IdleAt)
            .ThenBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => new UnreadCompletion(entry.Key, entry.Value.IdleAt))
            .ToList();

        var pending = nextYellow
            .Select(entry => new PendingInputState(
                entry.Key,
                entry.Value.RootSessionId,
                entry.Value.Requests,
                entry.Value.Attention == AttentionVerification.VerifiedPending)
            {
                AttentionState = entry.Value.Attention,
            })
            .OrderByDescending(state => state.Kind == PendingInputKind.Question)
            .ThenByDescending(state => state.Kind == PendingInputKind.Permission)
            .ThenBy(state => state.SessionId, StringComparer.Ordinal)
            .ToList();

        // Yellow keeps an unverified request visible; confirmed and unverified
        // counts are still reported separately so the UI never claims the
        // unverified rows are currently confirmed.
        var hasAnyPending = pending.Count > 0;
        var priority = hasAnyPending
            ? NotificationPriority.Yellow
            : unread.Count > 0
                ? NotificationPriority.Green
                : NotificationPriority.None;

        return new AgentNotificationState
        {
            UnreadCompletions = unread,
            PendingInputs = pending,
            Priority = priority,
            PulseKind = pulseKind,
            PulseToken = _pulseToken,
            PulseRootIds = newGreenRoots,
            PulseSessionIds = newYellowSessions,
            IsUnverified = unverified,
        };
    }

    private static bool TryRetainUnverified(
        string sessionId,
        IReadOnlyList<PendingRequest> requests,
        string rootSessionId,
        YellowState? previous,
        DateTimeOffset now,
        Dictionary<string, YellowState> next)
    {
        if (requests.Count == 0)
        {
            return false;
        }

        var since = previous?.UnverifiedSince ?? now;
        if (now - since >= UnverifiedHorizon)
        {
            // Horizon expired: drop the stale waiting claim and let coverage
            // report the gap instead of waiting forever.
            return false;
        }

        // Retained identities never inherit confirmation.
        var retained = requests
            .Select(request => request.Verified ? request with { Verified = false } : request)
            .ToList();

        next[sessionId] = new YellowState(
            retained,
            AttentionVerification.UnverifiedPending,
            rootSessionId,
            since,
            previous?.ConfirmedRequestIds
                ?? new HashSet<string>(StringComparer.Ordinal),
            ObservedAt: previous?.ObservedAt ?? now);
        return true;
    }

    private static HashSet<string> ConfirmedIds(YellowState? previous) =>
        previous is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(previous.ConfirmedRequestIds, StringComparer.Ordinal);

    private static HashSet<string> Union(
        IReadOnlySet<string> confirmed,
        IReadOnlyList<PendingRequest> requests)
    {
        var union = new HashSet<string>(confirmed, StringComparer.Ordinal);
        foreach (var request in requests)
        {
            union.Add(request.Id);
        }

        return union;
    }

    private static IReadOnlyList<PendingRequest> MergeRetainedUnverified(
        IReadOnlyList<PendingRequest> current,
        IReadOnlyList<PendingRequest>? previous)
    {
        if (previous is null || previous.Count == 0)
        {
            return current;
        }

        var merged = new List<PendingRequest>(current.Count + previous.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var request in current)
        {
            if (seen.Add(request.Id))
            {
                merged.Add(request);
            }
        }

        foreach (var request in previous)
        {
            if (seen.Add(request.Id))
            {
                // A retained identity is unverified even if it was confirmed
                // in an earlier pass.
                merged.Add(request with { Verified = false });
            }
        }

        return merged;
    }

    private static string ResolveRoot(AgentSession session, IReadOnlyDictionary<string, AgentSession> byId)
    {
        var current = session;
        var seen = new HashSet<string>(StringComparer.Ordinal) { session.Id };
        for (var depth = 0; depth < MaxRootDepth; depth++)
        {
            if (string.IsNullOrWhiteSpace(current.ParentId)
                || !byId.TryGetValue(current.ParentId, out var parent)
                || !seen.Add(parent.Id))
            {
                break;
            }

            current = parent;
        }

        return current.Id;
    }

    private static bool IsSucceeded(string? outcome) =>
        string.Equals(outcome?.Trim(), "succeeded", StringComparison.OrdinalIgnoreCase)
        || string.Equals(outcome?.Trim(), "success", StringComparison.OrdinalIgnoreCase);

    private sealed record GreenState(DateTimeOffset IdleAt);

    private sealed record YellowState(
        IReadOnlyList<PendingRequest> Requests,
        AttentionVerification Attention,
        string RootSessionId,
        DateTimeOffset? UnverifiedSince,
        IReadOnlySet<string> ConfirmedRequestIds,
        DateTimeOffset ObservedAt);
}

