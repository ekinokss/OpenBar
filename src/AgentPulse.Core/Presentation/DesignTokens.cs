namespace AgentPulse.Core.Presentation;

/// <summary>
/// Shared visual tokens for the preview, flyout and settings surfaces.
/// Values are in device-independent pixels (DIPs) and follow native WinUI 3
/// spacing/radii so the three surfaces stay cohesive without a third-party
/// theme dependency. Status colors remain in <see cref="ThemeColors"/> /
/// <see cref="StatusVisualPolicy"/>; this type owns geometry and type only.
/// </summary>
public static class DesignTokens
{
    // Page geometry
    public const double PageHorizontalMargin = 20;
    public const double HeaderTopMargin = 14;
    public const double SummaryTopMargin = 12;
    public const double SectionSpacing = 12;
    public const double ControlSpacing = 8;

    // Radii
    public const double RadiusSmall = 6;
    public const double RadiusCard = 8;
    public const double RadiusPill = 9;

    // Surfaces
    public const double CardPadding = 12;
    public const double GroupPaddingHorizontal = 10;
    public const double GroupPaddingVertical = 8;
    public const double HairlineThickness = 1;

    // Interaction targets (WinUI guidance: 40px preferred minimum for dense controls)
    public const double MinTouchTarget = 40;
    public const double ButtonMinHeight = 40;
    public const double IconButtonSize = 40;

    // Typography
    public const double TitleFontSize = 18;
    public const double TitleLineHeight = 22;
    public const double SubtitleFontSize = 11;
    public const double SummaryValueFontSize = 20;
    public const double SummaryValueLineHeight = 24;
    public const double SummaryLabelFontSize = 11;
    public const double RowTitleFontSize = 13;
    public const double RowTitleLineHeight = 16;
    public const double ChildTitleFontSize = 12;
    public const double ChildTitleLineHeight = 15;
    public const double MetaFontSize = 10.5;
    public const double MetaLineHeight = 13;
    public const double CaptionFontSize = 10;
    public const double SectionHeaderFontSize = 12;
    public const double SettingsTitleFontSize = 20;

    // Session list
    public const double GroupSpacing = 2;
    public const double RowColumnSpacing = 8;
    public const double ChildIndent = 18;
    public const double ChildDepthIndent = 14;
}
