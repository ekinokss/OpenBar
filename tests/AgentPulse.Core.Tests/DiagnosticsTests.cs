using AgentPulse.Core.Diagnostics;

namespace AgentPulse.Core.Tests;

public sealed class DiagnosticsTests
{
    [Fact]
    public void RedactsBearerTokensApiKeysAndQueries()
    {
        const string text = "Authorization: Bearer abc.def.ghi token=super-secret https://host/api?key=my-key sk-abcdefghijk";

        var redacted = DiagnosticsRedaction.Redact(text);

        Assert.DoesNotContain("abc.def.ghi", redacted);
        Assert.DoesNotContain("super-secret", redacted);
        Assert.DoesNotContain("my-key", redacted);
        Assert.DoesNotContain("sk-abcdefghijk", redacted);
        Assert.Contains("[redacted]", redacted);
    }

    [Fact]
    public void SafeExceptionKeepsTypeAndRemovesSecret()
    {
        var safe = DiagnosticsRedaction.SafeException(new InvalidOperationException("failed token=secret123"));

        Assert.Contains(nameof(InvalidOperationException), safe);
        Assert.DoesNotContain("secret123", safe);
    }

    [Fact]
    public void RedactionLeavesOrdinaryMessagesReadable()
    {
        var redacted = DiagnosticsRedaction.Redact("OpenCode returned 3 sessions.");

        Assert.Equal("OpenCode returned 3 sessions.", redacted);
    }
}
