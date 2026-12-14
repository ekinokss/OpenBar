using AgentPulse.Core.Presentation;
using AgentPulse.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WidBar.SDK;

namespace AgentPulse.Widget.Views;

/// <summary>
/// Settings for one taskbar instance. WidBar stores the JSON separately for
/// each copy, so two monitors can use different source/filter/density values.
///
/// Layout: concise grouped sections (General / OpenCode / Advanced) with
/// short labels instead of explanatory paragraphs. Advanced is collapsed by
/// default and holds the stale threshold, the Mock-only scenario picker and
/// diagnostics. The reserved <c>PreferEventStream</c> setting is preserved in
/// the serialized draft for backward compatibility but has no visible control
/// while the CLI adapter polls.
/// </summary>
public sealed class SettingsView : Grid
{
    private readonly IWidgetSettingsContext _context;
    private AgentPulseSettings _draft;
    private DisplayDensity _lastDensity;
    private StackPanel? _cliPathRow;
    private StackPanel? _mockScenarioRow;

    public SettingsView(AgentPulseSettings draft, IWidgetSettingsContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _draft = (draft ?? new AgentPulseSettings()).Normalized();
        _lastDensity = _draft.Density;

        var panel = new StackPanel
        {
            Spacing = 16,
            Margin = new Thickness(24, 20, 24, 24),
            MinWidth = 320,
            MaxWidth = 760,
        };

        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(ViewHelpers.Text("Agent Pulse settings", DesignTokens.SettingsTitleFontSize, semibold: true, brushKey: "TextFillColorPrimaryBrush"));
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

        panel.Children.Add(BuildAdvancedSection());

        Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = panel,
        });

        UpdateGroupVisibility();

        Loaded += (_, _) => ViewHelpers.ApplyTheme(this);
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
            "Agent Pulse reads OpenCode session metadata only. It never sends prompts, answers permissions, or stores credentials.",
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
            Minimum = AgentPulseSettings.MinRefreshSeconds,
            Maximum = AgentPulseSettings.MaxRefreshSeconds,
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
            Minimum = AgentPulseSettings.MinStaleAfterSeconds,
            Maximum = AgentPulseSettings.MaxStaleAfterSeconds,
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
        _draft = _draft.Normalized();
        _lastDensity = _draft.Density;
        _context.SaveSettings(_draft.ToJson());

        if (previousDensity != _draft.Density)
        {
            _context.RequestPreviewRefresh();
        }
    }
}

