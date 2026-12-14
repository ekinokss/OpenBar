using AgentPulse.Core.Models;
using AgentPulse.Core.Providers.OpenCode;

namespace AgentPulse.Core.Tests;

public sealed class MapperTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);

    private static OpenCodeMapContext Context(
        OpenCodeAttentionQueryResult? attention = null,
        bool liveStatusAvailable = true,
        bool complete = true,
        bool truncated = false,
        int pages = 1,
        IReadOnlyList<AgentSession>? carried = null) => new()
    {
        Now = Now,
        LiveStatusAvailable = liveStatusAvailable,
        ServiceVersion = "2.2.7",
        SessionsComplete = complete,
        SessionsTruncated = truncated,
        SessionPages = pages,
        SessionPageSize = 100,
        Attention = attention ?? AttentionResult(),
        CarriedSessions = carried ?? Array.Empty<AgentSession>(),
    };

    private static OpenCodeAttentionQueryResult AttentionResult(
        IReadOnlyDictionary<string, PendingInputKind>? pending = null,
        int candidates = 0,
        int failed = 0,
        int skipped = 0,
        int projects = 0,
        int pendingProjects = 0,
        bool permissionAvailable = true,
        bool formAvailable = true,
        bool totalFailure = false)
    {
        pending ??= new Dictionary<string, PendingInputKind>(StringComparer.Ordinal);
        var checkedCount = Math.Max(0, candidates - failed - skipped);
        return new OpenCodeAttentionQueryResult(
            CoverageScope.PerSession,
            pending,
            candidates,
            checkedCount,
            failed,
            skipped,
            0,
            projects,
            pendingProjects,
            permissionAvailable,
            formAvailable,
            totalFailure);
    }

    [Fact]
    public void MapsMetadataAttentionAndCoverage()
    {
        var attention = AttentionResult(
            new Dictionary<string, PendingInputKind>(StringComparer.Ordinal)
            {
                ["ses_child"] = PendingInputKind.Question,
            },
            candidates: 3,
            projects: 2,
            pendingProjects: 1);

        var snapshot = OpenCodeSnapshotMapper.Map(
            new[] { SampleData.SessionsJson },
            SampleData.ActiveJson,
            Context(attention));

        Assert.Equal(ConnectionState.Connected, snapshot.Connection);
        Assert.Equal("OpenCode CLI", snapshot.Source);
        Assert.Equal(Now, snapshot.LastSuccessAt);
        Assert.Equal(4, snapshot.Sessions.Count);
        Assert.True(snapshot.AttentionAvailable);
        Assert.Equal(CoverageScope.PerSession, snapshot.Coverage.AttentionScope);
        Assert.False(snapshot.Coverage.AttentionPartial);
        Assert.Equal(3, snapshot.Coverage.AttentionCandidates);
        Assert.Equal(3, snapshot.Coverage.AttentionChecked);
        Assert.Equal(1, snapshot.Coverage.AttentionPending);
        Assert.Equal(2, snapshot.Coverage.AttentionProjects);
        Assert.Equal(1, snapshot.Coverage.AttentionPendingProjects);
        Assert.True(snapshot.Coverage.SessionsComplete);
        Assert.False(snapshot.Coverage.SessionsTruncated);
        Assert.Equal("2.2.7", snapshot.Coverage.ServiceVersion);

        var root = Assert.Single(snapshot.Sessions, session => session.Id == "ses_root");
        Assert.Equal(AgentStatus.Running, root.Status);
        Assert.Equal("AgentPulse", root.ProjectName);
        Assert.Equal(@"C:\synthetic\AgentPulse", root.ProjectPath);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1794476400000), root.LastActivity);

        var child = Assert.Single(snapshot.Sessions, session => session.Id == "ses_child");
        Assert.Equal(AgentStatus.AwaitingAttention, child.Status);
        Assert.Equal(PendingInputKind.Question, child.PendingInput);
        Assert.Equal("ses_root", child.ParentId);
        Assert.DoesNotContain('\n', child.Title);

        var failed = Assert.Single(snapshot.Sessions, session => session.Id == "ses_failed");
        Assert.Equal(AgentStatus.Failed, failed.Status);

        var archived = Assert.Single(snapshot.Sessions, session => session.Id == "ses_archived");
        Assert.True(archived.IsArchived);
    }

    [Fact]
    public void SucceededInactiveSessionIsCompletedWithApproximateTimestamp()
    {
        var snapshot = OpenCodeSnapshotMapper.Map(
            new[] { SampleData.CompletedSessionsJson },
            "{\"data\":{}}",
            Context());

        var done = Assert.Single(snapshot.Sessions);
        Assert.Equal(AgentStatus.Completed, done.Status);
        Assert.NotNull(done.CompletedAt);
        Assert.Equal(done.LastActivity, done.CompletedAt);
        Assert.Equal(PendingInputKind.None, done.PendingInput);
    }

    [Fact]
    public void MissingAttentionQueryFallsBackToRunningAndMarksUnavailable()
    {
        var attention = AttentionResult(
            candidates: 2,
            failed: 2,
            permissionAvailable: false,
            formAvailable: false,
            totalFailure: true);

        var snapshot = OpenCodeSnapshotMapper.Map(
            new[] { SampleData.SessionsJson },
            SampleData.ActiveJson,
            Context(attention));

        var child = Assert.Single(snapshot.Sessions, session => session.Id == "ses_child");
        Assert.Equal(AgentStatus.Running, child.Status);
        Assert.False(snapshot.AttentionAvailable);
        Assert.True(snapshot.Coverage.AttentionFailed);
        Assert.True(snapshot.Coverage.AttentionPartial);
        Assert.Equal(2, snapshot.Coverage.AttentionFailedSessions);
    }

    [Fact]
    public void MissingLiveStatusMapsUnfinishedSessionsToUnknown()
    {
        var snapshot = OpenCodeSnapshotMapper.Map(
            new[] { SampleData.SessionsJson },
            activeJson: null,
            Context(liveStatusAvailable: false));

        var root = Assert.Single(snapshot.Sessions, session => session.Id == "ses_root");
        Assert.Equal(AgentStatus.Completed, root.Status);

        var child = Assert.Single(snapshot.Sessions, session => session.Id == "ses_child");
        Assert.Equal(AgentStatus.Unknown, child.Status);

        Assert.False(snapshot.Coverage.LiveStatusAvailable);
        Assert.Contains("Live session status unavailable", snapshot.Detail);
    }

    [Fact]
    public void TruncatedEnumerationIsExplicit()
    {
        var snapshot = OpenCodeSnapshotMapper.Map(
            new[] { SampleData.PageWithCursorJson },
            SampleData.ActiveJson,
            Context(complete: false, truncated: true, pages: 3));

        Assert.False(snapshot.Coverage.SessionsComplete);
        Assert.True(snapshot.Coverage.SessionsTruncated);
        Assert.Equal(3, snapshot.Coverage.SessionPages);
        Assert.Contains("Showing newest 1 sessions", snapshot.Detail);
    }

    [Fact]
    public void CarriedPendingSessionKeepsMetadataOutsideTheWindow()
    {
        var carried = new AgentSession
        {
            Id = "ses_carried",
            Title = "Carried waiting session",
            ProjectName = "OtherProject",
            ProjectPath = @"C:\synthetic\OtherProject",
            Status = AgentStatus.AwaitingAttention,
            PendingInput = PendingInputKind.Permission,
            LastActivity = Now.AddHours(-2),
        };
        var attention = AttentionResult(
            new Dictionary<string, PendingInputKind>(StringComparer.Ordinal)
            {
                ["ses_carried"] = PendingInputKind.Permission,
            },
            candidates: 1,
            projects: 1,
            pendingProjects: 1);

        var snapshot = OpenCodeSnapshotMapper.Map(
            new[] { SampleData.CompletedSessionsJson },
            SampleData.ActiveJson,
            Context(attention, carried: new[] { carried }));

        var session = Assert.Single(snapshot.Sessions, item => item.Id == "ses_carried");
        Assert.Equal(AgentStatus.AwaitingAttention, session.Status);
        Assert.Equal(PendingInputKind.Permission, session.PendingInput);
        Assert.Equal("OtherProject", session.ProjectName);
    }

    [Fact]
    public void ActiveIdWithoutDetailBecomesAnActivePlaceholder()
    {
        var snapshot = OpenCodeSnapshotMapper.Map(
            new[] { SampleData.CompletedSessionsJson },
            SampleData.OutsideActiveJson,
            Context());

        var active = Assert.Single(snapshot.Sessions, session => session.Id == "ses_outside");
        Assert.Equal(AgentStatus.Running, active.Status);
        Assert.Equal("Active session", active.Title);
    }

    [Fact]
    public void MalformedSessionsJsonThrowsSafeInvalidData()
    {
        var exception = Assert.Throws<InvalidDataException>(() =>
            OpenCodeSnapshotMapper.Map(new[] { "{ \"data\": [ }" }, SampleData.ActiveJson, Context()));

        Assert.DoesNotContain("data", exception.Message);
        Assert.Contains("session response", exception.Message);
    }

    [Fact]
    public void MalformedActiveJsonThrowsSafeInvalidData()
    {
        Assert.Throws<InvalidDataException>(() =>
            OpenCodeSnapshotMapper.Map(new[] { SampleData.SessionsJson }, "{ bad", Context()));
    }

    [Fact]
    public void MapsNativeUnreadWatermarksWithoutUsingUpdatedAsIdle()
    {
        var snapshot = OpenCodeSnapshotMapper.Map(
            new[] { SampleData.UnreadSessionsJson },
            "{\"data\":{}}",
            Context());

        var unread = Assert.Single(snapshot.Sessions);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1794476400000), unread.IdleAt);
        Assert.Null(unread.ViewedAt);
        Assert.Equal("succeeded", unread.Outcome);
        Assert.True(unread.IsUnread);
        Assert.True(unread.IsUnreadSuccess);
        Assert.Equal(unread.IdleAt, unread.CompletedAt);

        var page = OpenCodeSnapshotMapper.Map(
            new[] { SampleData.SessionsJson },
            "{\"data\":{}}",
            Context());
        var root = Assert.Single(page.Sessions, session => session.Id == "ses_root");
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1794476400000), root.IdleAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1794476300000), root.ViewedAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1794476300000), root.BusyAt);
        Assert.True(root.IsUnread);
        Assert.False(root.HasNewerExecution);
    }

    [Fact]
    public void ReadsStableRequestIdsWithoutRetainingContent()
    {
        var permission = Assert.Single(OpenCodeSnapshotMapper.ReadPendingPermissionRequests(SampleData.PermissionPendingJson));
        Assert.Equal("perm_1", permission.Id);
        Assert.Equal(PendingInputKind.Permission, permission.Kind);

        var question = Assert.Single(OpenCodeSnapshotMapper.ReadPendingFormRequests(SampleData.QuestionFormJson));
        Assert.Equal("frm_1", question.Id);
        Assert.Equal(PendingInputKind.Question, question.Kind);

        var form = Assert.Single(OpenCodeSnapshotMapper.ReadPendingFormRequests(SampleData.OtherFormJson));
        Assert.Equal("frm_2", form.Id);
        Assert.Equal(PendingInputKind.Form, form.Kind);

        Assert.Empty(OpenCodeSnapshotMapper.ReadPendingFormRequests(SampleData.EmptyFormJson));
        Assert.Empty(OpenCodeSnapshotMapper.ReadPendingPermissionRequests(SampleData.EmptyPermissionsJson));
    }

    [Fact]
    public void MappedAttentionRetainsRequestIdentityAndVerification()
    {
        var attention = AttentionResult(
            new Dictionary<string, PendingInputKind>(StringComparer.Ordinal)
            {
                ["ses_child"] = PendingInputKind.Question,
            },
            candidates: 1,
            projects: 1,
            pendingProjects: 1) with
        {
            Requests = new Dictionary<string, IReadOnlyList<PendingRequest>>(StringComparer.Ordinal)
            {
                ["ses_child"] = new[] { new PendingRequest("frm_1", PendingInputKind.Question) },
            },
            VerifiedSessionIds = new HashSet<string>(StringComparer.Ordinal) { "ses_child" },
        };

        var snapshot = OpenCodeSnapshotMapper.Map(
            new[] { SampleData.SessionsJson },
            SampleData.ActiveJson,
            Context(attention));

        var child = Assert.Single(snapshot.Sessions, session => session.Id == "ses_child");
        Assert.Equal("frm_1", Assert.Single(child.PendingRequests).Id);
        Assert.Equal(PendingInputKind.Question, child.PendingInput);
        Assert.True(child.PendingVerified);
    }

    [Fact]
    public void ReadsCursorLocationVersionAndPendingKinds()
    {
        Assert.Equal("cursor+/=", OpenCodeSnapshotMapper.ReadNextCursor(SampleData.PageOneJson));
        Assert.Null(OpenCodeSnapshotMapper.ReadNextCursor(SampleData.PageTwoJson));
        Assert.Null(OpenCodeSnapshotMapper.ReadNextCursor("{\"data\":[]}"));

        Assert.Equal(@"C:\synthetic\AgentPulse", OpenCodeSnapshotMapper.ReadPermissionLocation(SampleData.PermissionsJson));
        Assert.Null(OpenCodeSnapshotMapper.ReadPermissionLocation("{\"data\":[]}"));

        Assert.Equal("2.2.7", OpenCodeSnapshotMapper.ReadServiceVersion(SampleData.InfoJson));

        Assert.False(OpenCodeSnapshotMapper.ReadPendingPermission(SampleData.EmptyPermissionsJson));
        Assert.True(OpenCodeSnapshotMapper.ReadPendingPermission(SampleData.PermissionPendingJson));
        Assert.Equal(PendingInputKind.None, OpenCodeSnapshotMapper.ReadPendingFormKind(SampleData.EmptyFormJson));
        Assert.Equal(PendingInputKind.Question, OpenCodeSnapshotMapper.ReadPendingFormKind(SampleData.QuestionFormJson));
        Assert.Equal(PendingInputKind.Form, OpenCodeSnapshotMapper.ReadPendingFormKind(SampleData.OtherFormJson));

        var summaries = OpenCodeSnapshotMapper.ReadSessionSummaries(SampleData.SessionsJson);
        Assert.Equal(4, summaries.Count);
        Assert.Contains(summaries, summary => summary.Id == "ses_child" && summary.ParentId == "ses_root");
    }
}
