using System.Collections.Concurrent;
using System.Reflection;
using ModelContextProtocol.Server;
using PlaywrightMCPSharp.Server.Models;
using PlaywrightMCPSharp.Server.Services;

namespace PlaywrightMCPSharp.Server.Engines;

/// <summary>
/// The <see cref="IBrowserToolExecutor"/> the MCP tools talk to. It forwards each call to the
/// executor of the engine that owns the addressed instance, deciding from the call's arguments
/// by name: a non-blank <c>engine</c> picks that engine; otherwise an <c>instanceName</c> that
/// already exists picks the engine it was created with; anything else (including the default
/// instance before first use) goes to the default engine. Being a proxy, it needs no change
/// when a tool is added to the interface.
/// </summary>
public class BrowserToolRouter : DispatchProxy
{
    private static readonly ConcurrentDictionary<MethodInfo, RoutingParameters> ParameterCache = new();

    private BrowserEngineCatalog _catalog = null!;
    private BrowserSessionManager _sessions = null!;
    private IReadOnlyDictionary<string, IBrowserToolExecutor> _executors = null!;

    public static IBrowserToolExecutor Create(BrowserEngineCatalog catalog, BrowserSessionManager sessions)
    {
        var proxy = Create<IBrowserToolExecutor, BrowserToolRouter>();
        var router = (BrowserToolRouter)(object)proxy;
        router._catalog = catalog;
        router._sessions = sessions;
        router._executors = catalog.Engines.ToDictionary(static engine => engine.Name, engine => engine.CreateExecutor(sessions), StringComparer.Ordinal);
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        args ??= [];

        // Every tool method returns Task<BrowserCommandResult>, so routing failures surface as a
        // faulted task, exactly like a failure inside the engine.
        try
        {
            var executor = _executors[ResolveEngine(targetMethod, args)];
            return targetMethod.Invoke(executor, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            return Task.FromException<BrowserCommandResult>(ex.InnerException);
        }
        catch (Exception ex)
        {
            return Task.FromException<BrowserCommandResult>(ex);
        }
    }

    private string ResolveEngine(MethodInfo method, object?[] args)
    {
        var parameters = ParameterCache.GetOrAdd(method, RoutingParameters.Describe);

        if (parameters.Engine >= 0 && args[parameters.Engine] is string engine && !string.IsNullOrWhiteSpace(engine))
        {
            return _catalog.Get(engine).Name;
        }

        if (parameters.InstanceName >= 0 &&
            parameters.Server >= 0 &&
            args[parameters.Server] is McpServer server &&
            _sessions.FindEngineName(McpSessionIds.Resolve(server), args[parameters.InstanceName] as string) is { } owner)
        {
            return owner;
        }

        return _catalog.DefaultEngineName;
    }

    private sealed record RoutingParameters(int Server, int InstanceName, int Engine)
    {
        public static RoutingParameters Describe(MethodInfo method)
        {
            var parameters = method.GetParameters();
            return new RoutingParameters(
                Array.FindIndex(parameters, static p => p.ParameterType == typeof(McpServer)),
                Array.FindIndex(parameters, static p => p.Name == "instanceName"),
                Array.FindIndex(parameters, static p => p.Name == "engine"));
        }
    }
}
