using Microsoft.Extensions.Options;
using PlaywrightMCPSharp.Server.Configuration;
using PlaywrightMCPSharp.Server.Engines;
using PlaywrightMCPSharp.Server.Services;

namespace PlaywrightMCPSharp.Server.Tests;

public sealed class BrowserEngineConfigurationTests
{
    private readonly PlaywrightMCPSharpOptionsValidator _validator = new();

    [Fact]
    public void Defaults_EnableBothEngines_WithPatchrightSetUpForBrowsing()
    {
        var engines = new PlaywrightMCPSharpOptions().Engines;

        Assert.Equal([BrowserEngineNames.Playwright, BrowserEngineNames.Patchright], engines.EnabledEngines);
        Assert.Equal(BrowserEngineNames.Playwright, engines.ResolveDefault());
        Assert.True(engines.Patchright.PersistentContext);
        Assert.True(engines.Patchright.NativeViewport);
        Assert.Equal(UserAgentMode.Generated, engines.Patchright.UserAgentMode);
        Assert.False(engines.Playwright.PersistentContext);
        Assert.Equal(UserAgentMode.Browser, engines.Playwright.UserAgentMode);
    }

    [Fact]
    public void ResolveDefault_FallsBackToTheEnabledEngine()
    {
        var engines = new PlaywrightMCPSharpOptions().Engines;
        engines.Playwright.Enabled = false;

        Assert.Equal(BrowserEngineNames.Patchright, engines.ResolveDefault());
    }

    [Fact]
    public void Validate_Fails_WhenNoEngineIsEnabled()
    {
        var options = new PlaywrightMCPSharpOptions();
        options.Engines.Playwright.Enabled = false;
        options.Engines.Patchright.Enabled = false;

        var result = _validator.Validate(Options.DefaultName, options);

        Assert.False(result.Succeeded);
        Assert.Contains("Engines", result.FailureMessage);
    }

    [Fact]
    public void Validate_Fails_ForUnknownDefaultEngine()
    {
        var options = new PlaywrightMCPSharpOptions();
        options.Engines.Default = "selenium";

        var result = _validator.Validate(Options.DefaultName, options);

        Assert.False(result.Succeeded);
        Assert.Contains("Engines:Default", result.FailureMessage);
    }

    [Theory]
    [InlineData("156.0.8078.4", "Chrome/156.0.0.0 Safari/537.36")]
    [InlineData("159", "Chrome/159.0.0.0 Safari/537.36")]
    public void GeneratedChromiumUserAgent_UsesTheRealMajorVersion_AndNeverSaysHeadless(string version, string expectedSuffix)
    {
        var userAgent = UserAgentGenerator.Generate("chromium", version);

        Assert.NotNull(userAgent);
        Assert.StartsWith("Mozilla/5.0 (", userAgent);
        Assert.EndsWith(expectedSuffix, userAgent);
        Assert.DoesNotContain("Headless", userAgent);
    }

    [Fact]
    public void GeneratedUserAgent_MatchesTheHostOperatingSystem()
    {
        var userAgent = UserAgentGenerator.Generate("chromium", "156.0.1.2")!;

        if (OperatingSystem.IsWindows())
        {
            Assert.Contains("(Windows NT 10.0; Win64; x64)", userAgent);
        }
        else if (OperatingSystem.IsMacOS())
        {
            Assert.Contains("Macintosh", userAgent);
        }
        else
        {
            Assert.Contains("Linux", userAgent);
        }
    }

    [Fact]
    public void GeneratedUserAgent_CoversEdgeAndFirefox_ButNotWebKit()
    {
        Assert.EndsWith(" Edg/140.0.0.0", UserAgentGenerator.Generate("chromium", "140.0.3485.54", "msedge"));
        Assert.EndsWith("Gecko/20100101 Firefox/157.0", UserAgentGenerator.Generate("firefox", "157.0"));
        Assert.Null(UserAgentGenerator.Generate("webkit", "26.0"));
        Assert.Null(UserAgentGenerator.Generate("chromium", "not-a-version"));
    }

    [Fact]
    public void ServerInstructions_TellTheAgentWhichEngineIsForWhat()
    {
        var instructions = BrowserEngineGuidance.BuildServerInstructions(new PlaywrightMCPSharpOptions());

        Assert.Contains("patchright", instructions);
        Assert.Contains("casually browsing the internet", instructions);
        Assert.Contains("testing and automation", instructions);
        Assert.Contains("browser_instance_create", instructions);
        Assert.Contains("runs on playwright", instructions);
        Assert.DoesNotContain("Disabled on this server", instructions);
    }

    [Fact]
    public void ServerInstructions_SayWhenAnEngineIsDisabled()
    {
        var options = new PlaywrightMCPSharpOptions();
        options.Engines.Playwright.Enabled = false;

        var instructions = BrowserEngineGuidance.BuildServerInstructions(options);

        Assert.Contains("(Disabled on this server.)", instructions);
        Assert.Contains("runs on patchright", instructions);
        Assert.DoesNotContain("browser_instance_create", instructions);
    }
}
