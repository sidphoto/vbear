namespace VBear.Mcp;

/// <summary>
/// Describes how to start an external MCP server that talks over stdio. <see cref="Environment"/> is added on top of a
/// small clean environment (see <see cref="McpClientOptions"/>); the host's own environment is not handed to the child.
/// </summary>
public sealed record McpEndpoint(
    string Name,
    string Command,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string>? Environment = null)
{
    public bool IsValid => !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(Command);
}
