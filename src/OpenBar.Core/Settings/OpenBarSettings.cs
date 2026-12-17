using System.Text.Json;
using System.Text.Json.Serialization;
using OpenBar.Core.Models;

namespace OpenBar.Core.Settings;

public enum ActivityProviderKind
{
    Mock = 0,
    OpenCodeCli = 1,
}

public enum DisplayDensity
{
    Compact = 0,
    Comfortable = 1,
}

/// <summary>
/// Per-taskbar-instance settings. WidBar stores this JSON separately for every
/// copy of the widget, so two monitors can use different filters and density.
/// </summary>
public sealed class OpenBarSettings
{
    public const int CurrentSchemaVersion = 2;
    public const int MinRefreshSeconds = 10;
    public const int MaxRefreshSeconds = 300;
    public const int MinStaleAfterSeconds = 30;
    public const int MaxStaleAfterSeconds = 900;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public ActivityProviderKind Provider { get; set; } = ActivityProviderKind.Mock;

    public MockScenario MockScenario { get; set; } = MockScenario.ParentChild;

    public string OpenCodeCliPath { get; set; } = string.Empty;

    public int RefreshSeconds { get; set; } = 30;

    public int StaleAfterSeconds { get; set; } = 90;

    /// <summary>
    /// Reserved for a future authenticated event adapter. The current CLI
    /// adapter polls in bounded batches and does not consume SSE.
    /// </summary>
    public bool PreferEventStream { get; set; } = false;

    public bool ShowIdleSessions { get; set; } = true;

    public DisplayDensity Density { get; set; } = DisplayDensity.Compact;

    public string ProjectFilter { get; set; } = string.Empty;

    /// <summary>
    /// Sessions hidden locally in OpenBar for this taskbar instance. Schema v1
    /// JSON without this property migrates to an empty list; ids are stable
    /// OpenCode session ids and no OpenCode state is changed.
    /// </summary>
    public List<HiddenSession> HiddenSessions { get; set; } = new();

    public TimeSpan RefreshInterval => TimeSpan.FromSeconds(RefreshSeconds);

    public TimeSpan StaleAfter => TimeSpan.FromSeconds(StaleAfterSeconds);

    public static OpenBarSettings FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new OpenBarSettings();
        }

        try
        {
            return (JsonSerializer.Deserialize<OpenBarSettings>(json, JsonOptions) ?? new OpenBarSettings()).Normalized();
        }
        catch (JsonException)
        {
            return new OpenBarSettings();
        }
        catch (NotSupportedException)
        {
            return new OpenBarSettings();
        }
    }

    public OpenBarSettings Normalized()
    {
        var copy = (OpenBarSettings)MemberwiseClone();
        copy.SchemaVersion = SchemaVersion <= 0 || SchemaVersion < CurrentSchemaVersion
            ? CurrentSchemaVersion
            : SchemaVersion;
        copy.Provider = Enum.IsDefined(typeof(ActivityProviderKind), Provider) ? Provider : ActivityProviderKind.Mock;
        copy.MockScenario = Enum.IsDefined(typeof(MockScenario), MockScenario) ? MockScenario : MockScenario.ParentChild;
        copy.Density = Enum.IsDefined(typeof(DisplayDensity), Density) ? Density : DisplayDensity.Compact;
        copy.OpenCodeCliPath = (OpenCodeCliPath ?? string.Empty).Trim();
        copy.ProjectFilter = (ProjectFilter ?? string.Empty).Trim();
        copy.RefreshSeconds = Math.Clamp(RefreshSeconds, MinRefreshSeconds, MaxRefreshSeconds);
        copy.StaleAfterSeconds = Math.Clamp(StaleAfterSeconds, MinStaleAfterSeconds, MaxStaleAfterSeconds);
        copy.HiddenSessions = HiddenSession.Normalize(HiddenSessions);
        return copy;
    }

    public string ToJson() => JsonSerializer.Serialize(Normalized(), JsonOptions);
}
