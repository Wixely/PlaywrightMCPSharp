using ModelContextProtocol.Server;
using PlaywrightMCPSharp.Server.Models;

namespace PlaywrightMCPSharp.Server.Engines;

/// <summary>
/// The browser tool surface. Every engine implements it; the host exposes a single routing
/// implementation to the MCP tool classes that forwards each call to the engine owning the
/// addressed instance. Routing is by parameter name: a non-null <c>engine</c> argument picks
/// that engine, otherwise <c>instanceName</c> picks the instance's engine, otherwise the
/// configured default engine handles the call.
/// </summary>
public interface IBrowserToolExecutor
{
    Task<BrowserCommandResult> NavigateAsync(McpServer server, string url, string? tabId, bool newTab, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> NavigateBackAsync(McpServer server, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> CloseAsync(McpServer server, string? tabId, bool closeAll, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> TabsAsync(McpServer server, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> SnapshotAsync(McpServer server, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> ScreenshotAsync(McpServer server, string? tabId, string? fileName, bool fullPage, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> ClickAsync(McpServer server, string target, string? tabId, bool doubleClick, string? button, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> HoverAsync(McpServer server, string target, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> DragAsync(McpServer server, string sourceTarget, string targetTarget, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> TypeAsync(McpServer server, string target, string text, string? tabId, bool submit, bool slowly, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> FillFormAsync(McpServer server, IReadOnlyList<FormFieldInput> fields, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> SelectOptionAsync(McpServer server, string target, IReadOnlyList<string> values, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> PressKeyAsync(McpServer server, string key, string? target, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> WaitForAsync(McpServer server, string? text, string? textGone, double? timeSeconds, string? target, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> ResizeAsync(McpServer server, int? width, int? height, string? preset, string? orientation, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> ListViewportPresetsAsync(McpServer server, CancellationToken cancellationToken);

    Task<BrowserCommandResult> ListDevicesAsync(McpServer server, CancellationToken cancellationToken);

    Task<BrowserCommandResult> HandleDialogAsync(McpServer server, string action, string? promptText, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> FileUploadAsync(McpServer server, string target, IReadOnlyList<string> paths, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> ConsoleMessagesAsync(McpServer server, int limit, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> NetworkRequestsAsync(McpServer server, int limit, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> EvaluateAsync(McpServer server, string expression, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> GetConfigAsync(McpServer server, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> SetNetworkStateAsync(McpServer server, bool offline, Dictionary<string, string>? headers, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> RouteAsync(McpServer server, RouteMutation mutation, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> RouteListAsync(McpServer server, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> UnrouteAsync(McpServer server, string routeId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> CookieGetAsync(McpServer server, string? name, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> CookieSetAsync(McpServer server, CookieMutation cookie, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> CookieDeleteAsync(McpServer server, string name, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> CookieClearAsync(McpServer server, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> LocalStorageGetAsync(McpServer server, string? key, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> LocalStorageSetAsync(McpServer server, string key, string value, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> LocalStorageRemoveAsync(McpServer server, string key, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> LocalStorageClearAsync(McpServer server, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> SessionStorageGetAsync(McpServer server, string? key, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> SessionStorageSetAsync(McpServer server, string key, string value, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> SessionStorageRemoveAsync(McpServer server, string key, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> SessionStorageClearAsync(McpServer server, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> StorageStateAsync(McpServer server, string? fileName, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> SetStorageStateAsync(McpServer server, string? fileName, string? json, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> HighlightAsync(McpServer server, string target, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> HideHighlightAsync(McpServer server, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> GenerateLocatorAsync(McpServer server, string target, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> StartTracingAsync(McpServer server, string? title, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> StopTracingAsync(McpServer server, string? fileName, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> VerifyElementVisibleAsync(McpServer server, string target, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> VerifyTextVisibleAsync(McpServer server, string text, bool exact, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> VerifyValueAsync(McpServer server, string target, string expectedValue, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> VerifyListVisibleAsync(McpServer server, IReadOnlyList<string> items, string? target, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> MouseClickAsync(McpServer server, float x, float y, string? tabId, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> MouseDownAsync(McpServer server, string? button, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> MouseDragAsync(McpServer server, float fromX, float fromY, float toX, float toY, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> MouseMoveAsync(McpServer server, float x, float y, int steps, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> MouseUpAsync(McpServer server, string? button, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> MouseWheelAsync(McpServer server, float deltaX, float deltaY, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> RunCodeAsync(McpServer server, string? code, string? fileName, string? instanceName, CancellationToken cancellationToken);

    Task<BrowserCommandResult> RuntimeStatusAsync(McpServer server, string? browser, string? engine, CancellationToken cancellationToken);

    Task<BrowserCommandResult> InstallRuntimeAsync(McpServer server, string? browser, bool withDependencies, string? engine, CancellationToken cancellationToken);

    Task<BrowserCommandResult> EmulateDeviceAsync(
        McpServer server,
        string? device,
        string? preset,
        int? width,
        int? height,
        string? orientation,
        string? userAgent,
        bool? isMobile,
        bool? hasTouch,
        float? deviceScaleFactor,
        bool reset,
        string? instanceName,
        CancellationToken cancellationToken);
}
