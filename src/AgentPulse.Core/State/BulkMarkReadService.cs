using System.Collections.Concurrent;
using System.Diagnostics;
using AgentPulse.Core.Diagnostics;

namespace AgentPulse.Core.State;

public sealed record BulkSessionResult(
    string SessionId,
    DateTimeOffset Idle,
    SessionMarkReadStatus Status,
    string Message)
{
    /// <summary>
    /// Authoritative acknowledged idle watermark carried from the per-session
    /// result (Marked, MarkedWithNewerActivity, or AlreadyRead). Null when
    /// nothing was acknowledged. Init-only so existing constructions compile.
    /// </summary>
    public DateTimeOffset? AcknowledgedIdle { get; init; }
}

public sealed record BulkMarkReadProgress(
    int Total,
    int Processed,
    int Marked,
    int AlreadyRead,
    int SkippedNewer,
    int SkippedOther,
    int Failed,
    int Remaining,
    SessionMarkReadStatus LastStatus);

public sealed record BulkMarkReadResult(
    bool Started,
    bool Cancelled,
    int Total,
    int Processed,
    int Marked,
    int AlreadyRead,
    int SkippedNewer,
    int SkippedOther,
    int Failed,
    int Remaining,
    bool CoverageComplete,
    string? CoverageReason,
    string Message,
    IReadOnlyList<BulkSessionResult> Results,
    TimeSpan Elapsed)
{
    public bool IsConflict => !Started;
}

/// <summary>
/// Executes the user-confirmed bulk acknowledgement using the verified
/// per-session service. Discovery is already complete; this class only writes.
/// It never invents a scope, never starts without an explicit discovery result,
/// and stops at the caller's cancellation token before the next session.
/// </summary>
public sealed class BulkMarkReadService
{
    private readonly ISessionMarkReadService _service;
    private readonly SessionOperationCoordinator _coordinator;
    private readonly int _maxConcurrency;
    private readonly Action<string>? _log;

    public BulkMarkReadService(
        ISessionMarkReadService service,
        SessionOperationCoordinator coordinator,
        int maxConcurrency = 3,
        Action<string>? log = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _maxConcurrency = Math.Clamp(maxConcurrency, 1, 4);
        _log = log;

        if (service is SessionMarkReadService concrete
            && !ReferenceEquals(concrete.Coordinator, coordinator))
        {
            throw new ArgumentException(
                "The bulk service and the individual Mark read service must share one coordinator.",
                nameof(coordinator));
        }
    }

    public async Task<BulkMarkReadResult> MarkAllAsync(
        UnreadDiscoveryResult discovery,
        IProgress<BulkMarkReadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(discovery);

        if (!discovery.Succeeded)
        {
            return ConflictResult(
                discovery,
                discovery.Error ?? "Discovery did not complete. Nothing was marked read.");
        }

        if (discovery.Candidates.Count == 0)
        {
            return new BulkMarkReadResult(
                Started: true,
                Cancelled: false,
                Total: 0,
                Processed: 0,
                Marked: 0,
                AlreadyRead: 0,
                SkippedNewer: 0,
                SkippedOther: 0,
                Failed: 0,
                Remaining: 0,
                CoverageComplete: discovery.IsComplete,
                CoverageReason: discovery.StopReason,
                Message: "No eligible unread completions were discovered.",
                Results: Array.Empty<BulkSessionResult>(),
                Elapsed: TimeSpan.Zero);
        }

        if (!_coordinator.TryBeginBulk(out var conflict))
        {
            return ConflictResult(
                discovery,
                conflict == "bulk"
                    ? "Another bulk Mark all read operation is already in progress."
                    : "Individual Mark read actions are still running. Try again when they finish.");
        }

        var stopwatch = Stopwatch.StartNew();
        var results = new ConcurrentBag<BulkSessionResult>();
        var sync = new object();
        var processed = 0;
        var marked = 0;
        var alreadyRead = 0;
        var skippedNewer = 0;
        var skippedOther = 0;
        var failed = 0;
        var cancelled = false;

        void PublishProgress(SessionMarkReadStatus lastStatus)
        {
            BulkMarkReadProgress snapshot;
            lock (sync)
            {
                snapshot = new BulkMarkReadProgress(
                    discovery.Candidates.Count,
                    processed,
                    marked,
                    alreadyRead,
                    skippedNewer,
                    skippedOther,
                    failed,
                    Math.Max(0, discovery.Candidates.Count - processed),
                    lastStatus);
            }

            progress?.Report(snapshot);
        }

        PublishProgress(SessionMarkReadStatus.NoCompletion);

        try
        {
            await Parallel.ForEachAsync(
                discovery.Candidates,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = _maxConcurrency,
                    CancellationToken = cancellationToken,
                },
                async (candidate, token) =>
                {
                    token.ThrowIfCancellationRequested();

                    SessionMarkReadResult result;
                    try
                    {
                        result = await _service
                            .MarkReadForBulkAsync(candidate.SessionId, candidate.Idle, token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        _log?.Invoke("Bulk mark read failed for one session: "
                            + DiagnosticsRedaction.SafeException(exception));
                        result = new SessionMarkReadResult(
                            SessionMarkReadStatus.WriteFailed,
                            "OpenCode did not accept the mark-read request.",
                            candidate.SessionId);
                    }

                    results.Add(new BulkSessionResult(
                        candidate.SessionId,
                        candidate.Idle,
                        result.Status,
                        result.Message)
                    {
                        AcknowledgedIdle = result.AcknowledgedIdle,
                    });

                    lock (sync)
                    {
                        processed++;
                        switch (result.Status)
                        {
                            case SessionMarkReadStatus.Marked:
                            case SessionMarkReadStatus.MarkedWithNewerActivity:
                                marked++;
                                break;
                            case SessionMarkReadStatus.AlreadyRead:
                                alreadyRead++;
                                break;
                            case SessionMarkReadStatus.StaleCompletion:
                            case SessionMarkReadStatus.NewerExecution:
                                skippedNewer++;
                                break;
                            case SessionMarkReadStatus.NotRoot:
                            case SessionMarkReadStatus.NotSuccessful:
                            case SessionMarkReadStatus.NoCompletion:
                            case SessionMarkReadStatus.Archived:
                            case SessionMarkReadStatus.SessionNotFound:
                                skippedOther++;
                                break;
                            default:
                                failed++;
                                break;
                        }
                    }

                    PublishProgress(result.Status);
                })
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        finally
        {
            _coordinator.EndBulk();
        }

        stopwatch.Stop();

        int finalProcessed;
        int finalMarked;
        int finalAlready;
        int finalSkippedNewer;
        int finalSkippedOther;
        int finalFailed;
        lock (sync)
        {
            finalProcessed = processed;
            finalMarked = marked;
            finalAlready = alreadyRead;
            finalSkippedNewer = skippedNewer;
            finalSkippedOther = skippedOther;
            finalFailed = failed;
        }

        var remaining = Math.Max(0, discovery.Candidates.Count - finalProcessed);
        var message = BuildMessage(
            discovery,
            cancelled,
            finalProcessed,
            finalMarked,
            finalAlready,
            finalSkippedNewer,
            finalSkippedOther,
            finalFailed,
            remaining);

        return new BulkMarkReadResult(
            Started: true,
            Cancelled: cancelled,
            Total: discovery.Candidates.Count,
            Processed: finalProcessed,
            Marked: finalMarked,
            AlreadyRead: finalAlready,
            SkippedNewer: finalSkippedNewer,
            SkippedOther: finalSkippedOther,
            Failed: finalFailed,
            Remaining: remaining,
            CoverageComplete: discovery.IsComplete,
            CoverageReason: discovery.StopReason,
            Message: message,
            Results: results.ToList(),
            Elapsed: stopwatch.Elapsed);
    }

    private static BulkMarkReadResult ConflictResult(
        UnreadDiscoveryResult discovery,
        string message) => new(
        Started: false,
        Cancelled: false,
        Total: discovery.Candidates.Count,
        Processed: 0,
        Marked: 0,
        AlreadyRead: 0,
        SkippedNewer: 0,
        SkippedOther: 0,
        Failed: 0,
        Remaining: discovery.Candidates.Count,
        CoverageComplete: discovery.IsComplete,
        CoverageReason: discovery.StopReason,
        Message: message,
        Results: Array.Empty<BulkSessionResult>(),
        Elapsed: TimeSpan.Zero);

    private static string BuildMessage(
        UnreadDiscoveryResult discovery,
        bool cancelled,
        int processed,
        int marked,
        int alreadyRead,
        int skippedNewer,
        int skippedOther,
        int failed,
        int remaining)
    {
        var prefix = cancelled
            ? $"Cancelled after {processed} of {discovery.Candidates.Count}. "
                + "Completed acknowledgements are not rolled back. "
            : string.Empty;
        var body =
            $"Marked {marked} of {discovery.Candidates.Count} sessions read. "
            + $"{alreadyRead} already read · {skippedNewer} skipped (newer activity) · "
            + $"{skippedOther} skipped · {failed} failed · {remaining} remaining.";

        if (failed == 0 && marked == 0 && skippedNewer == 0 && skippedOther == 0 && cancelled)
        {
            body = "No sessions were marked read before cancellation.";
        }

        var coverage = discovery.IsComplete
            ? string.Empty
            : " Discovery coverage was incomplete"
                + (string.IsNullOrWhiteSpace(discovery.StopReason) ? string.Empty : $" ({discovery.StopReason})")
                + "; additional unread completions may remain.";
        var active = discovery.ActiveStatusAvailable
            ? string.Empty
            : " Live execution status was unavailable during discovery; newer sessions were revalidated before writing.";

        return prefix + body + coverage + active;
    }
}
