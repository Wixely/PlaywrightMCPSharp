using System.Text;
using PlaywrightMCPSharp.Server.Configuration;

namespace PlaywrightMCPSharp.Server.Engines;

/// <summary>
/// What the agent is told about the two engines: sent as the MCP server instructions and
/// repeated in the engine parameter of browser_instance_create, so it is seen whether or not
/// the client surfaces server instructions.
/// </summary>
public static class BrowserEngineGuidance
{
    public const string EngineParameterDescription =
        "Browser engine for this instance. 'patchright' hides the usual automation signals so the browser looks like a genuine user's: " +
        "use it for casually browsing the internet (reading and searching public sites, especially ones with bot protection). " +
        "'playwright' is standard Playwright: use it for testing and automation, and whenever you need console messages, " +
        "the page's own JavaScript variables in browser_evaluate, or firefox/webkit. Defaults to the server's default engine.";

    private const string PatchrightSummary =
        "- patchright: a patched Playwright that hides the usual automation signals, so the browser looks like a genuine user's. " +
        "Use it for casually browsing the internet: reading and searching public sites, especially ones with bot protection. " +
        "It is Chromium only, does not capture console messages, and browser_evaluate cannot see the page's own JavaScript variables.";

    private const string PlaywrightSummary =
        "- playwright: standard Playwright. Use it for testing and automation: exercising sites and apps under test, scripted flows, " +
        "and anything that needs console output, the page's JavaScript variables, or firefox/webkit.";

    public static string BuildServerInstructions(PlaywrightMCPSharpOptions options)
    {
        var engines = options.Engines;
        var enabled = engines.EnabledEngines;
        var defaultEngine = engines.ResolveDefault();
        if (defaultEngine is null)
        {
            return "No browser engine is enabled on this server.";
        }

        var builder = new StringBuilder();
        builder.AppendLine("This server drives real browsers. It has two browser engines:");
        builder.AppendLine(PatchrightSummary + (enabled.Contains(BrowserEngineNames.Patchright) ? string.Empty : " (Disabled on this server.)"));
        builder.AppendLine(PlaywrightSummary + (enabled.Contains(BrowserEngineNames.Playwright) ? string.Empty : " (Disabled on this server.)"));
        builder.AppendLine();
        builder.Append($"Browser tools called without instanceName use the session's default instance, which runs on {defaultEngine}. ");

        var namedInstances = options.Features.NamedInstances && !options.Features.ClaudeCompatibleToolCatalog;
        if (enabled.Count > 1 && namedInstances)
        {
            builder.Append(
                "To use the other engine, create a named instance with browser_instance_create, passing instanceName and engine, " +
                "then pass that instanceName to the browser tools. Pick the engine by the task: patchright for casual browsing, playwright for testing and automation.");
        }
        else if (enabled.Count > 1)
        {
            builder.Append("Named instances are not available here, so every call uses the default instance and its engine.");
        }

        return builder.ToString().TrimEnd();
    }
}
