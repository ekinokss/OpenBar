namespace AgentPulse.Core.Presentation;

/// <summary>
/// Visibility/count state for independent spinner target groups (preview and
/// flyout). Animation runs when any visible group still has an eligible target;
/// hiding one group must not pause another. The UI driver uses the same model
/// it exposes to tests.
/// </summary>
public sealed class SpinnerTargetGroups
{
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _visible = new(StringComparer.Ordinal);

    public int ActiveTargetCount => _counts
        .Where(group => _visible.Contains(group.Key))
        .Sum(group => group.Value);

    public bool HasAnyTarget => _counts.Values.Any(count => count > 0);

    public bool IsVisible(string group) => _visible.Contains(group);

    public void SetTargets(string group, int count)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        _counts[group] = Math.Max(0, count);
    }

    public void SetVisible(string group, bool visible)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        if (visible)
        {
            _visible.Add(group);
        }
        else
        {
            _visible.Remove(group);
        }
    }

    public void RemoveGroup(string group)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        _counts.Remove(group);
        _visible.Remove(group);
    }

    public void Clear()
    {
        _counts.Clear();
        _visible.Clear();
    }

    public bool ShouldAnimate(bool animationsEnabled) =>
        SpinnerAnimationPolicy.ShouldAnimate(
            visible: true,
            animationsEnabled,
            ActiveTargetCount);
}
