using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PlaywrightMCPSharp.Server.Configuration;
using PlaywrightMCPSharp.Server.Services;

namespace PlaywrightMCPSharp.Server.Engines;

/// <summary>Names of the browser engines the host knows how to load.</summary>
public static class BrowserEngineNames
{
    /// <summary>Standard Playwright, for testing and automation.</summary>
    public const string Playwright = "playwright";

    /// <summary>Patchright, a patched Playwright that hides automation signals, for casual browsing.</summary>
    public const string Patchright = "patchright";

    public static IReadOnlyList<string> All { get; } = [Playwright, Patchright];

    /// <summary>Normalizes an engine name, throwing for names that are not known engines.</summary>
    public static string Normalize(string name)
    {
        var trimmed = name.Trim().ToLowerInvariant();
        return All.Contains(trimmed, StringComparer.Ordinal)
            ? trimmed
            : throw new ArgumentException($"Unknown browser engine '{name}'. Use {string.Join(" or ", All)}.", nameof(name));
    }
}

/// <summary>
/// A browser engine loaded from its own AssemblyLoadContext. Implementations live in the
/// engine assemblies; the host only ever talks to them through this interface.
/// </summary>
public interface IBrowserEngine
{
    string Name { get; }

    /// <summary>Version of the Playwright client library the engine was built against.</summary>
    string ClientVersion { get; }

    IBrowserInstance CreateInstance(BrowserInstanceRequest request);

    IBrowserToolExecutor CreateExecutor(IBrowserInstanceRegistry registry);
}

/// <summary>Host services handed to an engine when it is loaded.</summary>
public sealed record BrowserEngineContext(
    IOptionsMonitor<PlaywrightMCPSharpOptions> Options,
    ILoggerFactory LoggerFactory,
    FileAccessService FileAccess);

/// <summary>Everything an engine needs to create one browser instance.</summary>
public sealed record BrowserInstanceRequest(
    string SessionId,
    string InstanceName,
    BrowserInstanceOverrides? Overrides,
    PlaywrightMCPSharpOptions Options,
    ISessionUserAgentStore UserAgents);

/// <summary>
/// Per-instance launch overrides supplied at browser_instance_create time. Null values
/// fall back to the server's configured defaults.
/// </summary>
public sealed record BrowserInstanceOverrides(
    string? BrowserType = null,
    bool? Headless = null,
    string? InitialStorageStatePath = null,
    string? Engine = null);

/// <summary>
/// One browser instance, as seen by the host's registry. The engine that created it owns the
/// Playwright objects behind it.
/// </summary>
public interface IBrowserInstance : IAsyncDisposable
{
    string SessionId { get; }

    string InstanceName { get; }

    string EngineName { get; }

    string ArtifactDirectory { get; }

    /// <summary>Directory that Playwright writes this instance's accepted downloads into.</summary>
    string DownloadsDirectory { get; }

    DateTimeOffset CreatedUtc { get; }

    DateTimeOffset LastAccessUtc { get; }

    bool IsStarted { get; }

    bool HasActiveCommand { get; }

    bool IsDisposed { get; }

    void Touch();

    Task<T> RunExclusiveAsync<T>(Func<IBrowserInstance, CancellationToken, Task<T>> action, CancellationToken cancellationToken);

    object GetInstanceStatus();
}

/// <summary>The part of the host's instance registry that engines call back into.</summary>
public interface IBrowserInstanceRegistry
{
    /// <summary>
    /// Resolves the instance addressed by an MCP call, creating the session's default instance
    /// on demand.
    /// </summary>
    Task<IBrowserInstance> GetAsync(string sessionId, string? instanceName, CancellationToken cancellationToken);
}

/// <summary>
/// Generated user agents for one MCP session. A user agent is generated the first time an
/// instance needs one and then reused for every later instance and context in the session,
/// so the session presents a single, consistent browser identity.
/// </summary>
public interface ISessionUserAgentStore
{
    string? Get(string key);

    string GetOrAdd(string key, Func<string> factory);
}
