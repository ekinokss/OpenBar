using OpenBar.Core.Models;
using OpenBar.Core.Presentation;
using OpenBar.Core.Settings;
using OpenBar.Core.State;

namespace OpenBar.Core.Tests;

public sealed class SessionVisibilityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IndividualHideRemovesRowAndCounters()
    {
        var sessions = new[]
        {
            Session("running", null, AgentStatus.Running, activity: Now.AddMinutes(-1)),
            Session("waiting", null, AgentStatus.AwaitingAttention, activity: Now.AddMinutes(-2), pending: PendingInputKind.Question),
            Session("idle", null, AgentStatus.Idle, activity: Now.AddMinutes(-5)),
        };
        var snapshot = Snapshot(sessions);
        var before = OpenBarStateBuilder.Build(snapshot, new OpenBarSettings(), Now);
        var idle = sessions[2];
        var hiddenRecord = HiddenSessionPolicy.CreateManualRecord(idle, Now);

        var after = OpenBarStateBuilder.Build(
            snapshot,
            SettingsWithHidden(hiddenRecord),
            Now);

        Assert.Equal(3, before.Groups.Count);
        Assert.Equal(2, after.Groups.Count);
        Assert.DoesNotContain(after.Groups, group => group.Root.Id == "idle");
        Assert.Equal(1, after.ActiveCount);
        Assert.Equal(1, after.AttentionCount);
        Assert.Equal(0, after.IdleCount);
        Assert.Equal(1, after.HiddenSessionCount);
        Assert.Equal(0, after.HideableIdleCount);
        Assert.True(hiddenRecord.HiddenWhileIdle);
    }

    [Fact]
    public void HidingParentKeepsActiveSubagentVisibleAsOrphan()
    {
        var sessions = new[]
        {
            Session("parent", null, AgentStatus.Running, activity: Now.AddMinutes(-3)),
            Session("active-child", "parent", AgentStatus.Running, activity: Now.AddMinutes(-1)),
            Session("idle-child", "parent", AgentStatus.Idle, activity: Now.AddMinutes(-2)),
        };
        var hidden = HiddenSessionPolicy.CreateManualRecord(sessions[0], Now);

        var state = OpenBarStateBuilder.Build(Snapshot(sessions), SettingsWithHidden(hidden), Now);

        var group = Assert.Single(state.Groups);
        Assert.Equal("active-child", group.Root.Id);
        Assert.True(group.IsOrphan);
        Assert.Empty(group.Children);
        Assert.Equal(1, state.ActiveCount);
        Assert.Equal(1, state.SubagentCount);
        Assert.Equal(0, state.IdleCount);
        Assert.DoesNotContain("parent", state.Groups.Select(item => item.Root.Id));
    }

    [Fact]
    public void HidingParentKeepsAttentionSubagentVisibleAsOrphan()
    {
        var sessions = new[]
        {
            Session("parent", null, AgentStatus.Running, activity: Now.AddMinutes(-3)),
            Session(
                "waiting-child",
                "parent",
                AgentStatus.AwaitingAttention,
                activity: Now.AddSeconds(-20),
                pending: PendingInputKind.Permission),
        };
        var hidden = HiddenSessionPolicy.CreateManualRecord(sessions[0], Now);

        var state = OpenBarStateBuilder.Build(Snapshot(sessions), SettingsWithHidden(hidden), Now);

        var group = Assert.Single(state.Groups);
        Assert.Equal("waiting-child", group.Root.Id);
        Assert.True(group.IsOrphan);
        Assert.Equal(1, state.AttentionCount);
        Assert.Equal(0, state.ActiveCount);
        Assert.Equal(NotificationPriority.Yellow, state.AlertKind);
    }

    [Fact]
    public void HidingParentHidesIdleDescendants()
    {
        var sessions = new[]
        {
            Session("parent", null, AgentStatus.Idle, activity: Now.AddMinutes(-5)),
            Session("idle-child", "parent", AgentStatus.Idle, activity: Now.AddMinutes(-4)),
        };
        var hidden = HiddenSessionPolicy.CreateManualRecord(sessions[0], Now);

        var state = OpenBarStateBuilder.Build(Snapshot(sessions), SettingsWithHidden(hidden), Now);

        Assert.Empty(state.Groups);
        Assert.Equal(0, state.IdleCount);
        Assert.Equal(1, state.HiddenSessionCount);
    }

    [Fact]
    public void HidingNestedActiveGrandchildPromotesItWhenIntermediateParentIsSuppressed()
    {
        var sessions = new[]
        {
            Session("grandparent", null, AgentStatus.Running, activity: Now.AddMinutes(-6)),
            Session("idle-parent", "grandparent", AgentStatus.Idle, activity: Now.AddMinutes(-5)),
            Session("active-grandchild", "idle-parent", AgentStatus.Running, activity: Now.AddMinutes(-1)),
        };
        var hidden = HiddenSessionPolicy.CreateManualRecord(sessions[0], Now);

        var state = OpenBarStateBuilder.Build(Snapshot(sessions), SettingsWithHidden(hidden), Now);

        var group = Assert.Single(state.Groups);
        Assert.Equal("active-grandchild", group.Root.Id);
        Assert.True(group.IsOrphan);
        Assert.Equal(1, state.ActiveCount);
        Assert.Equal(1, state.SubagentCount);
        Assert.Equal(0, state.IdleCount);
    }

    [Fact]
    public void HidingChildLeavesParentVisibleAndCounted()
    {
        var sessions = new[]
        {
            Session("parent", null, AgentStatus.Running, activity: Now.AddMinutes(-2)),
            Session("child", "parent", AgentStatus.Running, activity: Now.AddMinutes(-1)),
        };
        var hidden = HiddenSessionPolicy.CreateManualRecord(sessions[1], Now);

        var state = OpenBarStateBuilder.Build(Snapshot(sessions), SettingsWithHidden(hidden), Now);

        var group = Assert.Single(state.Groups);
        Assert.Equal("parent", group.Root.Id);
        Assert.Empty(group.Children);
        Assert.Equal(1, state.ActiveCount);
        Assert.Equal(0, state.SubagentCount);
    }

    [Fact]
    public void HiddenIdleSessionAutoReappearsWhenActive()
    {
        var session = Session("idle-then-active", null, AgentStatus.Running, activity: Now.AddMinutes(-1));
        var hidden = new HiddenSession
        {
            SessionId = "idle-then-active",
            Title = "idle-then-active",
            HiddenWhileIdle = true,
            HiddenAt = Now.AddMinutes(-10),
        };
        var state = OpenBarStateBuilder.Build(
            Snapshot(new[] { session }),
            SettingsWithHidden(hidden),
            Now);

        var group = Assert.Single(state.Groups);
        Assert.Equal(session.Id, group.Root.Id);
        Assert.Equal(1, state.ActiveCount);
        Assert.Equal(0, state.HiddenSessionCount);
        Assert.Equal(new[] { session.Id }, state.AutoRestoredSessionIds);
    }

    [Fact]
    public void HiddenIdleSessionAutoReappearsWhenRequiringAttention()
    {
        var session = Session(
            "idle-then-waiting",
            null,
            AgentStatus.AwaitingAttention,
            activity: Now.AddSeconds(-10),
            pending: PendingInputKind.Question);
        var hidden = new HiddenSession
        {
            SessionId = "idle-then-waiting",
            Title = "idle-then-waiting",
            HiddenWhileIdle = true,
            HiddenAt = Now.AddMinutes(-10),
        };
        var state = OpenBarStateBuilder.Build(
            Snapshot(new[] { session }),
            SettingsWithHidden(hidden),
            Now);

        var group = Assert.Single(state.Groups);
        Assert.Equal(session.Id, group.Root.Id);
        Assert.Equal(1, state.AttentionCount);
        Assert.Equal(new[] { session.Id }, state.AutoRestoredSessionIds);
    }

    [Fact]
    public void HiddenWhileActiveSessionStaysHiddenUntilRestored()
    {
        var session = Session("running", null, AgentStatus.Running, activity: Now.AddMinutes(-1));
        var hidden = HiddenSessionPolicy.CreateManualRecord(session, Now);
        Assert.False(hidden.HiddenWhileIdle);

        var state = OpenBarStateBuilder.Build(
            Snapshot(new[] { session }),
            SettingsWithHidden(hidden),
            Now);

        Assert.Empty(state.Groups);
        Assert.Empty(state.AutoRestoredSessionIds);
        Assert.Equal(0, state.ActiveCount);
        Assert.Equal(1, state.HiddenSessionCount);
    }

    [Fact]
    public void HiddenUnreadCompletionIsExcludedFromCountsAndPreview()
    {
        var unread = Session("unread", null, AgentStatus.Completed, activity: Now.AddMinutes(-5), unread: true);
        var oldUnread = Session("old-unread", null, AgentStatus.Completed, activity: Now.AddHours(-2), unread: true);
        var state = OpenBarStateBuilder.Build(
            Snapshot(new[] { unread, oldUnread }),
            SettingsWithHidden(
                HiddenSessionPolicy.CreateManualRecord(unread, Now),
                HiddenSessionPolicy.CreateManualRecord(oldUnread, Now)),
            Now);

        Assert.Equal(0, state.UnreadCount);
        Assert.Empty(state.Groups);
        Assert.Empty(state.EarlierUnread);
        Assert.Equal(NotificationPriority.None, state.AlertKind);
        Assert.Equal(2, state.HiddenSessionCount);
        Assert.Equal(0, state.CompletedCount);
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);
        Assert.Equal("idle", preview.Primary);
    }

    [Fact]
    public void HiddenSessionsAreExcludedFromUnverifiedCoverageCounts()
    {
        var hiddenSession = Session("hidden", null, AgentStatus.Idle);
        var visibleSession = Session("visible", null, AgentStatus.Idle);
        var snapshot = Snapshot(new[] { hiddenSession, visibleSession }) with
        {
            Coverage = Snapshot(new[] { hiddenSession, visibleSession }).Coverage with
            {
                FormOnlyUnverified = 2,
                FormOnlyUnverifiedSessionIds = new HashSet<string>(StringComparer.Ordinal) { "hidden", "visible" },
            },
        };

        var state = OpenBarStateBuilder.Build(
            snapshot,
            SettingsWithHidden(HiddenSessionPolicy.CreateManualRecord(hiddenSession, Now)),
            Now);

        Assert.Equal(1, state.UnverifiedSessionCount);
        var flyout = FlyoutPresentation.From(state);
        Assert.Equal(1, flyout.HiddenCount);
        Assert.Contains("1 session hidden in OpenBar", flyout.DiagnosticsText);
    }

    [Fact]
    public void HiddenSessionIsExcludedFromAttentionUnverifiedSignal()
    {
        var hiddenSession = Session("hidden", null, AgentStatus.Idle);
        var snapshot = Snapshot(new[] { hiddenSession }) with
        {
            Coverage = Snapshot(new[] { hiddenSession }).Coverage with
            {
                AttentionFailed = false,
                AttentionCandidates = 1,
                AttentionChecked = 1,
                AttentionFailedSessions = 1,
                AttentionFailedSessionIds = new HashSet<string>(StringComparer.Ordinal) { "hidden" },
            },
        };

        var state = OpenBarStateBuilder.Build(
            snapshot,
            SettingsWithHidden(HiddenSessionPolicy.CreateManualRecord(hiddenSession, Now)),
            Now);

        Assert.Equal(1, snapshot.Coverage.AttentionUnverified);
        Assert.Equal(0, state.AttentionUnverified);
        Assert.False(state.NotificationsUnverified);
        var flyout = FlyoutPresentation.From(state);
        Assert.Null(flyout.UnverifiedText);
    }

    [Fact]
    public void HiddenFailedFormOnlySessionRemovesBothUnverifiedCategoryContributions()
    {
        var hiddenSession = Session("hidden", null, AgentStatus.Idle);
        var snapshot = Snapshot(new[] { hiddenSession }) with
        {
            Coverage = Snapshot(new[] { hiddenSession }).Coverage with
            {
                AttentionCandidates = 1,
                AttentionChecked = 1,
                AttentionFailedSessions = 1,
                FormOnlyUnverified = 1,
                AttentionFailedSessionIds = new HashSet<string>(StringComparer.Ordinal) { "hidden" },
                FormOnlyUnverifiedSessionIds = new HashSet<string>(StringComparer.Ordinal) { "hidden" },
            },
        };

        // Failed + form-only is counted twice by coverage; both hidden
        // category contributions must be removed.
        Assert.Equal(2, snapshot.Coverage.AttentionUnverified);
        var state = OpenBarStateBuilder.Build(
            snapshot,
            SettingsWithHidden(HiddenSessionPolicy.CreateManualRecord(hiddenSession, Now)),
            Now);

        Assert.Equal(0, state.AttentionUnverified);
        Assert.Equal(0, state.UnverifiedSessionCount);
        Assert.False(state.NotificationsUnverified);
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);
        Assert.Equal("idle", preview.Primary);
        Assert.DoesNotContain("unverified", preview.AutomationName);
    }

    [Fact]
    public void HiddenSkippedSessionIsExcludedWhileVisibleSkippedSessionRemains()
    {
        var hiddenSession = Session("hidden", null, AgentStatus.Idle);
        var visibleSession = Session("visible", null, AgentStatus.Idle);
        var snapshot = Snapshot(new[] { hiddenSession, visibleSession }) with
        {
            Coverage = Snapshot(new[] { hiddenSession, visibleSession }).Coverage with
            {
                AttentionCandidates = 2,
                AttentionChecked = 0,
                AttentionSkipped = 2,
                AttentionSkippedSessionIds = new HashSet<string>(StringComparer.Ordinal) { "hidden", "visible" },
            },
        };

        var state = OpenBarStateBuilder.Build(
            snapshot,
            SettingsWithHidden(HiddenSessionPolicy.CreateManualRecord(hiddenSession, Now)),
            Now);

        Assert.Equal(1, state.AttentionUnverified);
        Assert.True(state.NotificationsUnverified);
        var flyout = FlyoutPresentation.From(state);
        Assert.Equal("1 unverified", flyout.UnverifiedText);
    }

    [Fact]
    public void HiddenExpiredAttentionIsExcludedFromPreviewAndDiagnostics()
    {
        var hiddenSession = Session("hidden", null, AgentStatus.Idle);
        var snapshot = Snapshot(new[] { hiddenSession }) with
        {
            Coverage = Snapshot(new[] { hiddenSession }).Coverage with
            {
                AttentionCandidates = 1,
                AttentionChecked = 1,
                ExpiredAttention = 1,
                ExpiredAttentionSessionIds = new HashSet<string>(StringComparer.Ordinal) { "hidden" },
            },
        };

        var state = OpenBarStateBuilder.Build(
            snapshot,
            SettingsWithHidden(HiddenSessionPolicy.CreateManualRecord(hiddenSession, Now)),
            Now);

        Assert.Equal(1, snapshot.Coverage.ExpiredAttention);
        Assert.Equal(0, state.ExpiredAttention);
        Assert.False(state.HasExpiredAttention);
        Assert.False(state.NotificationsUnverified);
        var preview = PreviewPresentation.From(state, DisplayDensity.Compact);
        Assert.Equal("idle", preview.Primary);
        Assert.DoesNotContain("expired", preview.AutomationName);
        var flyout = FlyoutPresentation.From(state);
        Assert.DoesNotContain("expired", flyout.DiagnosticsText);
    }

    [Fact]
    public void HiddenGrandparentConcealsNonExemptDescendantDespiteProjectFilter()
    {
        var sessions = new[]
        {
            Session("grandparent", null, AgentStatus.Idle, project: "Other"),
            Session("intermediate", "grandparent", AgentStatus.Idle, project: "Other"),
            Session("leaf", "intermediate", AgentStatus.Idle, project: "Alpha"),
        };
        var hidden = HiddenSessionPolicy.CreateManualRecord(sessions[0], Now);
        var settings = SettingsWithHidden(hidden);
        settings.ProjectFilter = "Alpha";

        var state = OpenBarStateBuilder.Build(Snapshot(sessions), settings, Now);

        Assert.Empty(state.Groups);
        Assert.Equal(0, state.IdleCount);
        Assert.Equal(1, state.HiddenSessionCount);
    }

    [Fact]
    public void HiddenGrandparentKeepsActiveDescendantVisibleAsOrphanDespiteProjectFilter()
    {
        var sessions = new[]
        {
            Session("grandparent", null, AgentStatus.Running, project: "Other"),
            Session("intermediate", "grandparent", AgentStatus.Idle, project: "Other"),
            Session("leaf", "intermediate", AgentStatus.Running, project: "Alpha"),
        };
        var hidden = HiddenSessionPolicy.CreateManualRecord(sessions[0], Now);
        var settings = SettingsWithHidden(hidden);
        settings.ProjectFilter = "Alpha";

        var state = OpenBarStateBuilder.Build(Snapshot(sessions), settings, Now);

        var group = Assert.Single(state.Groups);
        Assert.Equal("leaf", group.Root.Id);
        Assert.True(group.IsOrphan);
        Assert.Equal(1, state.ActiveCount);
    }

    [Fact]
    public void BulkDiscoveryFilterExcludesHiddenCandidatesAndKeepsCoverage()
    {
        var discovery = new UnreadDiscoveryResult
        {
            Candidates = new[]
            {
                new UnreadSessionCandidate("hidden-root", Now.AddMinutes(-1), "Alpha", @"C:\synthetic\Alpha"),
                new UnreadSessionCandidate("visible-root", Now.AddMinutes(-2), "Beta", @"C:\synthetic\Beta"),
                new UnreadSessionCandidate("visible-other", Now.AddMinutes(-3), "Beta", @"C:\synthetic\Beta"),
            },
            Succeeded = true,
            IsComplete = false,
            StopReason = "page limit",
            SessionsScanned = 9,
            PagesScanned = 2,
            Projects = 2,
            ActiveStatusAvailable = true,
        };

        var filtered = HiddenSessionPolicy.FilterDiscovery(discovery, new[] { "hidden-root" });

        Assert.Equal(new[] { "visible-root", "visible-other" }, filtered.Candidates.Select(item => item.SessionId));
        Assert.Equal(1, filtered.Projects);
        Assert.False(filtered.IsComplete);
        Assert.Equal("page limit", filtered.StopReason);
        Assert.Equal(9, filtered.SessionsScanned);
        Assert.Equal(2, filtered.PagesScanned);
        Assert.Equal(3, discovery.Candidates.Count);
    }

    [Fact]
    public void HideableIdleSessionsSelectOnlyVisibleIdleRowsWithoutAttention()
    {
        var sessions = new[]
        {
            Session("active", null, AgentStatus.Running, activity: Now.AddMinutes(-1)),
            Session("idle", null, AgentStatus.Idle, activity: Now.AddMinutes(-3)),
            Session("hidden-idle", null, AgentStatus.Idle, activity: Now.AddMinutes(-4)),
            Session("idle-attention", null, AgentStatus.Idle, activity: Now.AddMinutes(-5), pending: PendingInputKind.Question),
        };
        var hidden = HiddenSessionPolicy.CreateManualRecord(sessions[2], Now);
        var state = OpenBarStateBuilder.Build(
            Snapshot(sessions),
            SettingsWithHidden(hidden),
            Now);

        var idle = HiddenSessionPolicy.HideableIdleSessions(state);

        Assert.Equal(1, state.HideableIdleCount);
        Assert.Equal(new[] { "idle" }, idle.Select(session => session.Id));
        var bulkRecord = HiddenSessionPolicy.CreateIdleRecord(idle[0], Now);
        Assert.True(bulkRecord.HiddenWhileIdle);
    }

    [Fact]
    public void SettingsRoundTripPersistsHiddenSessions()
    {
        var record = new HiddenSession
        {
            SessionId = "ses_hidden",
            Title = "A hidden session",
            ProjectName = "AgentPulse",
            HiddenWhileIdle = true,
            HiddenAt = Now,
        };
        var settings = new OpenBarSettings
        {
            Provider = ActivityProviderKind.OpenCodeCli,
            OpenCodeCliPath = @"C:\Tools\opencode.cmd",
            RefreshSeconds = 45,
            StaleAfterSeconds = 120,
            Density = DisplayDensity.Comfortable,
            ProjectFilter = "AgentPulse",
            HiddenSessions = new List<HiddenSession> { record },
        };

        var restored = OpenBarSettings.FromJson(settings.ToJson());

        Assert.Equal(OpenBarSettings.CurrentSchemaVersion, restored.SchemaVersion);
        var hidden = Assert.Single(restored.HiddenSessions);
        Assert.Equal("ses_hidden", hidden.SessionId);
        Assert.Equal("A hidden session", hidden.Title);
        Assert.Equal("AgentPulse", hidden.ProjectName);
        Assert.True(hidden.HiddenWhileIdle);
        Assert.Equal(Now, hidden.HiddenAt);
        Assert.Equal(45, restored.RefreshSeconds);
        Assert.Equal(120, restored.StaleAfterSeconds);
        Assert.Equal(DisplayDensity.Comfortable, restored.Density);
    }

    [Fact]
    public void LegacySchemaOneSettingsMigrateWithoutLosingValues()
    {
        const string legacy = """
            {"SchemaVersion":1,"Provider":"OpenCodeCli","MockScenario":"Stale","OpenCodeCliPath":"C:\\Tools\\opencode.cmd","RefreshSeconds":60,"StaleAfterSeconds":180,"PreferEventStream":true,"ShowIdleSessions":false,"Density":"Comfortable","ProjectFilter":"WidBar"}
            """;

        var settings = OpenBarSettings.FromJson(legacy);

        Assert.Equal(OpenBarSettings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.Equal(ActivityProviderKind.OpenCodeCli, settings.Provider);
        Assert.Equal(MockScenario.Stale, settings.MockScenario);
        Assert.Equal(@"C:\Tools\opencode.cmd", settings.OpenCodeCliPath);
        Assert.Equal(60, settings.RefreshSeconds);
        Assert.Equal(180, settings.StaleAfterSeconds);
        Assert.True(settings.PreferEventStream);
        Assert.False(settings.ShowIdleSessions);
        Assert.Equal(DisplayDensity.Comfortable, settings.Density);
        Assert.Equal("WidBar", settings.ProjectFilter);
        Assert.Empty(settings.HiddenSessions);
    }

    [Fact]
    public void SettingsNormalizeDedupesHiddenSessionsAndBoundsText()
    {
        var longTitle = new string('a', HiddenSession.MaxTextLength + 20);
        var settings = new OpenBarSettings
        {
            HiddenSessions = new List<HiddenSession>
            {
                new() { SessionId = " ", Title = "blank" },
                new() { SessionId = "ses_a", Title = "old", HiddenWhileIdle = false, HiddenAt = Now.AddMinutes(-5) },
                new() { SessionId = "ses_a", Title = longTitle, HiddenWhileIdle = true, HiddenAt = Now },
                new() { SessionId = "ses_b", Title = "B", ProjectName = " Project ", HiddenAt = Now.AddMinutes(-1) },
            },
        }.Normalized();

        Assert.Equal(OpenBarSettings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.Equal(2, settings.HiddenSessions.Count);
        Assert.Equal("ses_a", settings.HiddenSessions[0].SessionId);
        Assert.True(settings.HiddenSessions[0].HiddenWhileIdle);
        Assert.Equal(HiddenSession.MaxTextLength, settings.HiddenSessions[0].Title.Length);
        Assert.Equal("Project", settings.HiddenSessions[1].ProjectName);
    }

    [Fact]
    public void HiddenSessionStorePersistsAcrossRestartAndRestore()
    {
        var directory = Directory.CreateTempSubdirectory("OpenBarHiddenTests-");
        try
        {
            var first = new HiddenSessionStore(directory.FullName);
            Assert.False(first.Load());
            var active = Session("active", null, AgentStatus.Running);
            var idle = Session("idle", null, AgentStatus.Idle);
            var records = new[]
            {
                HiddenSessionPolicy.CreateManualRecord(active, Now),
                HiddenSessionPolicy.CreateManualRecord(idle, Now),
            };

            Assert.Equal(2, first.Hide(records));
            Assert.True(File.Exists(Path.Combine(directory.FullName, HiddenSessionStore.FileName)));

            var second = new HiddenSessionStore(directory.FullName);
            Assert.True(second.Load());
            Assert.Equal(2, second.Snapshot().Count);
            Assert.True(second.IsHidden("active"));
            Assert.True(second.IsHidden("idle"));
            Assert.False(second.Snapshot()[0].HiddenWhileIdle);
            Assert.True(second.Snapshot()[1].HiddenWhileIdle);

            Assert.True(second.Remove("active"));
            var third = new HiddenSessionStore(directory.FullName);
            Assert.True(third.Load());
            var remaining = Assert.Single(third.Snapshot());
            Assert.Equal("idle", remaining.SessionId);
        }
        finally
        {
            try
            {
                directory.Delete(recursive: true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void HiddenSessionStoreRestoreAllAndCorruptFileAreSafe()
    {
        var directory = Directory.CreateTempSubdirectory("OpenBarHiddenTests-");
        try
        {
            var path = Path.Combine(directory.FullName, HiddenSessionStore.FileName);
            var store = new HiddenSessionStore(directory.FullName);
            Assert.False(store.HasPersistedFile);
            File.WriteAllText(path, "{not json");
            Assert.False(store.Load());
            Assert.True(store.HasPersistedFile);
            Assert.Empty(store.Snapshot());

            store.Hide(new[]
            {
                HiddenSession.Create(Session("a", null, AgentStatus.Idle), Now, true),
                HiddenSession.Create(Session("b", null, AgentStatus.Running), Now, false),
            });
            Assert.Equal(2, store.Snapshot().Count);
            Assert.True(store.Remove("missing") == false);
            Assert.Equal(2, store.Clear());
            Assert.Empty(store.Snapshot());

            var reloaded = new HiddenSessionStore(directory.FullName);
            Assert.True(reloaded.Load());
            Assert.Empty(reloaded.Snapshot());
        }
        finally
        {
            try
            {
                directory.Delete(recursive: true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void StoreSeedsFromSettingsHiddenSessionMirror()
    {
        var settings = new OpenBarSettings
        {
            HiddenSessions = new List<HiddenSession>
            {
                new()
                {
                    SessionId = "ses_migrated",
                    Title = "Migrated",
                    HiddenWhileIdle = true,
                    HiddenAt = Now,
                },
            },
        };
        var store = new HiddenSessionStore(null, null, settings.HiddenSessions);

        Assert.Single(store.Snapshot());
        Assert.True(store.IsHidden("ses_migrated"));
    }

    private static OpenBarSettings SettingsWithHidden(params HiddenSession[] hidden) => new()
    {
        HiddenSessions = hidden.ToList(),
    };

    private static AgentSnapshot Snapshot(IReadOnlyList<AgentSession> sessions) => new()
    {
        Sessions = sessions,
        Connection = ConnectionState.Connected,
        ObservedAt = Now,
        LastSuccessAt = Now,
        Source = "Test",
        Coverage = new AgentSnapshotCoverage
        {
            SessionScope = CoverageScope.Global,
            SessionsComplete = true,
            SessionsFetched = sessions.Count,
            SessionPages = 1,
            SessionPageSize = 100,
            LiveStatusAvailable = true,
            AttentionScope = CoverageScope.PerSession,
            AttentionCandidates = sessions.Count,
            AttentionChecked = sessions.Count,
            AttentionPending = sessions.Count(session => session.PendingInput != PendingInputKind.None),
            PermissionApiAvailable = true,
            FormApiAvailable = true,
        },
    };

    private static AgentSession Session(
        string id,
        string? parent,
        AgentStatus status,
        DateTimeOffset? activity = null,
        PendingInputKind pending = PendingInputKind.None,
        bool unread = false,
        string project = "AgentPulse")
    {
        var resolvedActivity = activity ?? Now.AddMinutes(-1);
        var requests = pending == PendingInputKind.None
            ? Array.Empty<PendingRequest>()
            : new[] { new PendingRequest($"request:{id}:{pending}", pending) };

        return new AgentSession
        {
            Id = id,
            ParentId = parent,
            Title = id,
            ProjectName = project,
            ProjectPath = $@"C:\synthetic\{project}",
            Status = status,
            LastActivity = resolvedActivity,
            PendingInput = pending,
            PendingRequests = requests,
            PendingVerified = true,
            AttentionState = pending == PendingInputKind.None
                ? AttentionVerification.VerifiedClear
                : AttentionVerification.VerifiedPending,
            IdleAt = status is AgentStatus.Completed or AgentStatus.Failed ? resolvedActivity : null,
            ViewedAt = status == AgentStatus.Completed ? (unread ? null : resolvedActivity) : null,
            BusyAt = status == AgentStatus.Running ? resolvedActivity : null,
            Outcome = status switch
            {
                AgentStatus.Completed => "succeeded",
                AgentStatus.Failed => "failed",
                _ => null,
            },
            CompletedAt = status == AgentStatus.Completed ? resolvedActivity : null,
        };
    }
}
