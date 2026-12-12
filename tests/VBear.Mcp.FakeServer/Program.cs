// A tiny stand-in for an MCP server, used only by the contract tests. It speaks newline-delimited JSON-RPC on
// stdio and misbehaves on request, so the client's timeout and crash handling can be tested without any real app.
//
//   dotnet VBear.Mcp.FakeServer.dll <mode> [--tools a,b,c] [--child-pid-file path]
//
// Modes:
//   normal          answers initialize, tools/list and tools/call
//   paginate        tools/list returns one tool per page (nextCursor)
//   ping-first      sends a server-to-client "ping" request and a "roots/list" request before each answer
//   hang-init       never answers initialize
//   hang-list       answers initialize, never answers tools/list
//   crash-list      answers initialize, then exits with code 7 when tools/list arrives
//   exit-silent     exits with code 9 immediately without reading anything
//   garbage         prints non-JSON lines before real answers
//   tool-error      tools/call returns isError=true
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

var mode = args.Length > 0 ? args[0] : "normal";
var tools = new[] { "make_video", "render", "job" };
string? childPidFile = null;
for (var i = 1; i < args.Length; i++)
{
    if (args[i] == "--tools" && i + 1 < args.Length)
        tools = args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries);
    else if (args[i] == "--child-pid-file" && i + 1 < args.Length)
        childPidFile = args[++i];
}

if (mode == "exit-silent")
{
    Console.Error.WriteLine("fake server: giving up");
    return 9;
}

if (childPidFile is not null)
{
    // A grandchild that would outlive us if the client only killed the direct child.
    var child = Process.Start(new ProcessStartInfo("/bin/sleep", "600") { UseShellExecute = false })!;
    File.WriteAllText(childPidFile, child.Id.ToString());
}

var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));

void Send(JsonNode message) => stdout.WriteLine(message.ToJsonString());

JsonObject Tool(string name) => new()
{
    ["name"] = name,
    ["description"] = $"fake {name}",
    ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
};

string? line;
while ((line = stdin.ReadLine()) is not null)
{
    if (string.IsNullOrWhiteSpace(line)) continue;
    JsonNode? node;
    try { node = JsonNode.Parse(line); }
    catch (JsonException) { continue; }
    if (node is not JsonObject msg) continue;

    var method = msg["method"]?.GetValue<string>();
    var id = msg["id"]?.DeepClone();
    if (method is null) continue;          // a response to something we sent (ping / roots/list)
    if (id is null) continue;              // a notification such as notifications/initialized

    if (mode == "garbage") stdout.WriteLine("this line is not json");
    if (mode == "ping-first")
    {
        Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "srv-1", ["method"] = "ping" });
        Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "srv-2", ["method"] = "roots/list" });
    }

    switch (method)
    {
        case "initialize":
            if (mode == "hang-init") { Thread.Sleep(Timeout.Infinite); }
            Send(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["result"] = new JsonObject
                {
                    ["protocolVersion"] = "2025-06-18",
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "fake-editkin", ["version"] = "9.9.9" },
                },
            });
            break;

        case "tools/list":
            if (mode == "hang-list") { Thread.Sleep(Timeout.Infinite); }
            if (mode == "crash-list")
            {
                Console.Error.WriteLine("fake server: boom");
                return 7;
            }
            var cursor = msg["params"]?["cursor"]?.GetValue<string>();
            var result = new JsonObject();
            var page = new JsonArray();
            if (mode == "paginate")
            {
                var index = cursor is null ? 0 : int.Parse(cursor);
                page.Add(Tool(tools[index]));
                if (index + 1 < tools.Length) result["nextCursor"] = (index + 1).ToString();
            }
            else
            {
                foreach (var t in tools) page.Add(Tool(t));
            }
            result["tools"] = page;
            Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });
            break;

        case "tools/call":
            var name = msg["params"]?["name"]?.GetValue<string>();
            if (name == "env")
            {
                // Reports one environment variable of this process, so tests can check what the client handed down.
                var variable = msg["params"]?["arguments"]?["name"]?.GetValue<string>() ?? "";
                Send(new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["result"] = new JsonObject
                    {
                        ["content"] = new JsonArray(new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = Environment.GetEnvironmentVariable(variable) ?? "<unset>",
                        }),
                    },
                });
                break;
            }
            if (name is null || !tools.Contains(name))
            {
                Send(new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["error"] = new JsonObject { ["code"] = -32602, ["message"] = $"unknown tool {name}" },
                });
                break;
            }
            var arguments = msg["params"]?["arguments"]?.ToJsonString() ?? "{}";
            Send(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["result"] = new JsonObject
                {
                    ["isError"] = mode == "tool-error",
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = $"{name}:{arguments}" }),
                },
            });
            break;

        default:
            Send(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "method not found" },
            });
            break;
    }
}
return 0;
