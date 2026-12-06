using System.Text.Json;
using ModelContextProtocol.Server;
using PlaywrightMCPSharp.Server.Engines;
using PlaywrightMCPSharp.Server.Models;

namespace PlaywrightMCPSharp.Server.Services;

/// <summary>
/// The browser_instance_* tools. These manage the registry rather than drive a browser, so
/// they run in the host instead of being routed to an engine.
/// </summary>
public sealed class BrowserInstanceService
{
    private readonly BrowserSessionManager _sessionManager;

    public BrowserInstanceService(BrowserSessionManager sessionManager)
    {
        _sessionManager = sessionManager;
    }

    public async Task<BrowserCommandResult> CreateAsync(
        McpServer server,
        string instanceName,
        string? engine,
        string? browserType,
        bool? headless,
        string? storageStateJson,
        CancellationToken cancellationToken)
    {
        var sessionId = McpSessionIds.Resolve(server);
        string? storageStatePath = null;
        if (!string.IsNullOrWhiteSpace(storageStateJson))
        {
            using var document = JsonDocument.Parse(storageStateJson);
            storageStatePath = Path.Combine(Path.GetTempPath(), "PlaywrightMCPSharp", "storage-states", $"{Guid.NewGuid():N}.json");
            Directory.CreateDirectory(Path.GetDirectoryName(storageStatePath)!);
            await File.WriteAllTextAsync(storageStatePath, storageStateJson, cancellationToken);
        }

        var overrides = new BrowserInstanceOverrides(
            BrowserType: string.IsNullOrWhiteSpace(browserType) ? null : browserType.Trim().ToLowerInvariant(),
            Headless: headless,
            InitialStorageStatePath: storageStatePath,
            Engine: string.IsNullOrWhiteSpace(engine) ? null : BrowserEngineNames.Normalize(engine));
        var session = await _sessionManager.CreateInstanceAsync(sessionId, instanceName, overrides, cancellationToken);

        return new BrowserCommandResult
        {
            Tool = "browser_instance_create",
            SessionId = sessionId,
            InstanceName = session.InstanceName,
            Data = session.GetInstanceStatus(),
            Message = $"Created {session.EngineName} browser instance '{session.InstanceName}'. Pass instanceName='{session.InstanceName}' to browser tools to use it.",
        };
    }

    public Task<BrowserCommandResult> ListAsync(McpServer server, CancellationToken cancellationToken)
    {
        var sessionId = McpSessionIds.Resolve(server);
        var instances = _sessionManager.ListInstances(sessionId).Select(static session => session.GetInstanceStatus()).ToArray();
        return Task.FromResult(new BrowserCommandResult
        {
            Tool = "browser_instance_list",
            SessionId = sessionId,
            Data = new { instances },
            Message = $"Found {instances.Length} browser instance(s) for this MCP session.",
        });
    }

    public Task<BrowserCommandResult> StatusAsync(McpServer server, string instanceName, CancellationToken cancellationToken)
    {
        var sessionId = McpSessionIds.Resolve(server);
        var session = _sessionManager.GetInstance(sessionId, instanceName);
        return Task.FromResult(new BrowserCommandResult
        {
            Tool = "browser_instance_status",
            SessionId = sessionId,
            InstanceName = session.InstanceName,
            Data = session.GetInstanceStatus(),
            Message = $"Browser instance '{session.InstanceName}' status.",
        });
    }

    public async Task<BrowserCommandResult> CloseAsync(McpServer server, string instanceName, CancellationToken cancellationToken)
    {
        var sessionId = McpSessionIds.Resolve(server);
        var normalized = BrowserInstanceName.Normalize(instanceName);
        var closed = await _sessionManager.CloseInstanceAsync(sessionId, normalized);
        if (!closed)
        {
            throw new InvalidOperationException($"Unknown browser instance '{normalized}' for this MCP session.");
        }

        return new BrowserCommandResult
        {
            Tool = "browser_instance_close",
            SessionId = sessionId,
            InstanceName = normalized,
            Data = new { instanceName = normalized, closed = true },
            Message = $"Closed browser instance '{normalized}'.",
        };
    }
}
