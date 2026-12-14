using AgentPulse.Core.State;

namespace AgentPulse.Core.Tests;

public sealed class TimeAgoTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0, "just now")]
    [InlineData(30, "just now")]
    [InlineData(60, "1m ago")]
    [InlineData(300, "5m ago")]
    [InlineData(3600, "1h ago")]
    [InlineData(7200, "2h ago")]
    [InlineData(86400, "1d ago")]
    public void FormatsRelativeTimes(int secondsAgo, string expected)
    {
        var value = TimeAgo.Format(Now.AddSeconds(-secondsAgo), Now);

        Assert.Equal(expected, value);
    }

    [Fact]
    public void FutureTimestampsReadAsJustNow()
    {
        Assert.Equal("just now", TimeAgo.Format(Now.AddMinutes(5), Now));
    }
}
