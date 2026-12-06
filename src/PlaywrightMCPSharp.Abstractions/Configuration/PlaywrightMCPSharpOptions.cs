using System.ComponentModel.DataAnnotations;
using PlaywrightMCPSharp.Server.Engines;

namespace PlaywrightMCPSharp.Server.Configuration;

public sealed class PlaywrightMCPSharpOptions
{
    public const string SectionName = "PlaywrightMCPSharp";

    public ServerOptions Server { get; set; } = new();

    public SecurityOptions Security { get; set; } = new();

    public BrowserOptions Browser { get; set; } = new();

    public SessionOptions Session { get; set; } = new();

    public FeatureOptions Features { get; set; } = new();

    public EnginesOptions Engines { get; set; } = new();
}

public sealed class ServerOptions
{
    public PlaywrightMCPSharpTransportMode Transport { get; set; } = PlaywrightMCPSharpTransportMode.Http;

    [Required]
    public string Host { get; set; } = "127.0.0.1";

    [Range(1, 65535)]
    public int Port { get; set; } = 5704;

    [Required]
    public string Route { get; set; } = "/mcp";

    public string Password { get; set; } = string.Empty;

    public List<string> AllowedHosts { get; set; } = ["127.0.0.1", "localhost"];

    public List<string> AllowedOrigins { get; set; } = [];
}

public enum PlaywrightMCPSharpTransportMode
{
    Http = 0,
    Stdio = 1,
}

public sealed class SecurityOptions
{
    public PlaywrightMCPSharpSecurityMode Mode { get; set; } = PlaywrightMCPSharpSecurityMode.LocalOnly;

    public string? BearerToken { get; set; }

    public bool DangerousAllowRemoteNoAuth { get; set; }
}

public enum PlaywrightMCPSharpSecurityMode
{
    LocalOnly = 0,
    RemoteNoAuth = 1,
    RemoteBearer = 2,
}

public sealed class BrowserOptions
{
    public string BrowserType { get; set; } = "chromium";

    public string? Channel { get; set; }

    public bool Headless { get; set; }

    [Range(0, 10_000)]
    public int SlowMoMs { get; set; }

    [Range(100, 10_000)]
    public int ViewportWidth { get; set; } = 1440;

    [Range(100, 10_000)]
    public int ViewportHeight { get; set; } = 900;

    /// <summary>
    /// Optional default viewport preset name (e.g. "fhd", "ipad-pro-11"). When set it
    /// takes precedence over <see cref="ViewportWidth"/>/<see cref="ViewportHeight"/>.
    /// An MCP client can still override the live viewport with browser_resize.
    /// </summary>
    public string? ViewportPreset { get; set; }

    /// <summary>
    /// Optional orientation ("landscape" or "portrait") applied to the default viewport.
    /// </summary>
    public string? ViewportOrientation { get; set; }

    public string Locale { get; set; } = "en-GB";

    public string TimezoneId { get; set; } = "Europe/London";

    /// <summary>
    /// Default Playwright device descriptor name (e.g. "iPhone 13"). When set, the
    /// device's viewport, user agent, scale factor, touch, and mobile flags are used
    /// as defaults. An MCP client can override these live with browser_emulate_device.
    /// </summary>
    public string? DeviceName { get; set; }

    /// <summary>Default user agent override. Null uses the browser/device default.</summary>
    public string? UserAgent { get; set; }

    /// <summary>Default device scale factor (DPR). Null uses the browser/device default.</summary>
    public float? DeviceScaleFactor { get; set; }

    /// <summary>Default mobile emulation flag. Null uses the browser/device default.</summary>
    public bool? IsMobile { get; set; }

    /// <summary>Default touch support flag. Null uses the browser/device default.</summary>
    public bool? HasTouch { get; set; }

    public string DownloadsPath { get; set; } = "artifacts/downloads";

    public bool IgnoreHttpsErrors { get; set; }
}

public sealed class SessionOptions
{
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(30);

    [Range(1, 100)]
    public int MaxTabs { get; set; } = 8;

    public string ArtifactRoot { get; set; } = "artifacts";

    public int MaxConsoleEntries { get; set; } = 200;

    public int MaxNetworkEntries { get; set; } = 500;

    /// <summary>Maximum named browser instances (including 'default') per MCP session.</summary>
    [Range(1, 64)]
    public int MaxInstancesPerSession { get; set; } = 4;

    /// <summary>Maximum browser instances across all MCP sessions on this server.</summary>
    [Range(1, 256)]
    public int MaxGlobalInstances { get; set; } = 16;
}

public sealed class FeatureOptions
{
    public bool Core { get; set; } = true;

    public bool Network { get; set; } = true;

    public bool Storage { get; set; } = true;

    public bool Devtools { get; set; } = true;

    public bool Testing { get; set; } = true;

    public bool Vision { get; set; } = true;

    public bool EnableRunCode { get; set; } = true;

    public bool AllowUnrestrictedFileAccess { get; set; }

    public bool ClaudeCompatibleToolCatalog { get; set; }

    /// <summary>
    /// Registers the browser_instance_* lifecycle tools and honors optional instanceName
    /// arguments on browser tools. Names route to isolated browser processes/contexts
    /// under the composite key (MCP session ID, instance name).
    /// </summary>
    public bool NamedInstances { get; set; } = true;
}

/// <summary>
/// The browser engines this server can run. Each engine is loaded side by side in the same
/// process, so both can be enabled at once and chosen per instance with browser_instance_create.
/// Changes take effect on restart.
/// </summary>
public sealed class EnginesOptions
{
    /// <summary>
    /// Engine used for the session's default instance and for instances created without an
    /// explicit engine. Falls back to the other engine when this one is disabled.
    /// </summary>
    public string Default { get; set; } = BrowserEngineNames.Playwright;

    /// <summary>Standard Playwright, for testing and automation.</summary>
    public EngineOptions Playwright { get; set; } = new();

    /// <summary>
    /// Patchright, a patched Playwright that hides automation signals, for casual browsing.
    /// Chromium only. Defaults follow Patchright's guidance: a real (non-incognito) profile, the
    /// browser's own window size, and a realistic user agent.
    /// </summary>
    public EngineOptions Patchright { get; set; } = new()
    {
        PersistentContext = true,
        NativeViewport = true,
        UserAgentMode = UserAgentMode.Generated,
    };

    public EngineOptions Get(string engineName)
        => string.Equals(engineName, BrowserEngineNames.Patchright, StringComparison.Ordinal) ? Patchright : Playwright;

    /// <summary>The enabled engines, in <see cref="BrowserEngineNames.All"/> order.</summary>
    public IReadOnlyList<string> EnabledEngines => BrowserEngineNames.All.Where(name => Get(name).Enabled).ToArray();

    /// <summary>
    /// The engine that actually serves as the default: the configured one when it is enabled,
    /// otherwise the first enabled engine. Null when no engine is enabled.
    /// </summary>
    public string? ResolveDefault()
    {
        var enabled = EnabledEngines;
        var configured = Default?.Trim().ToLowerInvariant();
        return enabled.Contains(configured) ? configured : enabled.FirstOrDefault();
    }

    /// <summary>Configuration key of an engine's section, e.g. "Patchright".</summary>
    public static string SectionKey(string engineName)
        => string.Equals(engineName, BrowserEngineNames.Patchright, StringComparison.Ordinal) ? nameof(Patchright) : nameof(Playwright);
}

public sealed class EngineOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>Browser channel for this engine (e.g. "chrome"). Null uses Browser:Channel.</summary>
    public string? Channel { get; set; }

    /// <summary>Headless override for this engine. Null uses Browser:Headless.</summary>
    public bool? Headless { get; set; }

    /// <summary>
    /// Launch each instance with a persistent profile instead of an incognito-style context.
    /// The profile is temporary: it lives under the instance's artifact folder and is deleted
    /// when the instance closes.
    /// </summary>
    public bool PersistentContext { get; set; }

    /// <summary>
    /// Size the browser window from the configured viewport and let the page use it as-is,
    /// instead of emulating a fixed viewport inside it. Emulation leaves the window and the
    /// viewport out of step, which sites can detect. Device emulation still applies a viewport.
    /// </summary>
    public bool NativeViewport { get; set; }

    /// <summary>How the user agent is chosen when Browser:UserAgent is not set.</summary>
    public UserAgentMode UserAgentMode { get; set; } = UserAgentMode.Browser;
}

public enum UserAgentMode
{
    /// <summary>Use the browser's own user agent.</summary>
    Browser = 0,

    /// <summary>
    /// Generate a realistic desktop user agent that matches the browser's real version and the
    /// host operating system (so it agrees with navigator.platform and the client hints), and
    /// keep it for the rest of the MCP session. Unlike the browser's own user agent it never
    /// says "HeadlessChrome".
    /// </summary>
    Generated = 1,
}
