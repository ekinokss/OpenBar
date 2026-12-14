using AgentPulse.Core.Models;
using AgentPulse.Core.Presentation;
using AgentPulse.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace AgentPulse.Widget.Views;

/// <summary>
/// Compact taskbar preview. Text changes only when a snapshot arrives. The
/// alert indicator is a non-hit-testable border with one finite opacity
/// storyboard; there is no per-frame timer and the persistent state is static.
/// </summary>
public sealed class PreviewView : Grid
{
    private const double PersistentOpacity = 0.55;
    private static readonly TimeSpan PulsePeakDelay = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan PulseHoldDelay = TimeSpan.FromMilliseconds(620);

    private readonly Grid _statusHost;
    private readonly Border _dot;
    private readonly TextBlock _statusGlyph;
    private readonly TextBlock _primary;
    private readonly TextBlock _secondary;
    private readonly StackPanel _textStack;
    private readonly Border _alertOverlay;
    private readonly ActivitySpinnerDriver _spinner;
    private Storyboard? _alertStoryboard;
    private PulseViewState? _lastState;
    private DisplayDensity _lastDensity = DisplayDensity.Compact;
    private long _lastPulseToken;
    private bool _primed;
    private bool _visible = true;

    public PreviewView(ActivitySpinnerDriver spinner)
    {
        _spinner = spinner ?? throw new ArgumentNullException(nameof(spinner));
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));

        _dot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ViewHelpers.UseBrush(_dot, Border.BackgroundProperty, "TextFillColorTertiaryBrush");

        _statusGlyph = new TextBlock
        {
            Width = 12,
            Height = 12,
            FontSize = 10,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            Visibility = Visibility.Collapsed,
        };
        ViewHelpers.UseBrush(_statusGlyph, TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");

        _statusHost = new Grid
        {
            Width = 14,
            Height = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _statusHost.Children.Add(_dot);
        _statusHost.Children.Add(_statusGlyph);

        _primary = ViewHelpers.Text("idle", 12, semibold: true, brushKey: "TextFillColorPrimaryBrush", lineHeight: 14);
        _secondary = ViewHelpers.Text("Agent Pulse", 10, brushKey: "TextFillColorSecondaryBrush", lineHeight: 12);

        _textStack = new StackPanel
        {
            Spacing = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _textStack.Children.Add(_primary);
        _textStack.Children.Add(_secondary);

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = DesignTokens.ControlSpacing,
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(_statusHost);
        row.Children.Add(_textStack);

        Children.Add(new Border
        {
            Background = null,
            Padding = new Thickness(DesignTokens.ControlSpacing, 0, DesignTokens.ControlSpacing, 0),
            Child = row,
        });

        _alertOverlay = new Border
        {
            IsHitTestVisible = false,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(1),
            Opacity = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = null,
        };
        Children.Add(_alertOverlay);

        AutomationProperties.SetName(this, "Agent Pulse");
        AutomationProperties.SetHelpText(this, "OpenCode session activity");

        Loaded += (_, _) =>
        {
            _spinner.SetGroupVisible("preview", _visible);
            Reapply();
        };
        ActualThemeChanged += (_, _) => Reapply();
        Unloaded += (_, _) =>
        {
            StopAnimation();
            _spinner.SetGroupVisible("preview", false);
        };
    }

    public void SetVisible(bool visible)
    {
        _visible = visible;
        _spinner.SetGroupVisible("preview", visible);
        if (!visible)
        {
            StopAnimation();
            if (_alertOverlay.Opacity > 0)
            {
                _alertOverlay.Opacity = PersistentOpacity;
            }
        }
    }

    public void Update(PulseViewState state, DisplayDensity density)
    {
        ArgumentNullException.ThrowIfNull(state);
        _lastState = state;
        _lastDensity = density;

        var comfortable = density == DisplayDensity.Comfortable;
        _primary.FontSize = comfortable ? 13 : 12;
        _primary.LineHeight = comfortable ? 15 : 14;
        _secondary.FontSize = comfortable ? 11 : 10;
        _secondary.LineHeight = comfortable ? 13 : 12;

        var presentation = PreviewPresentation.From(state, density);
        SetContent(
            presentation.Primary,
            presentation.Secondary,
            presentation.SecondaryBrushKey);
        SetIndicator(presentation);
        SetAutomation(presentation.AutomationName);
        ApplyAlert(state);
    }

    public void StopAnimation()
    {
        _alertStoryboard?.Stop();
        _alertStoryboard = null;
    }

    private void ApplyAlert(PulseViewState state)
    {
        if (state.AlertKind == NotificationPriority.None)
        {
            StopAnimation();
            _alertOverlay.Opacity = 0;
            _lastPulseToken = state.PulseToken;
            _primed = true;
            return;
        }

        var brushKey = state.AlertKind == NotificationPriority.Yellow
            ? "SystemFillColorCautionBrush"
            : "SystemFillColorSuccessBrush";
        ViewHelpers.UseBrush(_alertOverlay, Border.BorderBrushProperty, brushKey);

        if (!_primed)
        {
            // The first observation only establishes the persistent indicator.
            // A preview created after a pulse must not replay that pulse.
            _primed = true;
            _lastPulseToken = state.PulseToken;
            StopAnimation();
            _alertOverlay.Opacity = PersistentOpacity;
            return;
        }

        var action = AlertAnimationPolicy.Decide(
            state.AlertKind,
            _visible,
            AnimationsEnabled,
            state.PulseApplies,
            state.PulseToken,
            _lastPulseToken);

        if (action == AlertAnimationAction.Pulse)
        {
            StartPulse();
        }
        else
        {
            StopAnimation();
            _alertOverlay.Opacity = PersistentOpacity;
        }

        // Every preview consumes the global token, even while hidden or when
        // the pulse belonged to another project filter. A reveal never replays
        // a pulse that was already observed.
        _lastPulseToken = state.PulseToken;
    }

    private void StartPulse()
    {
        StopAnimation();

        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = new Duration(PulseHoldDelay),
        };
        animation.KeyFrames.Add(new LinearDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero),
            Value = 0,
        });
        animation.KeyFrames.Add(new EasingDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(PulsePeakDelay),
            Value = 0.95,
        });
        animation.KeyFrames.Add(new EasingDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(PulseHoldDelay),
            Value = PersistentOpacity,
        });

        Storyboard.SetTarget(animation, _alertOverlay);
        Storyboard.SetTargetProperty(animation, "Opacity");

        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Completed += (_, _) =>
        {
            _alertOverlay.Opacity = PersistentOpacity;
        };

        _alertStoryboard = storyboard;
        storyboard.Begin();
    }

    private static bool AnimationsEnabled => ReducedMotion.AnimationsEnabled;

    private void SetContent(string primary, string secondary, string secondaryBrush)
    {
        _primary.Text = primary;
        _secondary.Text = secondary;
        ViewHelpers.UseBrush(_secondary, TextBlock.ForegroundProperty, secondaryBrush);
        ViewHelpers.UseBrush(_primary, TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
    }

    private void SetIndicator(PreviewPresentation presentation)
    {
        _dot.Visibility = Visibility.Collapsed;
        _statusGlyph.Visibility = Visibility.Collapsed;

        switch (presentation.IndicatorKind)
        {
            case StatusIndicatorKind.Spinner:
                _statusGlyph.FontFamily = new FontFamily("Segoe UI Symbol");
                _statusGlyph.FontSize = 11;
                _statusGlyph.Text = string.IsNullOrEmpty(presentation.IndicatorGlyph)
                    ? ActivitySpinner.Frames[0]
                    : presentation.IndicatorGlyph;
                ViewHelpers.UseBrush(_statusGlyph, TextBlock.ForegroundProperty, presentation.DotBrushKey);
                _statusGlyph.Visibility = Visibility.Visible;
                _spinner.SetTargets("preview", new[] { _statusGlyph });
                break;

            case StatusIndicatorKind.Check:
            case StatusIndicatorKind.Clock:
                _statusGlyph.FontFamily = new FontFamily("Segoe MDL2 Assets");
                _statusGlyph.FontSize = 10;
                _statusGlyph.Text = string.IsNullOrEmpty(presentation.IndicatorGlyph)
                    ? presentation.IndicatorKind == StatusIndicatorKind.Check
                        ? StatusVisualPolicy.CheckGlyph
                        : StatusVisualPolicy.ClockGlyph
                    : presentation.IndicatorGlyph;
                ViewHelpers.UseBrush(_statusGlyph, TextBlock.ForegroundProperty, presentation.DotBrushKey);
                _statusGlyph.Visibility = Visibility.Visible;
                _spinner.SetTargets("preview", Array.Empty<TextBlock>());
                break;

            default:
                _dot.Visibility = Visibility.Visible;
                ViewHelpers.UseBrush(_dot, Border.BackgroundProperty, presentation.DotBrushKey);
                _spinner.SetTargets("preview", Array.Empty<TextBlock>());
                break;
        }

        AutomationProperties.SetName(
            _statusHost,
            presentation.IndicatorKind switch
            {
                StatusIndicatorKind.Spinner => "Running",
                StatusIndicatorKind.Check => "Finished",
                StatusIndicatorKind.Clock => "Needs you",
                _ => "Status",
            });
    }

    private void SetAutomation(string name)
    {
        AutomationProperties.SetName(this, name);
    }

    private void Reapply()
    {
        if (_lastState is not null)
        {
            Update(_lastState, _lastDensity);
        }
    }
}
