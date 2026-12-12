using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace VBear.Mcp;

/// <summary>
/// MCP over a child process's stdin/stdout: one JSON-RPC message per line, as the MCP stdio transport defines it.
/// Only what VBear needs (<c>initialize</c>, <c>tools/list</c>, <c>tools/call</c>), written against the BCL alone.
/// Every request has a timeout; <see cref="DisposeAsync"/> closes stdin, gives the child a moment, then kills it and
/// its descendants, so a crashed, hung or polite server never leaves a process behind.
/// </summary>
public sealed class StdioMcpClient : IMcpClient
{
    private const int MaxToolPages = 50;
    private const int StderrTailBytes = 4096;

    /// <summary>One shared <c>{}</c> for calls without arguments. A JsonElement from a parsed document is only valid while the document lives, so this one is never disposed.</summary>
    private static readonly JsonElement EmptyObject = JsonSerializer.SerializeToElement(new { });

    private readonly McpEndpoint _endpoint;
    private readonly McpClientOptions _options;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly StringBuilder _stderr = new();
    private readonly CancellationTokenSource _lifetime = new();

    private Process? _process;
    private Task? _reader;
    private Task? _stderrReader;
    private long _nextId;
    private bool _initialized;
    private int _disposed;
    private McpServerExitedException? _exited;

    public StdioMcpClient(McpEndpoint endpoint, McpClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsValid) throw new ArgumentException("MCP endpoint needs a name and a command.", nameof(endpoint));
        _endpoint = endpoint;
        _options = options ?? new McpClientOptions();
    }

    /// <summary>The child's process id once started (for tests and diagnostics), otherwise null.</summary>
    public int? ProcessId { get; private set; }

    /// <summary>The last few KB the server wrote to stderr. Diagnostics only; never shown to the user as-is.</summary>
    public string StderrTail
    {
        get { lock (_stderr) return _stderr.ToString(); }
    }

    public async Task<McpServerInfo> InitializeAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (_initialized) throw new InvalidOperationException("MCP client is already initialized.");
        Start();

        var result = await RequestAsync("initialize", new
        {
            protocolVersion = _options.ProtocolVersion,
            capabilities = new { },
            clientInfo = new { name = _options.ClientName, version = _options.ClientVersion },
        }, cancellationToken).ConfigureAwait(false);

        await NotifyAsync("notifications/initialized", cancellationToken).ConfigureAwait(false);
        _initialized = true;

        var info = result.TryGetProperty("serverInfo", out var si) && si.ValueKind == JsonValueKind.Object ? si : default;
        return new McpServerInfo(
            Text(info, "name"),
            Text(info, "version"),
            Text(result, "protocolVersion"));
    }

    public async Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(CancellationToken cancellationToken = default)
    {
        EnsureInitialized();
        var tools = new List<McpToolInfo>();
        string? cursor = null;
        for (var page = 0; page < MaxToolPages; page++)
        {
            var result = await RequestAsync("tools/list", cursor is null ? new { } : new { cursor }, cancellationToken)
                .ConfigureAwait(false);
            if (result.TryGetProperty("tools", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in list.EnumerateArray())
                {
                    var name = Text(t, "name");
                    if (string.IsNullOrEmpty(name)) continue;
                    JsonElement? schema = t.TryGetProperty("inputSchema", out var s) ? s.Clone() : null;
                    tools.Add(new McpToolInfo(name, Text(t, "description"), schema));
                }
            }
            cursor = Text(result, "nextCursor");
            if (string.IsNullOrEmpty(cursor)) return tools;
        }
        throw new McpException($"MCP 伺服器的工具清單超過 {MaxToolPages} 頁，已停止讀取。");
    }

    public async Task<McpToolResult> CallToolAsync(string name, JsonElement? arguments = null, CancellationToken cancellationToken = default)
    {
        EnsureInitialized();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var result = await RequestAsync("tools/call", new { name, arguments = arguments ?? EmptyObject }, cancellationToken)
            .ConfigureAwait(false);

        var isError = result.TryGetProperty("isError", out var e) && e.ValueKind == JsonValueKind.True;
        var text = new StringBuilder();
        if (result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in content.EnumerateArray())
            {
                if (Text(part, "type") == "text" && Text(part, "text") is { } t)
                {
                    if (text.Length > 0) text.Append('\n');
                    text.Append(t);
                }
            }
        }
        return new McpToolResult(isError, text.Length == 0 ? null : text.ToString(), result);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _lifetime.Cancel();
        FailPending(new ObjectDisposedException(nameof(StdioMcpClient)));

        var process = _process;
        if (process is not null)
        {
            try { process.StandardInput.Close(); } catch (Exception) { /* pipe already gone */ }

            var exited = false;
            try
            {
                using var grace = new CancellationTokenSource(_options.ShutdownGrace);
                await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
                exited = true;
            }
            catch (OperationCanceledException) { /* did not leave by itself */ }
            catch (InvalidOperationException) { exited = true; }

            if (!exited)
            {
                // Kill the whole tree: a server that launches helpers must not leave them behind.
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (Win32Exception) { }
                try
                {
                    using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (InvalidOperationException) { }
            }
        }

        foreach (var task in new[] { _reader, _stderrReader })
        {
            if (task is null) continue;
            try { await task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch (Exception) { /* best effort */ }
        }
        process?.Dispose();
        _lifetime.Dispose();
        _writeGate.Dispose();
    }

    private void Start()
    {
        if (_process is not null) throw new InvalidOperationException("MCP client is already started.");
        var psi = new ProcessStartInfo
        {
            FileName = _endpoint.Command,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        foreach (var a in _endpoint.Arguments) psi.ArgumentList.Add(a);

        // Clean slate: only a short allow-list from this process, then what the endpoint asks for.
        psi.Environment.Clear();
        foreach (var key in _options.InheritedVariables)
        {
            var value = System.Environment.GetEnvironmentVariable(key);
            if (value is not null) psi.Environment[key] = value;
        }
        if (_endpoint.Environment is not null)
            foreach (var (k, v) in _endpoint.Environment) psi.Environment[k] = v;

        try
        {
            _process = Process.Start(psi) ?? throw new McpStartException("無法啟動 MCP 伺服器程序。", new InvalidOperationException("Process.Start returned null"));
        }
        catch (Win32Exception ex)
        {
            throw new McpStartException("無法啟動 MCP 伺服器程序（找不到檔案或沒有執行權限）。", ex);
        }
        ProcessId = _process.Id;
        _reader = Task.Run(ReadLoopAsync);
        _stderrReader = Task.Run(DrainStderrAsync);
    }

    private async Task<JsonElement> RequestAsync(string method, object? parameters, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        // The server may already be gone: report that, not a timeout.
        if (_exited is not null) { _pending.TryRemove(id, out _); throw _exited; }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        timeout.CancelAfter(_options.RequestTimeout);
        try
        {
            await WriteAsync(new Dictionary<string, object?>
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = method,
                ["params"] = parameters,
            }, timeout.Token).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !_lifetime.IsCancellationRequested)
        {
            throw new McpTimeoutException(method, _options.RequestTimeout);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private Task NotifyAsync(string method, CancellationToken cancellationToken) =>
        WriteAsync(new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["method"] = method }, cancellationToken);

    private async Task WriteAsync(object message, CancellationToken cancellationToken)
    {
        var line = JsonSerializer.Serialize(message);       // compact, so it is one line
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stdin = _process!.StandardInput;
            await stdin.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
            await stdin.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            throw await ExitedAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException) when (_disposed == 0)
        {
            throw await ExitedAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        var stdout = _process!.StandardOutput;
        try
        {
            while (await stdout.ReadLineAsync(_lifetime.Token).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                JsonDocument doc;
                try { doc = JsonDocument.Parse(line); }
                catch (JsonException) { continue; }          // a server that prints a banner is not a reason to give up

                using (doc)
                {
                    await HandleMessageAsync(doc.RootElement).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) { return; }
        catch (IOException) { }
        catch (ObjectDisposedException) { }

        if (_disposed == 1) return;
        var ex = await ExitedAsync().ConfigureAwait(false);
        FailPending(ex);
    }

    private async Task HandleMessageAsync(JsonElement msg)
    {
        if (msg.ValueKind != JsonValueKind.Object) return;
        var hasMethod = msg.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String;
        var hasId = msg.TryGetProperty("id", out var id) && id.ValueKind is JsonValueKind.Number or JsonValueKind.String;

        if (hasMethod && hasId)
        {
            // A request from the server (ping, roots/list, ...). VBear offers no client features, so: ping is fine, the rest is unknown.
            var answer = method.GetString() == "ping"
                ? new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = id.Clone(), ["result"] = new { } }
                : new Dictionary<string, object?>
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id.Clone(),
                    ["error"] = new { code = -32601, message = "method not found" },
                };
            try { await WriteAsync(answer, _lifetime.Token).ConfigureAwait(false); }
            catch (McpException) { }
            catch (OperationCanceledException) { }
            return;
        }
        if (hasMethod) return;                                // notification: nothing to do
        if (!hasId || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var key)) return;
        if (!_pending.TryRemove(key, out var tcs)) return;

        if (msg.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            var code = error.TryGetProperty("code", out var c) && c.TryGetInt32(out var ci) ? ci : 0;
            tcs.TrySetException(new McpProtocolException(code, Text(error, "message") ?? "(no message)"));
        }
        else if (msg.TryGetProperty("result", out var result))
        {
            tcs.TrySetResult(result.Clone());
        }
        else
        {
            tcs.TrySetException(new McpException("MCP 伺服器的回應沒有 result 也沒有 error。"));
        }
    }

    private async Task DrainStderrAsync()
    {
        var buffer = new char[512];
        try
        {
            var stderr = _process!.StandardError;
            int n;
            while ((n = await stderr.ReadAsync(buffer.AsMemory(), _lifetime.Token).ConfigureAwait(false)) > 0)
            {
                lock (_stderr)
                {
                    _stderr.Append(buffer, 0, n);
                    if (_stderr.Length > StderrTailBytes) _stderr.Remove(0, _stderr.Length - StderrTailBytes);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task<McpServerExitedException> ExitedAsync()
    {
        if (_exited is not null) return _exited;
        int? code = null;
        try
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await _process!.WaitForExitAsync(wait.Token).ConfigureAwait(false);
            code = _process.ExitCode;
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException) { }
        // Give the stderr reader a beat to deliver the last words.
        if (_stderrReader is not null)
            try { await _stderrReader.WaitAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false); } catch (Exception) { }
        return _exited ??= new McpServerExitedException(code, StderrTail);
    }

    private void FailPending(Exception ex)
    {
        foreach (var key in _pending.Keys)
            if (_pending.TryRemove(key, out var tcs)) tcs.TrySetException(ex);
    }

    private void EnsureInitialized()
    {
        ThrowIfDisposed();
        if (!_initialized) throw new InvalidOperationException("Call InitializeAsync first.");
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed == 1, this);

    private static string? Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;
}
