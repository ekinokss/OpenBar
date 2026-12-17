namespace OpenBar.Core.Models;

/// <summary>
/// A session hidden locally in OpenBar for one taskbar instance. Only the
/// stable session id and display metadata already observed in the session
/// snapshot are retained; no transcript, prompt or payload is stored.
/// </summary>
public sealed record HiddenSession
{
    public const int MaxTextLength = 160;

    public string SessionId { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public string? ProjectName { get; init; }

    /// <summary>
    /// True when the session was idle and not waiting for attention when it
    /// was hidden. Such a record is lifted automatically once the session is
    /// active or requires attention again.
    /// </summary>
    public bool HiddenWhileIdle { get; init; }

    public DateTimeOffset HiddenAt { get; init; }

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? SessionId : Title;

    public static HiddenSession Create(
        AgentSession session,
        DateTimeOffset hiddenAt,
        bool hiddenWhileIdle)
    {
        ArgumentNullException.ThrowIfNull(session);

        return new HiddenSession
        {
            SessionId = session.Id.Trim(),
            Title = NormalizeText(session.Title, session.Id),
            ProjectName = string.IsNullOrWhiteSpace(session.ProjectName)
                ? null
                : NormalizeText(session.ProjectName, string.Empty),
            HiddenWhileIdle = hiddenWhileIdle,
            HiddenAt = hiddenAt,
        };
    }

    /// <summary>
    /// Drops blank ids, trims and bounds display text, and keeps one record per
    /// session id (the newest HiddenAt wins). Input order is preserved so an
    /// already-persisted list keeps its presentation order.
    /// </summary>
    public static List<HiddenSession> Normalize(IEnumerable<HiddenSession>? entries)
    {
        var result = new List<HiddenSession>();
        if (entries is null)
        {
            return result;
        }

        var indexById = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.SessionId))
            {
                continue;
            }

            var id = entry.SessionId.Trim();
            var normalized = new HiddenSession
            {
                SessionId = id,
                Title = NormalizeText(entry.Title, id),
                ProjectName = string.IsNullOrWhiteSpace(entry.ProjectName)
                    ? null
                    : NormalizeText(entry.ProjectName, string.Empty),
                HiddenWhileIdle = entry.HiddenWhileIdle,
                HiddenAt = entry.HiddenAt,
            };

            if (indexById.TryGetValue(id, out var existingIndex))
            {
                if (normalized.HiddenAt >= result[existingIndex].HiddenAt)
                {
                    result[existingIndex] = normalized;
                }
            }
            else
            {
                indexById[id] = result.Count;
                result.Add(normalized);
            }
        }

        return result;
    }

    public static string NormalizeText(string? value, string fallback)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return fallback;
        }

        return trimmed.Length <= MaxTextLength ? trimmed : trimmed[..MaxTextLength];
    }
}
