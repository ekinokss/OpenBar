namespace AgentPulse.Core.Settings;

/// <summary>
/// Deterministic scenarios used by the mock provider for UI acceptance. Auto
/// advances through the fixed sequence on each refresh so one widget can
/// demonstrate every state without external input.
/// </summary>
public enum MockScenario
{
    Auto = 0,
    Empty = 1,
    SingleRunning = 2,
    MultipleRunning = 3,
    ParentChild = 4,
    Attention = 5,
    Failed = 6,
    Completed = 7,
    Offline = 8,
    Stale = 9,
}
