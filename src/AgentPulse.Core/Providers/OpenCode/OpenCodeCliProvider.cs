using AgentPulse.Core.Diagnostics;
using AgentPulse.Core.Models;

namespace AgentPulse.Core.Providers.OpenCode;

/// <summary>
/// Read-only OpenCode adapter built on the official CLI's <c>api GET</c>
/// command. Sessions are enumerated in a bounded cursor window. Pending input
/// is checked per session id so permissions and questions are found across
/// projects, not just in one location-scoped queue.
/// </summary>
public sealed class OpenCodeCliProvider : ActivityProviderBase
{
    public const int SessionPageSize = 100;
    public const int MaxSessionPages = 3;
    public const int MaxActiveDetailFetches = 10;
    public const string InfoEndpoint = "/api/info";
    public const string SessionsEndpoint = "/api/session?limit=100";
    public const string ActiveEndpoint = "/api/session/active";

    private readonly IOpenCodeCommandRunner _runner;
    private readonly OpenCodeAttentionMonitor _attentionMonitor;
    private readonly IAsyncDisposable? _owner;
    private readonly bool _startupRecycle;
    private readonly TimeSpan _attentionCacheDuration;
    private readonly TimeSpan _activeMapFreshness;
    private readonly Func<DateTimeOffset> _now;
    private bool _activeFailureLogged;
    private bool _activeDetailFailureLogged;
    private bool _infoFailureLogged;
    private bool _pageFailureLogged;
    private bool _startupRecycled;
    private string? _serviceVersion;
    private string? _lastCoverageSignature;
    private Dictionary<string, AgentSession> _sessionCache = new(StringComparer.Ordinal);

    public OpenCodeCliProvider(
        TimeSpan interval,
        IOpenCodeCommandRunner runner,
        Action<string>? log = null,
        TimeSpan? attentionCacheDuration = null,
        TimeSpan? attentionQueryTimeout = null,
        IAsyncDisposable? owner = null,
        bool startupRecycle = true,
        TimeSpan? activeMapFreshness = null,
        Func<DateTimeOffset>? nowProvider = null)
        : base(interval, "OpenCode CLI", log)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _owner = owner;
        _startupRecycle = startupRecycle;
        _attentionCacheDuration = attentionCacheDuration is { } cache && cache > TimeSpan.Zero
            ? cache
            : TimeSpan.Zero;
        _activeMapFreshness = activeMapFreshness is { } freshness && freshness > TimeSpan.Zero
            ? freshness
            : TimeSpan.FromSeconds(2);
        _now = nowProvider ?? (() => DateTimeOffset.UtcNow);
        _attentionMonitor = new OpenCodeAttentionMonitor(attentionQueryTimeout);
    }

    /// <summary>Aggregate transport diagnostics; never contains paths or credentials.</summary>
    public OpenCodeTransportDiagnostics? TransportDiagnostics =>
        (_runner as IOpenCodeTransportDiagnosticsSource)?.GetTransportDiagnostics();

    public static string SessionsEndpointForCursor(string cursor) =>
        $"/api/session?limit={SessionPageSize}&cursor={Uri.EscapeDataString(cursor)}";

    protected override async Task<AgentSnapshot> FetchAsync(CancellationToken cancellationToken)
    {
        var pages = new List<string>();
        var summaries = new List<OpenCodeSessionSummary>();
        string? cursor = null;
        var complete = false;

        while (pages.Count < MaxSessionPages)
        {
            var endpoint = pages.Count == 0
                ? SessionsEndpoint
                : SessionsEndpointForCursor(cursor!);

            string json;
            try
            {
                json = await _runner.RunAsync(endpoint, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                if (pages.Count == 0)
                {
                    throw;
                }

                if (!_pageFailureLogged)
                {
                    _pageFailureLogged = true;
                    Log("Session pagination stopped early: " + DiagnosticsRedaction.SafeException(exception));
                }

                break;
            }

            pages.Add(json);
            summaries.AddRange(OpenCodeSnapshotMapper.ReadSessionSummaries(json));
            cursor = OpenCodeSnapshotMapper.ReadNextCursor(json);
            if (string.IsNullOrWhiteSpace(cursor))
            {
                complete = true;
                break;
            }
        }

        var truncated = !complete;

        var liveStatusAvailable = true;
        var permissionAdmissionAllowed = true;
        var activeMapStale = false;
        var activeMapFetchedAt = _now();
        string? activeJson = null;
        var activeIds = new List<string>();
        var activeSessionsOutsideWindow = 0;
        var activeSessionDetailsFetched = 0;
        var activeSessionsMissing = 0;

        try
        {
            activeJson = await _runner.RunAsync(ActiveEndpoint, cancellationToken).ConfigureAwait(false);
            if (!OpenCodeSnapshotMapper.TryReadActiveSessionIds(activeJson, out var parsedActive))
            {
                throw new InvalidDataException("The active-session response was not a valid map.");
            }

            activeIds = parsedActive
                .Distinct(StringComparer.Ordinal)
                .ToList();
            activeMapFetchedAt = _now();
            _activeFailureLogged = false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            liveStatusAvailable = false;
            permissionAdmissionAllowed = false;
            if (!_activeFailureLogged)
            {
                _activeFailureLogged = true;
                Log("Live session status unavailable: " + DiagnosticsRedaction.SafeException(exception));
            }
        }

        if (liveStatusAvailable)
        {
            var knownIds = summaries
                .Select(summary => summary.Id)
                .ToHashSet(StringComparer.Ordinal);
            var missingActive = activeIds
                .Where(id => !knownIds.Contains(id))
                .ToList();
            activeSessionsOutsideWindow = missingActive.Count;

            foreach (var id in missingActive.Take(MaxActiveDetailFetches))
            {
                try
                {
                    var detailJson = await _runner
                        .RunAsync("/api/session/" + Uri.EscapeDataString(id), cancellationToken)
                        .ConfigureAwait(false);
                    pages.Add(detailJson);
                    summaries.AddRange(OpenCodeSnapshotMapper.ReadSessionSummaries(detailJson));
                    activeSessionDetailsFetched++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    activeSessionsMissing++;
                    if (!_activeDetailFailureLogged)
                    {
                        _activeDetailFailureLogged = true;
                        Log("Active session detail unavailable: " + DiagnosticsRedaction.SafeException(exception));
                    }
                }
            }

            activeSessionsMissing += Math.Max(0, missingActive.Count - MaxActiveDetailFetches);
        }

        if (_serviceVersion is null)
        {
            try
            {
                var infoJson = await _runner.RunAsync(InfoEndpoint, cancellationToken).ConfigureAwait(false);
                _serviceVersion = OpenCodeSnapshotMapper.ReadServiceVersion(infoJson);
                _infoFailureLogged = false;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                if (!_infoFailureLogged)
                {
                    _infoFailureLogged = true;
                    Log("OpenCode service info unavailable: " + DiagnosticsRedaction.SafeException(exception));
                }
            }
        }

        var now = _now();

        // Batch admission: the active map is read once near the start of the
        // refresh. If attention is about to run against a map that is already
        // old, revalidate it once rather than issuing an active-map request per
        // candidate. A failed revalidation withholds permission admission; it
        // never falls back to historical permission polling.
        if (liveStatusAvailable
            && activeIds.Count > 0
            && now - activeMapFetchedAt > _activeMapFreshness)
        {
            activeMapStale = true;
            try
            {
                var refreshedJson = await _runner.RunAsync(ActiveEndpoint, cancellationToken).ConfigureAwait(false);
                if (OpenCodeSnapshotMapper.TryReadActiveSessionIds(refreshedJson, out var refreshedActive))
                {
                    activeIds = refreshedActive
                        .Distinct(StringComparer.Ordinal)
                        .ToList();
                    activeMapFetchedAt = _now();
                    now = activeMapFetchedAt;
                }
                else
                {
                    permissionAdmissionAllowed = false;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                permissionAdmissionAllowed = false;
                Log("Active-map revalidation failed; permission admission withheld: "
                    + DiagnosticsRedaction.SafeException(exception));
            }
        }

        var selection = _attentionMonitor.SelectCandidates(
            summaries,
            activeIds,
            now,
            permissionAdmissionAllowed);
        var attention = await _attentionMonitor
            .QueryAsync(selection, _runner, now, _attentionCacheDuration, cancellationToken)
            .ConfigureAwait(false);
        attention = attention with
        {
            PermissionAdmissionBlocked = !permissionAdmissionAllowed,
            ActiveMapStale = activeMapStale,
        };

        var context = new OpenCodeMapContext
        {
            Now = now,
            Source = Source,
            ServiceVersion = _serviceVersion,
            LiveStatusAvailable = liveStatusAvailable,
            ActiveSessionsOutsideWindow = activeSessionsOutsideWindow,
            ActiveSessionDetailsFetched = activeSessionDetailsFetched,
            ActiveSessionsMissing = activeSessionsMissing,
            SessionPages = pages.Count,
            SessionPageSize = SessionPageSize,
            SessionsComplete = complete,
            SessionsTruncated = truncated,
            Attention = attention,
            CarriedSessions = _sessionCache.Values.ToList(),
        };

        var snapshot = OpenCodeSnapshotMapper.Map(pages, activeJson, context);
        _sessionCache = snapshot.Sessions
            .GroupBy(session => session.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        var signature = string.Join(
            "|",
            snapshot.Coverage.SessionsComplete,
            snapshot.Coverage.SessionsTruncated,
            snapshot.Coverage.SessionsFetched,
            snapshot.Coverage.LiveStatusAvailable,
            snapshot.Coverage.ActiveSessionsOutsideWindow,
            snapshot.Coverage.ActiveSessionsMissing,
            snapshot.Coverage.AttentionScope,
            snapshot.Coverage.AttentionCandidates,
            snapshot.Coverage.AttentionChecked,
            snapshot.Coverage.AttentionFailedSessions,
            snapshot.Coverage.AttentionSkipped,
            snapshot.Coverage.AttentionPending,
            snapshot.Coverage.AttentionFailed);

        if (!string.Equals(signature, _lastCoverageSignature, StringComparison.Ordinal))
        {
            _lastCoverageSignature = signature;
            Log(
                $"Coverage: sessions={snapshot.Coverage.SessionsFetched} " +
                $"complete={snapshot.Coverage.SessionsComplete} " +
                $"truncated={snapshot.Coverage.SessionsTruncated} " +
                $"status={snapshot.Coverage.LiveStatusAvailable} " +
                $"attention={snapshot.Coverage.AttentionScope} " +
                $"candidates={snapshot.Coverage.AttentionCandidates} " +
                $"checked={snapshot.Coverage.AttentionChecked} " +
                $"failed={snapshot.Coverage.AttentionFailedSessions} " +
                $"skipped={snapshot.Coverage.AttentionSkipped} " +
                $"pending={snapshot.Coverage.AttentionPending} " +
                $"projects={snapshot.Coverage.AttentionProjects}");
        }

        // The first refresh performs a bounded recovery scan of older sessions.
        // That scan is intentionally broader than steady-state polling and can
        // retain a large server-side session working set. Recycle the private
        // server once, after the snapshot is complete, so long-lived polling
        // keeps only the steady-state cache. The next refresh starts a fresh
        // server; no request is in flight here.
        if (_startupRecycle
            && !_startupRecycled
            && snapshot.Coverage.AttentionCandidates > 0
            && _runner is IOpenCodeTransportLifecycle lifecycle)
        {
            _startupRecycled = true;
            _ = RecycleAfterStartupAsync(lifecycle);
        }

        return snapshot;
    }

    private async Task RecycleAfterStartupAsync(IOpenCodeTransportLifecycle lifecycle)
    {
        try
        {
            // Let the first snapshot reach the UI and the caller return before
            // the private server is stopped. Delay with ConfigureAwait(false)
            // so the recycle never resumes on the UI thread.
            await Task.Delay(1).ConfigureAwait(false);
            await lifecycle.RecycleAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Log("Startup transport recycle failed: " + DiagnosticsRedaction.SafeException(exception));
        }
    }

    public override async ValueTask DisposeAsync()
    {
        try
        {
            await base.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            if (_owner is not null)
            {
                await _owner.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}


