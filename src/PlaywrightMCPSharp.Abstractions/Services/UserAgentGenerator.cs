using System.Runtime.InteropServices;

namespace PlaywrightMCPSharp.Server.Services;

/// <summary>
/// Builds a desktop user agent of the kind a real, non-automated browser sends. The string is
/// derived from the browser's actual major version and the host operating system rather than
/// picked at random: a user agent that disagrees with navigator.platform, the client hints or
/// the JavaScript features of the running browser is itself a strong automation signal.
/// </summary>
public static class UserAgentGenerator
{
    /// <summary>
    /// Returns a user agent for <paramref name="browserType"/> at <paramref name="browserVersion"/>,
    /// or null when no convincing one can be built (WebKit, or an unparsable version).
    /// </summary>
    public static string? Generate(string browserType, string? browserVersion, string? channel = null)
    {
        if (!TryParseMajor(browserVersion, out var major))
        {
            return null;
        }

        return browserType.Trim().ToLowerInvariant() switch
        {
            "chromium" => GenerateChromium(major, channel),
            "firefox" => $"Mozilla/5.0 ({FirefoxPlatform()}; rv:{major}.0) Gecko/20100101 Firefox/{major}.0",
            // Safari's user agent names macOS, so a WebKit build on Windows or Linux has no
            // honest one to claim.
            _ => null,
        };
    }

    private static string GenerateChromium(int major, string? channel)
    {
        // Chrome has frozen everything but the major version ("reduced" user agent).
        var userAgent = $"Mozilla/5.0 ({ChromiumPlatform()}) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{major}.0.0.0 Safari/537.36";
        return channel?.StartsWith("msedge", StringComparison.OrdinalIgnoreCase) == true
            ? $"{userAgent} Edg/{major}.0.0.0"
            : userAgent;
    }

    // Chrome reports the same platform token on every Windows and macOS release and CPU.
    private static string ChromiumPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            return "Windows NT 10.0; Win64; x64";
        }

        if (OperatingSystem.IsMacOS())
        {
            return "Macintosh; Intel Mac OS X 10_15_7";
        }

        return RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "X11; Linux aarch64" : "X11; Linux x86_64";
    }

    private static string FirefoxPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            return "Windows NT 10.0; Win64; x64";
        }

        if (OperatingSystem.IsMacOS())
        {
            return "Macintosh; Intel Mac OS X 10.15";
        }

        return RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "X11; Linux aarch64" : "X11; Linux x86_64";
    }

    private static bool TryParseMajor(string? version, out int major)
    {
        major = 0;
        if (string.IsNullOrWhiteSpace(version))
        {
            return false;
        }

        var dot = version.IndexOf('.');
        return int.TryParse(dot < 0 ? version : version[..dot], out major) && major > 0;
    }
}
