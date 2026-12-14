using AgentPulse.Core.Models;
using AgentPulse.Core.Presentation;
using AgentPulse.Core.State;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AgentPulse.Widget.Views;

internal static class ViewHelpers
{
    private sealed record BrushBinding(DependencyProperty Property, string Key);

    public static void UseBrush(FrameworkElement element, DependencyProperty property, string key)
    {
        if (element.Tag is not List<BrushBinding> bindings)
        {
            bindings = new List<BrushBinding>();
            element.Tag = bindings;
        }

        bindings.RemoveAll(binding => binding.Property == property);
        bindings.Add(new BrushBinding(property, key));
        element.SetValue(property, ThemePalette.Get(element, key));
    }

    /// <summary>Re-applies every recorded brush after a Windows theme change.</summary>
    public static void ApplyTheme(FrameworkElement root)
    {
        foreach (var element in Descendants(root))
        {
            if (element.Tag is not List<BrushBinding> bindings)
            {
                continue;
            }

            foreach (var binding in bindings)
            {
                element.SetValue(binding.Property, ThemePalette.Get(element, binding.Key));
            }
        }
    }

    public static TextBlock Text(
        string text,
        double fontSize,
        bool semibold = false,
        string? brushKey = null,
        double lineHeight = 0)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = semibold ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        if (lineHeight > 0)
        {
            block.LineHeight = lineHeight;
        }

        if (brushKey is not null)
        {
            UseBrush(block, TextBlock.ForegroundProperty, brushKey);
        }

        return block;
    }

    public static Border Card(UIElement child, double padding = 12) => new()
    {
        Child = child,
        Padding = new Thickness(padding),
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        Background = null,
    };

    public static Border StatusDot(AgentStatus status, double size = 8)
    {
        var dot = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 5, 0, 0),
        };
        UseBrush(dot, Border.BackgroundProperty, StatusBrushKey(status));
        return dot;
    }

    /// <summary>
    /// Fixed-width status indicator shared by root and child rows. Active uses
    /// the authentic OpenCode braille spinner, Needs you uses a clock, Finished
    /// uses a check, and Idle/Unknown use a muted dot. The returned TextBlock is
    /// registered with the shared spinner driver only for an actually running,
    /// non-stale session.
    /// </summary>
    public static (FrameworkElement Element, TextBlock? Spinner) StatusIndicator(
        AgentSession session,
        bool stale)
    {
        ArgumentNullException.ThrowIfNull(session);
        var visual = StatusVisualPolicy.For(session);
        if (stale && visual.Kind == StatusIndicatorKind.Spinner)
        {
            visual = StatusVisualPolicy.StaleRunning;
        }

        var host = new Grid
        {
            Width = 14,
            Height = 14,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 0, 0),
        };
        TextBlock? spinner = null;

        switch (visual.Kind)
        {
            case StatusIndicatorKind.Spinner:
                spinner = new TextBlock
                {
                    Text = visual.Glyph,
                    FontFamily = new FontFamily("Segoe UI Symbol"),
                    FontSize = 12,
                    Width = 14,
                    TextAlignment = TextAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    LineHeight = 14,
                    TextWrapping = TextWrapping.NoWrap,
                };
                UseBrush(spinner, TextBlock.ForegroundProperty, visual.BrushKey);
                host.Children.Add(spinner);
                if (stale)
                {
                    spinner = null;
                }

                break;

            case StatusIndicatorKind.Check:
            case StatusIndicatorKind.Clock:
                var icon = new TextBlock
                {
                    Text = visual.Glyph,
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 11,
                    Width = 14,
                    TextAlignment = TextAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    LineHeight = 14,
                    TextWrapping = TextWrapping.NoWrap,
                };
                UseBrush(icon, TextBlock.ForegroundProperty, visual.BrushKey);
                host.Children.Add(icon);
                break;

            default:
                var dot = new Border
                {
                    Width = 8,
                    Height = 8,
                    CornerRadius = new CornerRadius(4),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                UseBrush(dot, Border.BackgroundProperty, visual.BrushKey);
                host.Children.Add(dot);
                break;
        }

        var indicatorLabel = session.HasMixedAttention
            ? "Needs you, waiting + unverified"
            : session.HasUnverifiedAttention
                ? "Unverified"
                : visual.Label;
        AutomationProperties.SetName(host, indicatorLabel);
        return (host, spinner);
    }

    public static string StatusText(AgentStatus status) => status switch
    {
        AgentStatus.Running => "Running",
        AgentStatus.AwaitingAttention => "Needs you",
        AgentStatus.Failed => "Failed",
        AgentStatus.Completed => "Finished",
        AgentStatus.Idle => "Idle",
        _ => "Unknown",
    };

    public static string AttentionText(AgentSession session) => session.PendingInput switch
    {
        PendingInputKind.Question => "Question waiting",
        PendingInputKind.Permission => "Permission required",
        PendingInputKind.Form => "Input required",
        _ => "Needs you",
    };

    public static string SessionStatusText(AgentSession session)
    {
        if (session.NeedsAttention || session.Status == AgentStatus.AwaitingAttention)
        {
            return AttentionText(session);
        }

        if (session.Status == AgentStatus.Completed)
        {
            var completedAt = session.CompletedAt ?? session.LastActivity;
            if (completedAt != DateTimeOffset.MinValue
                && DateTimeOffset.UtcNow - completedAt > AgentPulseStateBuilder.FinishedWindow)
            {
                return "Completed earlier";
            }
        }

        return StatusText(session.Status);
    }

    public static string StatusBrushKey(AgentStatus status) =>
        StatusVisualPolicy.For(status).BrushKey;

    public static string ProjectLabel(AgentSession session) =>
        string.IsNullOrWhiteSpace(session.ProjectName) ? "Unknown project" : session.ProjectName!;

    public static string SessionAutomationName(AgentSession session, string? extra = null)
    {
        var suffix = string.IsNullOrWhiteSpace(extra) ? string.Empty : ", " + extra;
        return $"{session.Title}, {ProjectLabel(session)}, {SessionStatusText(session)}{suffix}";
    }

    public static void SetAutomation(UIElement element, string name) =>
        AutomationProperties.SetName(element, name);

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
    }
}
