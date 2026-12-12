using System.Text.Json;

namespace VBear.Mcp;

public sealed record McpServerInfo(string? Name, string? Version, string? ProtocolVersion);

public sealed record McpToolInfo(string Name, string? Description, JsonElement? InputSchema);

/// <summary>The answer to a <c>tools/call</c>. <see cref="Text"/> joins the text parts; <see cref="Raw"/> is the whole result.</summary>
public sealed record McpToolResult(bool IsError, string? Text, JsonElement Raw);

public sealed class McpClientOptions
{
    /// <summary>How long one request (initialize, tools/list, tools/call) may take before it is given up on.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>After stdin is closed, how long the child gets to exit by itself before it is killed.</summary>
    public TimeSpan ShutdownGrace { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>MCP revision offered in <c>initialize</c>. The server may answer with an older one; that is recorded, not rejected.</summary>
    public string ProtocolVersion { get; set; } = "2025-06-18";

    public string ClientName { get; set; } = "vbear-studio";
    public string ClientVersion { get; set; } = "2.0";

    /// <summary>Environment variables copied from this process into the child. Everything else is dropped on purpose.</summary>
    public IReadOnlyList<string> InheritedVariables { get; set; } = ["PATH", "HOME", "TMPDIR", "LANG", "LC_ALL", "USER", "LOGNAME"];
}

public class McpException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A request got no answer in time.</summary>
public sealed class McpTimeoutException(string method, TimeSpan timeout)
    : McpException($"MCP 請求 {method} 在 {timeout.TotalSeconds:0.#} 秒內沒有回應。")
{
    public string Method { get; } = method;
    public TimeSpan Timeout { get; } = timeout;
}

/// <summary>The child process ended (or its pipes closed) before it answered.</summary>
public sealed class McpServerExitedException(int? exitCode, string stderrTail)
    : McpException(exitCode is null ? "MCP 伺服器程序已結束。" : $"MCP 伺服器程序已結束（結束碼 {exitCode}）。")
{
    public int? ExitCode { get; } = exitCode;
    public string StderrTail { get; } = stderrTail;
}

/// <summary>The server answered a request with a JSON-RPC error.</summary>
public sealed class McpProtocolException(int code, string message) : McpException($"MCP 伺服器回報錯誤 {code}：{message}")
{
    public int Code { get; } = code;
}

/// <summary>The command could not be started at all (missing file, not executable, ...).</summary>
public sealed class McpStartException(string message, Exception inner) : McpException(message, inner);
