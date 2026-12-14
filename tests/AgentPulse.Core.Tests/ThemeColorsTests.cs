using AgentPulse.Core.Presentation;

namespace AgentPulse.Core.Tests;

public sealed class ThemeColorsTests
{
    [Fact]
    public void ActiveFinishedAttentionAndIdleAreDistinctInBothThemes()
    {
        foreach (var dark in new[] { true, false })
        {
            var active = ThemeColors.For(dark, StatusVisualPolicy.ActiveBrushKey);
            var finished = ThemeColors.For(dark, StatusVisualPolicy.FinishedBrushKey);
            var attention = ThemeColors.For(dark, StatusVisualPolicy.AttentionBrushKey);
            var idle = ThemeColors.For(dark, StatusVisualPolicy.IdleBrushKey);

            Assert.Equal(4, new[] { active, finished, attention, idle }.Distinct().Count());
        }
    }

    [Fact]
    public void ActiveIsBlueFinishedIsGreenAndAttentionIsAmberInBothThemes()
    {
        foreach (var dark in new[] { true, false })
        {
            var active = ThemeColors.For(dark, StatusVisualPolicy.ActiveBrushKey);
            var finished = ThemeColors.For(dark, StatusVisualPolicy.FinishedBrushKey);
            var attention = ThemeColors.For(dark, StatusVisualPolicy.AttentionBrushKey);

            Assert.True(active.B > active.R, "active should be blue/cyan");
            Assert.True(finished.G > finished.R && finished.G > finished.B, "finished should be green");
            Assert.True(attention.R > attention.B && attention.G > attention.B, "attention should be amber");
        }
    }

    [Fact]
    public void LightThemeUsesDarkTextAndOpaqueLightCards()
    {
        var lightText = ThemeColors.For(false, "TextFillColorPrimaryBrush");
        var darkText = ThemeColors.For(true, "TextFillColorPrimaryBrush");
        var lightCard = ThemeColors.For(false, "CardBackgroundFillColorDefaultBrush");
        var darkCard = ThemeColors.For(true, "CardBackgroundFillColorDefaultBrush");

        Assert.True(lightText.R < 0x20 && lightText.G < 0x20 && lightText.B < 0x20);
        Assert.True(darkText.R > 0xF0 && darkText.G > 0xF0 && darkText.B > 0xF0);
        Assert.Equal(0xB3, lightCard.A);
        Assert.Equal(0x1A, darkCard.A);
    }

    [Fact]
    public void IdleAndUnknownStayMuted()
    {
        foreach (var dark in new[] { true, false })
        {
            var idle = ThemeColors.For(dark, StatusVisualPolicy.IdleBrushKey);
            var unknown = ThemeColors.For(dark, StatusVisualPolicy.UnknownBrushKey);
            var active = ThemeColors.For(dark, StatusVisualPolicy.ActiveBrushKey);

            Assert.True(idle.A < 0xFF);
            Assert.True(unknown.A < 0xFF);
            Assert.NotEqual(active, idle);
        }
    }
}
