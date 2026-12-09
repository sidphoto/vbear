namespace VBear.Mcp;

/// <summary>
/// Describes how to reach an external MCP server over stdio. Placeholder for Phase 2;
/// no MCP SDK package is referenced yet.
/// </summary>
public sealed record McpEndpoint(string Name, string Command, IReadOnlyList<string> Arguments)
{
    public bool IsValid => !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(Command);
}
