using AgentPulse.Core.Providers.OpenCode;
using AgentPulse.Core.Settings;

namespace AgentPulse.Core.Providers;

public static class ActivityProviderFactory
{
    public static IActivityProvider Create(AgentPulseSettings settings, Action<string>? log = null)
    {
        var normalized = settings.Normalized();
        return normalized.Provider switch
        {
            ActivityProviderKind.OpenCodeCli => CreateOpenCode(normalized, log),
            _ => new MockActivityProvider(normalized.RefreshInterval, log, normalized.MockScenario),
        };
    }

    private static IActivityProvider CreateOpenCode(AgentPulseSettings settings, Action<string>? log)
    {
        var lease = OpenCodeCliTransportRegistry.Shared.Acquire(
            settings.OpenCodeCliPath,
            log: log);
        return new OpenCodeCliProvider(
            settings.RefreshInterval,
            lease.Transport,
            log,
            attentionQueryTimeout: TimeSpan.FromSeconds(5),
            owner: lease);
    }
}
