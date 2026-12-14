using AgentPulse.Core.Settings;

namespace AgentPulse.Core.Tests;

public sealed class SettingsTests
{
    [Fact]
    public void EmptyJsonUsesSafeDefaults()
    {
        var settings = AgentPulseSettings.FromJson(null);

        Assert.Equal(ActivityProviderKind.Mock, settings.Provider);
        Assert.Equal(MockScenario.ParentChild, settings.MockScenario);
        Assert.Equal(30, settings.RefreshSeconds);
        Assert.Equal(90, settings.StaleAfterSeconds);
        Assert.True(settings.ShowIdleSessions);
        Assert.Equal(DisplayDensity.Compact, settings.Density);
        Assert.False(settings.PreferEventStream);
        Assert.Empty(settings.ProjectFilter);
    }

    [Fact]
    public void MalformedJsonFallsBackToDefaults()
    {
        var settings = AgentPulseSettings.FromJson("{not json");

        Assert.Equal(ActivityProviderKind.Mock, settings.Provider);
        Assert.Equal(MockScenario.ParentChild, settings.MockScenario);
        Assert.Equal(30, settings.RefreshSeconds);
    }

    [Fact]
    public void RoundTripPreservesValues()
    {
        var original = new AgentPulseSettings
        {
            Provider = ActivityProviderKind.OpenCodeCli,
            OpenCodeCliPath = @"C:\Tools\opencode.cmd",
            RefreshSeconds = 45,
            StaleAfterSeconds = 120,
            PreferEventStream = true,
            ShowIdleSessions = false,
            Density = DisplayDensity.Comfortable,
            MockScenario = MockScenario.Stale,
            ProjectFilter = "AgentPulse",
        };

        var restored = AgentPulseSettings.FromJson(original.ToJson());

        Assert.Equal(ActivityProviderKind.OpenCodeCli, restored.Provider);
        Assert.Equal(@"C:\Tools\opencode.cmd", restored.OpenCodeCliPath);
        Assert.Equal(45, restored.RefreshSeconds);
        Assert.Equal(120, restored.StaleAfterSeconds);
        Assert.True(restored.PreferEventStream);
        Assert.False(restored.ShowIdleSessions);
        Assert.Equal(DisplayDensity.Comfortable, restored.Density);
        Assert.Equal(MockScenario.Stale, restored.MockScenario);
        Assert.Equal("AgentPulse", restored.ProjectFilter);
    }

    [Fact]
    public void NormalizeClampsAndTrims()
    {
        var settings = new AgentPulseSettings
        {
            Provider = (ActivityProviderKind)99,
            MockScenario = (MockScenario)99,
            Density = (DisplayDensity)99,
            RefreshSeconds = 1,
            StaleAfterSeconds = 99999,
            ProjectFilter = "  AgentPulse  ",
            OpenCodeCliPath = "  C:\\opencode.cmd  ",
        }.Normalized();

        Assert.Equal(ActivityProviderKind.Mock, settings.Provider);
        Assert.Equal(MockScenario.ParentChild, settings.MockScenario);
        Assert.Equal(DisplayDensity.Compact, settings.Density);
        Assert.Equal(AgentPulseSettings.MinRefreshSeconds, settings.RefreshSeconds);
        Assert.Equal(AgentPulseSettings.MaxStaleAfterSeconds, settings.StaleAfterSeconds);
        Assert.Equal("AgentPulse", settings.ProjectFilter);
        Assert.Equal(@"C:\opencode.cmd", settings.OpenCodeCliPath);
    }
}

