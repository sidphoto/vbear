using System.Text.Json;

namespace VBear.Mcp;

/// <summary>
/// The smallest MCP client VBear needs: handshake, list tools, call a tool. Disposing it must leave no child process behind.
/// </summary>
public interface IMcpClient : IAsyncDisposable
{
    Task<McpServerInfo> InitializeAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(CancellationToken cancellationToken = default);

    Task<McpToolResult> CallToolAsync(string name, JsonElement? arguments = null, CancellationToken cancellationToken = default);
}
