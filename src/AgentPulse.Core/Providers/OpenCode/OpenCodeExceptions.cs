namespace AgentPulse.Core.Providers.OpenCode;

public sealed class OpenCodeCliNotFoundException : Exception
{
    public OpenCodeCliNotFoundException()
        : base("The OpenCode CLI was not found. Set its path in Agent Pulse settings or install OpenCode.")
    {
    }
}

public sealed class OpenCodeCommandException : Exception
{
    public OpenCodeCommandException(string endpoint, int exitCode, string? responseText = null)
        : base($"The OpenCode API returned status {exitCode} for {endpoint}.")
    {
        Endpoint = endpoint;
        ExitCode = exitCode;
        ResponseText = responseText ?? string.Empty;
    }

    public string Endpoint { get; }

    public int ExitCode { get; }

    /// <summary>
    /// Redacted-by-policy transport text used only to classify a missing
    /// session (404). It is never logged or surfaced in the UI.
    /// </summary>
    public string ResponseText { get; }

    public bool IsSessionNotFound =>
        ExitCode == 404
        || ResponseText.Contains("SessionNotFoundError", StringComparison.OrdinalIgnoreCase)
        || ResponseText.Contains("HTTP 404", StringComparison.OrdinalIgnoreCase);
}

public sealed class OpenCodeResponseTooLargeException : Exception
{
    public OpenCodeResponseTooLargeException()
        : base("The OpenCode response exceeded the safety limit.")
    {
    }
}

public sealed class OpenCodeServerStartException : Exception
{
    public OpenCodeServerStartException(string message, int? exitCode = null)
        : base(message)
    {
        ExitCode = exitCode;
    }

    public int? ExitCode { get; }
}

public sealed class OpenCodeTransportUnavailableException : Exception
{
    public OpenCodeTransportUnavailableException(string message)
        : base(message)
    {
    }
}

public sealed class OpenCodeTransportException : Exception
{
    public OpenCodeTransportException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

public sealed class OpenCodeAuthenticationException : Exception
{
    public OpenCodeAuthenticationException()
        : base("The private OpenCode server rejected its own generated credential.")
    {
    }
}
