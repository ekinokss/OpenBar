using System.Diagnostics;
using AgentPulse.Core.Diagnostics;
using AgentPulse.Core.Providers.OpenCode;

namespace AgentPulse.Core.State;

public sealed record UnreadSessionCandidate(
    string SessionId,
    DateTimeOffset Idle,
    string? ProjectName,
    string? ProjectPath);

public sealed record UnreadDiscoveryResult
{
    public required IReadOnlyList<UnreadSessionCandidate> Candidates { get; init; }

    public bool Succeeded { get; init; } = true;

    public string? Error { get; init; }

    public int SessionsScanned { get; init; }

    public int PagesScanned { get; init; }

    public int Projects { get; init; }

    public bool IsComplete { get; init; }

    public string? StopReason { get; init; }

    public bool ActiveStatusAvailable { get; init; }

    public TimeSpan Elapsed { get; init; }

    public int CandidateCount => Candidates.Count;

    public static UnreadDiscoveryResult Failed(string error, TimeSpan elapsed) => new()
    {
        Candidates = Array.Empty<UnreadSessionCandidate>(),
        Succeeded = false,
        Error = error,
        IsComplete = false,
        StopReason = error,
        Elapsed = elapsed,
    };
}

/// <summary>
/// On-demand global discovery for bulk Mark all read. This is deliberately
/// separate from normal monitoring: it scans the complete cursor chain with
/// hard request/session/time limits, deduplicates by session id, and reports
/// whether coverage is complete. It performs no writes.
/// </summary>
public sealed class OpenCodeUnreadDiscoveryService
{
    public const int PageSize = 100;
    public const int DefaultMaxPages = 50;
    public const int DefaultMaxSessions = 5000;
    public static readonly TimeSpan DefaultTimeBudget = TimeSpan.FromSeconds(60);

    private readonly Func<IOpenCodeCommandRunner> _readerFactory;
    private readonly Action<string>? _log;
    private readonly int _maxPages;
    private readonly int _maxSessions;
    private readonly TimeSpan _timeBudget;

    public OpenCodeUnreadDiscoveryService(
        Func<IOpenCodeCommandRunner> readerFactory,
        Action<string>? log = null,
        int maxPages = DefaultMaxPages,
        int maxSessions = DefaultMaxSessions,
        TimeSpan? timeBudget = null)
    {
        _readerFactory = readerFactory ?? throw new ArgumentNullException(nameof(readerFactory));
        _log = log;
        _maxPages = Math.Max(1, maxPages);
        _maxSessions = Math.Max(1, maxSessions);
        _timeBudget = timeBudget is { } budget && budget > TimeSpan.Zero
            ? budget
            : DefaultTimeBudget;
    }

    public async Task<UnreadDiscoveryResult> DiscoverAsync(
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var reader = _readerFactory();
        var activeIds = new HashSet<string>(StringComparer.Ordinal);
        var activeStatusAvailable = true;

        try
        {
            var activeJson = await reader
                .RunAsync("/api/session/active", cancellationToken)
                .ConfigureAwait(false);
            activeIds = OpenCodeSnapshotMapper
                .ReadActiveSessionIds(activeJson)
                .ToHashSet(StringComparer.Ordinal);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            activeStatusAvailable = false;
            _log?.Invoke("Bulk discovery could not read live status: "
                + DiagnosticsRedaction.SafeException(exception));
        }

        var candidates = new Dictionary<string, UnreadSessionCandidate>(StringComparer.Ordinal);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        var pages = 0;
        string? cursor = null;
        var complete = false;
        string? stopReason = null;

        while (true)
        {
            if (pages >= _maxPages)
            {
                stopReason = $"page limit ({_maxPages})";
                break;
            }

            if (seenIds.Count >= _maxSessions)
            {
                stopReason = $"session limit ({_maxSessions})";
                break;
            }

            if (stopwatch.Elapsed >= _timeBudget)
            {
                stopReason = $"time budget ({_timeBudget.TotalSeconds:0}s)";
                break;
            }

            var endpoint = cursor is null
                ? "/api/session?limit=" + PageSize
                : "/api/session?limit=" + PageSize + "&cursor=" + Uri.EscapeDataString(cursor);

            string json;
            try
            {
                json = await reader.RunAsync(endpoint, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                if (pages == 0)
                {
                    _log?.Invoke("Bulk discovery failed on the first page: "
                        + DiagnosticsRedaction.SafeException(exception));
                    return UnreadDiscoveryResult.Failed(
                        "OpenCode sessions could not be read. Nothing was marked read.",
                        stopwatch.Elapsed);
                }

                stopReason = "page read failed";
                _log?.Invoke("Bulk discovery stopped early: "
                    + DiagnosticsRedaction.SafeException(exception));
                break;
            }

            pages++;
            var summaries = OpenCodeSnapshotMapper.ReadSessionSummaries(json);
            foreach (var summary in summaries)
            {
                if (!seenIds.Add(summary.Id))
                {
                    continue;
                }

                if (!IsEligible(summary, activeIds))
                {
                    continue;
                }

                candidates[summary.Id] = new UnreadSessionCandidate(
                    summary.Id,
                    summary.IdleAt!.Value,
                    ProjectName(summary.ProjectPath),
                    summary.ProjectPath);
            }

            var next = OpenCodeSnapshotMapper.ReadNextCursor(json);
            if (string.IsNullOrWhiteSpace(next))
            {
                complete = true;
                break;
            }

            if (!seenCursors.Add(next))
            {
                stopReason = "cursor loop";
                break;
            }

            cursor = next;
            if (summaries.Count == 0)
            {
                stopReason = "empty page";
                break;
            }
        }

        if (!complete && stopReason is null)
        {
            stopReason = "pagination incomplete";
        }

        var ordered = candidates.Values
            .OrderByDescending(candidate => candidate.Idle)
            .ThenBy(candidate => candidate.SessionId, StringComparer.Ordinal)
            .ToList();
        var projects = ordered
            .Select(candidate => candidate.ProjectName ?? "Unknown project")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        return new UnreadDiscoveryResult
        {
            Candidates = ordered,
            Succeeded = true,
            SessionsScanned = seenIds.Count,
            PagesScanned = pages,
            Projects = projects,
            IsComplete = complete,
            StopReason = stopReason,
            ActiveStatusAvailable = activeStatusAvailable,
            Elapsed = stopwatch.Elapsed,
        };
    }

    private static bool IsEligible(
        OpenCodeSessionSummary summary,
        HashSet<string> activeIds)
    {
        if (!string.IsNullOrWhiteSpace(summary.ParentId)
            || summary.IsArchived
            || !string.Equals(summary.Outcome?.Trim(), "succeeded", StringComparison.OrdinalIgnoreCase)
            || summary.IdleAt is not { } idle
            || (summary.ViewedAt is { } viewed && viewed >= idle)
            || (summary.BusyAt is { } busy && busy > idle)
            || activeIds.Contains(summary.Id))
        {
            return false;
        }

        return true;
    }

    private static string? ProjectName(string? path)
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
}
