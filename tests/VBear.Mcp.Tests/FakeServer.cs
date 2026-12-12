using System.Diagnostics;
using VBear.Mcp;

namespace VBear.Mcp.Tests;

/// <summary>Launches the fake MCP server program that is built next to the tests.</summary>
internal static class FakeServer
{
    public static McpEndpoint Endpoint(string mode, string? tools = null, string? childPidFile = null, IReadOnlyDictionary<string, string>? env = null)
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "VBear.Mcp.FakeServer.dll");
        if (!File.Exists(dll)) throw new FileNotFoundException("The fake MCP server was not built next to the tests.", dll);
        var args = new List<string> { dll, mode };
        if (tools is not null) args.AddRange(["--tools", tools]);
        if (childPidFile is not null) args.AddRange(["--child-pid-file", childPidFile]);
        // Same dotnet that runs the tests; the client's clean environment may not have it on PATH.
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        return new McpEndpoint("fake", dotnet, args, env);
    }

    public static McpClientOptions Fast(double timeoutSeconds = 5) => new()
    {
        RequestTimeout = TimeSpan.FromSeconds(timeoutSeconds),
        ShutdownGrace = TimeSpan.FromMilliseconds(300),
    };

    public static bool IsAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static async Task<bool> DiesWithin(int pid, TimeSpan limit)
    {
        var until = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < until)
        {
            if (!IsAlive(pid)) return true;
            await Task.Delay(50);
        }
        return !IsAlive(pid);
    }
}
