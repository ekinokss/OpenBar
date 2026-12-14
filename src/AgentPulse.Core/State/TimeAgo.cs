namespace AgentPulse.Core.State;

/// <summary>Compact relative time used by the flyout; never updates on its own.</summary>
public static class TimeAgo
{
    public static string Format(DateTimeOffset lastActivity, DateTimeOffset now)
    {
        var delta = now - lastActivity;
        if (delta < TimeSpan.Zero)
        {
            return "just now";
        }

        if (delta < TimeSpan.FromSeconds(45))
        {
            return "just now";
        }

        if (delta < TimeSpan.FromSeconds(90))
        {
            return "1m ago";
        }

        if (delta < TimeSpan.FromHours(1))
        {
            return $"{Math.Max(1, (int)delta.TotalMinutes)}m ago";
        }

        if (delta < TimeSpan.FromHours(24))
        {
            return $"{Math.Max(1, (int)delta.TotalHours)}h ago";
        }

        if (delta < TimeSpan.FromDays(7))
        {
            return $"{Math.Max(1, (int)delta.TotalDays)}d ago";
        }

        return lastActivity.ToLocalTime().ToString("MMM d");
    }
}
