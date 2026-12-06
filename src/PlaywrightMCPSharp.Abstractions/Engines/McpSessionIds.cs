using ModelContextProtocol.Server;

namespace PlaywrightMCPSharp.Server.Engines;

public static class McpSessionIds
{
    /// <summary>Session identifier used for the stdio transport, which has no MCP session ID.</summary>
    public const string Stdio = "stdio-session";

    public static string Resolve(McpServer server) => server.SessionId ?? Stdio;
}
