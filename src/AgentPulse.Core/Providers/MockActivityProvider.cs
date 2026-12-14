using AgentPulse.Core.Models;
using AgentPulse.Core.Settings;

namespace AgentPulse.Core.Providers;

/// <summary>
/// Deterministic, credential-free data for design reviews, tests and the first
/// run of the widget. It never reads the machine or contacts OpenCode.
/// </summary>
public sealed class MockActivityProvider : ActivityProviderBase
{
    private static readonly AgentSnapshotCoverage MockCoverage = new()
    {
        SessionScope = CoverageScope.Global,
        SessionsComplete = true,
        SessionPages = 1,
        SessionPageSize = 0,
        SessionsFetched = 0,
        LiveStatusAvailable = true,
        AttentionScope = CoverageScope.Global,
        AttentionLocations = Array.Empty<string>(),
    };

    private static readonly MockScenario[] AutoSequence =
    {
        MockScenario.Empty,
        MockScenario.SingleRunning,
        MockScenario.MultipleRunning,
        MockScenario.ParentChild,
        MockScenario.Attention,
        MockScenario.Failed,
        MockScenario.Completed,
        MockScenario.Offline,
        MockScenario.Stale,
    };

    private readonly MockScenario _scenario;
    private int _autoIndex = -1;

    public MockActivityProvider(
        TimeSpan? interval = null,
        Action<string>? log = null,
        MockScenario scenario = MockScenario.ParentChild)
        : base(interval ?? TimeSpan.FromSeconds(30), "Mock data", log)
    {
        _scenario = scenario;
    }

    protected override Task<AgentSnapshot> FetchAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var scenario = _scenario == MockScenario.Auto ? NextAutoScenario() : _scenario;
        return Task.FromResult(Build(scenario, now));
    }

    private MockScenario NextAutoScenario()
    {
        _autoIndex = (_autoIndex + 1) % AutoSequence.Length;
        return AutoSequence[_autoIndex];
    }

    private AgentSnapshot Build(MockScenario scenario, DateTimeOffset now) => scenario switch
    {
        MockScenario.Empty => Snapshot(Array.Empty<AgentSession>(), now),
        MockScenario.SingleRunning => Snapshot(new[]
        {
            Session("mock-single", null, "Single agent", "AgentPulse", AgentStatus.Running, now.AddMinutes(-1)),
        }, now),
        MockScenario.MultipleRunning => Snapshot(new[]
        {
            Session("mock-multi-a", null, "Agent Pulse research", "AgentPulse", AgentStatus.Running, now.AddMinutes(-2)),
            Session("mock-multi-b", null, "WidBar layout check", "WidBar", AgentStatus.Running, now.AddMinutes(-1)),
            Session("mock-multi-c", null, "Legacy migration", "Legacy", AgentStatus.Running, now.AddSeconds(-30)),
        }, now),
        MockScenario.ParentChild => Snapshot(new[]
        {
            Session("mock-tree-root", null, "Agent Pulse MVP", "AgentPulse", AgentStatus.Running, now.AddMinutes(-3)),
            Session("mock-tree-run", "mock-tree-root", "State transition tests", "AgentPulse", AgentStatus.Running, now.AddMinutes(-1)),
            Session("mock-tree-idle", "mock-tree-root", "Historical cleanup", "Legacy", AgentStatus.Idle, now.AddMinutes(-20)),
        }, now),
        MockScenario.Attention => Snapshot(new[]
        {
            Session("mock-attn-root", null, "Agent Pulse review", "AgentPulse", AgentStatus.Running, now.AddMinutes(-2)),
            Session(
                "mock-attn-child",
                "mock-attn-root",
                "Permission review",
                "AgentPulse",
                AgentStatus.AwaitingAttention,
                now.AddSeconds(-25),
                pending: PendingInputKind.Question),
        }, now),
        MockScenario.Failed => Snapshot(new[]
        {
            Session("mock-failed-root", null, "Failed migration", "Legacy", AgentStatus.Failed, now.AddMinutes(-5)),
            Session("mock-failed-child", "mock-failed-root", "Cleanup task", "Legacy", AgentStatus.Idle, now.AddMinutes(-6)),
        }, now),
        MockScenario.Completed => Snapshot(new[]
        {
            Session(
                "mock-completed-root",
                null,
                "Completed review",
                "AgentPulse",
                AgentStatus.Completed,
                now.AddMinutes(-15),
                completedAt: now.AddMinutes(-15)),
            Session(
                "mock-completed-child",
                "mock-completed-root",
                "Completed tests",
                "AgentPulse",
                AgentStatus.Completed,
                now.AddMinutes(-14),
                completedAt: now.AddMinutes(-14)),
        }, now),
        MockScenario.Offline => new AgentSnapshot
        {
            Sessions = Array.Empty<AgentSession>(),
            Connection = ConnectionState.Disconnected,
            ObservedAt = now,
            Source = Source,
            Detail = "Mock offline scenario",
            Coverage = new AgentSnapshotCoverage
            {
                SessionScope = CoverageScope.Unknown,
                SessionsComplete = false,
                LiveStatusAvailable = false,
                AttentionScope = CoverageScope.Unknown,
                AttentionFailed = true,
            },
        },
        MockScenario.Stale => new AgentSnapshot
        {
            Sessions = new[]
            {
                Session("mock-stale-root", null, "Stale session", "AgentPulse", AgentStatus.Running, now.AddMinutes(-12)),
                Session(
                    "mock-stale-child",
                    "mock-stale-root",
                    "Stale subagent",
                    "AgentPulse",
                    AgentStatus.AwaitingAttention,
                    now.AddMinutes(-11),
                    pending: PendingInputKind.Permission),
            },
            Connection = ConnectionState.Connected,
            ObservedAt = now.AddMinutes(-10),
            LastSuccessAt = now.AddMinutes(-10),
            Source = Source,
            Coverage = MockCoverage,
        },
        _ => Snapshot(Array.Empty<AgentSession>(), now),
    };

    private AgentSnapshot Snapshot(IReadOnlyList<AgentSession> sessions, DateTimeOffset observedAt) => new()
    {
        Sessions = sessions,
        Connection = ConnectionState.Connected,
        ObservedAt = observedAt,
        LastSuccessAt = observedAt,
        Source = Source,
        Coverage = MockCoverage with { SessionsFetched = sessions.Count },
    };

    private static AgentSession Session(
        string id,
        string? parentId,
        string title,
        string project,
        AgentStatus status,
        DateTimeOffset lastActivity,
        PendingInputKind pending = PendingInputKind.None,
        DateTimeOffset? completedAt = null) => new()
    {
        Id = id,
        ParentId = parentId,
        Title = title,
        ProjectName = project,
        ProjectPath = $@"C:\synthetic\{project}",
        Status = status,
        LastActivity = lastActivity,
        PendingInput = pending,
        PendingRequests = pending == PendingInputKind.None
            ? Array.Empty<PendingRequest>()
            : new[] { new PendingRequest($"mock:{id}:{pending}", pending) },
        PendingVerified = true,
        AttentionState = pending == PendingInputKind.None
            ? AttentionVerification.VerifiedClear
            : AttentionVerification.VerifiedPending,
        IdleAt = status is AgentStatus.Completed or AgentStatus.Failed ? completedAt ?? lastActivity : null,
        ViewedAt = status == AgentStatus.Completed ? completedAt ?? lastActivity : null,
        BusyAt = status == AgentStatus.Running ? lastActivity : null,
        Outcome = status switch
        {
            AgentStatus.Completed => "succeeded",
            AgentStatus.Failed => "failed",
            _ => null,
        },
        CompletedAt = completedAt,
    };
}
