using AgentPulse.Core.Presentation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AgentPulse.Widget.Views;

/// <summary>
/// Small code-built palette for the custom surfaces. WinUI controls keep their
/// own theme styles; these colors cover the text, status dots and cards that
/// Agent Pulse draws itself. Values follow the Windows 11 light/dark system
/// colors closely enough to sit naturally on the taskbar.
/// </summary>
internal static class ThemePalette
{
    public static Brush Get(FrameworkElement element, string key)
    {
        var theme = element.ActualTheme;
        if (theme == ElementTheme.Default)
        {
            theme = Application.Current.RequestedTheme == ApplicationTheme.Dark
                ? ElementTheme.Dark
                : ElementTheme.Light;
        }

        return new SolidColorBrush(ColorFor(theme == ElementTheme.Dark, key));
    }

    private static Color ColorFor(bool dark, string key)
    {
        var color = ThemeColors.For(dark, key);
        return Color.FromArgb(color.A, color.R, color.G, color.B);
    }
}
