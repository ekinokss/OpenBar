using AgentPulse.Core.Diagnostics;
using AgentPulse.Core.Providers.OpenCode;

namespace AgentPulse.Core.State;

public enum SessionMarkReadStatus
{
    /// <summary>The observed completion was written and the viewed state was verified.</summary>
    Marked,

    /// <summary>The observed completion was acknowledged, but newer activity is still unread.</summary>
    MarkedWithNewerActivity,

    /// <summary>OpenCode already reports the completion as viewed.</summary>
    AlreadyRead,

    /// <summary>The authoritative idle watermark no longer matches the observed completion.</summary>
    StaleCompletion,

    /// <summary>The session is a subagent; its unread state belongs to the root.</summary>
    NotRoot,

    /// <summary>The session's latest terminal outcome is not a success.</summary>
    NotSuccessful,

    /// <summary>The session has no completion watermark to acknowledge.</summary>
    NoCompletion,

    /// <summary>A newer execution started after the observed completion.</summary>
    NewerExecution,

    /// <summary>The session no longer exists in OpenCode.</summary>
    SessionNotFound,

    /// <summary>This session is archived.</summary>
    Archived,

    /// <summary>A mark-read request for this session is already running.</summary>
    AlreadyInProgress,

    /// <summary>Authoritative metadata could not be read; nothing was written.</summary>
    ReadFailed,

    /// <summary>The CLI write failed; the completion remains unread.</summary>
    WriteFailed,

    /// <summary>The write returned success but the viewed state did not verify.</summary>
    VerificationFailed,
}

public sealed record SessionMarkReadResult(
    SessionMarkReadStatus Status,
    string Message,
    string SessionId,
    DateTimeOffset? AcknowledgedIdle = null,
    DateTimeOffset? NewerIdle = null)
{
    /// <summary>True only after the post-write fetch proved time.viewed >= time.idle.</summary>
    public bool IsVerified =>
        Status is SessionMarkReadStatus.Marked or SessionMarkReadStatus.MarkedWithNewerActivity;

    /// <summary>
    /// True when <see cref="AcknowledgedIdle"/> is an authoritative viewed
    /// watermark that callers may retain locally: either write-verify passed,
    /// or OpenCode already reported the completion as viewed (AlreadyRead).
    /// AlreadyRead remains unverified-write-wise (<see cref="IsVerified"/>
    /// stays false) but its watermark is still authoritative.
    /// </summary>
    public bool HasAuthoritativeAcknowledgement =>
        IsVerified
        || (Status is SessionMarkReadStatus.AlreadyRead && AcknowledgedIdle is not null);

    /// <summary>True when the flyout should fetch a fresh snapshot.</summary>
    public bool ShouldRefresh =>
        IsVerified
        || Status is SessionMarkReadStatus.AlreadyRead
            or SessionMarkReadStatus.StaleCompletion
            or SessionMarkReadStatus.NewerExecution
            or SessionMarkReadStatus.SessionNotFound;
}

public interface ISessionMarkReadService
{
    Task<SessionMarkReadResult> MarkReadAsync(
        string sessionId,
        DateTimeOffset observedIdle,
        CancellationToken cancellationToken = default);

    /// <summary>Entry point for a bulk operation that already holds the bulk gate.</summary>
    Task<SessionMarkReadResult> MarkReadForBulkAsync(
        string sessionId,
        DateTimeOffset observedIdle,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Marks one observed successful root completion read through OpenCode's native
/// <c>session.view</c> operation.
///
/// Safety contract:
/// <list type="bullet">
/// <item>The caller supplies the idle watermark it observed; a newer authoritative
/// completion is never acknowledged silently.</item>
/// <item>Every eligibility claim is checked against a fresh single-session read.</item>
/// <item>Exactly the verified idle epoch-millisecond value is submitted.</item>
/// <item>The write is followed by another authoritative read; an HTTP success
/// alone is never treated as evidence.</item>
/// </list>
/// This service never sends prompts, replies to forms, approves permissions,
/// interrupts executions, archives or deletes sessions.
/// </summary>
public sealed class SessionMarkReadService : ISessionMarkReadService
{
    private readonly Func<IOpenCodeCommandRunner> _readerFactory;
    private readonly Func<IOpenCodeSessionViewWriter> _writerFactory;
    private readonly Action<string>? _log;
    private readonly SessionOperationCoordinator _coordinator;

    public SessionMarkReadService(
        Func<IOpenCodeCommandRunner> readerFactory,
        Func<IOpenCodeSessionViewWriter> writerFactory,
        Action<string>? log = null,
        SessionOperationCoordinator? coordinator = null)
    {
        _readerFactory = readerFactory ?? throw new ArgumentNullException(nameof(readerFactory));
        _writerFactory = writerFactory ?? throw new ArgumentNullException(nameof(writerFactory));
        _log = log;
        _coordinator = coordinator ?? new SessionOperationCoordinator();
    }

    public SessionOperationCoordinator Coordinator => _coordinator;

    public async Task<SessionMarkReadResult> MarkReadAsync(
        string sessionId,
        DateTimeOffset observedIdle,
        CancellationToken cancellationToken = default)
    {
        Validate(sessionId, observedIdle);

        if (!_coordinator.TryEnterIndividual(sessionId, out var conflict))
        {
            return new SessionMarkReadResult(
                SessionMarkReadStatus.AlreadyInProgress,
                conflict == "bulk"
                    ? "A bulk Mark all read operation is in progress. Try again when it finishes."
                    : "A mark-read request for this session is already in progress.",
                sessionId);
        }

        try
        {
            return await MarkReadCoreAsync(sessionId, observedIdle, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _coordinator.ExitIndividual(sessionId);
        }
    }

    public async Task<SessionMarkReadResult> MarkReadForBulkAsync(
        string sessionId,
        DateTimeOffset observedIdle,
        CancellationToken cancellationToken = default)
    {
        Validate(sessionId, observedIdle);

        if (!_coordinator.TryEnterBulkSession(sessionId))
        {
            return new SessionMarkReadResult(
                SessionMarkReadStatus.AlreadyInProgress,
                "This session is already being acknowledged by another operation.",
                sessionId);
        }

        try
        {
            return await MarkReadCoreAsync(sessionId, observedIdle, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _coordinator.ExitBulkSession(sessionId);
        }
    }

    private static void Validate(string sessionId, DateTimeOffset observedIdle)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            throw new ArgumentException("A session id is required.", nameof(sessionId));
        }

        if (observedIdle == DateTimeOffset.MinValue)
        {
            throw new ArgumentException("An observed idle watermark is required.", nameof(observedIdle));
        }
    }

    private async Task<SessionMarkReadResult> MarkReadCoreAsync(
        string sessionId,
        DateTimeOffset observedIdle,
        CancellationToken cancellationToken)
    {
        OpenCodeSessionSummary before;
        try
        {
            before = await ReadSessionAsync(sessionId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OpenCodeCommandException exception) when (exception.IsSessionNotFound)
        {
            return new SessionMarkReadResult(
                SessionMarkReadStatus.SessionNotFound,
                "This session no longer exists in OpenCode.",
                sessionId);
        }
        catch (Exception exception)
        {
            _log?.Invoke("Mark read could not read the session: "
                + DiagnosticsRedaction.SafeException(exception));
            return new SessionMarkReadResult(
                SessionMarkReadStatus.ReadFailed,
                "OpenCode activity could not be read. The completion remains unread.",
                sessionId);
        }

        if (!string.Equals(before.Id, sessionId, StringComparison.Ordinal))
        {
            return new SessionMarkReadResult(
                SessionMarkReadStatus.SessionNotFound,
                "This session no longer exists in OpenCode.",
                sessionId);
        }

        if (before.IsArchived)
        {
            return new SessionMarkReadResult(
                SessionMarkReadStatus.Archived,
                "This session is archived and cannot be marked read.",
                sessionId);
        }

        if (!string.IsNullOrWhiteSpace(before.ParentId))
        {
            return new SessionMarkReadResult(
                SessionMarkReadStatus.NotRoot,
                "Subagent unread state belongs to its root session. Mark the root session instead.",
                sessionId);
        }

        if (!string.Equals(before.Outcome?.Trim(), "succeeded", StringComparison.OrdinalIgnoreCase))
        {
            return new SessionMarkReadResult(
                SessionMarkReadStatus.NotSuccessful,
                "Only successful completions can be marked read.",
                sessionId);
        }

        if (before.IdleAt is not { } authoritativeIdle)
        {
            return new SessionMarkReadResult(
                SessionMarkReadStatus.NoCompletion,
                "This session has no completed execution to mark read.",
                sessionId);
        }

        // The user acted on a specific completion. If the authoritative idle
        // watermark moved, acknowledge nothing and ask the UI to refresh.
        if (authoritativeIdle.ToUnixTimeMilliseconds() != observedIdle.ToUnixTimeMilliseconds())
        {
            return new SessionMarkReadResult(
                SessionMarkReadStatus.StaleCompletion,
                "A newer completion arrived before this one could be marked read. The list was refreshed; review the newer completion.",
                sessionId);
        }

        if (before.BusyAt is { } busy && busy > authoritativeIdle)
        {
            return new SessionMarkReadResult(
                SessionMarkReadStatus.NewerExecution,
                "A newer execution is running. This earlier completion stays unread until it finishes.",
                sessionId);
        }

        if (before.ViewedAt is { } viewed && viewed >= authoritativeIdle)
        {
            // No write: OpenCode already reports this completion viewed. The
            // exact authoritative idle is still returned so callers can retain
            // it as a local acknowledgement; a later truncated poll that
            // resurrects the stale unread row must not lose this state. The
            // writer is deliberately not called for AlreadyRead.
            return new SessionMarkReadResult(
                SessionMarkReadStatus.AlreadyRead,
                "This completion is already marked read.",
                sessionId,
                authoritativeIdle);
        }

        try
        {
            var writer = _writerFactory();
            await writer
                .WriteAsync(sessionId, authoritativeIdle.ToUnixTimeMilliseconds(), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _log?.Invoke("Mark read write failed: " + DiagnosticsRedaction.SafeException(exception));
            return new SessionMarkReadResult(
                SessionMarkReadStatus.WriteFailed,
                "OpenCode did not accept the mark-read request. The completion remains unread.",
                sessionId);
        }

        OpenCodeSessionSummary after;
        try
        {
            after = await ReadSessionAsync(sessionId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _log?.Invoke("Mark read verification failed: " + DiagnosticsRedaction.SafeException(exception));
            return new SessionMarkReadResult(
                SessionMarkReadStatus.VerificationFailed,
                "OpenCode did not confirm the viewed state change. The completion remains unread.",
                sessionId,
                authoritativeIdle);
        }

        if (after.ViewedAt is not { } viewedAfter || viewedAfter < authoritativeIdle)
        {
            return new SessionMarkReadResult(
                SessionMarkReadStatus.VerificationFailed,
                "OpenCode did not confirm the viewed state change. The completion remains unread.",
                sessionId,
                authoritativeIdle);
        }

        if (after.IdleAt is { } newerIdle && newerIdle > authoritativeIdle)
        {
            return new SessionMarkReadResult(
                SessionMarkReadStatus.MarkedWithNewerActivity,
                "Marked the earlier completion read. A newer completion is still unread.",
                sessionId,
                authoritativeIdle,
                newerIdle);
        }

        if (after.BusyAt is { } newerBusy && newerBusy > authoritativeIdle)
        {
            return new SessionMarkReadResult(
                SessionMarkReadStatus.MarkedWithNewerActivity,
                "Marked the earlier completion read. A newer execution is still running.",
                sessionId,
                authoritativeIdle);
        }

        return new SessionMarkReadResult(
            SessionMarkReadStatus.Marked,
            "Marked read in OpenCode.",
            sessionId,
            authoritativeIdle);
    }

    private async Task<OpenCodeSessionSummary> ReadSessionAsync(
        string sessionId,
        CancellationToken cancellationToken)
    {
        var reader = _readerFactory();
        var json = await reader
            .RunAsync("/api/session/" + Uri.EscapeDataString(sessionId), cancellationToken)
            .ConfigureAwait(false);

        var summary = OpenCodeSnapshotMapper
            .ReadSessionSummaries(json)
            .FirstOrDefault(candidate => string.Equals(candidate.Id, sessionId, StringComparison.Ordinal));

        return summary
            ?? throw new InvalidDataException("The OpenCode session response did not contain the requested session.");
    }
}
