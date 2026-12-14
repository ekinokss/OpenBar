using System.Text.Json;
using AgentPulse.Core.Providers.OpenCode;
using AgentPulse.Core.State;

namespace AgentPulse.Core.Tests;

public sealed class UnreadDiscoveryServiceTests
{
    private static readonly DateTimeOffset Now =
        DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);

    [Fact]
    public async Task DiscoversCandidatesBeyondTheNormalThreePageWindow()
    {
        var runner = new FakeRunner();
        runner.Pages.Enqueue(Page("a", "next-1"));
        runner.Pages.Enqueue(Page("b", "next-2"));
        runner.Pages.Enqueue(Page("c", "next-3"));
        runner.Pages.Enqueue(Page("d", null));
        runner.Sessions["a"] = Session("a", Now.AddMinutes(-1));
        runner.Sessions["b"] = Session("b", Now.AddMinutes(-2));
        runner.Sessions["c"] = Session("c", Now.AddMinutes(-3));
        runner.Sessions["d"] = Session("d", Now.AddMinutes(-4));
        runner.Active = "{}";

        var service = new OpenCodeUnreadDiscoveryService(
            () => runner,
            maxPages: 50,
            maxSessions: 5000,
            timeBudget: TimeSpan.FromSeconds(30));

        var result = await service.DiscoverAsync();

        Assert.True(result.Succeeded);
        Assert.True(result.IsComplete);
        Assert.Equal(4, result.PagesScanned);
        Assert.Equal(4, result.Candidates.Count);
        Assert.Contains(result.Candidates, candidate => candidate.SessionId == "d");
        Assert.Equal(1, result.Projects); // all synthetic paths share one project
    }

    [Fact]
    public async Task DeduplicatesSessionIdsAcrossPages()
    {
        var runner = new FakeRunner();
        runner.Pages.Enqueue(Page("same", "next"));
        runner.Pages.Enqueue(Page("same", null));
        runner.Sessions["same"] = Session("same", Now.AddMinutes(-1));

        var result = await new OpenCodeUnreadDiscoveryService(() => runner)
            .DiscoverAsync();

        Assert.Single(result.Candidates);
        Assert.Equal(2, result.PagesScanned);
        Assert.True(result.IsComplete);
    }

    [Fact]
    public async Task PageLimitProducesPartialCoverage()
    {
        var runner = new FakeRunner();
        runner.Pages.Enqueue(Page("a", "next-1"));
        runner.Pages.Enqueue(Page("b", "next-2"));
        runner.Pages.Enqueue(Page("c", null));
        runner.Sessions["a"] = Session("a", Now.AddMinutes(-1));
        runner.Sessions["b"] = Session("b", Now.AddMinutes(-2));
        runner.Sessions["c"] = Session("c", Now.AddMinutes(-3));

        var result = await new OpenCodeUnreadDiscoveryService(
                () => runner,
                maxPages: 2)
            .DiscoverAsync();

        Assert.True(result.Succeeded);
        Assert.False(result.IsComplete);
        Assert.Equal(2, result.PagesScanned);
        Assert.Equal(2, result.Candidates.Count);
        Assert.Contains("page limit", result.StopReason);
    }

    [Fact]
    public async Task CursorLoopIsFlaggedIncomplete()
    {
        var runner = new FakeRunner();
        runner.Pages.Enqueue(Page("a", "loop"));
        runner.Pages.Enqueue(Page("b", "loop"));
        runner.Sessions["a"] = Session("a", Now.AddMinutes(-1));
        runner.Sessions["b"] = Session("b", Now.AddMinutes(-2));

        var result = await new OpenCodeUnreadDiscoveryService(() => runner)
            .DiscoverAsync();

        Assert.False(result.IsComplete);
        Assert.Equal("cursor loop", result.StopReason);
        Assert.Equal(2, result.Candidates.Count);
    }

    [Fact]
    public async Task SessionLimitProducesPartialCoverage()
    {
        var runner = new FakeRunner();
        runner.Pages.Enqueue(Page("a", "next"));
        runner.Pages.Enqueue(Page("b", null));
        runner.Sessions["a"] = Session("a", Now.AddMinutes(-1));
        runner.Sessions["b"] = Session("b", Now.AddMinutes(-2));

        var result = await new OpenCodeUnreadDiscoveryService(
                () => runner,
                maxSessions: 1)
            .DiscoverAsync();

        Assert.False(result.IsComplete);
        Assert.Contains("session limit", result.StopReason);
        Assert.Single(result.Candidates);
    }

    [Fact]
    public async Task ExcludesIneligibleSessionsAndKeepsEligibleRoots()
    {
        var runner = new FakeRunner();
        runner.Pages.Enqueue(Page(
            "eligible",
            "active",
            "archived",
            "failed",
            "viewed",
            "subagent",
            "busy",
            "null-idle",
            null));
        runner.Sessions["eligible"] = Session("eligible", Now.AddMinutes(-1));
        runner.Sessions["active"] = Session("active", Now.AddMinutes(-2));
        runner.Sessions["archived"] = Session("archived", Now.AddMinutes(-3), archived: true);
        runner.Sessions["failed"] = Session("failed", Now.AddMinutes(-4), outcome: "failed");
        runner.Sessions["viewed"] = Session("viewed", Now.AddMinutes(-5), viewed: Now.AddMinutes(-5));
        runner.Sessions["subagent"] = Session("subagent", Now.AddMinutes(-6), parent: "eligible");
        runner.Sessions["busy"] = Session("busy", Now.AddMinutes(-7), busy: Now.AddMinutes(-6));
        runner.Sessions["null-idle"] = Session("null-idle", null);
        runner.Active = "{\"data\":{\"active\":true}}";

        var result = await new OpenCodeUnreadDiscoveryService(() => runner)
            .DiscoverAsync();

        Assert.Single(result.Candidates);
        Assert.Equal("eligible", result.Candidates[0].SessionId);
        Assert.True(result.ActiveStatusAvailable);
    }

    [Fact]
    public async Task CountsDistinctProjects()
    {
        var runner = new FakeRunner();
        runner.Pages.Enqueue(Page("a", "b", "c", null));
        runner.Sessions["a"] = Session("a", Now.AddMinutes(-1), path: @"C:\work\Alpha");
        runner.Sessions["b"] = Session("b", Now.AddMinutes(-2), path: @"C:\work\Beta");
        runner.Sessions["c"] = Session("c", Now.AddMinutes(-3), path: @"C:\work\Alpha");

        var result = await new OpenCodeUnreadDiscoveryService(() => runner)
            .DiscoverAsync();

        Assert.Equal(3, result.Candidates.Count);
        Assert.Equal(2, result.Projects);
    }

    [Fact]
    public async Task FirstPageFailureReportsNoDiscovery()
    {
        var runner = new FakeRunner { ThrowOnPage = 1 };
        var result = await new OpenCodeUnreadDiscoveryService(() => runner)
            .DiscoverAsync();

        Assert.False(result.Succeeded);
        Assert.Empty(result.Candidates);
        Assert.Contains("could not be read", result.Error);
    }

    [Fact]
    public async Task LaterPageFailurePreservesDiscoveredCandidatesAsPartial()
    {
        var runner = new FakeRunner { ThrowOnPage = 2 };
        runner.Pages.Enqueue(Page("a", "next"));
        runner.Sessions["a"] = Session("a", Now.AddMinutes(-1));

        var result = await new OpenCodeUnreadDiscoveryService(() => runner)
            .DiscoverAsync();

        Assert.True(result.Succeeded);
        Assert.False(result.IsComplete);
        Assert.Single(result.Candidates);
        Assert.Equal("page read failed", result.StopReason);
    }

    [Fact]
    public async Task ActiveStatusFailureStillDiscoversWithQualification()
    {
        var runner = new FakeRunner { ThrowOnActive = true };
        runner.Pages.Enqueue(Page("a", null));
        runner.Sessions["a"] = Session("a", Now.AddMinutes(-1));

        var result = await new OpenCodeUnreadDiscoveryService(() => runner)
            .DiscoverAsync();

        Assert.True(result.Succeeded);
        Assert.Single(result.Candidates);
        Assert.False(result.ActiveStatusAvailable);
    }

    [Fact]
    public async Task UsesGlobalPaginationEndpoints()
    {
        var runner = new FakeRunner();
        runner.Pages.Enqueue(Page("a", "next-cursor"));
        runner.Pages.Enqueue(Page("b", null));
        runner.Sessions["a"] = Session("a", Now.AddMinutes(-1));
        runner.Sessions["b"] = Session("b", Now.AddMinutes(-2));

        await new OpenCodeUnreadDiscoveryService(() => runner).DiscoverAsync();

        Assert.Equal("/api/session/active", runner.Endpoints[0]);
        Assert.Contains("/api/session?limit=100", runner.Endpoints);
        Assert.Contains("/api/session?limit=100&cursor=next-cursor", runner.Endpoints);
    }

    private static string Page(params string?[] values)
    {
        var ids = values.Take(values.Length - 1).Where(value => value is not null).Cast<string>().ToArray();
        var next = values[^1];
        return JsonSerializer.Serialize(new
        {
            data = ids.Select(_ => new { id = _ }).ToArray(),
            cursor = next is null ? null : new { next },
        });
    }

    private static Dictionary<string, object?> Session(
        string id,
        DateTimeOffset? idle,
        string? parent = null,
        bool archived = false,
        string outcome = "succeeded",
        DateTimeOffset? viewed = null,
        DateTimeOffset? busy = null,
        string? path = @"C:\work\Alpha")
    {
        return new Dictionary<string, object?>
        {
            ["id"] = id,
            ["parentID"] = parent,
            ["title"] = id,
            ["outcome"] = outcome,
            ["time"] = new Dictionary<string, object?>
            {
                ["idle"] = idle?.ToUnixTimeMilliseconds(),
                ["viewed"] = viewed?.ToUnixTimeMilliseconds(),
                ["busy"] = busy?.ToUnixTimeMilliseconds(),
                ["archived"] = archived ? 1L : null,
            },
            ["location"] = new Dictionary<string, object?> { ["directory"] = path },
        };
    }

    private sealed class FakeRunner : IOpenCodeCommandRunner
    {
        public Queue<string> Pages { get; } = new();

        public Dictionary<string, Dictionary<string, object?>> Sessions { get; } =
            new(StringComparer.Ordinal);

        public List<string> Endpoints { get; } = new();

        public string Active { get; set; } = "{\"data\":{}}";

        public bool ThrowOnActive { get; set; }

        public int ThrowOnPage { get; set; }

        private int _page;

        public Task<string> RunAsync(string endpoint, CancellationToken cancellationToken)
        {
            Endpoints.Add(endpoint);
            if (endpoint == "/api/session/active")
            {
                if (ThrowOnActive)
                {
                    throw new TimeoutException("active unavailable");
                }

                return Task.FromResult(Active);
            }

            _page++;
            if (ThrowOnPage > 0 && _page == ThrowOnPage)
            {
                throw new TimeoutException("page unavailable");
            }

            var page = Pages.Count > 0 ? Pages.Dequeue() : "{\"data\":[]}";
            var ids = JsonDocument.Parse(page).RootElement.GetProperty("data")
                .EnumerateArray()
                .Select(item => item.GetProperty("id").GetString()!)
                .ToArray();
            var next = JsonDocument.Parse(page).RootElement.TryGetProperty("cursor", out var cursor)
                && cursor.ValueKind == JsonValueKind.Object
                && cursor.TryGetProperty("next", out var nextElement)
                ? nextElement.GetString()
                : null;

            var sessions = ids
                .Where(Sessions.ContainsKey)
                .Select(id => Sessions[id])
                .ToArray();
            return Task.FromResult(JsonSerializer.Serialize(new
            {
                data = sessions,
                cursor = next is null ? null : new { next },
            }));
        }
    }
}
