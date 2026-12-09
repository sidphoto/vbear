using VBear.Mcp;

namespace VBear.Mcp.Tests;

public class McpEndpointTests
{
    [Fact]
    public void Endpoint_with_name_and_command_is_valid()
    {
        var endpoint = new McpEndpoint("editkin", "node", ["mcp.mjs"]);
        Assert.True(endpoint.IsValid);
    }

    [Theory]
    [InlineData("", "node")]
    [InlineData("editkin", " ")]
    public void Endpoint_missing_name_or_command_is_invalid(string name, string command)
    {
        Assert.False(new McpEndpoint(name, command, []).IsValid);
    }
}
