using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.Options;
using PlaywrightMCPSharp.Server.Configuration;
using PlaywrightMCPSharp.Server.Services;

namespace PlaywrightMCPSharp.Server.Engines;

/// <summary>
/// Loads the enabled browser engines from engines\&lt;name&gt;\ next to the host, each into its
/// own <see cref="AssemblyLoadContext"/>. Both engines ship an assembly called
/// Microsoft.Playwright (Patchright keeps the name), and a load context is the only way to have
/// two of them in one process.
/// </summary>
public sealed class BrowserEngineCatalog
{
    public const string EnginesFolderName = "engines";

    private readonly Dictionary<string, IBrowserEngine> _engines = new(StringComparer.Ordinal);

    public BrowserEngineCatalog(
        IOptionsMonitor<PlaywrightMCPSharpOptions> optionsMonitor,
        ILoggerFactory loggerFactory,
        FileAccessService fileAccessService,
        string? engineRoot = null)
    {
        var logger = loggerFactory.CreateLogger<BrowserEngineCatalog>();
        var engines = optionsMonitor.CurrentValue.Engines;
        var context = new BrowserEngineContext(optionsMonitor, loggerFactory, fileAccessService);
        EngineRoot = engineRoot ?? ResolveEngineRoot();

        foreach (var name in engines.EnabledEngines)
        {
            var engine = Load(name, EngineRoot, context);
            _engines[name] = engine;
            logger.LogInformation("Loaded the {Engine} browser engine (Playwright client {Version}).", name, engine.ClientVersion);
        }

        DefaultEngineName = engines.ResolveDefault()
            ?? throw new InvalidOperationException(
                $"No browser engine is enabled. Enable at least one of {string.Join(", ", BrowserEngineNames.All.Select(name => $"{PlaywrightMCPSharpOptions.SectionName}:Engines:{EnginesOptions.SectionKey(name)}:Enabled"))}.");

        if (!string.Equals(DefaultEngineName, engines.Default?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning(
                "The configured default engine '{Configured}' is not enabled; the {Engine} engine is the default instead.",
                engines.Default,
                DefaultEngineName);
        }
    }

    public string EngineRoot { get; }

    public string DefaultEngineName { get; }

    public IReadOnlyCollection<IBrowserEngine> Engines => _engines.Values;

    public bool IsEnabled(string engineName) => _engines.ContainsKey(engineName);

    /// <summary>Returns the named engine, or the default engine for a null or blank name.</summary>
    public IBrowserEngine Get(string? engineName)
    {
        var name = string.IsNullOrWhiteSpace(engineName) ? DefaultEngineName : BrowserEngineNames.Normalize(engineName);
        return _engines.TryGetValue(name, out var engine)
            ? engine
            : throw new InvalidOperationException(
                $"The {name} engine is disabled on this server ({PlaywrightMCPSharpOptions.SectionName}:Engines:{EnginesOptions.SectionKey(name)}:Enabled). " +
                $"Enabled engines: {string.Join(", ", _engines.Keys)}.");
    }

    private static IBrowserEngine Load(string engineName, string engineRoot, BrowserEngineContext context)
    {
        var assemblyName = $"PlaywrightMCPSharp.Engine.{EnginesOptions.SectionKey(engineName)}";
        var path = Path.Combine(engineRoot, engineName, assemblyName + ".dll");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"The {engineName} browser engine was not found at '{path}'. Rebuild the server so the engine is copied next to it, or disable the engine in configuration.",
                path);
        }

        var loadContext = new EngineLoadContext(engineName, path);
        var assembly = loadContext.LoadFromAssemblyPath(path);
        var engineType = assembly.GetExportedTypes()
            .Single(static type => typeof(IBrowserEngine).IsAssignableFrom(type) && !type.IsAbstract);
        var engine = (IBrowserEngine)Activator.CreateInstance(engineType, context)!;
        if (!string.Equals(engine.Name, engineName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"The assembly at '{path}' is the {engine.Name} engine, not the {engineName} engine.");
        }

        return engine;
    }

    /// <summary>
    /// Engines sit next to the host. A single-file publish extracts them with the rest of the
    /// content, so the extraction directory is tried before the executable's own directory.
    /// </summary>
    private static string ResolveEngineRoot()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, EnginesFolderName),
            Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory, EnginesFolderName),
        };

        return candidates.FirstOrDefault(Directory.Exists) ?? candidates[0];
    }

    /// <summary>
    /// Load context for one engine. Only the Playwright client is private to the engine; every
    /// other assembly the host can provide comes from the host, so the shared contracts, the MCP
    /// types and the options have a single identity across all engines.
    /// </summary>
    private sealed class EngineLoadContext(string engineName, string engineAssemblyPath)
        : AssemblyLoadContext($"engine:{engineName}")
    {
        private const string PlaywrightAssemblyName = "Microsoft.Playwright";

        private readonly AssemblyDependencyResolver _resolver = new(engineAssemblyPath);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (!string.Equals(assemblyName.Name, PlaywrightAssemblyName, StringComparison.Ordinal))
            {
                try
                {
                    return Default.LoadFromAssemblyName(assemblyName);
                }
                catch (IOException)
                {
                    // Not something the host has; fall through to the engine's own copy.
                }
            }

            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadFromAssemblyPath(path);
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
        }
    }
}
