using OpenBar.Core.Models;
using OpenBar.Core.Providers;
using OpenBar.Core.Providers.OpenCode;
using OpenBar.Core.Settings;
using OpenBar.Core.State;
using OpenBar.Widget.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WidBar.SDK;

namespace OpenBar.Widget;

/// <summary>
/// One WidBar plugin instance per placed taskbar copy. Instances with compatible
/// provider settings share one process-wide feed and notification tracker;
/// project filters, density and rendering stay per instance. Polling remains
/// active while the preview is hidden so alerts are not lost.
/// </summary>
public sealed class OpenBarPlugin :
    WidgetPluginBase,
    IConfigurableWidgetPlugin,
    IWidgetFlyoutLifecycle
{
    private OpenBarSettings _settings = new();
    private HiddenSessionStore _hiddenStore = new(null);
    private OpenBarLease? _lease;
    private OpenCodeCliTransportLease? _openCodeLease;
    private CancellationTokenSource? _lifetimeCts;
    private CancellationTokenSource? _restartCts;
    private DispatcherQueue? _dispatcher;
    private AgentSnapshot _latest = AgentSnapshot.Empty("Mock data");
    private AgentNotificationState _notifications = AgentNotificationState.Empty;
    private PreviewView? _preview;
    private FlyoutView? _flyout;
    private SessionMarkReadService? _markRead;
    private OpenCodeUnreadDiscoveryService? _discovery;
    private BulkMarkReadService? _bulkRead;
    private ActivitySpinnerDriver? _spinner;
    private bool _previewVisible = true;
    private bool _flyoutVisible;
    private bool _disposed;

    public override string Id => "com.ekin.agentpulse";

    public override string Name => "OpenBar";

    public override string Version => "0.2.2";

    public override int PreviewLogicalWidth =>
        _settings.Density == DisplayDensity.Compact ? 136 : 176;

    public override int FlyoutWidth => 440;

    public override int FlyoutHeight => 560;

    public override async Task InitializeAsync(IWidgetContext context)
    {
        _settings = OpenBarSettings.FromJson(context.SettingsJson);
        _hiddenStore = new HiddenSessionStore(context.DataDirectory, WidgetLog.Write);
        var loadedHiddenStore = _hiddenStore.Load();
        if (!loadedHiddenStore && !_hiddenStore.HasPersistedFile && _settings.HiddenSessions.Count > 0)
        {
            // Migrate hidden records mirrored in Host settings JSON only when no
            // sidecar file exists yet. An existing corrupt sidecar must not be
            // resurrected from a potentially stale settings mirror.
            _hiddenStore.Hide(_settings.HiddenSessions);
        }

        SyncHiddenSettings();
        await base.InitializeAsync(context);

        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _previewVisible = context.IsPreviewVisible;
        context.PreviewVisibilityChanged += OnPreviewVisibilityChanged;

        _spinner = new ActivitySpinnerDriver(_dispatcher);
        _lifetimeCts = new CancellationTokenSource();
        await StartHubAsync(_settings, _lifetimeCts.Token);
        PublishState();
    }

    public override UIElement? CreatePreviewContent()
    {
        _preview = new PreviewView(
            _spinner ??= new ActivitySpinnerDriver(
                _dispatcher ?? DispatcherQueue.GetForCurrentThread()));
        _preview.SetVisible(_previewVisible);
        _preview.Update(BuildState(), _settings.Density);
        return _preview;
    }

    public override UIElement? CreateFlyoutContent()
    {
        _flyout = new FlyoutView(
            RefreshNowAsync,
            MarkSessionReadAsync,
            DiscoverUnreadAsync,
            MarkAllReadAsync,
            HideSessions,
            () => !string.IsNullOrWhiteSpace(_settings.ProjectFilter),
            _spinner ??= new ActivitySpinnerDriver(
                _dispatcher ?? DispatcherQueue.GetForCurrentThread()));
        _flyout.SetVisible(_flyoutVisible);
        _flyout.Update(BuildState());
        return _flyout;
    }

    public UIElement? CreateSettingsContent(IWidgetSettingsContext context)
    {
        var draft = OpenBarSettings.FromJson(context.SettingsJson);
        draft.HiddenSessions = _hiddenStore.Snapshot().ToList();
        return new SettingsView(draft, context, _hiddenStore, OnSettingsHiddenSessionsChanged);
    }

    public override void OnSettingsDraftChanged(string settingsJson)
    {
        var previous = _settings;
        _settings = OpenBarSettings.FromJson(settingsJson);
        // The per-instance hidden-session store is authoritative for immediate
        // flyout/restore behavior; host settings JSON carries a mirror only.
        SyncHiddenSettings();

        if (previous.Density != _settings.Density)
        {
            Context?.RequestPreviewRefresh();
        }

        PublishState();

        if (ProviderConfigurationChanged(previous, _settings))
        {
            ScheduleProviderRestart();
        }
    }

    public void OnFlyoutShown()
    {
        _flyoutVisible = true;
        _flyout?.SetVisible(true);
        PublishState();

        if (_latest.LastUpdated == DateTimeOffset.MinValue
            || DateTimeOffset.UtcNow - _latest.LastUpdated > TimeSpan.FromSeconds(5))
        {
            _ = RefreshNowAsync();
        }
    }

    public void OnFlyoutHidden()
    {
        // Focus return to the taskbar button is owned by the WidBar host
        // (the previous focus owner); the plugin does not move focus here.
        _flyoutVisible = false;
        _flyout?.SetVisible(false);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (Context is not null)
        {
            Context.PreviewVisibilityChanged -= OnPreviewVisibilityChanged;
        }

        _restartCts?.Cancel();
        _restartCts?.Dispose();
        _restartCts = null;

        _lifetimeCts?.Cancel();
        await StopHubAsync();
        await StopOperationServicesAsync();
        _lifetimeCts?.Dispose();
        _lifetimeCts = null;

        _preview?.StopAnimation();
        _preview = null;
        _flyout?.StopAnimation();
        _flyout = null;
        _spinner?.Dispose();
        _spinner = null;
        _markRead = null;
        _discovery = null;
        _bulkRead = null;

        await base.DisposeAsync();
    }

    private async Task StartHubAsync(OpenBarSettings settings, CancellationToken cancellationToken)
    {
        await StopHubAsync();

        if (_disposed)
        {
            return;
        }

        StartOperationServices(settings);

        OpenBarLease lease;
        try
        {
            lease = await OpenBarHubRegistry.Shared.AcquireAsync(
                settings,
                WidgetLog.Write,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            WidgetLog.Write(exception);
            return;
        }

        if (_disposed)
        {
            await lease.DisposeAsync();
            return;
        }

        lease.Changed += OnHubChanged;
        _lease = lease;
        _latest = lease.Hub.Current;
        _notifications = lease.Hub.Notifications;
    }

    private async Task StopHubAsync()
    {
        var lease = _lease;
        _lease = null;
        if (lease is null)
        {
            return;
        }

        lease.Changed -= OnHubChanged;
        try
        {
            await lease.DisposeAsync();
        }
        catch (Exception exception)
        {
            WidgetLog.Write(exception);
        }
    }

    /// <summary>
    /// Mark-read and bulk-discovery operations share the same persistent
    /// OpenCode transport as polling. Acquiring the replacement lease before
    /// releasing the previous one keeps the server alive across a settings
    /// restart when the CLI path is unchanged.
    /// </summary>
    private void StartOperationServices(OpenBarSettings settings)
    {
        if (settings.Provider != ActivityProviderKind.OpenCodeCli)
        {
            StopOperationServices();
            return;
        }

        OpenCodeCliTransportLease lease;
        try
        {
            lease = OpenCodeCliTransportRegistry.Shared.Acquire(
                settings.OpenCodeCliPath,
                log: WidgetLog.Write);
        }
        catch (Exception exception)
        {
            WidgetLog.Write(exception);
            StopOperationServices();
            return;
        }

        var previous = _openCodeLease;
        _openCodeLease = lease;

        var operations = SessionOperationCoordinator.Shared;
        _markRead = new SessionMarkReadService(
            () => lease.Transport,
            () => lease.Transport,
            WidgetLog.Write,
            operations);
        _discovery = new OpenCodeUnreadDiscoveryService(
            () => lease.Transport,
            WidgetLog.Write);
        _bulkRead = new BulkMarkReadService(
            _markRead,
            operations,
            maxConcurrency: 3,
            WidgetLog.Write);

        if (previous is not null)
        {
            _ = DisposeLeaseAsync(previous);
        }
    }

    private void StopOperationServices()
    {
        var lease = _openCodeLease;
        _openCodeLease = null;
        _markRead = null;
        _discovery = null;
        _bulkRead = null;

        if (lease is not null)
        {
            _ = DisposeLeaseAsync(lease);
        }
    }

    private async Task StopOperationServicesAsync()
    {
        var lease = _openCodeLease;
        _openCodeLease = null;
        _markRead = null;
        _discovery = null;
        _bulkRead = null;

        if (lease is not null)
        {
            try
            {
                await lease.DisposeAsync();
            }
            catch (Exception exception)
            {
                WidgetLog.Write(exception);
            }
        }
    }

    private static async Task DisposeLeaseAsync(OpenCodeCliTransportLease lease)
    {
        try
        {
            await lease.DisposeAsync();
        }
        catch
        {
            // The transport logs its own shutdown failures.
        }
    }

    private void OnHubChanged(object? sender, OpenBarHubSnapshot snapshot)
    {
        _latest = snapshot.Snapshot;
        _notifications = snapshot.Notifications;

        var dispatcher = _dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        dispatcher.TryEnqueue(() =>
        {
            if (!_disposed)
            {
                PublishState();
            }
        });
    }

    private void OnPreviewVisibilityChanged(object? sender, bool isVisible)
    {
        _previewVisible = isVisible;
        _preview?.SetVisible(isVisible);

        if (isVisible)
        {
            PublishState();
        }
    }

    private Task<UnreadDiscoveryResult> DiscoverUnreadAsync(CancellationToken cancellationToken)
    {
        var discovery = _discovery;
        return discovery is null
            ? Task.FromResult(UnreadDiscoveryResult.Failed(
                "Bulk discovery is unavailable.",
                TimeSpan.Zero))
            : DiscoverUnreadCoreAsync(discovery, cancellationToken);
    }

    private async Task<UnreadDiscoveryResult> DiscoverUnreadCoreAsync(
        OpenCodeUnreadDiscoveryService discovery,
        CancellationToken cancellationToken)
    {
        var result = await discovery.DiscoverAsync(cancellationToken);
        if (!result.Succeeded)
        {
            return result;
        }

        // Hidden sessions are excluded before confirmation and before any
        // bulk mark-read write; discovery itself remains read-only and complete.
        var hiddenIds = _hiddenStore.Snapshot().Select(entry => entry.SessionId);
        return HiddenSessionPolicy.FilterDiscovery(result, hiddenIds);
    }

    private int HideSessions(IReadOnlyList<AgentSession> sessions)
    {
        if (sessions is null || sessions.Count == 0)
        {
            return 0;
        }

        var hiddenAt = DateTimeOffset.UtcNow;
        var records = sessions
            .Where(session => !string.IsNullOrWhiteSpace(session.Id))
            .Select(session => HiddenSessionPolicy.CreateManualRecord(session, hiddenAt))
            .ToList();
        if (records.Count == 0)
        {
            return 0;
        }

        var changed = _hiddenStore.Hide(records);
        if (changed > 0)
        {
            SyncHiddenSettings();
            PublishState();
            Context?.RequestPreviewRefresh();
        }

        return changed;
    }

    private void OnSettingsHiddenSessionsChanged()
    {
        SyncHiddenSettings();
        PublishState();
        Context?.RequestPreviewRefresh();
    }

    private void SyncHiddenSettings()
    {
        _settings.HiddenSessions = _hiddenStore.Snapshot().ToList();
    }

    private async Task<BulkMarkReadResult> MarkAllReadAsync(
        UnreadDiscoveryResult discovery,
        IProgress<BulkMarkReadProgress> progress,
        CancellationToken cancellationToken)
    {
        var bulk = _bulkRead;
        if (bulk is null)
        {
            return new BulkMarkReadResult(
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
                Message: "Bulk Mark all read is unavailable.",
                Results: Array.Empty<BulkSessionResult>(),
                Elapsed: TimeSpan.Zero);
        }

        var result = await bulk.MarkAllAsync(discovery, progress, cancellationToken);
        if (result.Started)
        {
            // Retain every authoritative acknowledgement on the shared hub
            // BEFORE refreshing, so the refresh cannot resurrect a stale
            // unread row for a completion that is already viewed.
            var hub = _lease?.Hub;
            if (hub is not null)
            {
                foreach (var item in result.Results)
                {
                    if (item.AcknowledgedIdle is { } acknowledged
                        && item.Status is SessionMarkReadStatus.Marked
                            or SessionMarkReadStatus.MarkedWithNewerActivity
                            or SessionMarkReadStatus.AlreadyRead)
                    {
                        hub.AcknowledgeViewed(item.SessionId, acknowledged);
                    }
                }
            }

            await RefreshNowAsync();
        }

        return result;
    }

    private async Task<SessionMarkReadResult> MarkSessionReadAsync(AgentSession session)
    {
        if (_hiddenStore.IsHidden(session.Id))
        {
            return new SessionMarkReadResult(
                SessionMarkReadStatus.NoCompletion,
                "This session is hidden in OpenBar. Restore it from Settings before marking it read.",
                session.Id);
        }

        var service = _markRead;
        if (service is null || session.IdleAt is not { } observedIdle)
        {
            return new SessionMarkReadResult(
                SessionMarkReadStatus.NoCompletion,
                "This completion cannot be marked read.",
                session.Id);
        }

        var result = await service.MarkReadAsync(session.Id, observedIdle);

        // Only the clean case can be applied immediately. If a newer
        // completion arrived, keep the row unread and let the authoritative
        // refresh replace the snapshot.
        if (result.Status == SessionMarkReadStatus.Marked
            && result.AcknowledgedIdle is { } acknowledged)
        {
            ApplyVerifiedRead(session.Id, acknowledged);
            PublishState();
        }

        // Retain the authoritative viewed watermark on the shared hub for
        // every acknowledged outcome, including AlreadyRead (no write was
        // made, but OpenCode already reports the completion viewed). Without
        // this, a later stale/truncated poll resurrects the unread row
        // SessionNotFound keeps its DismissMissingSession path.
        if (result.AcknowledgedIdle is { } hubAcknowledged
            && result.Status is SessionMarkReadStatus.Marked
                or SessionMarkReadStatus.MarkedWithNewerActivity
                or SessionMarkReadStatus.AlreadyRead)
        {
            _lease?.Hub.AcknowledgeViewed(session.Id, hubAcknowledged);
        }

        if (result.Status == SessionMarkReadStatus.SessionNotFound)
        {
            // A 404 means this temporary session has been removed from OpenCode.
            // Dismiss the orphan locally; it has no authoritative viewed state to write.
            _lease?.Hub.DismissMissingSession(session.Id);
        }

        if (result.ShouldRefresh)
        {
            _ = RefreshAfterMarkReadAsync();
        }

        return result;
    }

    /// <summary>
    /// Applies only the verified acknowledgement to the current snapshot so the
    /// badge and green count clear immediately. A newer completion keeps its
    /// own idle watermark above the acknowledged value and therefore stays
    /// unread.
    /// </summary>
    private void ApplyVerifiedRead(string sessionId, DateTimeOffset acknowledged)
    {
        var sessions = _latest.Sessions
            .Select(session =>
            {
                if (!string.Equals(session.Id, sessionId, StringComparison.Ordinal))
                {
                    return session;
                }

                if (session.ViewedAt is { } viewed && viewed >= acknowledged)
                {
                    return session;
                }

                // A completion newer than the acknowledged watermark is never
                // hidden, even briefly.
                if (session.IdleAt is { } idle && idle > acknowledged)
                {
                    return session;
                }

                return session with { ViewedAt = acknowledged };
            })
            .ToList();

        _latest = _latest with { Sessions = sessions };
    }

    private async Task RefreshAfterMarkReadAsync()
    {
        try
        {
            await RefreshNowAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            WidgetLog.Write(exception);
        }
    }

    private async Task RefreshNowAsync()
    {
        var lease = _lease;
        if (lease is null)
        {
            return;
        }

        try
        {
            await lease.Hub.RefreshAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            WidgetLog.Write(exception);
        }

        PublishState();
    }

    private void PublishState()
    {
        if (_disposed)
        {
            return;
        }

        var state = BuildState();
        _preview?.Update(state, _settings.Density);

        if (_flyoutVisible)
        {
            _flyout?.Update(state);
        }
    }

    private PulseViewState BuildState()
    {
        var state = OpenBarStateBuilder.Build(_latest, _settings, DateTimeOffset.UtcNow, _notifications);
        if (state.AutoRestoredSessionIds.Count > 0)
        {
            _hiddenStore.RemoveMany(state.AutoRestoredSessionIds);
            SyncHiddenSettings();
        }

        return state;
    }

    private static bool ProviderConfigurationChanged(OpenBarSettings previous, OpenBarSettings current) =>
        previous.Provider != current.Provider
        || previous.MockScenario != current.MockScenario
        || !string.Equals(previous.OpenCodeCliPath, current.OpenCodeCliPath, StringComparison.OrdinalIgnoreCase)
        || previous.RefreshSeconds != current.RefreshSeconds;

    private void ScheduleProviderRestart()
    {
        _restartCts?.Cancel();
        _restartCts?.Dispose();
        _restartCts = new CancellationTokenSource();
        _ = RestartAfterDelayAsync(_restartCts.Token);
    }

    private async Task RestartAfterDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(750, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cancellationToken.IsCancellationRequested || _disposed)
        {
            return;
        }

        var dispatcher = _dispatcher;
        if (dispatcher is null)
        {
            _ = RestartHubOnUiThreadAsync();
            return;
        }

        dispatcher.TryEnqueue(() => _ = RestartHubOnUiThreadAsync());
    }

    private async Task RestartHubOnUiThreadAsync()
    {
        if (_disposed)
        {
            return;
        }

        var token = _lifetimeCts?.Token ?? CancellationToken.None;
        await StartHubAsync(_settings, token);
        PublishState();
    }
}
