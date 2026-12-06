using Microsoft.Extensions.Options;
using PlaywrightMCPSharp.Server.Engines;

namespace PlaywrightMCPSharp.Server.Configuration;

public sealed class PlaywrightMCPSharpOptionsValidator : IValidateOptions<PlaywrightMCPSharpOptions>
{
    public ValidateOptionsResult Validate(string? name, PlaywrightMCPSharpOptions options)
    {
        if (options.Server.Transport == PlaywrightMCPSharpTransportMode.Http && !options.Server.Route.StartsWith('/'))
        {
            return ValidateOptionsResult.Fail("PlaywrightMCPSharp:Server:Route must start with '/'.");
        }

        if (options.Security.Mode == PlaywrightMCPSharpSecurityMode.RemoteNoAuth && !options.Security.DangerousAllowRemoteNoAuth)
        {
            return ValidateOptionsResult.Fail("RemoteNoAuth mode requires PlaywrightMCPSharp:Security:DangerousAllowRemoteNoAuth=true.");
        }

        if (options.Security.Mode == PlaywrightMCPSharpSecurityMode.RemoteBearer && string.IsNullOrWhiteSpace(options.Security.BearerToken))
        {
            return ValidateOptionsResult.Fail("RemoteBearer mode requires PlaywrightMCPSharp:Security:BearerToken.");
        }

        if (options.Session.MaxTabs < 1)
        {
            return ValidateOptionsResult.Fail("PlaywrightMCPSharp:Session:MaxTabs must be at least 1.");
        }

        if (options.Session.MaxInstancesPerSession < 1)
        {
            return ValidateOptionsResult.Fail("PlaywrightMCPSharp:Session:MaxInstancesPerSession must be at least 1.");
        }

        if (options.Session.MaxGlobalInstances < options.Session.MaxInstancesPerSession)
        {
            return ValidateOptionsResult.Fail("PlaywrightMCPSharp:Session:MaxGlobalInstances must be at least MaxInstancesPerSession.");
        }

        if (options.Engines.EnabledEngines.Count == 0)
        {
            return ValidateOptionsResult.Fail("At least one of PlaywrightMCPSharp:Engines:Playwright:Enabled and PlaywrightMCPSharp:Engines:Patchright:Enabled must be true.");
        }

        if (!BrowserEngineNames.All.Contains(options.Engines.Default?.Trim().ToLowerInvariant()))
        {
            return ValidateOptionsResult.Fail($"PlaywrightMCPSharp:Engines:Default must be one of: {string.Join(", ", BrowserEngineNames.All)}.");
        }

        return ValidateOptionsResult.Success;
    }
}
