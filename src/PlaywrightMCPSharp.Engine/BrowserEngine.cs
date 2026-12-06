using System.Collections.Concurrent;
using Microsoft.Playwright;
using PlaywrightMCPSharp.Server.Engines;

namespace PlaywrightMCPSharp.Server.Services;

/// <summary>
/// Entry point of an engine assembly. The host finds this type by its interface after loading
/// the assembly into the engine's AssemblyLoadContext, and constructs it with the host's
/// services. Which engine this is depends on the Playwright client it was compiled against.
/// </summary>
public sealed class BrowserEngine : IBrowserEngine
{
#if PATCHRIGHT
    private const string EngineName = BrowserEngineNames.Patchright;
#else
    private const string EngineName = BrowserEngineNames.Playwright;
#endif

    private readonly BrowserEngineContext _context;
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _probedVersions = new(StringComparer.Ordinal);
    private readonly Lazy<Task<IReadOnlyList<string>>> _deviceNames = new(LoadDeviceNamesAsync);

    public BrowserEngine(BrowserEngineContext context)
    {
        _context = context;
        Runtime = new PlaywrightRuntimeService(
            context.Options,
            context.LoggerFactory.CreateLogger<PlaywrightRuntimeService>(),
            EngineName,
            ChromiumOnly);
        RunCode = new RunCodeService(context.FileAccess);
    }

    public string Name => EngineName;

    public string ClientVersion => typeof(IPlaywright).Assembly.GetName().Version?.ToString(3) ?? "unknown";

    /// <summary>Patchright only patches Chromium, so its instances are always Chromium.</summary>
    internal bool ChromiumOnly => EngineName == BrowserEngineNames.Patchright;

    internal PlaywrightRuntimeService Runtime { get; }

    internal RunCodeService RunCode { get; }

    public IBrowserInstance CreateInstance(BrowserInstanceRequest request)
        => new BrowserSession(request, this, _context.LoggerFactory.CreateLogger<BrowserSession>());

    public IBrowserToolExecutor CreateExecutor(IBrowserInstanceRegistry registry)
        => new BrowserToolExecutor(registry, _context.FileAccess, Runtime, RunCode, _context.Options, this);

    /// <summary>
    /// Version of the browser a launch would start, without starting the instance's own
    /// browser. Bundled browsers report their version in the driver's browsers.json; a channel
    /// such as "chrome" is probed with one short headless launch, once per process.
    /// </summary>
    internal async Task<string> GetBrowserVersionAsync(IPlaywright playwright, string browserType, string? channel)
    {
        if (string.IsNullOrWhiteSpace(channel) && Runtime.GetBundledBrowserVersion(browserType) is { } bundled)
        {
            return bundled;
        }

        var key = $"{browserType}|{channel}";
        var probe = _probedVersions.GetOrAdd(key, _ => new Lazy<Task<string>>(() => ProbeVersionAsync(playwright, browserType, channel)));
        try
        {
            return await probe.Value;
        }
        catch
        {
            _probedVersions.TryRemove(new KeyValuePair<string, Lazy<Task<string>>>(key, probe));
            throw;
        }
    }

    /// <summary>Playwright device descriptor names available for emulation.</summary>
    internal Task<IReadOnlyList<string>> GetDeviceNamesAsync() => _deviceNames.Value;

    private static async Task<IReadOnlyList<string>> LoadDeviceNamesAsync()
    {
        using var playwright = await Playwright.CreateAsync();
        return playwright.Devices.Keys.OrderBy(static name => name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static async Task<string> ProbeVersionAsync(IPlaywright playwright, string browserType, string? channel)
    {
        var type = browserType switch
        {
            "firefox" => playwright.Firefox,
            "webkit" => playwright.Webkit,
            _ => playwright.Chromium,
        };

        await using var browser = await type.LaunchAsync(new() { Channel = channel, Headless = true });
        return browser.Version;
    }
}
