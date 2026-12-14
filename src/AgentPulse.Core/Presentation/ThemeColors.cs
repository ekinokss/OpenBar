namespace AgentPulse.Core.Presentation;

public readonly record struct ThemeColor(byte A, byte R, byte G, byte B);

/// <summary>
/// Theme-aware colors for the custom surfaces Agent Pulse draws itself. The
/// dark and light tables are deliberately explicit so status semantics can be
/// tested without a WinUI dispatcher.
/// </summary>
public static class ThemeColors
{
    public static ThemeColor For(bool dark, string key) => key switch
    {
        "TextFillColorPrimaryBrush" => dark
            ? new ThemeColor(0xFF, 0xFF, 0xFF, 0xFF)
            : new ThemeColor(0xE4, 0x00, 0x00, 0x00),
        "TextFillColorSecondaryBrush" => dark
            ? new ThemeColor(0xC5, 0xFF, 0xFF, 0xFF)
            : new ThemeColor(0x9E, 0x00, 0x00, 0x00),
        "TextFillColorTertiaryBrush" => dark
            ? new ThemeColor(0x87, 0xFF, 0xFF, 0xFF)
            : new ThemeColor(0x72, 0x00, 0x00, 0x00),
        "TextFillColorDisabledBrush" => dark
            ? new ThemeColor(0x5D, 0xFF, 0xFF, 0xFF)
            : new ThemeColor(0x5C, 0x00, 0x00, 0x00),
        "SystemFillColorSuccessBrush" => dark
            ? new ThemeColor(0xFF, 0x6C, 0xCB, 0x5F)
            : new ThemeColor(0xFF, 0x0F, 0x7B, 0x0F),
        "SystemFillColorCautionBrush" => dark
            ? new ThemeColor(0xFF, 0xFC, 0xE1, 0x00)
            : new ThemeColor(0xFF, 0x9D, 0x5D, 0x00),
        "SystemFillColorCriticalBrush" => dark
            ? new ThemeColor(0xFF, 0xFF, 0x99, 0xA4)
            : new ThemeColor(0xFF, 0xC4, 0x2B, 0x1C),
        "AccentTextFillColorPrimaryBrush" => dark
            ? new ThemeColor(0xFF, 0x4C, 0xC2, 0xFF)
            : new ThemeColor(0xFF, 0x00, 0x3E, 0x92),
        "CardBackgroundFillColorDefaultBrush" => dark
            ? new ThemeColor(0x1A, 0xFF, 0xFF, 0xFF)
            : new ThemeColor(0xB3, 0xFF, 0xFF, 0xFF),
        "CardStrokeColorDefaultBrush" => dark
            ? new ThemeColor(0x1A, 0xFF, 0xFF, 0xFF)
            : new ThemeColor(0x0F, 0x00, 0x00, 0x00),
        "ControlFillColorSecondaryBrush" => dark
            ? new ThemeColor(0x1A, 0xFF, 0xFF, 0xFF)
            : new ThemeColor(0x0F, 0x00, 0x00, 0x00),
        _ => dark
            ? new ThemeColor(0xC5, 0xFF, 0xFF, 0xFF)
            : new ThemeColor(0x9E, 0x00, 0x00, 0x00),
    };
}
