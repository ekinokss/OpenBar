namespace AgentPulse.Core.Presentation;

/// <summary>UI-neutral banner severity so presentation logic stays testable.</summary>
public enum BannerSeverity
{
    Informational = 0,
    Success = 1,
    Warning = 2,
    Error = 3,
}
