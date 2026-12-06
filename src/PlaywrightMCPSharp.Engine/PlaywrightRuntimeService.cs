using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;
using PlaywrightMCPSharp.Server.Configuration;

namespace PlaywrightMCPSharp.Server.Services;

/// <summary>
/// Installs and inspects the browsers of one engine. Engines share the Playwright browser
/// folder but each needs its own browser builds, so installation status is checked against
/// the exact revisions listed in the engine's own driver.
/// </summary>
public sealed class PlaywrightRuntimeService
{
    private static readonly string[] KnownBrowserPrefixes = ["chromium-", "chromium_headless_shell-", "firefox-", "webkit-", "msedge-", "chrome-"];

    private readonly IOptionsMonitor<PlaywrightMCPSharpOptions> _optionsMonitor;
    private readonly ILogger<PlaywrightRuntimeService> _logger;
    private readonly string _engineName;
    private readonly bool _chromiumOnly;
    private readonly IReadOnlyDictionary<string, BundledBrowser> _bundledBrowsers;
    private readonly SemaphoreSlim _installLock = new(1, 1);

    public PlaywrightRuntimeService(
        IOptionsMonitor<PlaywrightMCPSharpOptions> optionsMonitor,
        ILogger<PlaywrightRuntimeService> logger,
        string engineName,
        bool chromiumOnly)
    {
        _optionsMonitor = optionsMonitor;
        _logger = logger;
        _engineName = engineName;
        _chromiumOnly = chromiumOnly;
        _bundledBrowsers = ReadBundledBrowsers(logger);
    }

    public object GetStatus(string? browser = null)
    {
        var configuredBrowser = NormalizeBrowser(browser);
        var browserRoot = GetBrowserRoot();
        var installedBrowsers = GetInstalledBrowsers(browserRoot);
        var channel = GetConfiguredChannel();
        var hasChannel = !string.IsNullOrWhiteSpace(channel);
        var isInstalled = hasChannel || IsBrowserInstalled(configuredBrowser, installedBrowsers);

        return new
        {
            engine = _engineName,
            clientVersion = typeof(IPlaywright).Assembly.GetName().Version?.ToString(3),
            configuredBrowser,
            configuredChannel = channel,
            requiredBrowser = _bundledBrowsers.TryGetValue(configuredBrowser, out var bundled) ? bundled.FolderName : null,
            browserVersion = bundled?.BrowserVersion,
            browserRoot,
            installedBrowsers,
            isInstalled,
            needsInstall = !isInstalled,
            installCommand = GetSuggestedInstallCommand(configuredBrowser),
            mcpTool = "browser_install_runtime",
        };
    }

    public async Task<object> InstallAsync(string? browser, bool withDependencies, CancellationToken cancellationToken)
    {
        var normalizedBrowser = NormalizeBrowser(browser);
        var args = BuildInstallArgs(normalizedBrowser, withDependencies);

        await _installLock.WaitAsync(cancellationToken);
        try
        {
            _logger.LogInformation("Installing {Engine} browser runtime with args: {Args}", _engineName, string.Join(' ', args));
            var exitCode = await Task.Run(() => Microsoft.Playwright.Program.Main(args), cancellationToken);
            if (exitCode != 0)
            {
                throw new InvalidOperationException($"Playwright install for the {_engineName} engine exited with code {exitCode}.");
            }

            var status = GetStatus(normalizedBrowser);
            return new
            {
                engine = _engineName,
                installedBrowser = normalizedBrowser,
                withDependencies,
                exitCode,
                status,
            };
        }
        finally
        {
            _installLock.Release();
        }
    }

    public bool IsBrowserInstalled(string browser)
        => IsBrowserInstalled(browser, GetInstalledBrowsers(GetBrowserRoot()));

    /// <summary>Version of the browser build bundled with this engine's driver, if known.</summary>
    public string? GetBundledBrowserVersion(string browser)
        => _bundledBrowsers.TryGetValue(browser, out var bundled) ? bundled.BrowserVersion : null;

    public string GetSuggestedInstallCommand(string? browser = null)
    {
        var normalizedBrowser = NormalizeBrowser(browser);
        var scriptName = OperatingSystem.IsWindows() ? "playwright.ps1" : "playwright.sh";
        return $"{Path.Combine("engines", _engineName, scriptName)} install {normalizedBrowser}";
    }

    private bool IsBrowserInstalled(string browser, IReadOnlyList<string> installedBrowsers)
    {
        // An exact revision is only known for browsers without per-platform overrides; for the
        // rest any installed build of the browser counts, as before.
        if (_bundledBrowsers.TryGetValue(browser, out var bundled))
        {
            return installedBrowsers.Contains(bundled.FolderName, StringComparer.OrdinalIgnoreCase);
        }

        return installedBrowsers.Any(entry => entry.StartsWith(browser + '-', StringComparison.OrdinalIgnoreCase));
    }

    private string? GetConfiguredChannel()
    {
        var options = _optionsMonitor.CurrentValue;
        var engineChannel = options.Engines.Get(_engineName).Channel;
        return string.IsNullOrWhiteSpace(engineChannel) ? options.Browser.Channel : engineChannel;
    }

    private static IReadOnlyList<string> GetInstalledBrowsers(string browserRoot)
    {
        if (!Directory.Exists(browserRoot))
        {
            return [];
        }

        return Directory
            .EnumerateDirectories(browserRoot)
            .Select(Path.GetFileName)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Where(name => KnownBrowserPrefixes.Any(prefix => name!.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            .Cast<string>()
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private string NormalizeBrowser(string? browser)
    {
        var configured = _chromiumOnly ? "chromium" : _optionsMonitor.CurrentValue.Browser.BrowserType;
        var value = string.IsNullOrWhiteSpace(browser) ? configured : browser.Trim();

        var normalized = value.ToLowerInvariant() switch
        {
            "configured" => configured.ToLowerInvariant(),
            "chromium" => "chromium",
            "firefox" => "firefox",
            "webkit" => "webkit",
            _ => throw new InvalidOperationException($"Unsupported Playwright browser '{value}'. Use chromium, firefox, webkit, or configured."),
        };

        if (_chromiumOnly && normalized != "chromium")
        {
            throw new InvalidOperationException($"The {_engineName} engine only supports chromium.");
        }

        return normalized;
    }

    private static string[] BuildInstallArgs(string normalizedBrowser, bool withDependencies)
    {
        var args = new List<string> { "install" };
        if (withDependencies)
        {
            args.Add("--with-deps");
        }

        args.Add(normalizedBrowser);
        return [.. args];
    }

    /// <summary>
    /// Reads the browser builds this engine's driver expects from the browsers.json shipped
    /// next to its Playwright client.
    /// </summary>
    private static IReadOnlyDictionary<string, BundledBrowser> ReadBundledBrowsers(ILogger logger)
    {
        var clientDirectory = Path.GetDirectoryName(typeof(IPlaywright).Assembly.Location);
        var path = string.IsNullOrEmpty(clientDirectory)
            ? null
            : Path.Combine(clientDirectory, ".playwright", "package", "browsers.json");
        if (path is null || !File.Exists(path))
        {
            return new Dictionary<string, BundledBrowser>();
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var browsers = new Dictionary<string, BundledBrowser>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in document.RootElement.GetProperty("browsers").EnumerateArray())
            {
                if (entry.TryGetProperty("revisionOverrides", out _) ||
                    !entry.TryGetProperty("name", out var name) ||
                    !entry.TryGetProperty("revision", out var revision))
                {
                    continue;
                }

                var browserName = name.GetString()!;
                browsers[browserName] = new BundledBrowser(
                    $"{browserName.Replace('-', '_')}-{revision.GetString()}",
                    entry.TryGetProperty("browserVersion", out var version) ? version.GetString() : null);
            }

            return browsers;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Could not read the driver's browser list at {Path}.", path);
            return new Dictionary<string, BundledBrowser>();
        }
    }

    private static string GetBrowserRoot()
    {
        var overridePath = Environment.GetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath) && !string.Equals(overridePath, "0", StringComparison.Ordinal))
        {
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(overridePath));
        }

        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ms-playwright");
        }

        if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Caches", "ms-playwright");
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "ms-playwright");
    }

    private sealed record BundledBrowser(string FolderName, string? BrowserVersion);
}
