using System.Text.RegularExpressions;

namespace AgentPulse.Core.Diagnostics;

/// <summary>
/// Keeps diagnostics free of credentials and URL query strings. Agent Pulse
/// never reads OpenCode credentials, but redaction is still applied to every
/// message that can leave the process through trace output.
/// </summary>
public static class DiagnosticsRedaction
{
    private static readonly Regex BearerPattern = new(
        @"(?i)\bBearer\s+[A-Za-z0-9._~+/=-]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex KeyValuePattern = new(
        @"(?i)\b(?:token|api[_-]?key|password|secret|authorization)\s*[=:]\s*[^\s&,;]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex QueryPattern = new(
        @"\?[^\s""'<>]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex OpenAiKeyPattern = new(
        @"\bsk-[A-Za-z0-9_-]{8,}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string Redact(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var value = text;
        value = BearerPattern.Replace(value, "Bearer [redacted]");
        value = KeyValuePattern.Replace(value, "[redacted]");
        value = QueryPattern.Replace(value, "[redacted-query]");
        value = OpenAiKeyPattern.Replace(value, "[redacted-key]");

        if (value.Length > 400)
        {
            value = value[..397] + "...";
        }

        return value;
    }

    public static string SafeException(Exception exception)
    {
        var message = Redact(exception.Message);
        return string.IsNullOrWhiteSpace(message)
            ? exception.GetType().Name
            : $"{exception.GetType().Name}: {message}";
    }
}
