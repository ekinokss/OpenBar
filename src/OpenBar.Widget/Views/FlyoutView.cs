using OpenBar.Core.Models;
using OpenBar.Core.Presentation;
using OpenBar.Core.State;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace OpenBar.Widget.Views;

/// <summary>
/// Flyout: connection health, aggregate counts, the parent/child session tree,
/// distinct status indicators, per-session native Mark read, and the explicitly
/// confirmed global Mark all read action. It never sends prompts, answers forms
/// or approves permissions.
///
/// Minimalist layout: flat summary strip (no dashboard cards), compact
/// unverified indicator beside the confirmed Needs you count, diagnostics in
/// tooltips only, and no persistent diagnostic footer. Genuine offline/stale
/// problems keep a compact banner; transient action feedback stays in a
/// collapsed-unless-active status row.
/// </summary>
public sealed class FlyoutView : Grid
{
    private readonly Button _connectionPill;
    private readonly TextBlock _connectionText;
    private readonly TextBlock _subtitleText;
    private readonly Border _diagnosticsPanel;
    private readonly TextBlock _diagnosticsText;
    private readonly Border _activeCell;
    private readonly Border _finishedCell;
    private readonly ScrollViewer _scrollViewer;
    private readonly TextBlock _activeValue;
    private readonly TextBlock _activeGlyph;
    private readonly TextBlock _attentionValue;
    private readonly TextBlock _unverifiedText;
    private readonly Border _attentionCell;
    private readonly TextBlock _finishedValue;
    private readonly InfoBar _banner;
    private readonly TextBlock _bulkLabel;
    private readonly Button _hideIdleButton;
    private readonly Button _markAllPersistentButton;
    private readonly StackPanel _list;
    private readonly StackPanel _footerStack;
    private readonly TextBlock _actionStatus;
    private readonly Button _cancelButton;
    private readonly Button _refreshButton;
    private readonly Func<Task> _refresh;
    private readonly Func<AgentSession, Task<SessionMarkReadResult>> _markRead;
    private readonly Func<CancellationToken, Task<UnreadDiscoveryResult>> _discover;
    private readonly Func<UnreadDiscoveryResult, IProgress<BulkMarkReadProgress>, CancellationToken, Task<BulkMarkReadResult>> _markAllRead;
    private readonly Func<IReadOnlyList<AgentSession>, int> _hideSessions;
    private readonly Func<bool> _projectFilterActive;
    private readonly ActivitySpinnerDriver _spinner;
    private readonly HashSet<string> _markingRead = new(StringComparer.Ordinal);
    private readonly HashSet<string> _hoveredRowIds = new(StringComparer.Ordinal);
    private readonly List<TextBlock> _spinnerTargets = new();
    private PulseViewState? _lastState;
    private bool _refreshing;
    private bool _bulkRunning;
    private CancellationTokenSource? _bulkCts;

    public FlyoutView(
        Func<Task> refresh,
        Func<AgentSession, Task<SessionMarkReadResult>> markRead,
        Func<CancellationToken, Task<UnreadDiscoveryResult>> discover,
        Func<UnreadDiscoveryResult, IProgress<BulkMarkReadProgress>, CancellationToken, Task<BulkMarkReadResult>> markAllRead,
        Func<IReadOnlyList<AgentSession>, int> hideSessions,
        Func<bool> projectFilterActive,
        ActivitySpinnerDriver spinner)
    {
        _refresh = refresh ?? throw new ArgumentNullException(nameof(refresh));
        _markRead = markRead ?? throw new ArgumentNullException(nameof(markRead));
        _discover = discover ?? throw new ArgumentNullException(nameof(discover));
        _markAllRead = markAllRead ?? throw new ArgumentNullException(nameof(markAllRead));
        _hideSessions = hideSessions ?? throw new ArgumentNullException(nameof(hideSessions));
        _projectFilterActive = projectFilterActive ?? throw new ArgumentNullException(nameof(projectFilterActive));
        _spinner = spinner ?? throw new ArgumentNullException(nameof(spinner));

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid
        {
            Margin = new Thickness(DesignTokens.PageHorizontalMargin, DesignTokens.HeaderTopMargin, DesignTokens.PageHorizontalMargin, 0),
            ColumnSpacing = DesignTokens.ControlSpacing,
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titles = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(ViewHelpers.Text("OpenBar", DesignTokens.TitleFontSize, semibold: true, brushKey: "TextFillColorPrimaryBrush", lineHeight: DesignTokens.TitleLineHeight));
        _subtitleText = ViewHelpers.Text("OpenCode activity", DesignTokens.SubtitleFontSize, brushKey: "TextFillColorSecondaryBrush");
        titles.Children.Add(_subtitleText);
        header.Children.Add(titles);

        _connectionText = ViewHelpers.Text("Offline", 10.5, semibold: true, brushKey: "SystemFillColorCriticalBrush");
        _connectionPill = new Button
        {
            Content = _connectionText,
            Padding = new Thickness(8, 3, 8, 3),
            MinHeight = DesignTokens.ButtonMinHeight,
            CornerRadius = new CornerRadius(DesignTokens.RadiusPill),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        ViewHelpers.UseBrush(_connectionPill, Microsoft.UI.Xaml.Controls.Primitives.ButtonBase.BackgroundProperty, "ControlFillColorSecondaryBrush");
        ViewHelpers.UseBrush(_connectionPill, Microsoft.UI.Xaml.Controls.Primitives.ButtonBase.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        _connectionPill.BorderThickness = new Thickness(1);
        ToolTipService.SetToolTip(_connectionPill, "Connection and coverage diagnostics");
        AutomationProperties.SetName(_connectionPill, "Connection and coverage diagnostics");
        AutomationProperties.SetHelpText(_connectionPill, "Toggle coverage diagnostics. Hover or activate for checked and unverified counts.");
        _connectionPill.Click += (_, _) => ToggleDiagnostics();
        Grid.SetColumn(_connectionPill, 1);
        header.Children.Add(_connectionPill);

        _refreshButton = new Button
        {
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 14 },
            Width = DesignTokens.IconButtonSize,
            Height = DesignTokens.IconButtonSize,
            MinWidth = DesignTokens.MinTouchTarget,
            MinHeight = DesignTokens.MinTouchTarget,
            Padding = new Thickness(0),
            Background = null,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(DesignTokens.RadiusCard),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(_refreshButton, "Refresh read-only activity");
        AutomationProperties.SetName(_refreshButton, "Refresh OpenCode activity");
        AutomationProperties.SetHelpText(_refreshButton, "Refresh read-only OpenCode activity.");
        AutomationProperties.SetAutomationId(_refreshButton, "refresh-activity");
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        Grid.SetColumn(_refreshButton, 2);
        header.Children.Add(_refreshButton);

        Children.Add(header);
        Grid.SetRow(header, 0);

        var summary = new Grid
        {
            Margin = new Thickness(DesignTokens.PageHorizontalMargin, DesignTokens.SummaryTopMargin, DesignTokens.PageHorizontalMargin, 0),
            ColumnSpacing = 16,
        };
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        (_activeValue, _activeGlyph, _activeCell, _) = BuildSummaryCell(
            "Active",
            StatusVisualPolicy.ActiveBrushKey,
            StatusIndicatorKind.Spinner,
            ActivitySpinner.Frames[0],
            showUnverified: false);
        (_attentionValue, _, _attentionCell, _unverifiedText) = BuildSummaryCell(
            "Needs you",
            StatusVisualPolicy.AttentionBrushKey,
            StatusIndicatorKind.Clock,
            StatusVisualPolicy.ClockGlyph,
            showUnverified: true);
        (_finishedValue, _, _finishedCell, _) = BuildSummaryCell(
            "Finished",
            StatusVisualPolicy.FinishedBrushKey,
            StatusIndicatorKind.Check,
            StatusVisualPolicy.CheckGlyph,
            showUnverified: false);

        ToolTipService.SetToolTip(
            _activeCell,
            "Sessions executing now.");
        ToolTipService.SetToolTip(
            _attentionCell,
            "Sessions with a confirmed permission, question or form request.");
        ToolTipService.SetToolTip(
            _finishedCell,
            "Successful completions in the last 30 minutes.");
        AutomationProperties.SetName(_activeCell, "Active, sessions executing now");
        AutomationProperties.SetName(_attentionCell, "Needs you, confirmed waiting sessions");
        AutomationProperties.SetName(_finishedCell, "Finished, successful completions in the last 30 minutes");

        summary.Children.Add(_activeCell);
        summary.Children.Add(_attentionCell);
        summary.Children.Add(_finishedCell);
        Grid.SetColumn(_attentionCell, 1);
        Grid.SetColumn(_finishedCell, 2);

        Children.Add(summary);
        Grid.SetRow(summary, 1);

        // Persistent bulk row directly under the summary strip: always
        // visible regardless of list contents, scroll or rendering caps.
        _bulkLabel = ViewHelpers.Text(string.Empty, 13, semibold: true, brushKey: "TextFillColorPrimaryBrush");
        _bulkLabel.VerticalAlignment = VerticalAlignment.Center;

        _markAllPersistentButton = new Button
        {
            Content = "Mark all read",
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Padding = new Thickness(12, 5, 12, 5),
            MinWidth = 104,
            MinHeight = DesignTokens.ButtonMinHeight,
            CornerRadius = new CornerRadius(DesignTokens.RadiusSmall),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(
            _markAllPersistentButton,
            "Scan all projects for eligible unread successful completions, then ask before marking them read.");
        AutomationProperties.SetAutomationId(_markAllPersistentButton, "mark-all-read");
        AutomationProperties.SetName(_markAllPersistentButton, "Mark all unread sessions read");
        AutomationProperties.SetHelpText(
            _markAllPersistentButton,
            "Discover all unread successful root completions across projects. A confirmation is required. Pending questions and permissions are not answered.");
        _markAllPersistentButton.Click += async (_, _) => await StartBulkAsync();

        _hideIdleButton = new Button
        {
            Content = "Hide idle sessions",
            FontSize = 11,
            Padding = new Thickness(10, 4, 10, 4),
            MinHeight = DesignTokens.ButtonMinHeight,
            CornerRadius = new CornerRadius(DesignTokens.RadiusSmall),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        AutomationProperties.SetAutomationId(_hideIdleButton, "hide-idle-sessions");
        AutomationProperties.SetName(_hideIdleButton, "Hide idle sessions");
        AutomationProperties.SetHelpText(
            _hideIdleButton,
            "Hides visible idle sessions in OpenBar only. OpenCode sessions are never changed. Restore hidden sessions from Settings.");
        ToolTipService.SetToolTip(
            _hideIdleButton,
            "Hide visible idle sessions in OpenBar only. OpenCode is unchanged; restore them from Settings.");
        _hideIdleButton.Click += (_, _) => HideIdleSessions();

        var bulkActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = DesignTokens.ControlSpacing,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        bulkActions.Children.Add(_hideIdleButton);
        bulkActions.Children.Add(_markAllPersistentButton);

        var bulkRow = new Grid
        {
            Margin = new Thickness(DesignTokens.PageHorizontalMargin, 8, DesignTokens.PageHorizontalMargin, 0),
            ColumnSpacing = DesignTokens.ControlSpacing,
        };
        bulkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bulkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bulkRow.Children.Add(_bulkLabel);
        Grid.SetColumn(bulkActions, 1);
        bulkRow.Children.Add(bulkActions);
        Children.Add(bulkRow);
        Grid.SetRow(bulkRow, 2);

        _banner = new InfoBar
        {
            Margin = new Thickness(DesignTokens.PageHorizontalMargin, 10, DesignTokens.PageHorizontalMargin, 0),
            IsOpen = false,
            IsClosable = false,
            Severity = InfoBarSeverity.Warning,
        };

        _diagnosticsText = ViewHelpers.Text(string.Empty, 10.5, brushKey: "TextFillColorSecondaryBrush");
        _diagnosticsText.TextWrapping = TextWrapping.Wrap;
        _diagnosticsPanel = new Border
        {
            Child = _diagnosticsText,
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(DesignTokens.PageHorizontalMargin, 10, DesignTokens.PageHorizontalMargin, 0),
            CornerRadius = new CornerRadius(DesignTokens.RadiusCard),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
        };
        ViewHelpers.UseBrush(_diagnosticsPanel, Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        ViewHelpers.UseBrush(_diagnosticsPanel, Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        AutomationProperties.SetName(_diagnosticsPanel, "Coverage diagnostics");

        var noticeStack = new StackPanel { Spacing = 0 };
        noticeStack.Children.Add(_diagnosticsPanel);
        noticeStack.Children.Add(_banner);
        Children.Add(noticeStack);
        Grid.SetRow(noticeStack, 3);

        _list = new StackPanel { Spacing = DesignTokens.GroupSpacing, Padding = new Thickness(0, 2, 6, 2) };
        _scrollViewer = new ScrollViewer
        {
            Margin = new Thickness(DesignTokens.PageHorizontalMargin - 10, 8, DesignTokens.PageHorizontalMargin - 10, 0),
            Content = _list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        Children.Add(_scrollViewer);
        Grid.SetRow(_scrollViewer, 4);

        _footerStack = new StackPanel
        {
            Margin = new Thickness(DesignTokens.PageHorizontalMargin, 6, DesignTokens.PageHorizontalMargin, 12),
            Spacing = 1,
            Visibility = Visibility.Collapsed,
        };
        _actionStatus = ViewHelpers.Text(string.Empty, 10.5, brushKey: "TextFillColorSecondaryBrush");
        _actionStatus.TextWrapping = TextWrapping.Wrap;
        _actionStatus.VerticalAlignment = VerticalAlignment.Center;
        _actionStatus.Visibility = Visibility.Collapsed;
        // WinAppSDK 2.6 does expose AutomationLiveSetting; announce status
        // changes politely (the tree also carries them for browse-mode reading).
        AutomationProperties.SetLiveSetting(_actionStatus, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);

        _cancelButton = new Button
        {
            Content = "Cancel",
            FontSize = 11,
            Padding = new Thickness(10, 4, 10, 4),
            MinWidth = 64,
            MinHeight = DesignTokens.ButtonMinHeight,
            CornerRadius = new CornerRadius(DesignTokens.RadiusSmall),
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetName(_cancelButton, "Cancel Mark all read");
        AutomationProperties.SetAutomationId(_cancelButton, "cancel-mark-all-read");
        ToolTipService.SetToolTip(_cancelButton, "Stop after the current session operation");
        _cancelButton.Click += (_, _) =>
        {
            _bulkCts?.Cancel();
            ShowActionStatus(
                "Cancelling after the current session operation. Completed acknowledgements are not rolled back.",
                "SystemFillColorCautionBrush");
        };

        var actionRow = new Grid { ColumnSpacing = 8 };
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actionRow.Children.Add(_actionStatus);
        Grid.SetColumn(_cancelButton, 1);
        actionRow.Children.Add(_cancelButton);

        _footerStack.Children.Add(actionRow);

        Children.Add(_footerStack);
        Grid.SetRow(_footerStack, 5);

        Loaded += (_, _) =>
        {
            // Re-apply recorded brushes now that the tree has a resolved
            // theme (elements created while detached captured the app theme).
            ViewHelpers.ApplyTheme(this);
            NameHostSettingsButton();
            _spinner.SetGroupVisible("flyout", true);
            Reapply();
        };
        Unloaded += (_, _) =>
        {
            _spinner.SetGroupVisible("flyout", false);
        };
        ActualThemeChanged += (_, _) =>
        {
            ViewHelpers.ApplyTheme(this);
            Reapply();
        };
        KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Escape && _bulkRunning)
            {
                _bulkCts?.Cancel();
                ShowActionStatus(
                    "Cancelling after the current session operation. Completed acknowledgements are not rolled back.",
                    "SystemFillColorCautionBrush");
                args.Handled = true;
            }
        };
    }

    private void ToggleDiagnostics()
    {
        _diagnosticsPanel.Visibility = _diagnosticsPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    public void SetVisible(bool visible)
    {
        _spinner.SetGroupVisible("flyout", visible);
        if (visible)
        {
            Reapply();
            // Defined initial focus: Refresh (non-destructive first control).
            // Only when loaded in a visual tree; focusing a detached element
            // is unsafe (and a managed try/catch cannot catch native faults).
            if (IsLoaded)
            {
                try
                {
                    _refreshButton.Focus(FocusState.Programmatic);
                }
                catch
                {
                }
            }
        }
    }

    public void StopAnimation()
    {
        _spinner.RemoveGroup("flyout");
    }

    public void Update(PulseViewState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _lastState = state;
        var presentation = FlyoutPresentation.From(state);

        _connectionText.Text = presentation.ConnectionLabel;
        ViewHelpers.UseBrush(_connectionText, TextBlock.ForegroundProperty, presentation.ConnectionBrushKey);
        _diagnosticsText.Text = presentation.DiagnosticsText;
        ToolTipService.SetToolTip(_connectionPill, presentation.DiagnosticsText);
        AutomationProperties.SetHelpText(_connectionPill, presentation.DiagnosticsText);
        _subtitleText.Text = state.IsDisconnected
            ? "OpenCode · offline"
            : state.IsStale
                ? "OpenCode · stale"
                : string.Equals(state.Source, "Mock data", StringComparison.OrdinalIgnoreCase)
                    ? "Mock activity"
                    : "OpenCode activity";
        _bulkLabel.Text = state.UnreadCount == 1
            ? "1 unread completion"
            : state.UnreadCount > 1
                ? $"{state.UnreadCount} unread completions"
                : string.Empty;
        _markAllPersistentButton.Content = _bulkRunning ? "Marking…" : "Mark all read";
        _markAllPersistentButton.IsEnabled = !(state.IsDisconnected || _bulkRunning || _markingRead.Count > 0);
        _hideIdleButton.IsEnabled = state.HideableIdleCount > 0
            && !_bulkRunning
            && _markingRead.Count == 0;
        var lowerBoundSuffix = state.SessionsTruncated || state.MissingActiveSessions > 0 ? "+" : string.Empty;
        AutomationProperties.SetName(
            _activeCell,
            state.IsStale
                ? $"Active, {state.ActiveCount}{lowerBoundSuffix} executing, stale, last known"
                : $"Active, {state.ActiveCount}{lowerBoundSuffix} executing now");
        AutomationProperties.SetName(
            _finishedCell,
            $"Finished, {state.FinishedCount}{lowerBoundSuffix} successful completions in the last 30 minutes");

        _activeValue.Text = presentation.ActiveText;
        _attentionValue.Text = presentation.AttentionText;
        _finishedValue.Text = presentation.FinishedText;
        _unverifiedText.Text = presentation.UnverifiedText ?? string.Empty;
        _unverifiedText.Visibility = presentation.UnverifiedText is null
            ? Visibility.Collapsed
            : Visibility.Visible;
        ToolTipService.SetToolTip(_connectionPill, presentation.DiagnosticsText);
        AutomationProperties.SetName(
            _attentionCell,
            presentation.UnverifiedText is null
                ? "Needs you, confirmed waiting sessions"
                : $"Needs you, {presentation.AttentionText} confirmed waiting sessions, {presentation.UnverifiedText}");
        ToolTipService.SetToolTip(
            _attentionCell,
            "Sessions with a confirmed permission, question or form request.\n" + presentation.DiagnosticsText);
        AutomationProperties.SetHelpText(_attentionCell, presentation.DiagnosticsText);
        ViewHelpers.UseBrush(
            _attentionValue,
            TextBlock.ForegroundProperty,
            state.AttentionCount == 0 && state.UnverifiedAttentionCount > 0
                ? "TextFillColorTertiaryBrush"
                : StatusVisualPolicy.AttentionBrushKey);
        ViewHelpers.UseBrush(
            _activeGlyph,
            TextBlock.ForegroundProperty,
            state.IsStale || state.ActiveCount == 0
                ? "TextFillColorTertiaryBrush"
                : StatusVisualPolicy.ActiveBrushKey);
        if (state.IsStale || state.ActiveCount == 0)
        {
            _activeGlyph.Text = ActivitySpinner.Frames[0];
        }

        if (presentation.Banner is { } banner)
        {
            _banner.Severity = banner.Severity switch
            {
                BannerSeverity.Error => InfoBarSeverity.Error,
                BannerSeverity.Warning => InfoBarSeverity.Warning,
                BannerSeverity.Success => InfoBarSeverity.Success,
                _ => InfoBarSeverity.Informational,
            };
            _banner.Title = banner.Title;
            _banner.Message = banner.Message;
            _banner.IsOpen = true;
        }
        else
        {
            _banner.IsOpen = false;
        }

        RenderList(state);

        var targets = new List<TextBlock>(_spinnerTargets);
        if (!state.IsStale && state.ActiveCount > 0)
        {
            targets.Add(_activeGlyph);
        }

        _spinner.SetTargets("flyout", targets);
        _cancelButton.Visibility = _bulkRunning ? Visibility.Visible : Visibility.Collapsed;
        UpdateFooterVisibility();
    }

    private void RenderList(PulseViewState state)
    {
        var focusKey = CaptureFocusKey();
        var scrollOffset = _scrollViewer.VerticalOffset;
        RenderListCore(state);
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (scrollOffset > 0)
            {
                _scrollViewer.ScrollToVerticalOffset(scrollOffset);
            }

            RestoreFocus(focusKey);
        });
    }

    private string? CaptureFocusKey()
    {
        try
        {
            var focused = FocusManager.GetFocusedElement(XamlRoot) as FrameworkElement;
            if (focused is null)
            {
                return null;
            }

            var automationId = AutomationProperties.GetAutomationId(focused);
            if (!string.IsNullOrWhiteSpace(automationId))
            {
                return "id:" + automationId;
            }

            var name = AutomationProperties.GetName(focused);
            return string.IsNullOrWhiteSpace(name)
                ? null
                : "name:" + focused.GetType().Name + ":" + name;
        }
        catch
        {
            return null;
        }
    }

    private void RestoreFocus(string? focusKey)
    {
        if (string.IsNullOrWhiteSpace(focusKey))
        {
            return;
        }

        try
        {
            foreach (var element in Descendants(this))
            {
                if (element is not Control control || !control.IsEnabled || !control.IsLoaded)
                {
                    continue;
                }

                var matches = focusKey.StartsWith("id:", StringComparison.Ordinal)
                    ? string.Equals(AutomationProperties.GetAutomationId(element), focusKey[3..], StringComparison.Ordinal)
                    : string.Equals(
                        "name:" + element.GetType().Name + ":" + AutomationProperties.GetName(element),
                        focusKey,
                        StringComparison.Ordinal);
                if (matches)
                {
                    control.Focus(FocusState.Programmatic);
                    return;
                }
            }

            // The captured control vanished (e.g. its session resolved):
            // fall back to Refresh, the defined non-destructive target.
            if (_refreshButton.IsLoaded)
            {
                _refreshButton.Focus(FocusState.Programmatic);
            }
        }
        catch
        {
        }
    }

    // The settings gear is host chrome (FlyoutHostWindow), not plugin content,
    // and the SDK exposes no naming hook for it. Name it defensively: exactly
    // one unnamed Button outside this subtree in the window root is the gear.
    private void NameHostSettingsButton()
    {
        try
        {
            var root = XamlRoot?.Content as DependencyObject;
            if (root is null)
            {
                return;
            }

            var candidates = new List<Button>();
            foreach (var element in Descendants(root))
            {
                if (element is not Button button)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)))
                {
                    continue;
                }

                var inside = false;
                for (DependencyObject? p = button; p is not null; p = VisualTreeHelper.GetParent(p))
                {
                    if (ReferenceEquals(p, this))
                    {
                        inside = true;
                        break;
                    }
                }

                if (!inside)
                {
                    candidates.Add(button);
                }
            }

            if (candidates.Count == 1)
            {
                AutomationProperties.SetName(candidates[0], "OpenBar settings");
                AutomationProperties.SetHelpText(candidates[0], "Open settings for this widget instance.");
            }
        }
        catch
        {
        }
    }

    private static IEnumerable<FrameworkElement> Descendants(DependencyObject root)
    {
        if (root is FrameworkElement element)
        {
            yield return element;
        }

        if (root is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                foreach (var descendant in Descendants(child))
                {
                    yield return descendant;
                }
            }
        }
        else if (root is Border border && border.Child is not null)
        {
            foreach (var descendant in Descendants(border.Child))
            {
                yield return descendant;
            }
        }
        else if (root is ContentControl content && content.Content is DependencyObject contentRoot)
        {
            foreach (var descendant in Descendants(contentRoot))
            {
                yield return descendant;
            }
        }
        else if (root is ContentPresenter presenter && presenter.Content is DependencyObject presenterRoot)
        {
            foreach (var descendant in Descendants(presenterRoot))
            {
                yield return descendant;
            }
        }
    }

    private void RenderListCore(PulseViewState state)
    {
        _list.Children.Clear();
        _spinnerTargets.Clear();
        var renderedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in state.Groups.Concat(state.EarlierUnread))
        {
            renderedIds.Add(group.Root.Id);
            foreach (var child in group.Children)
            {
                renderedIds.Add(child.Session.Id);
            }
        }

        _hoveredRowIds.RemoveWhere(id => !renderedIds.Contains(id));

        if (state.Groups.Count == 0 && state.EarlierUnread.Count == 0)
        {
            var hasHidden = state.HiddenSessionCount > 0;
            var empty = new StackPanel
            {
                Spacing = 3,
                Margin = new Thickness(0, 32, 0, 24),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            empty.Children.Add(ViewHelpers.Text(
                state.IsDisconnected
                    ? "No OpenCode connection"
                    : hasHidden
                        ? "No visible sessions"
                        : "No current activity",
                14,
                semibold: true,
                brushKey: "TextFillColorPrimaryBrush"));
            empty.Children.Add(ViewHelpers.Text(
                state.IsDisconnected
                    ? "Start OpenCode or set its CLI path in OpenBar settings."
                    : hasHidden
                        ? (state.HiddenSessionCount == 1
                            ? "1 session is hidden in OpenBar. Restore it from Settings."
                            : $"{state.HiddenSessionCount} sessions are hidden in OpenBar. Restore them from Settings.")
                        : "No active, waiting or recently finished sessions.",
                11,
                brushKey: "TextFillColorSecondaryBrush"));
            _list.Children.Add(empty);
            return;
        }

        var rendered = 0;
        var earlierReserve = Math.Min(state.EarlierUnread.Count, 6);
        var groupCap = Math.Max(1, FlyoutPresentation.MaxRenderedSessions - earlierReserve);
        foreach (var group in state.Groups)
        {
            if (rendered >= groupCap)
            {
                break;
            }

            var remainingChildren = Math.Max(0, groupCap - rendered - 1);
            _list.Children.Add(BuildGroupCard(group, remainingChildren));
            rendered += 1 + Math.Min(group.Children.Count, remainingChildren);
        }

        if (state.EarlierUnread.Count == 0 || rendered >= FlyoutPresentation.MaxRenderedSessions)
        {
            return;
        }

        _list.Children.Add(BuildEarlierUnreadHeader());

        foreach (var group in state.EarlierUnread)
        {
            if (rendered >= FlyoutPresentation.MaxRenderedSessions)
            {
                break;
            }

            _list.Children.Add(BuildGroupCard(group, maxChildren: 0));
            rendered++;
        }
    }

    private Grid BuildEarlierUnreadHeader()
    {
        var text = new StackPanel { Spacing = 1 };
        text.Children.Add(ViewHelpers.Text(
            "Earlier unread",
            13,
            semibold: true,
            brushKey: "TextFillColorPrimaryBrush"));
        text.Children.Add(ViewHelpers.Text(
            "Finished earlier · still unread",
            10,
            brushKey: "TextFillColorSecondaryBrush"));

        var grid = new Grid
        {
            ColumnSpacing = 8,
            Margin = new Thickness(2, 12, 0, 0),
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(text);
        AutomationProperties.SetName(grid, "Earlier unread");
        return grid;
    }

    private async Task StartBulkAsync()
    {
        if (_bulkRunning)
        {
            return;
        }

        _bulkRunning = true;
        _bulkCts = new CancellationTokenSource();
        var cancellationToken = _bulkCts.Token;
        Reapply();
        ShowActionStatus("Scanning OpenCode for unread completions across all projects…", "TextFillColorSecondaryBrush");

        try
        {
            var discovery = await _discover(cancellationToken);
            if (!discovery.Succeeded)
            {
                ShowActionStatus(
                    discovery.Error ?? "OpenCode activity could not be read. Nothing was marked read.",
                    "SystemFillColorCriticalBrush");
                return;
            }

            if (discovery.Candidates.Count == 0)
            {
                ShowActionStatus(
                    discovery.IsComplete
                        ? "No unread completions."
                        : "No eligible completions were found before discovery stopped. Coverage was incomplete; nothing was marked read.",
                    "TextFillColorSecondaryBrush");
                return;
            }

            var confirmed = await ConfirmBulkAsync(discovery);
            if (!confirmed)
            {
                ShowActionStatus("Mark all read cancelled. Nothing was changed.", "TextFillColorSecondaryBrush");
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var progress = new Progress<BulkMarkReadProgress>(ShowBulkProgress);
            var result = await _markAllRead(discovery, progress, cancellationToken);
            ShowBulkResult(result);
        }
        catch (OperationCanceledException)
        {
            ShowActionStatus(
                "Mark all read cancelled before the next session operation. Completed acknowledgements are not rolled back.",
                "SystemFillColorCautionBrush");
        }
        catch (Exception exception)
        {
            WidgetLog.Write(exception);
            ShowActionStatus(
                "Mark all read failed unexpectedly. Some completions may remain unread.",
                "SystemFillColorCriticalBrush");
        }
        finally
        {
            _bulkCts?.Dispose();
            _bulkCts = null;
            _bulkRunning = false;
            Reapply();
        }
    }

    private async Task<bool> ConfirmBulkAsync(UnreadDiscoveryResult discovery)
    {
        if (XamlRoot is null)
        {
            ShowActionStatus("The flyout is not ready to confirm a bulk action.", "SystemFillColorCriticalBrush");
            return false;
        }

        var count = discovery.Candidates.Count;
        var noun = count == 1 ? "unread successful completion" : "unread successful completions";
        var projectNoun = discovery.Projects == 1 ? "project" : "projects";
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(ViewHelpers.Text(
            $"This will acknowledge {count} {noun} across {discovery.Projects} {projectNoun} in OpenCode. "
            + "Sessions and histories will be preserved. Pending questions and permission requests will not be answered.",
            12,
            brushKey: "TextFillColorPrimaryBrush"));

        if (!discovery.IsComplete)
        {
            var reason = string.IsNullOrWhiteSpace(discovery.StopReason)
                ? "the safety limit"
                : discovery.StopReason;
            content.Children.Add(ViewHelpers.Text(
                $"Discovery stopped after {discovery.PagesScanned} pages ({discovery.SessionsScanned} sessions) because {reason}. "
                + $"Additional unread completions may remain. This action covers only the {count} discovered sessions.",
                11,
                brushKey: "SystemFillColorCautionBrush"));
        }

        if (!discovery.ActiveStatusAvailable)
        {
            content.Children.Add(ViewHelpers.Text(
                "Live execution status was unavailable during discovery. Sessions that have started a newer execution will be skipped during verification.",
                11,
                brushKey: "SystemFillColorCautionBrush"));
        }

        if (_projectFilterActive())
        {
            content.Children.Add(ViewHelpers.Text(
                "The current project filter does not limit this action; it covers all projects.",
                11,
                brushKey: "TextFillColorSecondaryBrush"));
        }

        // Safety wording must wrap in the narrow dialog instead of ellipsising.
        foreach (var descendant in Descendants(content))
        {
            if (descendant is TextBlock textBlock)
            {
                textBlock.TextWrapping = TextWrapping.Wrap;
            }
        }

        var dialog = new ContentDialog
        {
            Title = discovery.IsComplete
                ? $"Mark {count} sessions read?"
                : $"Mark {count} discovered sessions read?",
            Content = content,
            PrimaryButtonText = discovery.IsComplete ? "Mark all read" : $"Mark discovered {count}",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private void ShowBulkProgress(BulkMarkReadProgress progress)
    {
        var text =
            $"Marking read: {progress.Processed}/{progress.Total} processed · "
            + $"{progress.Marked} marked · {progress.AlreadyRead} already read · "
            + $"{progress.SkippedNewer} newer activity · {progress.SkippedOther} skipped · "
            + $"{progress.Failed} failed · {progress.Remaining} remaining";
        ShowActionStatus(
            text,
            progress.Failed > 0 ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
    }

    private void ShowBulkResult(BulkMarkReadResult result)
    {
        var brush = result.Failed > 0
            ? "SystemFillColorCriticalBrush"
            : result.Marked > 0
                ? "SystemFillColorSuccessBrush"
                : "SystemFillColorCautionBrush";
        var message = result.Message;
        if (result.Started)
        {
            message += " Pending questions and permissions were not changed.";
        }

        ShowActionStatus(message, brush);
    }

    private Border BuildGroupCard(SessionGroup group, int maxChildren)
    {
        var stack = new StackPanel { Spacing = 3 };
        stack.Children.Add(BuildRootRow(group));

        foreach (var child in group.Children.Take(maxChildren))
        {
            stack.Children.Add(BuildChildRow(child));
        }

        // Flat row container: transparent surface with a hairline divider.
        // Waiting/unread roots keep a left accent in their status color;
        // ordinary rows have no card chrome.
        var card = new Border
        {
            Child = stack,
            Padding = new Thickness(
                DesignTokens.GroupPaddingHorizontal,
                DesignTokens.GroupPaddingVertical,
                DesignTokens.GroupPaddingHorizontal,
                DesignTokens.GroupPaddingVertical),
            CornerRadius = new CornerRadius(4),
            Background = null,
        };

        if (group.Root.NeedsAttention)
        {
            card.BorderThickness = new Thickness(3, 0, 0, DesignTokens.HairlineThickness);
            ViewHelpers.UseBrush(card, Border.BorderBrushProperty, StatusVisualPolicy.AttentionBrushKey);
        }
        else if (group.Root.IsUnreadAlert)
        {
            card.BorderThickness = new Thickness(3, 0, 0, DesignTokens.HairlineThickness);
            ViewHelpers.UseBrush(card, Border.BorderBrushProperty, StatusVisualPolicy.FinishedBrushKey);
        }
        else
        {
            // Unverified-only rows keep the neutral treatment; they already
            // carry an "unverified" pill and are never shown as waiting.
            card.BorderThickness = new Thickness(0, 0, 0, DesignTokens.HairlineThickness);
            ViewHelpers.UseBrush(card, Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        }

        AutomationProperties.SetName(card, SessionAutomationName(
            group.Root,
            group.Children.Count == 0 ? null : $"{group.Children.Count} subagents"));
        return card;
    }

    private Grid BuildRootRow(SessionGroup group)
    {
        var session = group.Root;
        var row = new Grid
        {
            ColumnSpacing = 8,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AttachHideContextMenu(row, session);

        var (indicator, spinner) = ViewHelpers.StatusIndicator(session, _lastState?.IsStale ?? false);
        if (spinner is not null)
        {
            _spinnerTargets.Add(spinner);
        }

        row.Children.Add(indicator);

        var content = new StackPanel { Spacing = 1 };
        var titleRow = new Grid { ColumnSpacing = 6 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = ViewHelpers.Text(session.Title, 13, semibold: true, brushKey: "TextFillColorPrimaryBrush", lineHeight: 16);
        title.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(title, session.Title);
        titleRow.Children.Add(title);
        if (BuildAlertPill(session) is { } rootPill)
        {
            Grid.SetColumn(rootPill, 1);
            titleRow.Children.Add(rootPill);
        }

        content.Children.Add(titleRow);

        var metaParts = new List<string> { ViewHelpers.ProjectLabel(session) };
        if (group.IsOrphan)
        {
            metaParts.Add("parent not visible");
        }

        metaParts.Add(SessionStatusText(session));
        if (session.IsUnreadAlert)
        {
            metaParts.Add("unread");
        }

        if (group.Children.Count > 0)
        {
            metaParts.Add(group.Children.Count == 1 ? "1 subagent" : $"{group.Children.Count} subagents");
        }

        var meta = ViewHelpers.Text(
            string.Join(" · ", metaParts),
            10.5,
            brushKey: MetaBrushKey(session),
            lineHeight: 13);
        if (!string.IsNullOrWhiteSpace(session.ProjectPath))
        {
            ToolTipService.SetToolTip(meta, session.ProjectPath);
        }

        content.Children.Add(meta);

        Grid.SetColumn(content, 1);
        row.Children.Add(content);

        var trailing = new StackPanel
        {
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var time = ViewHelpers.Text(
            TimeAgo.Format(ActivityTimestamp(session), DateTimeOffset.UtcNow),
            10,
            brushKey: "TextFillColorSecondaryBrush");
        time.HorizontalAlignment = HorizontalAlignment.Right;
        time.VerticalAlignment = VerticalAlignment.Center;
        var trailingTop = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        trailingTop.Children.Add(time);
        var hideButton = BuildHideButton(session);
        trailingTop.Children.Add(hideButton);
        trailing.Children.Add(trailingTop);

        if (IsMarkReadEligible(session))
        {
            trailing.Children.Add(BuildMarkReadButton(session));
        }

        Grid.SetColumn(trailing, 2);
        row.Children.Add(trailing);
        WireHideButtonHover(row, hideButton, session.Id);

        return row;
    }

    private Grid BuildChildRow(SessionRow child)
    {
        var session = child.Session;
        var row = new Grid
        {
            ColumnSpacing = 5,
            Margin = new Thickness(DesignTokens.ChildIndent + Math.Max(0, child.Depth - 1) * DesignTokens.ChildDepthIndent, 2, 0, 0),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AttachHideContextMenu(row, session);

        var branch = ViewHelpers.Text("↳", 11, brushKey: "TextFillColorTertiaryBrush");
        branch.VerticalAlignment = VerticalAlignment.Top;
        branch.Margin = new Thickness(0, 1, 0, 0);
        row.Children.Add(branch);

        var (indicator, spinner) = ViewHelpers.StatusIndicator(session, _lastState?.IsStale ?? false);
        if (spinner is not null)
        {
            _spinnerTargets.Add(spinner);
        }

        Grid.SetColumn(indicator, 1);
        row.Children.Add(indicator);

        var content = new StackPanel { Spacing = 0 };
        var titleRow = new Grid { ColumnSpacing = 6 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = ViewHelpers.Text(session.Title, 12, brushKey: "TextFillColorPrimaryBrush", lineHeight: 15);
        title.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(title, session.Title);
        titleRow.Children.Add(title);
        if (BuildAlertPill(session) is { } childPill)
        {
            Grid.SetColumn(childPill, 1);
            titleRow.Children.Add(childPill);
        }

        content.Children.Add(titleRow);
        var childMeta = $"{ViewHelpers.ProjectLabel(session)} · {SessionStatusText(session)}" +
                        (session.IsUnreadAlert ? " · unread" : string.Empty);
        var childMetaBlock = ViewHelpers.Text(
            childMeta,
            10.5,
            brushKey: MetaBrushKey(session),
            lineHeight: 13);
        if (!string.IsNullOrWhiteSpace(session.ProjectPath))
        {
            ToolTipService.SetToolTip(childMetaBlock, session.ProjectPath);
        }

        content.Children.Add(childMetaBlock);
        AutomationProperties.SetName(row, SessionAutomationName(session, "subagent"));
        Grid.SetColumn(content, 2);
        row.Children.Add(content);

        var time = ViewHelpers.Text(
            TimeAgo.Format(ActivityTimestamp(session), DateTimeOffset.UtcNow),
            10,
            brushKey: "TextFillColorSecondaryBrush");
        time.VerticalAlignment = VerticalAlignment.Center;
        var trailing = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Top,
        };
        trailing.Children.Add(time);
        var childHideButton = BuildHideButton(session);
        trailing.Children.Add(childHideButton);
        Grid.SetColumn(trailing, 3);
        row.Children.Add(trailing);
        WireHideButtonHover(row, childHideButton, session.Id);

        return row;
    }

    private void HideSession(AgentSession session)
    {
        if (_bulkRunning || _markingRead.Count > 0)
        {
            ShowActionStatus(
                "Wait for the current read operation to finish before hiding a session.",
                "SystemFillColorCautionBrush");
            return;
        }

        _hoveredRowIds.Remove(session.Id);
        var hidden = _hideSessions(new[] { session });
        if (hidden > 0)
        {
            ShowActionStatus(
                "Hidden in OpenBar only. Restore it from Settings.",
                "TextFillColorSecondaryBrush");
        }
    }

    private void HideIdleSessions()
    {
        if (_bulkRunning || _markingRead.Count > 0)
        {
            ShowActionStatus(
                "Wait for the current read operation to finish before hiding sessions.",
                "SystemFillColorCautionBrush");
            return;
        }

        var idle = _lastState is null
            ? Array.Empty<AgentSession>()
            : HiddenSessionPolicy.HideableIdleSessions(_lastState);
        if (idle.Count == 0)
        {
            ShowActionStatus("No visible idle sessions to hide.", "TextFillColorSecondaryBrush");
            Reapply();
            return;
        }

        foreach (var session in idle)
        {
            _hoveredRowIds.Remove(session.Id);
        }

        var hidden = _hideSessions(idle);
        if (hidden > 0)
        {
            ShowActionStatus(
                hidden == 1
                    ? "1 idle session hidden in OpenBar only. Restore it from Settings."
                    : $"{hidden} idle sessions hidden in OpenBar only. Restore them from Settings.",
                "TextFillColorSecondaryBrush");
        }
    }

    private Button BuildHideButton(AgentSession session)
    {
        var button = new Button
        {
            Content = "Hide",
            FontSize = 10.5,
            Padding = new Thickness(6, 2, 6, 2),
            MinWidth = 36,
            MinHeight = 24,
            CornerRadius = new CornerRadius(4),
            Background = null,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Opacity = 0,
        };
        ViewHelpers.UseBrush(button, Control.ForegroundProperty, "TextFillColorSecondaryBrush");
        ToolTipService.SetToolTip(
            button,
            "Hide this session in OpenBar only. The OpenCode session is unchanged; restore it from Settings.");
        AutomationProperties.SetAutomationId(button, "hide-session-" + session.Id);
        AutomationProperties.SetName(button, $"Hide {session.Title}");
        AutomationProperties.SetHelpText(
            button,
            "Hides this row locally from OpenBar and its counts. It does not modify, stop, archive or delete the OpenCode session. Restore hidden sessions from Settings.");
        button.Click += (_, _) => HideSession(session);
        return button;
    }

    private void WireHideButtonHover(Grid row, Button button, string sessionId)
    {
        void RefreshVisibility()
        {
            var show = _hoveredRowIds.Contains(sessionId)
                || button.FocusState != FocusState.Unfocused;
            button.Opacity = show ? 1 : 0;
        }

        void ShowHover()
        {
            _hoveredRowIds.Add(sessionId);
            RefreshVisibility();
        }

        void HideIfOutside(PointerRoutedEventArgs args)
        {
            try
            {
                var position = args.GetCurrentPoint(row).Position;
                if (position.X >= 0
                    && position.Y >= 0
                    && position.X <= row.ActualWidth
                    && position.Y <= row.ActualHeight)
                {
                    return;
                }
            }
            catch
            {
            }

            _hoveredRowIds.Remove(sessionId);
            RefreshVisibility();
        }

        foreach (var element in Descendants(row))
        {
            element.PointerEntered += (_, _) => ShowHover();
            element.PointerMoved += (_, _) => ShowHover();
            element.PointerExited += (_, args) => HideIfOutside(args);
            element.PointerCanceled += (_, args) => HideIfOutside(args);
        }

        button.GotFocus += (_, _) => RefreshVisibility();
        button.LostFocus += (_, _) => RefreshVisibility();
        RefreshVisibility();
    }

    private void AttachHideContextMenu(FrameworkElement row, AgentSession session)
    {
        var item = new MenuFlyoutItem
        {
            Text = "Hide session",
        };
        AutomationProperties.SetAutomationId(item, "hide-session-menu-" + session.Id);
        AutomationProperties.SetName(item, $"Hide {session.Title}");
        item.Click += (_, _) => HideSession(session);
        var menu = new MenuFlyout();
        menu.Items.Add(item);
        row.ContextFlyout = menu;
    }

    private static bool IsMarkReadEligible(AgentSession session) =>
        string.IsNullOrWhiteSpace(session.ParentId)
        && session.IsUnreadAlert
        && session.IdleAt is not null;

    private Button BuildMarkReadButton(AgentSession session)
    {
        var inProgress = _markingRead.Contains(session.Id);
        var button = new Button
        {
            Content = inProgress ? "Marking…" : "Mark read",
            FontSize = 11,
            Padding = new Thickness(10, 4, 10, 4),
            MinWidth = 88,
            MinHeight = DesignTokens.ButtonMinHeight,
            CornerRadius = new CornerRadius(DesignTokens.RadiusSmall),
            HorizontalAlignment = HorizontalAlignment.Right,
            IsEnabled = !inProgress && !_bulkRunning,
        };
        ToolTipService.SetToolTip(
            button,
            inProgress
                ? "A mark-read request for this session is already in progress"
                : _bulkRunning
                    ? "Individual Mark read is paused while Mark all read is running"
                    : "Mark this successful completion read in OpenCode");
        AutomationProperties.SetAutomationId(button, "mark-read-" + session.Id);
        AutomationProperties.SetName(
            button,
            inProgress ? $"Mark {session.Title} read in progress" : $"Mark {session.Title} read");
        AutomationProperties.SetHelpText(
            button,
            "Updates OpenCode's viewed state for this successful completion. It does not answer forms or approve permissions.");
        button.Click += async (_, _) => await MarkReadAsync(session, button);
        return button;
    }

    private async Task MarkReadAsync(AgentSession session, Button button)
    {
        if (_bulkRunning)
        {
            ShowActionStatus(
                "Wait for Mark all read to finish before acknowledging one session.",
                "SystemFillColorCautionBrush");
            return;
        }

        if (session.IdleAt is null || !IsMarkReadEligible(session))
        {
            ShowActionStatus(
                "This completion is no longer eligible to be marked read. Refresh the list.",
                "SystemFillColorCautionBrush");
            Reapply();
            return;
        }

        if (!_markingRead.Add(session.Id))
        {
            return;
        }

        // Keep the button enabled so keyboard focus is not destroyed; the
        // _markingRead guard above makes repeat clicks a no-op.
        button.Content = "Marking…";
        _markAllPersistentButton.IsEnabled = false;
        _hideIdleButton.IsEnabled = false;
        ShowActionStatus("Marking read in OpenCode…", "TextFillColorSecondaryBrush");

        try
        {
            var result = await _markRead(session);
            ShowActionStatus(result.Message, BrushFor(result));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            WidgetLog.Write(exception);
            ShowActionStatus(
                "Mark read failed unexpectedly. The completion remains unread.",
                "SystemFillColorCriticalBrush");
        }
        finally
        {
            _markingRead.Remove(session.Id);
            Reapply();
        }
    }

    private async Task RefreshAsync()
    {
        if (_refreshing)
        {
            return;
        }

        _refreshing = true;
        // Keep Refresh enabled so focus survives; the _refreshing guard makes
        // repeat clicks a no-op.
        try
        {
            await _refresh();
        }
        catch (Exception exception)
        {
            WidgetLog.Write(exception);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void ShowActionStatus(string message, string brushKey)
    {
        _actionStatus.Text = message;
        ViewHelpers.UseBrush(_actionStatus, TextBlock.ForegroundProperty, brushKey);
        _actionStatus.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;
        UpdateFooterVisibility();
    }

    private void UpdateFooterVisibility()
    {
        _footerStack.Visibility = _actionStatus.Visibility == Visibility.Visible
            || _cancelButton.Visibility == Visibility.Visible
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private static string BrushFor(SessionMarkReadResult result) =>
        result.IsVerified
            ? StatusVisualPolicy.FinishedBrushKey
            : result.Status is SessionMarkReadStatus.ReadFailed
                or SessionMarkReadStatus.WriteFailed
                or SessionMarkReadStatus.VerificationFailed
                ? StatusVisualPolicy.FailureBrushKey
                : StatusVisualPolicy.AttentionBrushKey;

    private (TextBlock Value, TextBlock Glyph, Border Cell, TextBlock Sublabel) BuildSummaryCell(
        string label,
        string valueBrush,
        StatusIndicatorKind kind,
        string glyph,
        bool showUnverified)
    {
        var stack = new StackPanel { Spacing = 0 };

        var valueRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var glyphBlock = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily(kind == StatusIndicatorKind.Spinner
                ? "Segoe UI Symbol"
                : "Segoe MDL2 Assets"),
            FontSize = 12,
            Width = 14,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
        };
        ViewHelpers.UseBrush(glyphBlock, TextBlock.ForegroundProperty, valueBrush);
        valueRow.Children.Add(glyphBlock);
        var value = ViewHelpers.Text("0", DesignTokens.SummaryValueFontSize, semibold: true, brushKey: valueBrush, lineHeight: DesignTokens.SummaryValueLineHeight);
        valueRow.Children.Add(value);
        stack.Children.Add(valueRow);

        stack.Children.Add(ViewHelpers.Text(label, DesignTokens.SummaryLabelFontSize, brushKey: "TextFillColorSecondaryBrush"));

        TextBlock sublabel;
        if (showUnverified)
        {
            sublabel = ViewHelpers.Text(string.Empty, DesignTokens.CaptionFontSize, brushKey: "TextFillColorSecondaryBrush");
            sublabel.Visibility = Visibility.Collapsed;
            stack.Children.Add(sublabel);
        }
        else
        {
            sublabel = ViewHelpers.Text(string.Empty, DesignTokens.CaptionFontSize);
            sublabel.Visibility = Visibility.Collapsed;
        }

        // Flat cell: no card background or border. Status is carried by the
        // glyph + value color and the label, keeping the strip quiet.
        var cell = new Border
        {
            Child = stack,
            Padding = new Thickness(0, 2, 0, 0),
            Background = null,
            BorderThickness = new Thickness(0),
        };
        return (value, glyphBlock, cell, sublabel);
    }

    private static string MetaBrushKey(AgentSession session) =>
        // Status color lives on the indicator glyph and pill, never as
        // whole-line text color (and tertiary grey is too low-contrast for
        // meaningful 10px text in light theme).
        "TextFillColorSecondaryBrush";

    // Meta line only: do not repeat the alert pill wording (the pill and
    // AutomationStatusText carry mixed/unverified). Mixed sessions keep
    // their kind-specific text (e.g. "Question waiting"); unverified-only
    // sessions keep their underlying status (e.g. Running/Idle).
    private static string SessionStatusText(AgentSession session) =>
        ViewHelpers.SessionStatusText(session);

    private static string AutomationStatusText(AgentSession session)
    {
        var kind = ViewHelpers.AttentionText(session);
        if (session.HasMixedAttention)
        {
            return $"{kind} + unverified";
        }

        if (session.HasUnverifiedAttention)
        {
            return session.PendingInput == PendingInputKind.None
                ? "unverified"
                : $"unverified ({kind})";
        }

        return ViewHelpers.SessionStatusText(session);
    }

    private static string SessionAutomationName(AgentSession session, string? extra)
    {
        var suffix = string.IsNullOrWhiteSpace(extra) ? string.Empty : ", " + extra;
        var unread = session.IsUnreadAlert ? ", unread" : string.Empty;
        return $"{session.Title}, {ViewHelpers.ProjectLabel(session)}, {AutomationStatusText(session)}{unread}{suffix}";
    }

    private static Border? BuildAlertPill(AgentSession session)
    {
        // Unread is a meta suffix, not a pill: it frees title-row width and
        // cannot be mistaken for an action. Waiting states keep pills.
        var (label, brushKey) = session.HasMixedAttention
            ? ("waiting + unverified", StatusVisualPolicy.AttentionBrushKey)
            : session.HasUnverifiedAttention
                ? ("unverified", "TextFillColorSecondaryBrush")
                : session.NeedsAttention
                    ? ("waiting", StatusVisualPolicy.AttentionBrushKey)
                    : (null, null);

        if (label is null || brushKey is null)
        {
            return null;
        }

        var pill = new Border
        {
            Child = ViewHelpers.Text(label, 10, semibold: true, brushKey: brushKey),
            Padding = new Thickness(6, 2, 6, 2),
            CornerRadius = new CornerRadius(DesignTokens.RadiusSmall),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ViewHelpers.UseBrush(pill, Border.BorderBrushProperty, brushKey);
        return pill;
    }

    private static DateTimeOffset ActivityTimestamp(AgentSession session) =>
        session.Status == AgentStatus.Completed && session.CompletedAt is { } completed
            ? completed
            : session.LastActivity;

    private void Reapply()
    {
        if (_lastState is not null)
        {
            Update(_lastState);
        }
    }
}



