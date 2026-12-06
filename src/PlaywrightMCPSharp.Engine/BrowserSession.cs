using System.Text.RegularExpressions;
using System.Text.Json;
using Microsoft.Playwright;
using PlaywrightMCPSharp.Server.Configuration;
using PlaywrightMCPSharp.Server.Engines;
using PlaywrightMCPSharp.Server.Models;

namespace PlaywrightMCPSharp.Server.Services;

public sealed class BrowserSession : IBrowserInstance
{
    private static readonly Regex RefPattern = new("^(?:ref=)?(?:e\\d+|f\\d+e\\d+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>How long disposal waits for an in-flight command before tearing down regardless.</summary>
    private static readonly TimeSpan DisposeLockTimeout = TimeSpan.FromSeconds(10);

    /// <summary>How long each individual teardown step may run before it is abandoned.</summary>
    private static readonly TimeSpan DisposeStepTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Reads cookies from a Playwright storage state file ("sameSite": "Lax" and so on).</summary>
    private static readonly JsonSerializerOptions StorageStateJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private readonly PlaywrightMCPSharpOptions _options;
    private readonly EngineOptions _engineOptions;
    private readonly BrowserEngine _engine;
    private readonly ISessionUserAgentStore _userAgents;
    private readonly ILogger<BrowserSession> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly List<ConsoleEntry> _consoleEntries = [];
    private readonly List<NetworkEntry> _networkEntries = [];
    private readonly List<DialogRecord> _dialogs = [];
    private readonly Dictionary<string, RouteState> _routes = new(StringComparer.Ordinal);
    private readonly Dictionary<IPage, string> _pageIds = new();
    private readonly Dictionary<string, IPage> _pages = new(StringComparer.Ordinal);
    private readonly object _stateLock = new();

    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private string? _currentTabId;
    private int _tabCounter;
    private PendingDialogAction? _nextDialogAction;
    private bool _tracingStarted;
    private EmulationSettings? _emulationOverride;
    private string? _pendingInitialStorageStatePath;
    private string? _generatedUserAgent;
    private JsonElement? _clientHints;
    private bool _routingEnabled;
    private int _activeCommands;
    private volatile bool _disposed;

    internal BrowserSession(BrowserInstanceRequest request, BrowserEngine engine, ILogger<BrowserSession> logger)
    {
        SessionId = request.SessionId;
        InstanceName = request.InstanceName;
        Overrides = request.Overrides ?? new BrowserInstanceOverrides();
        _options = request.Options;
        _engine = engine;
        _engineOptions = request.Options.Engines.Get(engine.Name);
        _userAgents = request.UserAgents;
        _logger = logger;

        if (engine.ChromiumOnly &&
            Overrides.BrowserType is { } requestedType &&
            !string.Equals(requestedType, "chromium", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"The {engine.Name} engine only supports chromium, so browserType '{requestedType}' cannot be used. " +
                $"Use the {BrowserEngineNames.Playwright} engine for firefox or webkit.");
        }

        ArtifactDirectory = Path.GetFullPath(Path.Combine(_options.Session.ArtifactRoot, SessionId, InstanceName));
        Directory.CreateDirectory(ArtifactDirectory);
        DownloadsDirectory = Path.GetFullPath(Path.Combine(_options.Browser.DownloadsPath, SessionId, InstanceName));
        Directory.CreateDirectory(DownloadsDirectory);
        ProfileDirectory = Path.Combine(ArtifactDirectory, "profile");
        _pendingInitialStorageStatePath = Overrides.InitialStorageStatePath;
    }

    public string SessionId { get; }

    public string InstanceName { get; }

    public string EngineName => _engine.Name;

    public BrowserInstanceOverrides Overrides { get; }

    public string ArtifactDirectory { get; }

    /// <summary>Temporary browser profile used when the engine runs persistent contexts.</summary>
    public string ProfileDirectory { get; }

    /// <summary>
    /// True when this instance runs in a persistent profile rather than an incognito-style
    /// context. Context resets then relaunch the browser on the same profile, so cookies and
    /// storage survive them.
    /// </summary>
    public bool UsesPersistentContext => _engineOptions.PersistentContext;

    /// <summary>False for Patchright, which turns the console domain off to stay undetected.</summary>
    public bool CapturesConsole => !_engine.ChromiumOnly;

    /// <summary>Directory that Playwright writes this instance's accepted downloads into.</summary>
    public string DownloadsDirectory { get; }

    public DateTimeOffset CreatedUtc { get; } = DateTimeOffset.UtcNow;

    public DateTimeOffset LastAccessUtc { get; private set; } = DateTimeOffset.UtcNow;

    public string EffectiveBrowserType => _engine.ChromiumOnly
        ? "chromium"
        : (Overrides.BrowserType ?? _options.Browser.BrowserType).ToLowerInvariant();

    public bool EffectiveHeadless => Overrides.Headless ?? _engineOptions.Headless ?? _options.Browser.Headless;

    /// <summary>
    /// The user agent new contexts are created with: an explicit Browser:UserAgent, else the
    /// session's generated user agent, else null for the browser's own. Device emulation can
    /// still override it per context.
    /// </summary>
    public string? ConfiguredUserAgent => string.IsNullOrWhiteSpace(_options.Browser.UserAgent)
        ? _generatedUserAgent
        : _options.Browser.UserAgent;

    public bool IsStarted => _browser is not null || _context is not null;

    public bool HasActiveCommand => Volatile.Read(ref _activeCommands) > 0;

    public bool IsDisposed => _disposed;

    public void Touch() => LastAccessUtc = DateTimeOffset.UtcNow;

    public async Task<T> RunExclusiveAsync<T>(Func<BrowserSession, CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _activeCommands);
        try
        {
            await _lock.WaitAsync(cancellationToken);
            try
            {
                ThrowIfDisposed();
                Touch();
                return await action(this, cancellationToken);
            }
            finally
            {
                _lock.Release();
            }
        }
        finally
        {
            Interlocked.Decrement(ref _activeCommands);
        }
    }

    Task<T> IBrowserInstance.RunExclusiveAsync<T>(Func<IBrowserInstance, CancellationToken, Task<T>> action, CancellationToken cancellationToken)
        => RunExclusiveAsync((session, ct) => action(session, ct), cancellationToken);

    public object GetInstanceStatus() => new
    {
        instanceName = InstanceName,
        sessionId = SessionId,
        engine = EngineName,
        browserType = EffectiveBrowserType,
        channel = GetEffectiveChannel(),
        headless = EffectiveHeadless,
        persistentContext = UsesPersistentContext,
        userAgent = ConfiguredUserAgent ?? _userAgents.Get(UserAgentKey),
        started = IsStarted,
        connected = _browser?.IsConnected ?? _context is not null,
        tabCount = _pages.Count,
        busy = HasActiveCommand,
        createdUtc = CreatedUtc,
        lastAccessUtc = LastAccessUtc,
        artifactDirectory = ArtifactDirectory,
    };

    public async Task EnsureStartedAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        if (_context is not null)
        {
            return;
        }

        var browserType = EffectiveBrowserType;
        if (string.IsNullOrWhiteSpace(GetEffectiveChannel()) &&
            !_engine.Runtime.IsBrowserInstalled(browserType))
        {
            throw new InvalidOperationException(
                $"The {EngineName} engine's '{browserType}' browser is not installed on this machine. " +
                $"Call the MCP tool 'browser_install_runtime' with engine '{EngineName}', or run '{_engine.Runtime.GetSuggestedInstallCommand(browserType)}' on the host.");
        }

        _playwright ??= await Playwright.CreateAsync();

        // The user agent is settled before launch because headless Chromium takes it as a
        // launch argument (see OverridesClientHints).
        await EnsureUserAgentAsync();
        if (!UsesPersistentContext)
        {
            _browser ??= await LaunchBrowserAsync(cancellationToken);
        }

        var initialStorageStatePath = _pendingInitialStorageStatePath;
        _pendingInitialStorageStatePath = null;
        await RecreateContextAsync(initialStorageStatePath, cancellationToken);
    }

    public async Task<IPage> GetPageAsync(string? tabId, bool createIfMissing, CancellationToken cancellationToken)
    {
        await EnsureStartedAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(tabId))
        {
            // An unknown tab id must fail rather than silently retargeting this instance's current
            // tab. Two different mistakes land here - a handle from another instance, and a handle
            // that has since been closed or invalidated by a context recreation - so the message
            // states both possibilities instead of asserting the cross-instance one.
            if (!_pages.TryGetValue(tabId, out var requested))
            {
                var knownTabs = _pages.Count == 0
                    ? "none"
                    : string.Join(", ", _pages.Keys.OrderBy(static key => key, StringComparer.Ordinal));

                throw new InvalidOperationException(
                    $"Tab '{tabId}' is not open in browser instance '{InstanceName}' of session '{SessionId}'. " +
                    $"Tabs open in this instance: {knownTabs}. Either the tab was closed (or invalidated by a " +
                    "context reset), or the identifier belongs to a different instance - tab identifiers are " +
                    "scoped to one instance. Call browser_tabs for the current list.");
            }

            _currentTabId = tabId;
            return requested;
        }

        if (_currentTabId is not null && _pages.TryGetValue(_currentTabId, out var page))
        {
            return page;
        }

        if (_pages.Count > 0)
        {
            var existing = _pages.OrderBy(pair => pair.Key, StringComparer.Ordinal).First();
            _currentTabId = existing.Key;
            return existing.Value;
        }

        if (!createIfMissing)
        {
            throw new InvalidOperationException("No active browser tab is available.");
        }

        return await NewPageAsync(cancellationToken);
    }

    public async Task<IPage> NewPageAsync(CancellationToken cancellationToken)
    {
        await EnsureStartedAsync(cancellationToken);

        if (_context is null)
        {
            throw new InvalidOperationException("Browser context was not initialized.");
        }

        if (_pages.Count >= _options.Session.MaxTabs)
        {
            throw new InvalidOperationException($"Session already has the maximum {_options.Session.MaxTabs} tabs.");
        }

        var page = await _context.NewPageAsync();
        RegisterPage(page);
        await ApplyClientHintsAsync(page);
        return page;
    }

    public bool HasPages => _pages.Count > 0;

    public string GetTabId(IPage page)
    {
        if (_pageIds.TryGetValue(page, out var tabId))
        {
            return tabId;
        }

        throw new InvalidOperationException("The supplied page is not tracked by this session.");
    }

    public async Task<PageState?> BuildPageStateAsync(string? tabId, bool includeSnapshot, CancellationToken cancellationToken)
    {
        if (!HasPages)
        {
            return null;
        }

        var page = await GetPageAsync(tabId, createIfMissing: false, cancellationToken);
        var pageId = _pageIds[page];
        var title = await page.TitleAsync();
        var snapshot = includeSnapshot
            ? await page.Locator("body").AriaSnapshotAsync(new() { Mode = AriaSnapshotMode.Ai, Depth = 30 })
            : null;

        var tabs = _pages
            .Select(pair => new TabInfo
            {
                TabId = pair.Key,
                Url = pair.Value.Url,
                Title = SafeGetTitle(pair.Value),
                IsCurrent = string.Equals(pair.Key, pageId, StringComparison.Ordinal),
            })
            .OrderBy(static tab => tab.TabId, StringComparer.Ordinal)
            .ToArray();

        return new PageState
        {
            TabId = pageId,
            Url = page.Url,
            Title = title,
            Snapshot = snapshot,
            Summary = $"Page '{title ?? "(untitled)"}' at {page.Url}. Tabs: {_pages.Count}. Console entries: {_consoleEntries.Count}. Network entries: {_networkEntries.Count}.",
            Tabs = tabs,
        };
    }

    public ILocator ResolveTarget(IPage page, string target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            throw new ArgumentException("Target is required.", nameof(target));
        }

        var trimmed = target.Trim();
        if (RefPattern.IsMatch(trimmed))
        {
            var normalized = trimmed.StartsWith("ref=", StringComparison.OrdinalIgnoreCase)
                ? trimmed[4..]
                : trimmed;
            return page.Locator($"aria-ref={normalized}");
        }

        return page.Locator(trimmed);
    }

    public IReadOnlyList<ConsoleEntry> GetConsoleEntries(int limit)
        => _consoleEntries.TakeLast(Math.Max(limit, 1)).ToArray();

    public IReadOnlyList<NetworkEntry> GetNetworkEntries(int limit)
        => _networkEntries.TakeLast(Math.Max(limit, 1)).ToArray();

    public IReadOnlyList<DialogRecord> GetDialogs()
        => _dialogs.ToArray();

    public IReadOnlyCollection<RouteRuleInfo> GetRoutes()
        => _routes.Values
            .OrderBy(static route => route.Info.RuleId, StringComparer.Ordinal)
            .Select(static route => route.Info)
            .ToArray();

    public async Task SetOfflineAsync(bool offline)
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Browser context was not initialized.");
        }

        await _context.SetOfflineAsync(offline);
    }

    public async Task SetExtraHttpHeadersAsync(IDictionary<string, string>? headers)
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Browser context was not initialized.");
        }

        await _context.SetExtraHTTPHeadersAsync(headers ?? new Dictionary<string, string>());
    }

    public async Task<string> AddRouteAsync(RouteMutation mutation)
    {
        await EnableRoutingAsync();
        var routeId = $"route-{_routes.Count + 1}";
        _routes[routeId] = new RouteState
        {
            Info = new RouteRuleInfo
            {
                RuleId = routeId,
                Pattern = mutation.Pattern,
                Action = mutation.Action,
                Status = mutation.Status,
                Body = mutation.Body,
                ContentType = mutation.ContentType,
            },
            Headers = mutation.Headers,
            AbortErrorCode = mutation.AbortErrorCode,
        };

        return routeId;
    }

    public bool RemoveRoute(string routeId) => _routes.Remove(routeId);

    public void ArmNextDialog(string action, string? promptText)
    {
        _nextDialogAction = new PendingDialogAction(action, promptText);
    }

    /// <summary>
    /// Replaces the browser context, applying <paramref name="storageStatePath"/> when given.
    /// For a persistent profile this relaunches the browser on the same profile, so cookies and
    /// storage survive unless a storage state is supplied, which starts from a fresh profile.
    /// </summary>
    public async Task RecreateContextAsync(string? storageStatePath, CancellationToken cancellationToken)
    {
        if (!UsesPersistentContext && _browser is null)
        {
            throw new InvalidOperationException("Browser was not initialized.");
        }

        if (_context is not null)
        {
            await _context.CloseAsync();
            _context = null;
        }

        _pages.Clear();
        _pageIds.Clear();
        _currentTabId = null;
        _tracingStarted = false;
        _routingEnabled = false;

        if (UsesPersistentContext)
        {
            if (storageStatePath is not null)
            {
                DeleteProfileDirectory();
            }

            _context = await LaunchPersistentContextAsync();
            if (storageStatePath is not null)
            {
                await ApplyStorageStateAsync(_context, storageStatePath);
            }
        }
        else
        {
            _context = await _browser!.NewContextAsync(BuildContextOptions(storageStatePath));
        }

        // Read before the context's events are hooked, so the probe tab is never tracked.
        if (_clientHints is null &&
            OverridesClientHints(_emulationOverride, ResolveDevice(_emulationOverride?.DeviceName ?? _options.Browser.DeviceName)))
        {
            _clientHints = await ReadClientHintsAsync(_context);
        }

        HookContextEvents(_context);
        if (_routes.Count > 0)
        {
            await EnableRoutingAsync();
        }

        // A persistent profile opens with a tab already; adopt it rather than adding another.
        foreach (var existing in _context.Pages)
        {
            RegisterPage(existing);
            await ApplyClientHintsAsync(existing);
        }

        if (_pages.Count == 0)
        {
            await NewPageAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Sends the context's requests through <see cref="HandleRouteAsync"/>. This is only
    /// switched on once a route rule exists: intercepting every request turns off the browser's
    /// HTTP cache, which slows browsing and makes the browser look less like a normal one.
    /// </summary>
    private async Task EnableRoutingAsync()
    {
        if (_routingEnabled || _context is null)
        {
            return;
        }

        await _context.RouteAsync("**/*", HandleRouteAsync);
        _routingEnabled = true;
    }

    /// <summary>
    /// Applies a device emulation override (or clears it when <paramref name="settings"/>
    /// is null) and recreates the browser context. Open tabs and in-memory state are reset.
    /// </summary>
    public async Task ApplyEmulationAsync(EmulationSettings? settings, CancellationToken cancellationToken)
    {
        await EnsureStartedAsync(cancellationToken);
        _emulationOverride = settings;
        await RecreateContextAsync(null, cancellationToken);
    }

    /// <summary>Returns the emulation values that will be used for the current context.</summary>
    public object GetEffectiveEmulation()
    {
        var browser = _options.Browser;
        var emu = _emulationOverride;
        var device = ResolveDevice(emu?.DeviceName ?? browser.DeviceName);
        var (width, height) = ResolveViewport(emu, device);

        return new
        {
            source = emu is null ? "config" : "override",
            deviceName = emu?.DeviceName ?? browser.DeviceName,
            viewport = new { width, height },
            nativeViewport = UsesNativeViewport(emu, device),
            userAgent = emu?.UserAgent ?? device?.UserAgent ?? ConfiguredUserAgent,
            deviceScaleFactor = emu?.DeviceScaleFactor ?? device?.DeviceScaleFactor ?? browser.DeviceScaleFactor,
            isMobile = emu?.IsMobile ?? device?.IsMobile ?? browser.IsMobile,
            hasTouch = emu?.HasTouch ?? device?.HasTouch ?? browser.HasTouch,
        };
    }

    public async Task StartTracingAsync(string? title)
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Browser context was not initialized.");
        }

        if (_tracingStarted)
        {
            return;
        }

        await _context.Tracing.StartAsync(new()
        {
            Title = title ?? $"PlaywrightMCPSharp {SessionId}/{InstanceName}",
            Screenshots = true,
            Snapshots = true,
            Sources = true,
        });
        _tracingStarted = true;
    }

    public async Task<string> StopTracingAsync(string fileName)
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Browser context was not initialized.");
        }

        var path = CreateArtifactPath(fileName, ".zip");
        if (_tracingStarted)
        {
            await _context.Tracing.StopAsync(new() { Path = path });
            _tracingStarted = false;
        }

        return path;
    }

    public string CreateArtifactPath(string? fileName, string extension)
    {
        var safeName = string.IsNullOrWhiteSpace(fileName)
            ? $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmssfff}{extension}"
            : fileName!;

        if (!Path.HasExtension(safeName))
        {
            safeName += extension;
        }

        safeName = Path.GetFileName(safeName);
        return Path.GetFullPath(Path.Combine(ArtifactDirectory, safeName));
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        var lockAcquired = false;
        try
        {
            // Wait for any in-flight command before tearing the browser down; later waiters
            // observe _disposed after acquiring the lock and fail deterministically. The wait
            // is bounded because callers dispose instances one after another, so a hung
            // command here would otherwise stall cleanup for every other instance.
            lockAcquired = await _lock.WaitAsync(DisposeLockTimeout);
            if (!lockAcquired)
            {
                _logger.LogWarning(
                    "Browser instance '{Instance}' in session '{Session}' was still busy after {TimeoutSeconds}s; closing it anyway.",
                    InstanceName,
                    SessionId,
                    DisposeLockTimeout.TotalSeconds);
            }

            // Each step is isolated so a crashed browser cannot skip the steps that follow.
            await RunTeardownStepAsync("close the browser context", () => _context?.CloseAsync() ?? Task.CompletedTask);
            await RunTeardownStepAsync("close the browser", () => _browser?.CloseAsync() ?? Task.CompletedTask);
            await RunTeardownStepAsync("dispose the Playwright driver", () => Task.Run(() => _playwright?.Dispose()));
            await RunTeardownStepAsync("delete the temporary browser profile", () => Task.Run(DeleteProfileDirectory));
        }
        catch (Exception ex)
        {
            // Disposal is best effort and must never throw at the caller.
            _logger.LogError(
                ex,
                "Unexpected failure closing browser instance '{Instance}' in session '{Session}'.",
                InstanceName,
                SessionId);
        }
        finally
        {
            if (lockAcquired)
            {
                try
                {
                    _lock.Release();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to release the command lock for browser instance '{Instance}'.", InstanceName);
                }
            }
        }
    }

    /// <summary>
    /// Runs one teardown step, bounding how long it may block and swallowing any failure so
    /// the remaining steps still run. Never throws.
    /// </summary>
    private async Task RunTeardownStepAsync(string description, Func<Task> step)
    {
        try
        {
            var task = step();
            if (await Task.WhenAny(task, Task.Delay(DisposeStepTimeout)) != task)
            {
                // Observe any later fault so it does not resurface as an unobserved exception.
                _ = task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                _logger.LogWarning(
                    "Timed out after {TimeoutSeconds}s trying to {Step} for browser instance '{Instance}' in session '{Session}'.",
                    DisposeStepTimeout.TotalSeconds,
                    description,
                    InstanceName,
                    SessionId);
                return;
            }

            await task;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to {Step} for browser instance '{Instance}' in session '{Session}'.",
                description,
                InstanceName,
                SessionId);
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new InvalidOperationException($"Browser instance '{InstanceName}' has been closed.");
        }
    }

    private string? GetEffectiveChannel()
    {
        if (!string.IsNullOrWhiteSpace(_engineOptions.Channel))
        {
            return _engineOptions.Channel;
        }

        // Browser:Channel names a build of the configured browser type, so it only applies
        // while this instance runs that same type.
        return string.Equals(EffectiveBrowserType, _options.Browser.BrowserType, StringComparison.OrdinalIgnoreCase)
            ? _options.Browser.Channel
            : null;
    }

    /// <summary>Key under which the session stores this engine and browser's generated user agent.</summary>
    private string UserAgentKey => $"{EngineName}:{EffectiveBrowserType}";

    /// <summary>
    /// Fills <see cref="_generatedUserAgent"/> when the engine generates user agents. The first
    /// instance in a session generates one from the browser's real version; later instances and
    /// context resets reuse it, so the session keeps one identity even across browser updates.
    /// </summary>
    private async Task EnsureUserAgentAsync()
    {
        if (_engineOptions.UserAgentMode != UserAgentMode.Generated ||
            !string.IsNullOrWhiteSpace(_options.Browser.UserAgent) ||
            _generatedUserAgent is not null)
        {
            return;
        }

        if (_userAgents.Get(UserAgentKey) is { } existing)
        {
            _generatedUserAgent = existing;
            return;
        }

        var channel = GetEffectiveChannel();
        var version = _browser?.Version
            ?? await _engine.GetBrowserVersionAsync(_playwright!, EffectiveBrowserType, channel);
        var generated = UserAgentGenerator.Generate(EffectiveBrowserType, version, channel);
        if (generated is null)
        {
            _logger.LogInformation(
                "No user agent is generated for {BrowserType} (version '{Version}'); instance '{Instance}' keeps the browser's own.",
                EffectiveBrowserType,
                version,
                InstanceName);
            return;
        }

        _generatedUserAgent = _userAgents.GetOrAdd(UserAgentKey, () => generated);
    }

    /// <summary>
    /// Brings a page's client hints (navigator.userAgentData and the Sec-CH-UA headers) into
    /// line with the generated user agent. Overriding the user agent string alone leaves headless
    /// Chromium announcing a "HeadlessChrome" brand there, which contradicts the user agent. The
    /// hints are read once from the browser itself, so the GREASE brand and versions stay real,
    /// and only the headless brand is renamed.
    /// </summary>
    private async Task ApplyClientHintsAsync(IPage page)
    {
        var device = ResolveDevice(_emulationOverride?.DeviceName ?? _options.Browser.DeviceName);
        if (_clientHints is null || !OverridesClientHints(_emulationOverride, device))
        {
            return;
        }

        // Emulation overrides belong to the DevTools session that set them and are dropped when it
        // detaches, so the session is left attached; it closes with the page.
        var session = await page.Context.NewCDPSessionAsync(page);
        await session.SendAsync("Emulation.setUserAgentOverride", new Dictionary<string, object>
        {
            ["userAgent"] = _generatedUserAgent!,
            ["acceptLanguage"] = _options.Browser.Locale,
            ["platform"] = _clientHints.Value.GetProperty("navigatorPlatform").GetString() ?? string.Empty,
            ["userAgentMetadata"] = _clientHints.Value.GetProperty("metadata"),
        });
    }

    /// <summary>
    /// True when the generated user agent goes on headless Chromium, whose client hints need
    /// rewriting to match it. Chromium honours only one DevTools user agent override per page,
    /// the first session's, which is Playwright's own, so in this case the user agent is passed
    /// as a launch argument instead of a context option, leaving the override to
    /// <see cref="ApplyClientHintsAsync"/>. Device or explicit user agents keep the normal path.
    /// </summary>
    private bool OverridesClientHints(EmulationSettings? emu, BrowserNewContextOptions? device)
        => LaunchesWithGeneratedUserAgent &&
           emu?.UserAgent is null &&
           device?.UserAgent is null;

    private bool LaunchesWithGeneratedUserAgent
        => _generatedUserAgent is not null &&
           EffectiveHeadless &&
           string.Equals(EffectiveBrowserType, "chromium", StringComparison.Ordinal) &&
           string.IsNullOrWhiteSpace(_options.Browser.UserAgent);

    /// <summary>
    /// Reads the browser's real client hints. They only exist in secure contexts, so a probe
    /// tab loads an https page that is answered locally; nothing goes over the network.
    /// </summary>
    private static async Task<JsonElement?> ReadClientHintsAsync(IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        try
        {
            await page.RouteAsync("**/*", route => route.FulfillAsync(new() { Body = "<html></html>", ContentType = "text/html" }));
            await page.GotoAsync("https://client-hints.invalid/");
            return await ReadClientHintsAsync(page);
        }
        finally
        {
            await page.CloseAsync();
        }
    }

    private static async Task<JsonElement?> ReadClientHintsAsync(IPage page)
    {
        var hints = await page.EvaluateAsync<JsonElement>(
            """
            async () => {
              const data = navigator.userAgentData;
              if (!data) return null;
              const high = await data.getHighEntropyValues(['architecture', 'bitness', 'model', 'platformVersion', 'fullVersionList', 'wow64']);
              const rename = list => (list || []).map(item => ({
                brand: item.brand === 'HeadlessChrome' ? 'Google Chrome' : item.brand,
                version: item.version,
              }));
              return {
                navigatorPlatform: navigator.platform,
                metadata: {
                  brands: rename(data.brands),
                  fullVersionList: rename(high.fullVersionList),
                  platform: data.platform,
                  platformVersion: high.platformVersion || '',
                  architecture: high.architecture || '',
                  model: high.model || '',
                  mobile: data.mobile,
                  bitness: high.bitness || '',
                  wow64: !!high.wow64,
                },
              };
            }
            """);

        return hints.ValueKind == JsonValueKind.Object ? hints : null;
    }

    /// <summary>
    /// True when the page should use the browser window's own size instead of an emulated
    /// viewport. Only Chromium takes the window size from a launch argument, and any device or
    /// explicit viewport emulation takes precedence.
    /// </summary>
    private bool UsesNativeViewport(EmulationSettings? emu, BrowserNewContextOptions? device)
        => _engineOptions.NativeViewport &&
           string.Equals(EffectiveBrowserType, "chromium", StringComparison.Ordinal) &&
           device is null &&
           emu?.ViewportWidth is null &&
           emu?.ViewportHeight is null;

    private BrowserNewContextOptions BuildContextOptions(string? storageStatePath)
    {
        var browser = _options.Browser;
        var emu = _emulationOverride;
        var device = ResolveDevice(emu?.DeviceName ?? browser.DeviceName);
        var (width, height) = ResolveViewport(emu, device);

        return new BrowserNewContextOptions
        {
            IgnoreHTTPSErrors = browser.IgnoreHttpsErrors,
            Locale = browser.Locale,
            TimezoneId = browser.TimezoneId,
            AcceptDownloads = true,
            RecordVideoDir = null,
            StorageStatePath = storageStatePath,
            ViewportSize = UsesNativeViewport(emu, device)
                ? ViewportSize.NoViewport
                : new ViewportSize { Width = width, Height = height },
            UserAgent = emu?.UserAgent ?? device?.UserAgent ?? (OverridesClientHints(emu, device) ? null : ConfiguredUserAgent),
            DeviceScaleFactor = emu?.DeviceScaleFactor ?? device?.DeviceScaleFactor ?? browser.DeviceScaleFactor,
            IsMobile = emu?.IsMobile ?? device?.IsMobile ?? browser.IsMobile,
            HasTouch = emu?.HasTouch ?? device?.HasTouch ?? browser.HasTouch,
        };
    }

    /// <summary>
    /// Launch arguments shared by both launch paths. With a native viewport the window is
    /// sized from the configured viewport so the page still gets roughly the expected size.
    /// </summary>
    private List<string> BuildLaunchArgs()
    {
        var args = new List<string>();
        if (LaunchesWithGeneratedUserAgent)
        {
            args.Add($"--user-agent={_generatedUserAgent}");
        }

        if (UsesNativeViewport(_emulationOverride, ResolveDevice(_emulationOverride?.DeviceName ?? _options.Browser.DeviceName)))
        {
            var (width, height) = ResolveConfigViewport();
            args.Add($"--window-size={width},{height}");
        }

        return args;
    }

    private async Task<IBrowserContext> LaunchPersistentContextAsync()
    {
        Directory.CreateDirectory(ProfileDirectory);
        var context = BuildContextOptions(storageStatePath: null);
        var launchOptions = new BrowserTypeLaunchPersistentContextOptions
        {
            Channel = GetEffectiveChannel(),
            Headless = EffectiveHeadless,
            SlowMo = _options.Browser.SlowMoMs,
            DownloadsPath = DownloadsDirectory,
            Args = BuildLaunchArgs(),
            IgnoreHTTPSErrors = context.IgnoreHTTPSErrors,
            Locale = context.Locale,
            TimezoneId = context.TimezoneId,
            AcceptDownloads = context.AcceptDownloads,
            ViewportSize = context.ViewportSize,
            UserAgent = context.UserAgent,
            DeviceScaleFactor = context.DeviceScaleFactor,
            IsMobile = context.IsMobile,
            HasTouch = context.HasTouch,
        };

        var browserType = EffectiveBrowserType switch
        {
            "firefox" => _playwright!.Firefox,
            "webkit" => _playwright!.Webkit,
            _ => _playwright!.Chromium,
        };

        return await browserType.LaunchPersistentContextAsync(ProfileDirectory, launchOptions);
    }

    /// <summary>
    /// Loads a Playwright storage state file into a persistent context, which cannot take one
    /// at launch. Cookies are added directly; each origin's localStorage is written from a
    /// throwaway tab whose requests are answered locally, so nothing is sent to the site.
    /// </summary>
    private static async Task ApplyStorageStateAsync(IBrowserContext context, string storageStatePath)
    {
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(storageStatePath));
        var root = document.RootElement;

        if (root.TryGetProperty("cookies", out var cookiesElement) && cookiesElement.ValueKind == JsonValueKind.Array)
        {
            var cookies = cookiesElement.Deserialize<List<Cookie>>(StorageStateJsonOptions) ?? [];
            if (cookies.Count > 0)
            {
                await context.AddCookiesAsync(cookies);
            }
        }

        if (!root.TryGetProperty("origins", out var origins) || origins.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var origin in origins.EnumerateArray())
        {
            if (!origin.TryGetProperty("origin", out var originUrl) ||
                !origin.TryGetProperty("localStorage", out var items) ||
                items.ValueKind != JsonValueKind.Array ||
                items.GetArrayLength() == 0)
            {
                continue;
            }

            var page = await context.NewPageAsync();
            try
            {
                await page.RouteAsync("**/*", route => route.FulfillAsync(new() { Body = "<html></html>", ContentType = "text/html" }));
                await page.GotoAsync(originUrl.GetString()!);
                await page.EvaluateAsync(
                    "items => { for (const item of items) localStorage.setItem(item.name, item.value); }",
                    JsonSerializer.Deserialize<object>(items.GetRawText()));
            }
            finally
            {
                await page.CloseAsync();
            }
        }
    }

    private void DeleteProfileDirectory()
    {
        // The browser can hold files open for a moment after it exits.
        for (var attempt = 1; Directory.Exists(ProfileDirectory); attempt++)
        {
            try
            {
                Directory.Delete(ProfileDirectory, recursive: true);
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(200 * attempt);
            }
            catch (UnauthorizedAccessException) when (attempt < 5)
            {
                Thread.Sleep(200 * attempt);
            }
        }
    }

    private BrowserNewContextOptions? ResolveDevice(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return null;
        }

        if (_playwright is not null && _playwright.Devices.TryGetValue(deviceName, out var device))
        {
            return device;
        }

        _logger.LogWarning("Unknown Playwright device '{Device}'. Use browser_list_devices to see valid names.", deviceName);
        return null;
    }

    private (int Width, int Height) ResolveViewport(EmulationSettings? emu, BrowserNewContextOptions? device)
    {
        var orientation = emu?.Orientation ?? _options.Browser.ViewportOrientation;

        int baseWidth;
        int baseHeight;
        if (emu?.ViewportWidth is { } explicitWidth && emu?.ViewportHeight is { } explicitHeight)
        {
            baseWidth = explicitWidth;
            baseHeight = explicitHeight;
        }
        else if (device?.ViewportSize is { } deviceViewport)
        {
            baseWidth = deviceViewport.Width;
            baseHeight = deviceViewport.Height;
        }
        else
        {
            (baseWidth, baseHeight) = ResolveConfigViewport();
        }

        return ViewportPresets.TryApplyOrientation(baseWidth, baseHeight, orientation, out var w, out var h, out _)
            ? (w, h)
            : (baseWidth, baseHeight);
    }

    private (int Width, int Height) ResolveConfigViewport()
    {
        var browser = _options.Browser;
        if (!string.IsNullOrWhiteSpace(browser.ViewportPreset))
        {
            if (ViewportPresets.TryResolve(browser.ViewportPreset, null, out var width, out var height, out var error))
            {
                return (width, height);
            }

            _logger.LogWarning("Ignoring invalid default viewport preset configuration: {Error}", error);
        }

        return (browser.ViewportWidth, browser.ViewportHeight);
    }

    private async Task<IBrowser> LaunchBrowserAsync(CancellationToken cancellationToken)
    {
        BrowserTypeLaunchOptions launchOptions = new()
        {
            Channel = GetEffectiveChannel(),
            Headless = EffectiveHeadless,
            SlowMo = _options.Browser.SlowMoMs,
            // Keeps accepted downloads in this instance's own folder rather than the
            // shared Playwright temp directory. Downloads are a browser-level setting,
            // so this must be applied here and not on the context options.
            DownloadsPath = DownloadsDirectory,
            Args = BuildLaunchArgs(),
        };

        return EffectiveBrowserType.ToLowerInvariant() switch
        {
            "firefox" => await _playwright!.Firefox.LaunchAsync(launchOptions),
            "webkit" => await _playwright!.Webkit.LaunchAsync(launchOptions),
            _ => await _playwright!.Chromium.LaunchAsync(launchOptions),
        };
    }

    private void HookContextEvents(IBrowserContext context)
    {
        context.Page += async (_, page) =>
        {
            RegisterPage(page);

            // Pages the site opens itself (popups, target=_blank) get the same client hints.
            // This races the page's first script, which is the best a context event allows.
            // An exception escaping this async event handler would crash the process.
            try
            {
                await ApplyClientHintsAsync(page);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not apply client hints to a new page in instance '{Instance}'.", InstanceName);
            }
        };

        context.Request += (_, request) =>
        {
            AddNetworkEntry(new NetworkEntry
            {
                Method = request.Method,
                Url = request.Url,
                ResourceType = request.ResourceType,
                FromRoute = false,
            });
        };

        context.Response += (_, response) =>
        {
            AddNetworkEntry(new NetworkEntry
            {
                Method = response.Request.Method,
                Url = response.Url,
                Status = response.Status,
                ResourceType = response.Request.ResourceType,
                FromRoute = false,
            });
        };
    }

    private void RegisterPage(IPage page)
    {
        if (_pageIds.ContainsKey(page))
        {
            return;
        }

        var tabId = $"tab-{Interlocked.Increment(ref _tabCounter)}";
        _pageIds[page] = tabId;
        _pages[tabId] = page;
        _currentTabId = tabId;

        page.Console += (_, message) =>
        {
            AddConsoleEntry(new ConsoleEntry
            {
                Type = message.Type,
                Text = message.Text,
                Location = message.Location,
            });
        };

        page.PageError += (_, error) =>
        {
            AddConsoleEntry(new ConsoleEntry
            {
                Type = "pageerror",
                Text = error,
            });
        };

        page.Dialog += async (_, dialog) =>
        {
            _dialogs.Add(new DialogRecord
            {
                Type = dialog.Type,
                Message = dialog.Message,
                DefaultValue = dialog.DefaultValue,
            });

            var action = _nextDialogAction;
            _nextDialogAction = null;
            if (action is null || string.Equals(action.Action, "dismiss", StringComparison.OrdinalIgnoreCase))
            {
                await dialog.DismissAsync();
                return;
            }

            if (string.Equals(action.Action, "accept", StringComparison.OrdinalIgnoreCase))
            {
                await dialog.AcceptAsync(action.PromptText);
                return;
            }

            await dialog.DismissAsync();
        };

        page.Close += (_, _) =>
        {
            if (!_pageIds.TryGetValue(page, out var id))
            {
                return;
            }

            _pageIds.Remove(page);
            _pages.Remove(id);
            if (_currentTabId == id)
            {
                _currentTabId = _pages.Keys.OrderBy(static key => key, StringComparer.Ordinal).FirstOrDefault();
            }
        };
    }

    private async Task HandleRouteAsync(IRoute route)
    {
        foreach (var state in _routes.Values)
        {
            if (!WildcardMatcher.IsMatch(state.Info.Pattern, route.Request.Url))
            {
                continue;
            }

            AddNetworkEntry(new NetworkEntry
            {
                Method = route.Request.Method,
                Url = route.Request.Url,
                ResourceType = route.Request.ResourceType,
                Status = state.Info.Status,
                FromRoute = true,
            });

            switch (state.Info.Action.ToLowerInvariant())
            {
                case "fulfill":
                    await route.FulfillAsync(new()
                    {
                        Status = state.Info.Status ?? StatusCodes.Status200OK,
                        Body = state.Info.Body ?? string.Empty,
                        ContentType = state.Info.ContentType,
                        Headers = state.Headers,
                    });
                    return;

                case "abort":
                    await route.AbortAsync(state.AbortErrorCode);
                    return;

                default:
                    await route.ContinueAsync();
                    return;
            }
        }

        await route.ContinueAsync();
    }

    private void AddConsoleEntry(ConsoleEntry entry)
    {
        _consoleEntries.Add(entry);
        Trim(_consoleEntries, _options.Session.MaxConsoleEntries);
    }

    private void AddNetworkEntry(NetworkEntry entry)
    {
        _networkEntries.Add(entry);
        Trim(_networkEntries, _options.Session.MaxNetworkEntries);
    }

    private static void Trim<T>(List<T> entries, int maxEntries)
    {
        if (entries.Count <= maxEntries)
        {
            return;
        }

        entries.RemoveRange(0, entries.Count - maxEntries);
    }

    private static string? SafeGetTitle(IPage page)
    {
        try
        {
            return page.TitleAsync().GetAwaiter().GetResult();
        }
        catch
        {
            return null;
        }
    }

    private sealed class PendingDialogAction
    {
        public PendingDialogAction(string action, string? promptText)
        {
            Action = action;
            PromptText = promptText;
        }

        public string Action { get; }

        public string? PromptText { get; }
    }

    private sealed class RouteState
    {
        public required RouteRuleInfo Info { get; init; }

        public Dictionary<string, string>? Headers { get; init; }

        public string? AbortErrorCode { get; init; }
    }
}

internal static class WildcardMatcher
{
    public static bool IsMatch(string pattern, string value)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return false;
        }

        var regex = "^" + Regex.Escape(pattern)
            .Replace("\\*\\*", ".*", StringComparison.Ordinal)
            .Replace("\\*", "[^/]*", StringComparison.Ordinal) + "$";

        return Regex.IsMatch(value, regex, RegexOptions.IgnoreCase);
    }
}
