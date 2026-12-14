using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using AgentPulse.Core.Models;
using AgentPulse.Core.Providers;
using AgentPulse.Core.Providers.OpenCode;
using AgentPulse.Core.Settings;
using AgentPulse.Core.State;

namespace AgentPulse.Probe;

/// <summary>
/// Read-only smoke test and acceptance harness for the provider layer. It
/// prints aggregate metadata only: no session titles, paths, prompts or
/// permission payloads.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var live = HasFlag(args, "--live");
        var json = HasFlag(args, "--json");
        var legacy = HasFlag(args, "--legacy");
        var outputPath = ValueOf(args, "--output");
        var runtimeRoot = ValueOf(args, "--runtime-root");
        var bunTempPath = ValueOf(args, "--bun-temp");

        var settings = new AgentPulseSettings
        {
            Provider = live ? ActivityProviderKind.OpenCodeCli : ActivityProviderKind.Mock,
            RefreshSeconds = 300,
            ShowIdleSessions = true,
        };

        var cli = ValueOf(args, "--cli");
        if (!string.IsNullOrWhiteSpace(cli))
        {
            settings.OpenCodeCliPath = cli;
        }

        var interval = TimeSpan.FromSeconds(settings.RefreshSeconds);
        if (int.TryParse(ValueOf(args, "--interval-ms"), out var intervalMs) && intervalMs > 0)
        {
            interval = TimeSpan.FromMilliseconds(intervalMs);
        }

        var refreshes = 1;
        if (int.TryParse(ValueOf(args, "--refreshes"), out var requestedRefreshes))
        {
            refreshes = Math.Clamp(requestedRefreshes, 1, 1000);
        }

        var delayMs = 0;
        if (int.TryParse(ValueOf(args, "--delay-ms"), out var requestedDelay))
        {
            delayMs = Math.Clamp(requestedDelay, 0, 60_000);
        }

        var soakMinutes = 0.0;
        if (double.TryParse(ValueOf(args, "--soak-minutes"), out var requestedSoak))
        {
            soakMinutes = Math.Clamp(requestedSoak, 0, 240);
        }

        var concurrency = 0;
        if (int.TryParse(ValueOf(args, "--concurrency"), out var requestedConcurrency))
        {
            concurrency = Math.Clamp(requestedConcurrency, 0, 64);
        }

        var killServerBeforeRefresh = 0;
        if (int.TryParse(ValueOf(args, "--kill-server-before-refresh"), out var requestedKill))
        {
            killServerBeforeRefresh = Math.Clamp(requestedKill, 0, 1000);
        }

        var persistent = HasFlag(args, "--persistent");
        var startupRecycle = !HasFlag(args, "--no-startup-recycle");
        var coldCache = HasFlag(args, "--cold-cache");
        var cliConcurrency = 4;
        if (int.TryParse(ValueOf(args, "--cli-concurrency"), out var requestedCliConcurrency))
        {
            cliConcurrency = Math.Clamp(requestedCliConcurrency, 1, 32);
        }

        var burst = 0;
        if (int.TryParse(ValueOf(args, "--burst"), out var requestedBurst))
        {
            burst = Math.Clamp(requestedBurst, 0, 64);
        }

        string? writeProbe = null;

        var legacyMetrics = new ConcurrentBag<OpenCodeProcessMetrics>();
        var log = new Action<string>(message => Console.Error.WriteLine("probe: " + message));

        IActivityProvider? provider = null;
        IAsyncDisposable? leaseOwner = null;
        IOpenCodeCommandRunner? transport = null;
        try
        {
            if (!live)
            {
                provider = ActivityProviderFactory.Create(settings, log);
            }
            else if (legacy)
            {
                var runner = new ProcessOpenCodeCommandRunner(
                    settings.OpenCodeCliPath,
                    bunTempPath: bunTempPath,
                    onCompleted: legacyMetrics.Add);
                transport = runner;
                provider = new OpenCodeCliProvider(
                    interval,
                    runner,
                    log,
                    attentionQueryTimeout: TimeSpan.FromSeconds(5),
                    startupRecycle: startupRecycle);
            }
            else if (persistent)
            {
                var options = new OpenCodeTransportOptions
                {
                    RuntimeRoot = runtimeRoot,
                };
                var persistentLease = OpenCodeTransportRegistry.Shared.Acquire(
                    settings.OpenCodeCliPath,
                    options,
                    log);
                leaseOwner = persistentLease;
                transport = persistentLease.Transport;
                provider = new OpenCodeCliProvider(
                    interval,
                    persistentLease.Transport,
                    log,
                    attentionQueryTimeout: TimeSpan.FromSeconds(5),
                    owner: null,
                    startupRecycle: startupRecycle);
            }
            else
            {
                var cliLease = OpenCodeCliTransportRegistry.Shared.Acquire(
                    settings.OpenCodeCliPath,
                    new OpenCodeCliTransportOptions
                    {
                        RuntimeRoot = runtimeRoot,
                        MaxConcurrency = cliConcurrency,
                        WarmupEnabled = !coldCache,
                    },
                    log);
                leaseOwner = cliLease;
                transport = cliLease.Transport;
                provider = new OpenCodeCliProvider(
                    interval,
                    cliLease.Transport,
                    log,
                    attentionQueryTimeout: TimeSpan.FromSeconds(5),
                    owner: null,
                    startupRecycle: startupRecycle);
            }

            var refreshElapsedMs = new List<long>();
            var stopwatch = Stopwatch.StartNew();
            await provider.RefreshAsync();
            stopwatch.Stop();
            refreshElapsedMs.Add(stopwatch.ElapsedMilliseconds);

            for (var index = 1; index < refreshes; index++)
            {
                if (killServerBeforeRefresh == index + 1
                    && provider is OpenCodeCliProvider beforeKill
                    && beforeKill.TransportDiagnostics?.ServerProcessId is { } pid)
                {
                    TryKill(pid);
                    await Task.Delay(250);
                }

                if (delayMs > 0)
                {
                    await Task.Delay(delayMs);
                }

                var refreshWatch = Stopwatch.StartNew();
                await provider.RefreshAsync();
                refreshWatch.Stop();
                refreshElapsedMs.Add(refreshWatch.ElapsedMilliseconds);
            }

            long burstElapsedMs = 0;
            if (burst > 0)
            {
                var burstWatch = Stopwatch.StartNew();
                await Task.WhenAll(Enumerable.Range(0, burst).Select(_ => provider.RefreshAsync()));
                burstWatch.Stop();
                burstElapsedMs = burstWatch.ElapsedMilliseconds;
            }

            if (concurrency > 0 && transport is not null)
            {
                var tasks = Enumerable.Range(0, concurrency)
                    .Select(_ => transport.RunAsync("/api/info", CancellationToken.None));
                await Task.WhenAll(tasks);
            }

            if (HasFlag(args, "--verify-write-visibility") && transport is IOpenCodeSessionViewWriter viewWriter)
            {
                try
                {
                    var sessionsJson = await transport.RunAsync(
                        OpenCodeCliProvider.SessionsEndpoint,
                        CancellationToken.None);
                    var summaries = OpenCodeSnapshotMapper.ReadSessionSummaries(sessionsJson);
                    var candidate = summaries.FirstOrDefault(session =>
                        !session.IsArchived
                        && string.IsNullOrWhiteSpace(session.ParentId)
                        && string.Equals(session.Outcome?.Trim(), "succeeded", StringComparison.OrdinalIgnoreCase)
                        && session.IdleAt is { } idle
                        && session.ViewedAt is { } viewed
                        && viewed >= idle
                        && (session.BusyAt is null || session.BusyAt <= idle));

                    if (candidate is null)
                    {
                        writeProbe = "no-eligible-session";
                    }
                    else
                    {
                        await viewWriter.WriteAsync(
                            candidate.Id,
                            candidate.IdleAt!.Value.ToUnixTimeMilliseconds(),
                            CancellationToken.None);

                        var afterJson = await transport.RunAsync(
                            "/api/session/" + Uri.EscapeDataString(candidate.Id),
                            CancellationToken.None);
                        var after = OpenCodeSnapshotMapper
                            .ReadSessionSummaries(afterJson)
                            .FirstOrDefault(session => session.Id == candidate.Id);
                        writeProbe = after?.ViewedAt is { } verified
                            && verified >= candidate.IdleAt
                                ? "visibility-ok"
                                : "visibility-stale";
                    }
                }
                catch (Exception exception)
                {
                    writeProbe = "visibility-" + exception.GetType().Name;
                }
            }
            else if (HasFlag(args, "--legacy-write-404"))
            {
                var writer = new ProcessOpenCodeSessionViewWriter(
                    settings.OpenCodeCliPath,
                    bunTempPath: bunTempPath);
                try
                {
                    await writer.WriteAsync("ses_doesnotexist", 1, CancellationToken.None);
                    writeProbe = "unexpected-success";
                }
                catch (OpenCodeCommandException exception) when (exception.IsSessionNotFound)
                {
                    writeProbe = "not-found";
                }
                catch (Exception exception)
                {
                    writeProbe = exception.GetType().Name;
                }
            }
            else if (HasFlag(args, "--write-404") && transport is IOpenCodeSessionViewWriter write404)
            {
                try
                {
                    await write404.WriteAsync("ses_doesnotexist", 1, CancellationToken.None);
                    writeProbe = "unexpected-success";
                }
                catch (OpenCodeCommandException exception) when (exception.IsSessionNotFound)
                {
                    writeProbe = "not-found";
                }
                catch (Exception exception)
                {
                    writeProbe = exception.GetType().Name;
                }
            }

            var tracker = new AgentNotificationTracker();
            tracker.Update(provider.Current ?? AgentSnapshot.Empty(provider.Source));

            if (soakMinutes > 0)
            {
                await RunSoakAsync(
                    provider,
                    interval,
                    TimeSpan.FromMinutes(soakMinutes),
                    outputPath,
                    transport,
                    json);
            }

            var snapshot = provider.Current ?? AgentSnapshot.Empty(provider.Source);
            var notifications = tracker.Update(snapshot);
            var state = AgentPulseStateBuilder.Build(snapshot, settings, DateTimeOffset.UtcNow, notifications);
            var diagnostics = (provider as OpenCodeCliProvider)?.TransportDiagnostics;
            var summary = BuildSummary(
                live,
                legacy,
                state,
                snapshot,
                notifications,
                refreshElapsedMs,
                diagnostics,
                legacyMetrics.ToList(),
                writeProbe,
                burstElapsedMs);

            if (json)
            {
                Console.WriteLine(JsonSerializer.Serialize(summary, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                }));
            }
            else
            {
                Console.WriteLine($"mode={summary["mode"]} source={summary["source"]} connection={summary["connection"]}");
                Console.WriteLine($"sessions={summary["sessions"]} groups={summary["groups"]} active={summary["active"]} subagents={summary["subagents"]} attention={summary["attention"]} unread={summary["unread"]} pending={summary["pendingSessions"]} finished={summary["finished"]} failed={summary["failed"]} idle={summary["idle"]} completed={summary["completed"]} unknown={summary["unknown"]}");
                Console.WriteLine($"startupElapsedMs={summary["startupElapsedMs"]} elapsedMs={summary["elapsedMs"]} attentionAvailable={summary["attentionAvailable"]} alert={summary["alert"]} pulse={summary["pulseKind"]} token={summary["pulseToken"]}");
                Console.WriteLine($"transport={diagnostics?.Describe() ?? "legacy"}");
                if (!string.IsNullOrWhiteSpace(summary["detail"]?.ToString()))
                {
                    Console.WriteLine("detail=" + summary["detail"]);
                }
            }

            if (!live)
            {
                return 0;
            }

            return state.Connection == ConnectionState.Connected ? 0 : 2;
        }
        finally
        {
            if (leaseOwner is not null)
            {
                await leaseOwner.DisposeAsync();
            }

            if (provider is not null)
            {
                await provider.DisposeAsync();
            }
        }
    }

    private static async Task RunSoakAsync(
        IActivityProvider provider,
        TimeSpan interval,
        TimeSpan duration,
        string? outputPath,
        IOpenCodeCommandRunner? transport,
        bool json)
    {
        var started = DateTimeOffset.UtcNow;
        var deadline = started + duration;
        var sampleIndex = 0;

        while (DateTimeOffset.UtcNow < deadline)
        {
            var delay = interval;
            var remaining = deadline - DateTimeOffset.UtcNow;
            if (delay > remaining)
            {
                delay = remaining;
            }

            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay);
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                break;
            }

            var watch = Stopwatch.StartNew();
            await provider.RefreshAsync();
            watch.Stop();
            sampleIndex++;

            var process = Process.GetCurrentProcess();
            var diagnostics = (provider as OpenCodeCliProvider)?.TransportDiagnostics
                ?? (transport as IOpenCodeTransportDiagnosticsSource)?.GetTransportDiagnostics();
            var sample = new
            {
                sample = sampleIndex,
                capturedAt = DateTimeOffset.UtcNow,
                elapsedMinutes = Math.Round((DateTimeOffset.UtcNow - started).TotalMinutes, 3),
                refreshElapsedMs = watch.ElapsedMilliseconds,
                connection = provider.Current?.Connection.ToString(),
                sessions = provider.Current?.Sessions.Count ?? 0,
                attention = provider.Current?.Sessions.Count(session => session.NeedsAttention) ?? 0,
                probeWorkingSetMb = Math.Round(process.WorkingSet64 / 1048576.0, 1),
                probePrivateMb = Math.Round(process.PrivateMemorySize64 / 1048576.0, 1),
                probeCpuMs = Math.Round(process.TotalProcessorTime.TotalMilliseconds, 0),
                transport = diagnostics,
            };

            var line = JsonSerializer.Serialize(sample);
            if (!string.IsNullOrWhiteSpace(outputPath))
            {
                await File.AppendAllTextAsync(outputPath, line + Environment.NewLine);
            }

            if (!json)
            {
                Console.Error.WriteLine("soak: " + line);
            }
        }
    }

    private static Dictionary<string, object?> BuildSummary(
        bool live,
        bool legacy,
        PulseViewState state,
        AgentSnapshot snapshot,
        AgentNotificationState notifications,
        IReadOnlyList<long> refreshElapsedMs,
        OpenCodeTransportDiagnostics? diagnostics,
        IReadOnlyList<OpenCodeProcessMetrics> legacyMetrics,
        string? writeProbe,
        long burstElapsedMs)
    {
        var process = Process.GetCurrentProcess();
        var legacyCpuMs = legacyMetrics.Sum(metric => metric.CpuTime.TotalMilliseconds);
        var legacyPeakWorkingSet = legacyMetrics.Count == 0
            ? 0
            : legacyMetrics.Max(metric => metric.PeakWorkingSetBytes);
        var legacyPeakPrivate = legacyMetrics.Count == 0
            ? 0
            : legacyMetrics.Max(metric => metric.PeakPrivateBytes);

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["capturedAt"] = DateTimeOffset.UtcNow,
            ["mode"] = live ? (legacy ? "live-legacy" : "live") : "mock",
            ["source"] = state.Source,
            ["connection"] = state.Connection.ToString(),
            ["attentionAvailable"] = state.AttentionAvailable,
            ["sessions"] = snapshot.Sessions.Count,
            ["groups"] = state.Groups.Count,
            ["active"] = state.ActiveCount,
            ["running"] = state.RunningCount,
            ["subagents"] = state.SubagentCount,
            ["attention"] = state.AttentionCount,
            ["unread"] = state.UnreadCount,
            ["earlierUnread"] = state.EarlierUnread.Count,
            ["pendingSessions"] = notifications.PendingSessionCount,
            ["alert"] = state.AlertKind.ToString(),
            ["pulseKind"] = state.PulseKind.ToString(),
            ["pulseToken"] = state.PulseToken,
            ["pulseApplies"] = state.PulseApplies,
            ["notificationsUnverified"] = state.NotificationsUnverified,
            ["finished"] = state.FinishedCount,
            ["failed"] = state.FailedCount,
            ["idle"] = state.IdleCount,
            ["completed"] = state.CompletedCount,
            ["unknown"] = state.UnknownCount,
            ["lastSuccessAt"] = state.LastSuccessAt,
            ["sessionScope"] = state.Coverage.SessionScope.ToString(),
            ["sessionsComplete"] = state.Coverage.SessionsComplete,
            ["sessionsTruncated"] = state.Coverage.SessionsTruncated,
            ["sessionPages"] = state.Coverage.SessionPages,
            ["sessionsFetched"] = state.Coverage.SessionsFetched,
            ["attentionScope"] = state.Coverage.AttentionScope.ToString(),
            ["attentionPartial"] = state.AttentionPartial,
            ["attentionFailed"] = state.Coverage.AttentionFailed,
            ["attentionCandidates"] = state.Coverage.AttentionCandidates,
            ["attentionChecked"] = state.Coverage.AttentionChecked,
            ["attentionFailedSessions"] = state.Coverage.AttentionFailedSessions,
            ["attentionSkipped"] = state.Coverage.AttentionSkipped,
            ["attentionPending"] = state.Coverage.AttentionPending,
            ["attentionProjects"] = state.Coverage.AttentionProjects,
            ["attentionPendingProjects"] = state.Coverage.AttentionPendingProjects,
            ["permissionApiAvailable"] = state.Coverage.PermissionApiAvailable,
            ["formApiAvailable"] = state.Coverage.FormApiAvailable,
            ["attentionLocation"] = state.Coverage.AttentionLocation,
            ["liveStatusAvailable"] = state.Coverage.LiveStatusAvailable,
            ["serviceVersion"] = state.Coverage.ServiceVersion,
            ["startupElapsedMs"] = refreshElapsedMs.Count > 0 ? refreshElapsedMs[0] : 0,
            ["elapsedMs"] = refreshElapsedMs.Count > 0 ? refreshElapsedMs[^1] : 0,
            ["refreshElapsedMs"] = refreshElapsedMs.ToArray(),
            ["probeWorkingSetMb"] = Math.Round(process.WorkingSet64 / 1048576.0, 1),
            ["probePrivateMb"] = Math.Round(process.PrivateMemorySize64 / 1048576.0, 1),
            ["legacyProcessStarts"] = legacyMetrics.Count,
            ["legacyCpuMs"] = Math.Round(legacyCpuMs, 0),
            ["legacyPeakWorkingSetMb"] = Math.Round(legacyPeakWorkingSet / 1048576.0, 1),
            ["legacyPeakPrivateMb"] = Math.Round(legacyPeakPrivate / 1048576.0, 1),
            ["writeProbe"] = writeProbe,
            ["burstElapsedMs"] = burstElapsedMs,
            ["transport"] = diagnostics,
            ["detail"] = state.Detail,
        };
    }

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(arg => arg.Equals(flag, StringComparison.OrdinalIgnoreCase));

    private static string? ValueOf(string[] args, string option)
    {
        var index = Array.FindIndex(args, arg => arg.Equals(option, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static void TryKill(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            process.Kill(entireProcessTree: true);
        }
        catch
        {
        }
    }
}
