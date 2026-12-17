using OpenBar.Core.Models;

namespace OpenBar.Core.State;

/// <summary>
/// Pure rules for local session hiding and restoration. Hiding is per-instance
/// presentation state only: nothing here reads or writes OpenCode.
/// </summary>
public static class HiddenSessionPolicy
{
    /// <summary>True when the session is executing outside a waiting state.</summary>
    public static bool IsActive(AgentSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Status == AgentStatus.Running && !session.HasConfirmedAttention;
    }

    /// <summary>
    /// True when the session has a confirmed or retained-unverified request,
    /// or is explicitly awaiting attention.
    /// </summary>
    public static bool RequiresAttention(AgentSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.HasConfirmedAttention
            || session.HasUnverifiedAttention
            || session.Status == AgentStatus.AwaitingAttention;
    }

    /// <summary>
    /// Bulk Hide idle sessions and manual hides of idle rows record this flag.
    /// </summary>
    public static bool IsHiddenWhileIdle(AgentSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Status == AgentStatus.Idle && !RequiresAttention(session);
    }

    /// <summary>
    /// Active subagents and outstanding attention requests stay visible even
    /// when an ancestor session is hidden.
    /// </summary>
    public static bool IsExemptFromHiddenAncestor(AgentSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return IsActive(session) || RequiresAttention(session);
    }

    /// <summary>
    /// A session hidden while idle reappears automatically once it becomes
    /// active or requires attention. Records hidden while active, waiting,
    /// finished or failed remain hidden until restored.
    /// </summary>
    public static bool ShouldAutoRestore(HiddenSession hidden, AgentSession session)
    {
        ArgumentNullException.ThrowIfNull(hidden);
        ArgumentNullException.ThrowIfNull(session);
        return hidden.HiddenWhileIdle
            && (IsActive(session) || RequiresAttention(session));
    }

    public static HiddenSession CreateManualRecord(AgentSession session, DateTimeOffset hiddenAt)
    {
        ArgumentNullException.ThrowIfNull(session);
        return HiddenSession.Create(session, hiddenAt, IsHiddenWhileIdle(session));
    }

    public static HiddenSession CreateIdleRecord(AgentSession session, DateTimeOffset hiddenAt)
    {
        ArgumentNullException.ThrowIfNull(session);
        return HiddenSession.Create(session, hiddenAt, hiddenWhileIdle: true);
    }

    public static IReadOnlyList<AgentSession> VisibleSessions(PulseViewState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var sessions = new List<AgentSession>();
        void AddGroup(SessionGroup group)
        {
            sessions.Add(group.Root);
            foreach (var child in group.Children)
            {
                sessions.Add(child.Session);
            }
        }

        foreach (var group in state.Groups)
        {
            AddGroup(group);
        }

        foreach (var group in state.EarlierUnread)
        {
            AddGroup(group);
        }

        return sessions;
    }

    public static IReadOnlyList<AgentSession> HideableIdleSessions(PulseViewState state) =>
        VisibleSessions(state).Where(IsHiddenWhileIdle).ToList();

    /// <summary>
    /// Removes hidden sessions from an unread-discovery result before the
    /// confirmation dialog or bulk mark-read write runs. Coverage fields and
    /// scan statistics are preserved; only eligible candidates and the project
    /// count are recomputed.
    /// </summary>
    public static UnreadDiscoveryResult FilterDiscovery(
        UnreadDiscoveryResult discovery,
        IEnumerable<string> hiddenSessionIds)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(hiddenSessionIds);

        var hidden = hiddenSessionIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .ToHashSet(StringComparer.Ordinal);
        if (hidden.Count == 0 || discovery.Candidates.Count == 0)
        {
            return discovery;
        }

        var filtered = discovery.Candidates
            .Where(candidate => !hidden.Contains(candidate.SessionId))
            .ToList();
        if (filtered.Count == discovery.Candidates.Count)
        {
            return discovery;
        }

        var projects = filtered
            .Select(candidate => candidate.ProjectName ?? "Unknown project")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        return discovery with
        {
            Candidates = filtered,
            Projects = projects,
        };
    }
}
