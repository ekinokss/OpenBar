using OpenBar.Core.Providers.OpenCode;
using OpenBar.Core.Settings;

namespace OpenBar.Core.Providers;

public static class ActivityProviderFactory
{
    public static IActivityProvider Create(OpenBarSettings settings, Action<string>? log = null)
    {
        var normalized = settings.Normalized();
        return normalized.Provider switch
        {
            ActivityProviderKind.OpenCodeCli => CreateOpenCode(normalized, log),
            _ => new MockActivityProvider(normalized.RefreshInterval, log, normalized.MockScenario),
        };
    }

    private static IActivityProvider CreateOpenCode(OpenBarSettings settings, Action<string>? log)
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
