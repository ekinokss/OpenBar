using System.Diagnostics;
using AgentPulse.Core.Providers.OpenCode;

namespace AgentPulse.Core.Tests;

public sealed class OpenCodeProcessTests
{
    [Fact]
    public void ServerStartInfoUsesStdioAndExplicitLoopback()
    {
        var startInfo = OpenCodeProcessStartInfoFactory.CreateServer(
            @"C:\tools\opencode.exe",
            @"C:\work");

        Assert.Equal(@"C:\tools\opencode.exe", startInfo.FileName);
        Assert.Contains("serve", startInfo.ArgumentList);
        Assert.Contains("--stdio", startInfo.ArgumentList);
        Assert.Contains("127.0.0.1", startInfo.ArgumentList);
        Assert.Equal(@"C:\work", startInfo.WorkingDirectory);
        Assert.True(startInfo.RedirectStandardInput);
        Assert.True(startInfo.RedirectStandardOutput);
        Assert.True(startInfo.RedirectStandardError);
        Assert.False(startInfo.UseShellExecute);
        Assert.True(startInfo.CreateNoWindow);
    }

    [Fact]
    public void CmdShimIsQuotedAsOneCommand()
    {
        var startInfo = OpenCodeProcessStartInfoFactory.CreateApi(
            @"C:\Program Files\opencode.cmd",
            @"C:\work",
            "GET",
            "/api/session?limit=1",
            payload: null);

        Assert.EndsWith("cmd.exe", startInfo.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"C:\\Program Files\\opencode.cmd\"", startInfo.Arguments, StringComparison.Ordinal);
        Assert.Contains("\"/api/session?limit=1\"", startInfo.Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void PowerShellShimUsesFileAndArgumentList()
    {
        var startInfo = OpenCodeProcessStartInfoFactory.CreateApi(
            @"C:\Program Files\opencode.ps1",
            @"C:\work",
            "POST",
            "/api/session/ses_abc/view",
            "{\"idle\":1}");

        Assert.Contains("-File", startInfo.ArgumentList);
        Assert.Contains(@"C:\Program Files\opencode.ps1", startInfo.ArgumentList);
        Assert.Contains("POST", startInfo.ArgumentList);
        Assert.Contains("{\"idle\":1}", startInfo.ArgumentList);
    }

    [Fact]
    public void ServerEnvironmentIsChildOnlyAndNeverMutatesTheParent()
    {
        var parentBunTemp = Environment.GetEnvironmentVariable(OpenCodeProcessEnvironment.BunTempVariable);
        var parentPassword = Environment.GetEnvironmentVariable(OpenCodeProcessEnvironment.PasswordVariable);
        var startInfo = new ProcessStartInfo();
        var password = OpenCodeProcessEnvironment.CreatePassword();

        OpenCodeProcessEnvironment.ApplyServer(
            startInfo,
            @"C:\runtime\session-1",
            password,
            disableAutoUpdate: true);

        Assert.Equal(@"C:\runtime\session-1", startInfo.Environment[OpenCodeProcessEnvironment.BunTempVariable]);
        Assert.Equal(password, startInfo.Environment[OpenCodeProcessEnvironment.PasswordVariable]);
        Assert.Equal(password, startInfo.Environment[OpenCodeProcessEnvironment.ServerPasswordVariable]);
        Assert.Equal("true", startInfo.Environment[OpenCodeProcessEnvironment.DisableAutoUpdateVariable]);
        Assert.Equal(
            "{\"plugin\":[]}",
            startInfo.Environment[OpenCodeProcessEnvironment.ConfigContentVariable]);

        Assert.Equal(parentBunTemp, Environment.GetEnvironmentVariable(OpenCodeProcessEnvironment.BunTempVariable));
        Assert.Equal(parentPassword, Environment.GetEnvironmentVariable(OpenCodeProcessEnvironment.PasswordVariable));
    }

    [Fact]
    public void BunTempOverrideDoesNotTouchCredentials()
    {
        var startInfo = new ProcessStartInfo();
        OpenCodeProcessEnvironment.ApplyBunTemp(startInfo, @"C:\runtime\cache");

        Assert.Equal(@"C:\runtime\cache", startInfo.Environment[OpenCodeProcessEnvironment.BunTempVariable]);
        Assert.False(startInfo.Environment.ContainsKey(OpenCodeProcessEnvironment.PasswordVariable));
    }

    [Fact]
    public void ClientEnvironmentDisablesUpdateAndNeverInjectsAPassword()
    {
        var startInfo = new ProcessStartInfo();
        OpenCodeProcessEnvironment.ApplyClient(startInfo, @"C:\runtime\cache");

        Assert.Equal("true", startInfo.Environment[OpenCodeProcessEnvironment.DisableAutoUpdateVariable]);
        Assert.Equal(@"C:\runtime\cache", startInfo.Environment[OpenCodeProcessEnvironment.BunTempVariable]);
        Assert.False(startInfo.Environment.ContainsKey(OpenCodeProcessEnvironment.PasswordVariable));
        Assert.False(startInfo.Environment.ContainsKey(OpenCodeProcessEnvironment.ServerPasswordVariable));
    }

    [Fact]
    public void GeneratedPasswordsAreUniqueAndNonEmpty()
    {
        var first = OpenCodeProcessEnvironment.CreatePassword();
        var second = OpenCodeProcessEnvironment.CreatePassword();

        Assert.False(string.IsNullOrWhiteSpace(first));
        Assert.False(string.IsNullOrWhiteSpace(second));
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void PreferDirectLauncherAvoidsPowerShellWhenASiblingShimExists()
    {
        var root = Path.Combine(Path.GetTempPath(), "AgentPulseTests", "launcher-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var ps1 = Path.Combine(root, "opencode.ps1");
            var cmd = Path.Combine(root, "opencode.cmd");
            File.WriteAllText(ps1, string.Empty);
            File.WriteAllText(cmd, string.Empty);

            Assert.Equal(cmd, OpenCodeCliLocator.PreferDirectLauncher(ps1));

            var exe = Path.Combine(root, "tool.exe");
            var cmd2 = Path.Combine(root, "tool.cmd");
            File.WriteAllText(exe, string.Empty);
            File.WriteAllText(cmd2, string.Empty);

            Assert.Equal(exe, OpenCodeCliLocator.PreferDirectLauncher(cmd2));
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void SessionNotFoundClassificationIncludesHttp404()
    {
        var exception = new OpenCodeCommandException("/api/session/ses_missing", 404);

        Assert.True(exception.IsSessionNotFound);
    }

    [Theory]
    [InlineData("SessionNotFoundError")]
    [InlineData("HTTP 404")]
    public void SessionNotFoundClassificationKeepsLegacyCliText(string text)
    {
        var exception = new OpenCodeCommandException("/api/session/ses_missing", 2, text);

        Assert.True(exception.IsSessionNotFound);
    }
}
