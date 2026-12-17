using System.Text.Json;
using OpenBar.Core.Models;

namespace OpenBar.Core.Providers.OpenCode;

/// <summary>
/// Context for one live map operation. Values come from the provider so the
/// mapper stays pure and the coverage claims are explicit.
/// </summary>
public sealed record OpenCodeMapContext
{
    public DateTimeOffset Now { get; init; }

    public string Source { get; init; } = "OpenCode CLI";

    public string? ServiceVersion { get; init; }

    public bool LiveStatusAvailable { get; init; } = true;

    public int ActiveSessionsOutsideWindow { get; init; }

    public int ActiveSessionDetailsFetched { get; init; }

    public int ActiveSessionsMissing { get; init; }

    public int SessionPages { get; init; } = 1;

    public int SessionPageSize { get; init; } = 100;

    public bool SessionsComplete { get; init; }

    public bool SessionsTruncated { get; init; }

    /// <summary>Bounded per-session pending-input result for this refresh.</summary>
    public OpenCodeAttentionQueryResult? Attention { get; init; }

    /// <summary>
    /// Rows from the previous snapshot. Only rows still verified as pending are
    /// carried forward when they fall outside the current session window.
    /// </summary>
    public IReadOnlyList<AgentSession> CarriedSessions { get; init; } = Array.Empty<AgentSession>();
}

/// <summary>
/// Maps the metadata-only OpenCode V2 responses to OpenBar sessions.
/// Prompts, messages, tool output, form fields and permission payloads are
/// ignored.
/// </summary>
public static class OpenCodeSnapshotMapper
{
    private const int MaxTitleLength = 120;

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private static readonly OpenCodeAttentionQueryResult EmptyAttention = new(
        CoverageScope.Unknown,
        new Dictionary<string, PendingInputKind>(StringComparer.Ordinal),
        Candidates: 0,
        Checked: 0,
        FailedSessions: 0,
        Skipped: 0,
        Cached: 0,
        ProjectsChecked: 0,
        PendingProjects: 0,
        PermissionApiAvailable: true,
        FormApiAvailable: true,
        TotalFailure: false);

    public static AgentSnapshot Map(
        IReadOnlyList<string> sessionPages,
        string? activeJson,
        OpenCodeMapContext context)
    {
        ArgumentNullException.ThrowIfNull(sessionPages);
        ArgumentNullException.ThrowIfNull(context);

        if (sessionPages.Count == 0 || sessionPages.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("At least one non-empty session page is required.", nameof(sessionPages));
        }

        var observedAt = context.Now.ToUniversalTime();
        var summaries = ReadSessionSummaries(sessionPages);
        var parsedCount = summaries.Count;

        var activeIds = string.IsNullOrWhiteSpace(activeJson)
            ? new HashSet<string>(StringComparer.Ordinal)
            : ParseActiveIds(activeJson);

        var attention = context.Attention ?? EmptyAttention;
        var pending = attention.Pending;

        var records = new Dictionary<string, SessionRecord>(StringComparer.Ordinal);
        foreach (var summary in summaries)
        {
            var record = new SessionRecord(
                new AgentSession
                {
                    Id = summary.Id,
                    ParentId = summary.ParentId,
                    Title = summary.Title,
                    ProjectName = ProjectNameFromPath(summary.ProjectPath),
                    ProjectPath = summary.ProjectPath,
                    Status = AgentStatus.Unknown,
                    LastActivity = summary.LastActivity,
                    IdleAt = summary.IdleAt,
                    ViewedAt = summary.ViewedAt,
                    BusyAt = summary.BusyAt,
                    Outcome = summary.Outcome,
                    IsArchived = summary.IsArchived,
                },
                summary.Outcome,
                IsCarried: false);
            AddOrReplace(records, record);
        }

        // A complete listing proves missing unread-only sessions have gone away.
        // Preserve a carried row for genuinely verified pending input, or when
        // incomplete pagination cannot disprove the earlier unread completion.
        foreach (var carried in context.CarriedSessions)
        {
            if (records.ContainsKey(carried.Id)
                || (context.SessionsComplete && !pending.ContainsKey(carried.Id))
                || (!pending.ContainsKey(carried.Id) && !carried.IsUnreadSuccess))
            {
                continue;
            }

            records[carried.Id] = new SessionRecord(carried, carried.Outcome, IsCarried: true);
        }

        foreach (var pendingId in pending.Keys)
        {
            if (records.ContainsKey(pendingId))
            {
                continue;
            }

            var kind = pending[pendingId];
            var requests = RequestsFor(
                attention,
                pendingId,
                kind,
                verifiedFallback: attention.UsesStructuredVerification
                    ? attention.VerifiedPendingSessionIds.Contains(pendingId)
                    : true);
            var anyVerified = requests.Any(request => request.Verified);
            var anyUnverified = requests.Any(request => !request.Verified);
            records[pendingId] = new SessionRecord(
                new AgentSession
                {
                    Id = pendingId,
                    Title = "Session waiting for input",
                    Status = anyVerified ? AgentStatus.AwaitingAttention : AgentStatus.Idle,
                    LastActivity = observedAt,
                    PendingInput = kind,
                    PendingRequests = requests,
                    PendingVerified = anyVerified,
                    AttentionState = anyVerified
                        ? AttentionVerification.VerifiedPending
                        : anyUnverified
                            ? AttentionVerification.UnverifiedPending
                            : AttentionVerification.Unknown,
                    AttentionExpired = attention.ExpiredSessionIds.Contains(pendingId),
                },
                Outcome: null,
                IsCarried: false);
        }

        foreach (var activeId in activeIds)
        {
            if (records.ContainsKey(activeId))
            {
                continue;
            }

            records[activeId] = new SessionRecord(
                new AgentSession
                {
                    Id = activeId,
                    Title = "Active session",
                    Status = AgentStatus.Running,
                    LastActivity = observedAt,
                },
                Outcome: null,
                IsCarried: false);
        }

        var carriedById = context.CarriedSessions
            .Where(session => !string.IsNullOrWhiteSpace(session.Id))
            .GroupBy(session => session.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        var expiredAttention = attention.ExpiredSessionIds;

        var mapped = records.Values
            .Select(record =>
            {
                var hasPendingKind = pending.TryGetValue(record.Session.Id, out var pendingKind);
                var requests = RequestsFor(
                    attention,
                    record.Session.Id,
                    hasPendingKind ? pendingKind : PendingInputKind.None,
                    verifiedFallback: attention.UsesStructuredVerification
                        ? attention.VerifiedPendingSessionIds.Contains(record.Session.Id)
                        : true);
                var kind = KindOfRequests(requests);

                var anyVerified = requests.Any(request => request.Verified);
                var anyUnverified = requests.Any(request => !request.Verified);

                // A form-only check can authoritatively resolve the form queue
                // without proving whole-session absence. Treat that as a clear
                // for the form identities so carried rows cannot resurrect a
                // question/form that the live form endpoint no longer reports.
                var formResolved = attention.UsesStructuredVerification
                    && requests.Count == 0
                    && attention.FormResolvedSessionIds.Contains(record.Session.Id);

                var verifiedAbsence = formResolved
                    || (attention.UsesStructuredVerification
                        ? attention.VerifiedAbsenceSessionIds.Contains(record.Session.Id)
                        : requests.Count == 0 && ResolvePendingVerified(attention, record.Session.Id));

                var state = anyVerified
                    ? AttentionVerification.VerifiedPending
                    : anyUnverified
                        ? AttentionVerification.UnverifiedPending
                        : verifiedAbsence
                            ? AttentionVerification.VerifiedClear
                            : AttentionVerification.Unknown;

                // A terminal outcome proves the execution advanced past the
                // wait. Clear only when the session is inactive and no request
                // is currently confirmed, so an older completion cannot
                // suppress newly confirmed input.
                if (!string.IsNullOrWhiteSpace(record.Session.Outcome)
                    && !activeIds.Contains(record.Session.Id)
                    && !anyVerified)
                {
                    requests = Array.Empty<PendingRequest>();
                    kind = PendingInputKind.None;
                    state = AttentionVerification.Unknown;
                }

                // Only a genuinely unchecked pass may fall back to carried
                // pending state. VerifiedClear is authoritative and must clear;
                // an observed unverified pending state keeps its own identities.
                // A session whose retained requests expired must not be
                // resurrected from a carried row.
                if (state == AttentionVerification.Unknown
                    && string.IsNullOrWhiteSpace(record.Session.Outcome)
                    && !expiredAttention.Contains(record.Session.Id)
                    && carriedById.TryGetValue(record.Session.Id, out var previous)
                    && previous.PendingInput != PendingInputKind.None)
                {
                    requests = (previous.PendingRequests ?? Array.Empty<PendingRequest>())
                        .Select(request => request with { Verified = false })
                        .ToList();
                    kind = requests.Count > 0
                        ? KindOfRequests(requests)
                        : previous.PendingInput;
                    state = AttentionVerification.UnverifiedPending;
                }
                else if (requests.Count == 0)
                {
                    kind = PendingInputKind.None;
                }

                var confirmedKind = state == AttentionVerification.VerifiedPending
                    ? kind
                    : PendingInputKind.None;
                var status = ResolveStatus(record, activeIds, confirmedKind, context.LiveStatusAvailable);
                DateTimeOffset? completedAt = status == AgentStatus.Completed
                    ? record.Session.IdleAt ?? record.Session.CompletedAt ?? record.Session.LastActivity
                    : null;

                return record.Session with
                {
                    Status = status,
                    PendingInput = state is AttentionVerification.VerifiedPending or AttentionVerification.UnverifiedPending
                        ? kind
                        : PendingInputKind.None,
                    PendingRequests = requests,
                    PendingVerified = anyVerified,
                    AttentionState = state,
                    AttentionExpired = expiredAttention.Contains(record.Session.Id),
                    CompletedAt = completedAt,
                };
            })
            .OrderByDescending(session => session.LastActivity)
            .ThenBy(session => session.Id, StringComparer.Ordinal)
            .ToList();

        var coverage = new AgentSnapshotCoverage
        {
            SessionScope = CoverageScope.Global,
            SessionsComplete = context.SessionsComplete,
            SessionsTruncated = context.SessionsTruncated,
            SessionPages = context.SessionPages,
            SessionPageSize = context.SessionPageSize,
            SessionsFetched = parsedCount,
            LiveStatusAvailable = context.LiveStatusAvailable,
            ActiveSessionsOutsideWindow = context.ActiveSessionsOutsideWindow,
            ActiveSessionDetailsFetched = context.ActiveSessionDetailsFetched,
            ActiveSessionsMissing = context.ActiveSessionsMissing,
            AttentionScope = attention.Scope,
            AttentionLocations = Array.Empty<string>(),
            AttentionFailed = attention.TotalFailure,
            AttentionCandidates = attention.Candidates,
            AttentionChecked = attention.Checked,
            AttentionFailedSessions = attention.FailedSessions,
            AttentionSkipped = attention.Skipped,
            AttentionSkippedSessionIds = attention.SkippedSessionIds,
            AttentionPending = attention.UsesStructuredVerification
                ? attention.VerifiedPendingSessionIds.Count
                : pending.Count,
            AttentionProjects = attention.ProjectsChecked,
            AttentionPendingProjects = attention.PendingProjects,
            PermissionApiAvailable = attention.PermissionApiAvailable,
            FormApiAvailable = attention.FormApiAvailable,
            ActiveMapStale = attention.ActiveMapStale,
            PermissionAdmissionBlocked = attention.PermissionAdmissionBlocked,
            PermissionCandidates = attention.PermissionCandidates,
            FormOnlyCandidates = attention.FormOnlyCandidates,
            FormOnlyUnverified = attention.UnverifiedFormOnlySessionIds.Count,
            FormOnlyUnverifiedSessionIds = attention.UnverifiedFormOnlySessionIds,
            AttentionFailedSessionIds = attention.FailedSessionIds,
            ExpiredAttention = attention.ExpiredSessionIds.Count,
            ExpiredAttentionSessionIds = attention.ExpiredSessionIds,
            ServiceVersion = context.ServiceVersion,
        };

        return new AgentSnapshot
        {
            Sessions = mapped,
            Connection = ConnectionState.Connected,
            ObservedAt = observedAt,
            LastSuccessAt = observedAt,
            Source = context.Source,
            Detail = BuildDetail(context, coverage),
            Coverage = coverage,
        };
    }

    /// <summary>
    /// Reads only the metadata needed for candidate discovery. No transcript,
    /// prompt, tool output or permission payload is returned.
    /// </summary>
    public static IReadOnlyList<OpenCodeSessionSummary> ReadSessionSummaries(
        IReadOnlyList<string> sessionPages)
    {
        ArgumentNullException.ThrowIfNull(sessionPages);

        var summaries = new List<OpenCodeSessionSummary>();
        foreach (var page in sessionPages)
        {
            summaries.AddRange(ReadSessionSummaries(page));
        }

        return summaries;
    }

    /// <summary>
    /// Reads the metadata of one session page or detail payload.
    /// </summary>
    public static IReadOnlyList<OpenCodeSessionSummary> ReadSessionSummaries(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<OpenCodeSessionSummary>();
        }

        try
        {
            using var document = JsonDocument.Parse(json, JsonOptions);
            var rows = new List<OpenCodeSessionSummary>();

            foreach (var item in EnumerateData(document.RootElement))
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var id = GetString(item, "id");
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                var parentId = GetString(item, "parentID")
                    ?? GetString(item, "parentId")
                    ?? GetString(item, "parent_id");

                var projectPath = GetProjectPath(item);
                var updated = ReadTimestamp(item, "time", "updated");
                var created = ReadTimestamp(item, "time", "created");
                var archived = ReadTimestamp(item, "time", "archived");
                var idle = ReadTimestamp(item, "time", "idle");
                var viewed = ReadTimestamp(item, "time", "viewed");
                var busy = ReadTimestamp(item, "time", "busy");

                rows.Add(new OpenCodeSessionSummary(
                    id,
                    string.IsNullOrWhiteSpace(parentId) ? null : parentId,
                    SanitizeTitle(GetString(item, "title")),
                    projectPath,
                    GetString(item, "outcome"),
                    updated ?? created ?? DateTimeOffset.UtcNow,
                    archived.HasValue)
                {
                    IdleAt = idle,
                    ViewedAt = viewed,
                    BusyAt = busy,
                });
            }

            return rows;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The OpenCode session response was not valid JSON.");
        }
    }

    /// <summary>True when the per-session permission response contains any pending item.</summary>
    public static bool ReadPendingPermission(string json) =>
        ReadPendingPermissionRequests(json).Count > 0;

    /// <summary>
    /// Reads stable permission request ids only. Permission resources, actions
    /// and other payload fields are ignored.
    /// </summary>
    public static IReadOnlyList<PendingRequest> ReadPendingPermissionRequests(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<PendingRequest>();
        }

        try
        {
            using var document = JsonDocument.Parse(json, JsonOptions);
            var requests = new List<PendingRequest>();
            foreach (var item in EnumerateData(document.RootElement))
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var id = GetString(item, "id");
                if (!string.IsNullOrWhiteSpace(id))
                {
                    requests.Add(new PendingRequest(id, PendingInputKind.Permission));
                }
            }

            return requests;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The OpenCode permission response was not valid JSON.");
        }
    }

    /// <summary>
    /// Reads only stable form ids and <c>metadata.kind</c>. The title, fields,
    /// answers and payload are ignored.
    /// </summary>
    public static IReadOnlyList<PendingRequest> ReadPendingFormRequests(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<PendingRequest>();
        }

        try
        {
            using var document = JsonDocument.Parse(json, JsonOptions);
            var requests = new List<PendingRequest>();
            foreach (var item in EnumerateData(document.RootElement))
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var id = GetString(item, "id");
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                var metadataKind = item.TryGetProperty("metadata", out var metadata)
                    && metadata.ValueKind == JsonValueKind.Object
                        ? GetString(metadata, "kind")
                        : null;

                var kind = string.Equals(metadataKind, "question", StringComparison.OrdinalIgnoreCase)
                    ? PendingInputKind.Question
                    : PendingInputKind.Form;
                requests.Add(new PendingRequest(id, kind));
            }

            return requests;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The OpenCode form response was not valid JSON.");
        }
    }

    /// <summary>
    /// Reads only <c>metadata.kind</c> from a per-session form response. The
    /// title, fields and payload are ignored.
    /// </summary>
    public static PendingInputKind ReadPendingFormKind(string json)
    {
        var requests = ReadPendingFormRequests(json);
        return requests.Any(request => request.Kind == PendingInputKind.Question)
            ? PendingInputKind.Question
            : requests.Count > 0
                ? PendingInputKind.Form
                : PendingInputKind.None;
    }

    /// <summary>Reads the opaque cursor for the next session page, if any.</summary>
    public static string? ReadNextCursor(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json, JsonOptions);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("cursor", out var cursor)
                || cursor.ValueKind != JsonValueKind.Object
                || !cursor.TryGetProperty("next", out var next)
                || next.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var value = next.GetString();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The OpenCode session cursor was not valid JSON.");
        }
    }

    /// <summary>Reads session ids from one page without exposing any other field.</summary>
    public static IReadOnlyList<string> ReadSessionIds(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<string>();
        }

        try
        {
            using var document = JsonDocument.Parse(json, JsonOptions);
            var ids = new List<string>();
            foreach (var item in EnumerateData(document.RootElement))
            {
                var id = GetString(item, "id");
                if (!string.IsNullOrWhiteSpace(id))
                {
                    ids.Add(id);
                }
            }

            return ids;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The OpenCode session response was not valid JSON.");
        }
    }

    /// <summary>Reads the directory reported by the legacy permission endpoint.</summary>
    public static string? ReadPermissionLocation(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json, JsonOptions);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("location", out var location)
                && location.ValueKind == JsonValueKind.Object)
            {
                var directory = GetString(location, "directory");
                return string.IsNullOrWhiteSpace(directory) ? null : directory;
            }
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The OpenCode permission response was not valid JSON.");
        }

        return null;
    }

    /// <summary>Reads the server version from /api/info.</summary>
    public static string? ReadServiceVersion(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json, JsonOptions);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? GetString(document.RootElement, "version")
                : null;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The OpenCode info response was not valid JSON.");
        }
    }

    /// <summary>Reads the ids from the active-session map.</summary>
    public static IReadOnlyList<string> ReadActiveSessionIds(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<string>();
        }

        try
        {
            using var document = JsonDocument.Parse(json, JsonOptions);
            var root = document.RootElement;
            var ids = new List<string>();

            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("data", out var data))
            {
                if (data.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in data.EnumerateObject())
                    {
                        ids.Add(property.Name);
                    }
                }
                else if (data.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in data.EnumerateArray())
                    {
                        var id = GetString(item, "sessionID") ?? GetString(item, "sessionId") ?? GetString(item, "id");
                        if (!string.IsNullOrWhiteSpace(id))
                        {
                            ids.Add(id);
                        }
                    }
                }
            }
            else if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    var id = GetString(item, "sessionID") ?? GetString(item, "sessionId") ?? GetString(item, "id");
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        ids.Add(id);
                    }
                }
            }

            return ids;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The OpenCode active-session response was not valid JSON.");
        }
    }

    /// <summary>
    /// Strict active-map parser. Returns false for malformed payloads so the
    /// provider can withhold permission admission instead of treating a broken
    /// response as an empty active map.
    /// </summary>
    public static bool TryReadActiveSessionIds(string json, out IReadOnlyList<string> ids)
    {
        ids = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json, JsonOptions);
            var root = document.RootElement;
            var parsed = new List<string>();

            if (root.ValueKind == JsonValueKind.Object)
            {
                if (!root.TryGetProperty("data", out var data)
                    || (data.ValueKind != JsonValueKind.Object && data.ValueKind != JsonValueKind.Array))
                {
                    return false;
                }

                if (data.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in data.EnumerateObject())
                    {
                        parsed.Add(property.Name);
                    }
                }
                else
                {
                    foreach (var item in data.EnumerateArray())
                    {
                        var id = GetString(item, "sessionID") ?? GetString(item, "sessionId") ?? GetString(item, "id");
                        if (!string.IsNullOrWhiteSpace(id))
                        {
                            parsed.Add(id);
                        }
                    }
                }
            }
            else if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    var id = GetString(item, "sessionID") ?? GetString(item, "sessionId") ?? GetString(item, "id");
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        parsed.Add(id);
                    }
                }
            }
            else
            {
                return false;
            }

            ids = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static AgentStatus ResolveStatus(
        SessionRecord record,
        HashSet<string> activeIds,
        PendingInputKind pendingInput,
        bool liveStatusAvailable)
    {
        if (pendingInput != PendingInputKind.None)
        {
            return AgentStatus.AwaitingAttention;
        }

        if (liveStatusAvailable && activeIds.Contains(record.Session.Id))
        {
            return AgentStatus.Running;
        }

        if (record.Outcome is not null)
        {
            return MapOutcome(record.Outcome, liveStatusAvailable);
        }

        if (record.IsCarried)
        {
            return record.Session.Status;
        }

        return liveStatusAvailable ? AgentStatus.Idle : AgentStatus.Unknown;
    }

    private static AgentStatus MapOutcome(string outcome, bool liveStatusAvailable) =>
        outcome.Trim().ToLowerInvariant() switch
        {
            "succeeded" or "success" => AgentStatus.Completed,
            "failed" or "failure" or "interrupted" or "cancelled" or "canceled" => AgentStatus.Failed,
            "" => liveStatusAvailable ? AgentStatus.Idle : AgentStatus.Unknown,
            _ => AgentStatus.Unknown,
        };

    private static string? BuildDetail(OpenCodeMapContext context, AgentSnapshotCoverage coverage)
    {
        var parts = new List<string>();
        if (!context.LiveStatusAvailable)
        {
            parts.Add("Live session status unavailable");
        }

        if (coverage.AttentionFailed)
        {
            parts.Add("Attention checks unavailable");
        }
        else if (coverage.AttentionIncomplete)
        {
            parts.Add($"Attention checks incomplete ({coverage.AttentionUnverified} unverified)");
        }

        if (context.ActiveSessionsMissing > 0)
        {
            parts.Add($"{context.ActiveSessionsMissing} active sessions outside the fetched window");
        }

        if (context.SessionsTruncated)
        {
            parts.Add($"Showing newest {coverage.SessionsFetched} sessions");
        }

        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private static void AddOrReplace(
        IDictionary<string, SessionRecord> records,
        SessionRecord record)
    {
        if (!records.TryGetValue(record.Session.Id, out var existing)
            || record.Session.LastActivity >= existing.Session.LastActivity)
        {
            records[record.Session.Id] = record;
        }
    }

    private static IReadOnlyList<PendingRequest> RequestsFor(
        OpenCodeAttentionQueryResult attention,
        string sessionId,
        PendingInputKind kind,
        bool verifiedFallback)
    {
        if (attention.Requests.TryGetValue(sessionId, out var requests) && requests.Count > 0)
        {
            // Retained requests are only confirmed when this pass positively
            // observed the session. The per-request flags are kept as given so
            // a mixed session keeps its verified/unverified split.
            return attention.UsesStructuredVerification
                && !attention.VerifiedPendingSessionIds.Contains(sessionId)
                    ? requests.Select(request => request with { Verified = false }).ToList()
                    : requests;
        }

        return kind == PendingInputKind.None
            ? Array.Empty<PendingRequest>()
            : new[]
            {
                new PendingRequest($"session:{sessionId}:{kind}", kind)
                {
                    Verified = verifiedFallback,
                },
            };
    }

    private static PendingInputKind KindOfRequests(IReadOnlyList<PendingRequest> requests)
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

    private static bool ResolvePendingVerified(
        OpenCodeAttentionQueryResult attention,
        string sessionId)
    {
        if (attention.VerifiedSessionIds.Count > 0)
        {
            return attention.VerifiedSessionIds.Contains(sessionId);
        }

        // No candidates were selected, so there was nothing to verify. When a
        // pass selected candidates but produced no verification set, the
        // session's queues are unknown and must not be treated as resolved.
        return attention.Candidates == 0 && attention.Skipped == 0;
    }

    private static HashSet<string> ParseActiveIds(string json) =>
        new(ReadActiveSessionIds(json), StringComparer.Ordinal);

    private static IEnumerable<JsonElement> EnumerateData(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            return root.EnumerateArray().ToArray();
        }

        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("data", out var data))
        {
            if (data.ValueKind == JsonValueKind.Array)
            {
                return data.EnumerateArray().ToArray();
            }

            if (data.ValueKind == JsonValueKind.Object)
            {
                return new[] { data };
            }
        }

        throw new InvalidDataException("The OpenCode response did not contain a data collection.");
    }

    private static string? GetProjectPath(JsonElement item)
    {
        if (item.TryGetProperty("location", out var location)
            && location.ValueKind == JsonValueKind.Object)
        {
            var directory = GetString(location, "directory");
            if (!string.IsNullOrWhiteSpace(directory))
            {
                return directory;
            }
        }

        return GetString(item, "directory");
    }

    private static string? ProjectNameFromPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (trimmed.Length == 0)
        {
            return path;
        }

        var name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }

    private static DateTimeOffset? ReadTimestamp(JsonElement item, string objectName, string propertyName)
    {
        if (!item.TryGetProperty(objectName, out var time)
            || time.ValueKind != JsonValueKind.Object
            || !time.TryGetProperty(propertyName, out var value))
        {
            return null;
        }

        long milliseconds;
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (!value.TryGetInt64(out milliseconds))
            {
                if (!value.TryGetDouble(out var number))
                {
                    return null;
                }

                milliseconds = (long)number;
            }
        }
        else if (value.ValueKind == JsonValueKind.String
                 && long.TryParse(value.GetString(), out var parsed))
        {
            milliseconds = parsed;
        }
        else
        {
            return null;
        }

        if (milliseconds <= 0)
        {
            return null;
        }

        if (milliseconds < 10_000_000_000)
        {
            milliseconds *= 1000;
        }

        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static string SanitizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return "Untitled session";
        }

        var sanitized = title.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return sanitized.Length <= MaxTitleLength ? sanitized : sanitized[..(MaxTitleLength - 1)] + "…";
    }

    private static string? GetString(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }

    private sealed record SessionRecord(AgentSession Session, string? Outcome, bool IsCarried);
}
