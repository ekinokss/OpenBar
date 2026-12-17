using OpenBar.Core.Models;
using OpenBar.Core.Presentation;
using OpenBar.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WidBar.SDK;

namespace OpenBar.Widget.Views;

/// <summary>
/// Settings for one taskbar instance. WidBar stores the JSON separately for
/// each copy, so two monitors can use different source/filter/density values.
///
/// Layout: concise grouped sections (General / OpenCode / Hidden sessions /
/// Advanced) with short labels instead of explanatory paragraphs. Advanced is
/// collapsed by default and holds the stale threshold, the Mock-only scenario
/// picker and diagnostics. The reserved <c>PreferEventStream</c> setting is
/// preserved in the serialized draft for backward compatibility but has no
/// visible control while the CLI adapter polls.
/// </summary>
public sealed class SettingsView : Grid
{
    private readonly IWidgetSettingsContext _context;
    private readonly HiddenSessionStore _hiddenStore;
    private readonly Action? _onHiddenSessionsChanged;
    private OpenBarSettings _draft;
    private DisplayDensity _lastDensity;
    private StackPanel? _cliPathRow;
    private StackPanel? _mockScenarioRow;
    private StackPanel? _hiddenItems;
    private TextBlock? _hiddenSummary;
    private Button? _restoreAllHiddenButton;
    private bool _hiddenStoreAttached;

    public SettingsView(
        OpenBarSettings draft,
        IWidgetSettingsContext context,
        HiddenSessionStore? hiddenStore = null,
        Action? onHiddenSessionsChanged = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _hiddenStore = hiddenStore ?? new HiddenSessionStore(null, null, (draft ?? new OpenBarSettings()).HiddenSessions);
        _onHiddenSessionsChanged = onHiddenSessionsChanged;
        _draft = (draft ?? new OpenBarSettings()).Normalized();
        _draft.HiddenSessions = _hiddenStore.Snapshot().ToList();
        _lastDensity = _draft.Density;

        var panel = new StackPanel
        {
            Spacing = 16,
            Margin = new Thickness(24, 20, 24, 24),
            MinWidth = 320,
            MaxWidth = 760,
        };

        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(ViewHelpers.Text("OpenBar settings", DesignTokens.SettingsTitleFontSize, semibold: true, brushKey: "TextFillColorPrimaryBrush"));
        header.Children.Add(ViewHelpers.Text(
            "Applies to this taskbar instance only.",
            12,
            brushKey: "TextFillColorSecondaryBrush"));
        panel.Children.Add(header);

        panel.Children.Add(BuildGroupCard("General", new[]
        {
            BuildRow("Refresh interval", "Seconds between refreshes.", BuildRefreshControl()),
            BuildRow("Show idle sessions", null, BuildIdleControl()),
            BuildRow("Display density", "Compact: one line. Comfortable: adds subagent detail.", BuildDensityControl()),
            BuildRow("Project filter", "Only matching projects. Empty = all projects.", BuildProjectFilterControl()),
        }));

        _cliPathRow = BuildRow("OpenCode CLI path", "Leave empty to auto-detect.", BuildCliPathControl());
        panel.Children.Add(BuildGroupCard("OpenCode", new[]
        {
            BuildRow("Data source", null, BuildProviderControl()),
            _cliPathRow,
        }));

        panel.Children.Add(BuildHiddenSessionsSection());

        panel.Children.Add(BuildAdvancedSection());

        Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = panel,
        });

        UpdateGroupVisibility();

        Loaded += (_, _) =>
        {
            ViewHelpers.ApplyTheme(this);
            AttachHiddenStore();
        };
        Unloaded += (_, _) => DetachHiddenStore();
        ActualThemeChanged += (_, _) => ViewHelpers.ApplyTheme(this);
    }

    private Expander BuildAdvancedSection()
    {
        var content = new StackPanel { Spacing = 14, Padding = new Thickness(0, 12, 0, 4) };
        content.Children.Add(BuildRow(
            "Stale threshold",
            "Mark stale after this many seconds without a successful refresh.",
            BuildStaleControl()));

        _mockScenarioRow = BuildRow("Mock scenario", "Used only with Mock data.", BuildMockScenarioControl());
        content.Children.Add(_mockScenarioRow);

        var diagnostics = ViewHelpers.Text(
            "OpenBar reads OpenCode session metadata only. It never sends prompts, answers permissions, or stores credentials.",
            10.5,
            brushKey: "TextFillColorSecondaryBrush");
        diagnostics.TextWrapping = TextWrapping.Wrap;
        content.Children.Add(diagnostics);

        return new Expander
        {
            Header = "Advanced",
            IsExpanded = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = content,
        };
    }

    private Border BuildHiddenSessionsSection()
    {
        var stack = new StackPanel { Spacing = 10 };
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var heading = new StackPanel { Spacing = 4 };
        heading.Children.Add(ViewHelpers.Text(
            "Hidden sessions",
            DesignTokens.SectionHeaderFontSize,
            semibold: true,
            brushKey: "TextFillColorSecondaryBrush"));
        _hiddenSummary = ViewHelpers.Text(string.Empty, 10.5, brushKey: "TextFillColorSecondaryBrush");
        _hiddenSummary.TextWrapping = TextWrapping.Wrap;
        heading.Children.Add(_hiddenSummary);
        header.Children.Add(heading);

        _restoreAllHiddenButton = new Button
        {
            Content = "Restore all",
            FontSize = 11.5,
            Padding = new Thickness(10, 4, 10, 4),
            MinHeight = 32,
            CornerRadius = new CornerRadius(DesignTokens.RadiusSmall),
            VerticalAlignment = VerticalAlignment.Top,
        };
        AutomationProperties.SetAutomationId(_restoreAllHiddenButton, "restore-all-hidden-sessions");
        AutomationProperties.SetName(_restoreAllHiddenButton, "Restore all hidden sessions");
        AutomationProperties.SetHelpText(
            _restoreAllHiddenButton,
            "Restores every session hidden in OpenBar for this taskbar instance. OpenCode sessions are unchanged.");
        ToolTipService.SetToolTip(_restoreAllHiddenButton, "Restore every hidden session for this taskbar instance");
        _restoreAllHiddenButton.Click += (_, _) => RestoreAllHiddenSessions();
        Grid.SetColumn(_restoreAllHiddenButton, 1);
        header.Children.Add(_restoreAllHiddenButton);

        stack.Children.Add(header);

        _hiddenItems = new StackPanel { Spacing = 8 };
        stack.Children.Add(_hiddenItems);

        var card = ViewHelpers.Card(stack, 16);
        ViewHelpers.UseBrush(card, Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        ViewHelpers.UseBrush(card, Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        RefreshHiddenSection();
        return card;
    }

    private void RefreshHiddenSection()
    {
        if (_hiddenItems is null || _hiddenSummary is null || _restoreAllHiddenButton is null)
        {
            return;
        }

        var items = _hiddenStore.Snapshot()
            .OrderByDescending(item => item.HiddenAt)
            .ThenBy(item => item.SessionId, StringComparer.Ordinal)
            .ToList();
        _hiddenSummary.Text = items.Count switch
        {
            0 => "None hidden. Hiding is local to OpenBar; OpenCode sessions are never changed.",
            1 => "1 session hidden in OpenBar only. OpenCode is never changed.",
            _ => $"{items.Count} sessions hidden in OpenBar only. OpenCode is never changed.",
        };
        _restoreAllHiddenButton.IsEnabled = items.Count > 0;
        _hiddenItems.Children.Clear();

        if (items.Count == 0)
        {
            _hiddenItems.Children.Add(ViewHelpers.Text(
                "No hidden sessions.",
                11,
                brushKey: "TextFillColorSecondaryBrush"));
            return;
        }

        foreach (var item in items)
        {
            _hiddenItems.Children.Add(BuildHiddenItemRow(item));
        }
    }

    private Grid BuildHiddenItemRow(HiddenSession item)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var title = ViewHelpers.Text(
            item.DisplayTitle,
            12,
            semibold: true,
            brushKey: "TextFillColorPrimaryBrush",
            lineHeight: 15);
        ToolTipService.SetToolTip(title, item.DisplayTitle);
        text.Children.Add(title);

        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.ProjectName))
        {
            metaParts.Add(item.ProjectName!);
        }

        metaParts.Add(item.HiddenWhileIdle ? "Hidden while idle" : "Hidden");
        metaParts.Add("OpenBar only");
        var meta = ViewHelpers.Text(
            string.Join(" - ", metaParts),
            10.5,
            brushKey: "TextFillColorSecondaryBrush",
            lineHeight: 13);
        text.Children.Add(meta);
        row.Children.Add(text);

        var restore = new Button
        {
            Content = "Restore",
            FontSize = 11,
            Padding = new Thickness(10, 4, 10, 4),
            MinHeight = 32,
            MinWidth = 72,
            CornerRadius = new CornerRadius(DesignTokens.RadiusSmall),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(restore, "restore-hidden-" + item.SessionId);
        AutomationProperties.SetName(restore, $"Restore {item.DisplayTitle}");
        AutomationProperties.SetHelpText(
            restore,
            "Shows this session in the flyout and counters again. The OpenCode session was never changed.");
        ToolTipService.SetToolTip(restore, "Restore this hidden session");
        restore.Click += (_, _) => RestoreHiddenSession(item.SessionId);
        Grid.SetColumn(restore, 1);
        row.Children.Add(restore);

        AutomationProperties.SetName(
            row,
            $"{item.DisplayTitle}, {(item.HiddenWhileIdle ? "hidden while idle" : "hidden")}, OpenBar only");
        return row;
    }

    private void RestoreHiddenSession(string sessionId)
    {
        if (!_hiddenStore.Remove(sessionId))
        {
            return;
        }

        SyncHiddenDraftAndRefresh();
        Save();
        _onHiddenSessionsChanged?.Invoke();
    }

    private void RestoreAllHiddenSessions()
    {
        if (_hiddenStore.Clear() == 0)
        {
            return;
        }

        SyncHiddenDraftAndRefresh();
        Save();
        _onHiddenSessionsChanged?.Invoke();
    }

    private void SyncHiddenDraftAndRefresh()
    {
        _draft.HiddenSessions = _hiddenStore.Snapshot().ToList();
        RefreshHiddenSection();
    }

    private void AttachHiddenStore()
    {
        if (_hiddenStoreAttached)
        {
            return;
        }

        _hiddenStore.Changed += OnHiddenStoreChanged;
        _hiddenStoreAttached = true;
    }

    private void DetachHiddenStore()
    {
        if (!_hiddenStoreAttached)
        {
            return;
        }

        _hiddenStore.Changed -= OnHiddenStoreChanged;
        _hiddenStoreAttached = false;
    }

    private void OnHiddenStoreChanged(object? sender, EventArgs e)
    {
        SyncHiddenDraftAndRefresh();
    }

    private Border BuildGroupCard(string title, IEnumerable<FrameworkElement> rows)
    {
        var stack = new StackPanel { Spacing = 14 };
        var header = ViewHelpers.Text(title, DesignTokens.SectionHeaderFontSize, semibold: true, brushKey: "TextFillColorSecondaryBrush");
        stack.Children.Add(header);
        foreach (var row in rows)
        {
            stack.Children.Add(row);
        }

        var card = ViewHelpers.Card(stack, 16);
        ViewHelpers.UseBrush(card, Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        ViewHelpers.UseBrush(card, Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return card;
    }

    private StackPanel BuildRow(string label, string? hint, FrameworkElement control)
    {
        var row = new StackPanel { Spacing = 4 };
        row.Children.Add(ViewHelpers.Text(label, 13, semibold: true, brushKey: "TextFillColorPrimaryBrush"));
        control.Margin = new Thickness(0, 4, 0, 0);
        if (!string.IsNullOrWhiteSpace(hint))
        {
            AutomationProperties.SetHelpText(control, hint);
        }

        row.Children.Add(control);

        if (!string.IsNullOrWhiteSpace(hint))
        {
            var hintBlock = ViewHelpers.Text(hint, 10.5, brushKey: "TextFillColorSecondaryBrush");
            hintBlock.TextWrapping = TextWrapping.Wrap;
            hintBlock.Margin = new Thickness(0, 4, 0, 0);
            row.Children.Add(hintBlock);
        }

        return row;
    }

    private ComboBox BuildProviderControl()
    {
        var combo = new ComboBox
        {
            Width = 260,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        combo.Items.Add(new ComboBoxItem { Content = "Mock data", Tag = ActivityProviderKind.Mock });
        combo.Items.Add(new ComboBoxItem { Content = "OpenCode CLI", Tag = ActivityProviderKind.OpenCodeCli });
        combo.SelectedIndex = _draft.Provider == ActivityProviderKind.OpenCodeCli ? 1 : 0;
        AutomationProperties.SetName(combo, "Activity data source");
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: ActivityProviderKind provider })
            {
                _draft.Provider = provider;
                Save();
                UpdateGroupVisibility();
            }
        };
        return combo;
    }

    private ComboBox BuildMockScenarioControl()
    {
        var combo = new ComboBox
        {
            Width = 260,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        combo.Items.Add(new ComboBoxItem { Content = "Auto (cycle on refresh)", Tag = MockScenario.Auto });
        combo.Items.Add(new ComboBoxItem { Content = "Empty", Tag = MockScenario.Empty });
        combo.Items.Add(new ComboBoxItem { Content = "Single running", Tag = MockScenario.SingleRunning });
        combo.Items.Add(new ComboBoxItem { Content = "Multiple running", Tag = MockScenario.MultipleRunning });
        combo.Items.Add(new ComboBoxItem { Content = "Parent + subagent", Tag = MockScenario.ParentChild });
        combo.Items.Add(new ComboBoxItem { Content = "Awaiting attention", Tag = MockScenario.Attention });
        combo.Items.Add(new ComboBoxItem { Content = "Failed", Tag = MockScenario.Failed });
        combo.Items.Add(new ComboBoxItem { Content = "Completed", Tag = MockScenario.Completed });
        combo.Items.Add(new ComboBoxItem { Content = "Offline", Tag = MockScenario.Offline });
        combo.Items.Add(new ComboBoxItem { Content = "Stale", Tag = MockScenario.Stale });

        combo.SelectedIndex = _draft.MockScenario switch
        {
            MockScenario.Auto => 0,
            MockScenario.Empty => 1,
            MockScenario.SingleRunning => 2,
            MockScenario.MultipleRunning => 3,
            MockScenario.ParentChild => 4,
            MockScenario.Attention => 5,
            MockScenario.Failed => 6,
            MockScenario.Completed => 7,
            MockScenario.Offline => 8,
            MockScenario.Stale => 9,
            _ => 4,
        };

        AutomationProperties.SetName(combo, "Mock scenario");
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: MockScenario scenario })
            {
                _draft.MockScenario = scenario;
                Save();
            }
        };
        return combo;
    }

    private TextBox BuildCliPathControl()
    {
        var box = new TextBox
        {
            Text = _draft.OpenCodeCliPath,
            PlaceholderText = "Auto-detect from PATH",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(box, "OpenCode CLI path");
        box.TextChanged += (_, _) =>
        {
            _draft.OpenCodeCliPath = box.Text;
            Save();
        };
        return box;
    }

    private NumberBox BuildRefreshControl()
    {
        var box = new NumberBox
        {
            Value = _draft.RefreshSeconds,
            Minimum = OpenBarSettings.MinRefreshSeconds,
            Maximum = OpenBarSettings.MaxRefreshSeconds,
            SmallChange = 5,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            Width = 180,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(box, "Refresh interval in seconds");
        box.ValueChanged += (_, args) =>
        {
            if (double.IsNaN(args.NewValue))
            {
                return;
            }

            _draft.RefreshSeconds = (int)args.NewValue;
            Save();
        };
        return box;
    }

    private ToggleSwitch BuildIdleControl()
    {
        var toggle = new ToggleSwitch
        {
            IsOn = _draft.ShowIdleSessions,
            OnContent = "Shown",
            OffContent = "Hidden",
        };
        AutomationProperties.SetName(toggle, "Idle sessions");
        toggle.Toggled += (_, _) =>
        {
            _draft.ShowIdleSessions = toggle.IsOn;
            Save();
        };
        return toggle;
    }

    private ComboBox BuildDensityControl()
    {
        var combo = new ComboBox
        {
            Width = 260,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        combo.Items.Add(new ComboBoxItem { Content = "Compact", Tag = DisplayDensity.Compact });
        combo.Items.Add(new ComboBoxItem { Content = "Comfortable", Tag = DisplayDensity.Comfortable });
        combo.SelectedIndex = _draft.Density == DisplayDensity.Comfortable ? 1 : 0;
        AutomationProperties.SetName(combo, "Preview display density");
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: DisplayDensity density })
            {
                _draft.Density = density;
                Save();
            }
        };
        return combo;
    }

    private TextBox BuildProjectFilterControl()
    {
        var box = new TextBox
        {
            Text = _draft.ProjectFilter,
            PlaceholderText = "All projects",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(box, "Project filter");
        box.TextChanged += (_, _) =>
        {
            _draft.ProjectFilter = box.Text;
            Save();
        };
        return box;
    }

    private NumberBox BuildStaleControl()
    {
        var box = new NumberBox
        {
            Value = _draft.StaleAfterSeconds,
            Minimum = OpenBarSettings.MinStaleAfterSeconds,
            Maximum = OpenBarSettings.MaxStaleAfterSeconds,
            SmallChange = 15,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            Width = 180,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(box, "Stale threshold in seconds");
        box.ValueChanged += (_, args) =>
        {
            if (double.IsNaN(args.NewValue))
            {
                return;
            }

            _draft.StaleAfterSeconds = (int)args.NewValue;
            Save();
        };
        return box;
    }

    private void UpdateGroupVisibility()
    {
        var isOpenCode = _draft.Provider == ActivityProviderKind.OpenCodeCli;
        if (_cliPathRow is not null)
        {
            _cliPathRow.Visibility = isOpenCode ? Visibility.Visible : Visibility.Collapsed;
        }

        if (_mockScenarioRow is not null)
        {
            _mockScenarioRow.Visibility = isOpenCode ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void Save()
    {
        var previousDensity = _lastDensity;
        _draft.HiddenSessions = _hiddenStore.Snapshot().ToList();
        _draft = _draft.Normalized();
        _lastDensity = _draft.Density;
        _context.SaveSettings(_draft.ToJson());

        if (previousDensity != _draft.Density)
        {
            _context.RequestPreviewRefresh();
        }
    }
}
