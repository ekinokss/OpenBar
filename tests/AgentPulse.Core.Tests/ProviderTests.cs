using System.Collections.Concurrent;
using AgentPulse.Core.Models;
using AgentPulse.Core.Providers;
using AgentPulse.Core.Providers.OpenCode;

namespace AgentPulse.Core.Tests;

public sealed class ProviderTests
{
    [Fact]
    public async Task LiveProviderReadsSessionsActiveAndPerSessionAttention()
    {
        var runner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.SessionsJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
            [OpenCodeCliProvider.ActiveEndpoint] = SampleData.ActiveJson,
            ["/api/session/ses_child/form"] = SampleData.QuestionFormJson,
        });

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);
        var snapshot = await provider.RefreshAsync();

        Assert.Equal(ConnectionState.Connected, snapshot.Connection);
        Assert.Equal(OpenCodeCliProvider.SessionsEndpoint, runner.Calls[0]);
        Assert.Equal(OpenCodeCliProvider.ActiveEndpoint, runner.Calls[1]);
        Assert.Equal(OpenCodeCliProvider.InfoEndpoint, runner.Calls[2]);
        Assert.DoesNotContain("/api/permission/request", runner.Calls);
        Assert.Contains("/api/session/ses_child/permission", runner.Calls);
        Assert.Contains("/api/session/ses_child/form", runner.Calls);

        Assert.Single(snapshot.Sessions, session => session.Status == AgentStatus.AwaitingAttention);
        Assert.Equal(PendingInputKind.Question,
            Assert.Single(snapshot.Sessions, session => session.Id == "ses_child").PendingInput);
        Assert.True(snapshot.Coverage.SessionsComplete);
        Assert.Equal("2.2.7", snapshot.Coverage.ServiceVersion);
        Assert.Equal(CoverageScope.PerSession, snapshot.Coverage.AttentionScope);
        Assert.Equal(1, snapshot.Coverage.AttentionPending);
        Assert.Equal(2, snapshot.Coverage.AttentionCandidates);
        Assert.Equal(2, snapshot.Coverage.AttentionChecked);
        Assert.False(snapshot.Coverage.AttentionPartial);
        Assert.Equal(1, snapshot.Coverage.AttentionProjects);
        Assert.Equal(1, snapshot.Coverage.AttentionPendingProjects);
    }

    [Fact]
    public async Task CursorPaginationStopsWhenTheCursorEnds()
    {
        var runner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.PageOneJson,
            [OpenCodeCliProvider.SessionsEndpointForCursor("cursor+/=")] = SampleData.PageTwoJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
            [OpenCodeCliProvider.ActiveEndpoint] = "{\"data\":{}}",
        });

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);
        var snapshot = await provider.RefreshAsync();

        Assert.Equal(2, runner.Calls.Count(call => call.StartsWith("/api/session?", StringComparison.Ordinal)));
        Assert.Equal(2, snapshot.Coverage.SessionPages);
        Assert.True(snapshot.Coverage.SessionsComplete);
        Assert.False(snapshot.Coverage.SessionsTruncated);
        Assert.Equal(2, snapshot.Sessions.Count);
    }

    [Fact]
    public async Task PageCapMarksEnumerationAsTruncated()
    {
        var runner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.PageWithCursorJson,
            [OpenCodeCliProvider.SessionsEndpointForCursor("still-more")] = SampleData.PageWithCursorJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
            [OpenCodeCliProvider.ActiveEndpoint] = SampleData.ActiveJson,
        });

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);
        var snapshot = await provider.RefreshAsync();

        Assert.Equal(3, runner.Calls.Count(call => call.StartsWith("/api/session?", StringComparison.Ordinal)));
        Assert.Equal(3, snapshot.Coverage.SessionPages);
        Assert.False(snapshot.Coverage.SessionsComplete);
        Assert.True(snapshot.Coverage.SessionsTruncated);
        Assert.Contains("Showing newest", snapshot.Detail);
    }

    [Fact]
    public async Task SessionFailureBecomesDisconnectedSnapshot()
    {
        var runner = Runner(new Dictionary<string, string>());
        runner.Failure = endpoint => endpoint == OpenCodeCliProvider.SessionsEndpoint
            ? new OpenCodeCliNotFoundException()
            : null;

        await using var provider = new OpenCodeCliProvider(TimeSpan.FromSeconds(30), runner);
        var snapshot = await provider.RefreshAsync();

        Assert.Equal(ConnectionState.Disconnected, snapshot.Connection);
        Assert.Contains(nameof(OpenCodeCliNotFoundException), snapshot.Detail);
        Assert.False(snapshot.AttentionAvailable);
        Assert.Null(snapshot.LastSuccessAt);
    }

    [Fact]
    public async Task AttentionEndpointFailureKeepsSessionsButMarksAttentionUnavailable()
    {
        var runner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.SessionsJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
            [OpenCodeCliProvider.ActiveEndpoint] = SampleData.ActiveJson,
        });
        runner.Failure = endpoint => endpoint.EndsWith("/permission", StringComparison.Ordinal)
            || endpoint.EndsWith("/form", StringComparison.Ordinal)
                ? new OpenCodeCommandException(endpoint, 2)
                : null;

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);
        var snapshot = await provider.RefreshAsync();

        Assert.Equal(ConnectionState.Connected, snapshot.Connection);
        Assert.False(snapshot.AttentionAvailable);
        Assert.True(snapshot.Coverage.AttentionFailed);
        Assert.Equal(0, snapshot.Coverage.AttentionChecked);
        Assert.True(snapshot.Coverage.AttentionFailedSessions > 0);
        Assert.DoesNotContain(snapshot.Sessions, session => session.Status == AgentStatus.AwaitingAttention);
    }

    [Fact]
    public async Task ActiveFailureKeepsSessionsAndMarksStatusUnknown()
    {
        var runner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.SessionsJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
        });
        runner.Failure = endpoint => endpoint == OpenCodeCliProvider.ActiveEndpoint
            ? new TimeoutException("active timeout")
            : null;

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);
        var snapshot = await provider.RefreshAsync();

        Assert.Equal(ConnectionState.Connected, snapshot.Connection);
        Assert.False(snapshot.Coverage.LiveStatusAvailable);
        Assert.Equal(AgentStatus.Completed, Assert.Single(snapshot.Sessions, s => s.Id == "ses_root").Status);
        Assert.Equal(AgentStatus.Unknown, Assert.Single(snapshot.Sessions, s => s.Id == "ses_child").Status);
        Assert.Contains("Live session status unavailable", snapshot.Detail);
    }

    [Fact]
    public async Task InfoFailureIsOptionalAndRetried()
    {
        var runner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.SessionsJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
            [OpenCodeCliProvider.ActiveEndpoint] = SampleData.ActiveJson,
        });

        var infoCalls = 0;
        runner.Failure = endpoint =>
        {
            if (endpoint != OpenCodeCliProvider.InfoEndpoint)
            {
                return null;
            }

            infoCalls++;
            return infoCalls == 1 ? new InvalidOperationException("info unavailable") : null;
        };

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);
        var first = await provider.RefreshAsync();
        Assert.Null(first.Coverage.ServiceVersion);

        var second = await provider.RefreshAsync();
        Assert.Equal("2.2.7", second.Coverage.ServiceVersion);
        Assert.True(infoCalls >= 2);
    }

    [Fact]
    public async Task KnownPendingIsRetainedThroughFailureAndRemovedOnResolution()
    {
        var childForm = "/api/session/ses_child/form";
        var runner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.SessionsJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
            [OpenCodeCliProvider.ActiveEndpoint] = SampleData.ActiveJson,
            [childForm] = SampleData.QuestionFormJson,
        });

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);
        var first = await provider.RefreshAsync();
        Assert.Equal(PendingInputKind.Question,
            Assert.Single(first.Sessions, session => session.Id == "ses_child").PendingInput);

        runner.Failure = endpoint => endpoint.EndsWith("/permission", StringComparison.Ordinal)
            || endpoint.EndsWith("/form", StringComparison.Ordinal)
                ? new OpenCodeCommandException(endpoint, 3)
                : null;
        var second = await provider.RefreshAsync();

        Assert.False(second.AttentionAvailable);
        Assert.Equal(PendingInputKind.Question,
            Assert.Single(second.Sessions, session => session.Id == "ses_child").PendingInput);

        runner.Failure = null;
        runner.SetResponse(childForm, SampleData.EmptyFormJson);
        var third = await provider.RefreshAsync();

        Assert.True(third.AttentionAvailable);
        Assert.DoesNotContain(third.Sessions, session => session.PendingInput != PendingInputKind.None);
    }

    [Fact]
    public async Task KnownPendingWithoutActiveMapIsCarriedForward()
    {
        var childForm = "/api/session/ses_child/form";
        var runner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.SessionsJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
            [OpenCodeCliProvider.ActiveEndpoint] = SampleData.ActiveJson,
            [childForm] = SampleData.QuestionFormJson,
        });

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);
        var first = await provider.RefreshAsync();
        Assert.Contains(first.Sessions, session => session.Id == "ses_child" && session.NeedsAttention);

        runner.SetResponse(OpenCodeCliProvider.SessionsEndpoint, SampleData.CompletedSessionsJson);
        runner.SetResponse(OpenCodeCliProvider.ActiveEndpoint, "{\"data\":{}}");
        var second = await provider.RefreshAsync();

        var carried = Assert.Single(second.Sessions, session => session.Id == "ses_child");
        Assert.Equal(AgentStatus.AwaitingAttention, carried.Status);
        Assert.Equal(PendingInputKind.Question, carried.PendingInput);
        Assert.Contains("/api/session/ses_child/form", runner.Calls);
    }

    [Fact]
    public async Task PartialAttentionFailureIsReportedHonestly()
    {
        var failingForm = "/api/session/ses_child/form";
        var runner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.SessionsJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
            [OpenCodeCliProvider.ActiveEndpoint] = SampleData.ActiveJson,
            [failingForm] = SampleData.QuestionFormJson,
        });
        runner.Failure = endpoint => endpoint == failingForm
            ? new OpenCodeCommandException(endpoint, 5)
            : null;

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);
        var snapshot = await provider.RefreshAsync();

        Assert.True(snapshot.AttentionAvailable);
        Assert.True(snapshot.Coverage.AttentionPartial);
        Assert.True(snapshot.Coverage.AttentionFailedSessions >= 1);
        Assert.True(snapshot.Coverage.AttentionChecked >= 1);
        Assert.Contains("Attention checks incomplete", snapshot.Detail);
    }

    [Fact]
    public async Task BoundedPollingDeduplicatesAndCapsCandidates()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var rows = string.Join(",", Enumerable.Range(0, 40).Select(index =>
            $"{{\"id\":\"ses_bulk_{index}\",\"title\":\"Bulk {index}\",\"time\":{{\"updated\":{now - index * 1000}}},\"location\":{{\"directory\":\"C:\\\\synthetic\\\\Bulk\"}},\"outcome\":\"succeeded\"}}"));
        var sessionsJson = "{\"data\":[" + rows + "]}";

        var runner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = sessionsJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
            [OpenCodeCliProvider.ActiveEndpoint] = "{\"data\":{}}",
        });

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);
        var snapshot = await provider.RefreshAsync();

        var attentionCalls = runner.Calls.Count(call =>
            call.EndsWith("/permission", StringComparison.Ordinal)
            || call.EndsWith("/form", StringComparison.Ordinal));
        // Inactive candidates are form-only. The bound still applies, but
        // no permission request may be issued without active-map admission.
        Assert.Equal(OpenCodeAttentionCandidateSelector.MaxCandidates, attentionCalls);
        Assert.DoesNotContain(runner.Calls, call => call.EndsWith("/permission", StringComparison.Ordinal));
        Assert.Equal(40, snapshot.Coverage.AttentionCandidates);
        Assert.Equal(OpenCodeAttentionCandidateSelector.MaxCandidates, snapshot.Coverage.AttentionChecked);
        Assert.Equal(16, snapshot.Coverage.AttentionSkipped);
        Assert.True(snapshot.Coverage.AttentionPartial);
        Assert.Equal(OpenCodeAttentionCandidateSelector.MaxCandidates,
            runner.Calls.Distinct(StringComparer.Ordinal)
                .Count(call => call.EndsWith("/form", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task CrossProjectQuestionAndPermissionCountOneSession()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var sessionsJson = $$"""
            {
              "data": [
                {
                  "id": "ses_cross",
                  "title": "Cross project",
                  "time": { "updated": {{now}} },
                  "location": { "directory": "C:\\synthetic\\OtherProject" },
                  "outcome": "succeeded"
                }
              ]
            }
            """;

        var runner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = sessionsJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
            [OpenCodeCliProvider.ActiveEndpoint] = "{\"data\":{}}",
            ["/api/session/ses_cross/permission"] = SampleData.PermissionPendingJson,
            ["/api/session/ses_cross/form"] = SampleData.QuestionFormJson,
        });

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);
        var snapshot = await provider.RefreshAsync();

        var session = Assert.Single(snapshot.Sessions);
        Assert.Equal(AgentStatus.AwaitingAttention, session.Status);
        Assert.Equal(PendingInputKind.Question, session.PendingInput);
        Assert.Equal("OtherProject", session.ProjectName);
        Assert.Equal(1, snapshot.Coverage.AttentionPending);
        Assert.Equal(1, snapshot.Coverage.AttentionPendingProjects);
    }

    [Fact]
    public async Task LastSuccessAndCoverageArePreservedAcrossFailure()
    {
        var runner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.SessionsJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
            [OpenCodeCliProvider.ActiveEndpoint] = SampleData.ActiveJson,
        });

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);
        var first = await provider.RefreshAsync();

        runner.Failure = endpoint => endpoint == OpenCodeCliProvider.SessionsEndpoint
            ? new TimeoutException("session timeout")
            : null;
        var second = await provider.RefreshAsync();

        Assert.Equal(ConnectionState.Disconnected, second.Connection);
        Assert.Equal(first.LastSuccessAt, second.LastSuccessAt);
        Assert.Equal(first.Sessions.Count, second.Sessions.Count);
        Assert.Equal(CoverageScope.Unknown, second.Coverage.AttentionScope);
        Assert.True(second.Coverage.LiveStatusAvailable);
    }

    [Fact]
    public async Task CancellationPropagatesFromTheRunner()
    {
        var runner = Runner(new Dictionary<string, string>());
        runner.AsyncHandler = async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return string.Empty;
        };

        await using var provider = new OpenCodeCliProvider(TimeSpan.FromSeconds(30), runner);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.RefreshAsync(cts.Token));
    }

    [Fact]
    public async Task TwoProvidersKeepIndependentState()
    {
        var firstRunner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.SessionsJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
            [OpenCodeCliProvider.ActiveEndpoint] = SampleData.ActiveJson,
            ["/api/session/ses_child/form"] = SampleData.QuestionFormJson,
        });
        var secondRunner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.CompletedSessionsJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
            [OpenCodeCliProvider.ActiveEndpoint] = "{\"data\":{}}",
        });

        await using var first = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            firstRunner,
            attentionCacheDuration: TimeSpan.Zero);
        await using var second = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            secondRunner,
            attentionCacheDuration: TimeSpan.Zero);

        await Task.WhenAll(first.RefreshAsync(), second.RefreshAsync());

        Assert.Equal(4, first.Current!.Sessions.Count);
        Assert.Single(second.Current!.Sessions);
        Assert.Single(first.Current.Sessions, s => s.Status == AgentStatus.Running);
        Assert.Single(first.Current.Sessions, s => s.Status == AgentStatus.AwaitingAttention);
        Assert.Equal(AgentStatus.Completed, second.Current.Sessions[0].Status);
    }

    [Fact]
    public async Task ActiveSessionOutsideWindowIsFetchedByDetail()
    {
        var detailEndpoint = "/api/session/ses_outside";
        var runner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.CompletedSessionsJson,
            [OpenCodeCliProvider.ActiveEndpoint] = SampleData.OutsideActiveJson,
            [detailEndpoint] = SampleData.OutsideSessionDetailJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
        });

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);
        var snapshot = await provider.RefreshAsync();

        Assert.Contains(detailEndpoint, runner.Calls);
        Assert.Equal(2, snapshot.Sessions.Count);
        Assert.Single(snapshot.Sessions, session => session.Id == "ses_outside" && session.Status == AgentStatus.Running);
        Assert.Equal(1, snapshot.Coverage.ActiveSessionsOutsideWindow);
        Assert.Equal(1, snapshot.Coverage.ActiveSessionDetailsFetched);
        Assert.Equal(0, snapshot.Coverage.ActiveSessionsMissing);
    }

    [Fact]
    public async Task ActiveDetailFailureIsReportedAsMissing()
    {
        var runner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.CompletedSessionsJson,
            [OpenCodeCliProvider.ActiveEndpoint] = SampleData.OutsideActiveJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
        });

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);
        var snapshot = await provider.RefreshAsync();

        Assert.Equal(1, snapshot.Coverage.ActiveSessionsOutsideWindow);
        Assert.Equal(1, snapshot.Coverage.ActiveSessionsMissing);
        Assert.Contains("active sessions outside the fetched window", snapshot.Detail);
        Assert.Contains(snapshot.Sessions, session => session.Id == "ses_outside" && session.Status == AgentStatus.Running);
    }

    [Fact]
    public async Task ProviderOnlyUsesReadOnlyApiGetEndpoints()
    {
        var runner = Runner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.SessionsJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
            [OpenCodeCliProvider.ActiveEndpoint] = SampleData.ActiveJson,
        });

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);
        await provider.RefreshAsync();

        Assert.All(runner.Calls, call => Assert.StartsWith("/api/", call, StringComparison.Ordinal));
        Assert.DoesNotContain(runner.Calls, call =>
            call.Contains("reply", StringComparison.OrdinalIgnoreCase)
            || call.Contains("prompt", StringComparison.OrdinalIgnoreCase)
            || call.Contains("approve", StringComparison.OrdinalIgnoreCase)
            || call.Contains("post", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task MockProviderStartsWithDeterministicConnectedData()
    {
        await using var provider = new MockActivityProvider(
            TimeSpan.FromSeconds(30),
            scenario: AgentPulse.Core.Settings.MockScenario.ParentChild);
        await provider.StartAsync();

        Assert.NotNull(provider.Current);
        Assert.Equal(ConnectionState.Connected, provider.Current!.Connection);
        Assert.Equal(3, provider.Current.Sessions.Count);
        Assert.Equal(2, provider.Current.Sessions.Count(session => session.Status == AgentStatus.Running));
        Assert.Equal(2, provider.Current.Sessions.Count(session => session.IsSubagent));
        Assert.Equal(CoverageScope.Global, provider.Current.Coverage.AttentionScope);
        Assert.True(provider.Current.Coverage.SessionsComplete);

        provider.SetActive(false);
        provider.SetActive(true);
        await provider.StopAsync();
    }

    [Fact]
    public async Task FirstSuccessfulRefreshRecyclesTheStartupTransportOnce()
    {
        var runner = new RecycleRunner(new Dictionary<string, string>
        {
            [OpenCodeCliProvider.SessionsEndpoint] = SampleData.SessionsJson,
            [OpenCodeCliProvider.InfoEndpoint] = SampleData.InfoJson,
            [OpenCodeCliProvider.ActiveEndpoint] = SampleData.ActiveJson,
        });

        await using var provider = new OpenCodeCliProvider(
            TimeSpan.FromSeconds(30),
            runner,
            attentionCacheDuration: TimeSpan.Zero);

        await provider.RefreshAsync();
        for (var attempt = 0; attempt < 100 && runner.RecycleCalls == 0; attempt++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(1, runner.RecycleCalls);

        await provider.RefreshAsync();
        await Task.Delay(50);
        Assert.Equal(1, runner.RecycleCalls);
    }

    private static FakeRunner Runner(Dictionary<string, string> responses) => new(responses);

    private sealed class RecycleRunner : IOpenCodeCommandRunner, IOpenCodeTransportLifecycle
    {
        private readonly Dictionary<string, string> _responses;

        public RecycleRunner(Dictionary<string, string> responses)
        {
            _responses = new Dictionary<string, string>(responses, StringComparer.Ordinal);
        }

        public int RecycleCalls { get; private set; }

        public Task<string> RunAsync(string endpoint, CancellationToken cancellationToken)
        {
            if (_responses.TryGetValue(endpoint, out var response))
            {
                return Task.FromResult(response);
            }

            if (endpoint.EndsWith("/permission", StringComparison.Ordinal)
                || endpoint.EndsWith("/form", StringComparison.Ordinal))
            {
                return Task.FromResult("{\"data\":[]}");
            }

            return Task.FromException<string>(
                new InvalidOperationException("No fake response for " + endpoint));
        }

        public Task RecycleAsync(CancellationToken cancellationToken = default)
        {
            RecycleCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeRunner : IOpenCodeCommandRunner
    {
        private readonly ConcurrentQueue<string> _calls = new();
        private readonly Dictionary<string, string> _responses;

        public FakeRunner(Dictionary<string, string> responses)
        {
            _responses = new Dictionary<string, string>(responses, StringComparer.Ordinal);
        }

        public IReadOnlyList<string> Calls => _calls.ToArray();

        public Func<string, Exception?>? Failure { get; set; }

        public Func<string, CancellationToken, Task<string>>? AsyncHandler { get; set; }

        public void SetResponse(string endpoint, string response) => _responses[endpoint] = response;

        public Task<string> RunAsync(string endpoint, CancellationToken cancellationToken)
        {
            _calls.Enqueue(endpoint);
            var failure = Failure?.Invoke(endpoint);
            if (failure is not null)
            {
                return Task.FromException<string>(failure);
            }

            if (AsyncHandler is not null)
            {
                return AsyncHandler(endpoint, cancellationToken);
            }

            if (_responses.TryGetValue(endpoint, out var response))
            {
                return Task.FromResult(response);
            }

            if (endpoint.EndsWith("/permission", StringComparison.Ordinal)
                || endpoint.EndsWith("/form", StringComparison.Ordinal))
            {
                return Task.FromResult("{\"data\":[]}");
            }

            return Task.FromException<string>(new InvalidOperationException("No fake response for " + endpoint));
        }
    }
}
