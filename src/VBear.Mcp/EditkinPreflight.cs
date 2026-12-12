namespace VBear.Mcp;

public enum EditkinStatus
{
    /// <summary>Installed, answered, and offers every tool VBear needs.</summary>
    Ready,
    /// <summary>Installed and answered, but some tools VBear needs are missing (an older Editkin).</summary>
    Outdated,
    NotInstalled,
    /// <summary>The probe could not finish. Never a guess: the reason says why.</summary>
    Unknown,
}

/// <param name="Version">What Editkin's own Info.plist says. Null when it could not be read.</param>
/// <param name="MissingTools">Filled only for <see cref="EditkinStatus.Outdated"/>.</param>
/// <param name="ToolCount">How many tools the server listed. Null when the server was not asked or did not answer.</param>
/// <param name="Reason">One plain zh-TW sentence for the UI. Contains no file paths and no server output.</param>
public sealed record EditkinPreflightResult(
    EditkinStatus Status,
    string? Version,
    IReadOnlyList<string> MissingTools,
    int? ToolCount,
    string Reason,
    DateTimeOffset CheckedAt);

public sealed class EditkinPreflightOptions
{
    /// <summary>Tools VBear's editing flow relies on (Editkin's agent API). Missing ones make the result Outdated.</summary>
    public IReadOnlyList<string> RequiredTools { get; set; } =
        ["make_video", "project", "material_prepare", "material_view", "catalog", "draft_apply", "preview_frames", "seal", "render", "job", "review"];

    public TimeSpan ProbeTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// A folder that belongs to VBear (not Editkin). The probe points the server's workspace and cache here, so
    /// merely asking for the tool list cannot create anything inside Editkin's own folders.
    /// </summary>
    public string? ScratchRoot { get; set; }
}

public interface IEditkinPreflight
{
    Task<EditkinPreflightResult> CheckAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Answers "what can Editkin do on this computer right now?" without ever guessing: locate it, start its MCP server
/// once, ask for <c>tools/list</c>, compare with what VBear needs, and shut the server down. Every failure to find
/// out becomes <see cref="EditkinStatus.Unknown"/> with a reason; nothing here throws for a broken Editkin.
/// </summary>
public sealed class EditkinPreflight(
    IEditkinLocator locator,
    Func<McpEndpoint, McpClientOptions, IMcpClient> clientFactory,
    EditkinPreflightOptions? options = null,
    TimeProvider? clock = null) : IEditkinPreflight
{
    private readonly EditkinPreflightOptions _options = options ?? new EditkinPreflightOptions();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<EditkinPreflightResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        EditkinLocateResult located;
        try { located = locator.Locate(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Make(EditkinStatus.Unknown, null, "尋找 Editkin 時發生錯誤，無法確認。");
        }

        if (located.Status == EditkinLocateStatus.NotInstalled)
            return Make(EditkinStatus.NotInstalled, null, located.Reason);
        if (located.Status != EditkinLocateStatus.Found || located.Install is not { } install)
            return Make(EditkinStatus.Unknown, null, located.Reason);

        var version = install.Version;
        if (install.NodePath is null || install.LauncherPath is null)
            return Make(EditkinStatus.Unknown, version, "這個 Editkin 沒有提供 Agent MCP 的啟動資料，無法探測它的工具。");
        if (!install.AgentStateReady)
            return Make(EditkinStatus.Unknown, version, "Editkin 還沒有產生 Agent 啟動資料（需要先在 Editkin 內啟用 Agent 設定），無法探測它的工具。");

        var endpoint = BuildEndpoint(install);
        var clientOptions = new McpClientOptions { RequestTimeout = _options.ProbeTimeout };
        IMcpClient? client = null;
        try
        {
            client = clientFactory(endpoint, clientOptions);
            await client.InitializeAsync(cancellationToken).ConfigureAwait(false);
            var tools = await client.ListToolsAsync(cancellationToken).ConfigureAwait(false);

            var names = tools.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
            var missing = _options.RequiredTools.Where(r => !names.Contains(r)).ToList();
            return missing.Count == 0
                ? Make(EditkinStatus.Ready, version, "Editkin 就緒，VBear 需要的工具都在。", [], names.Count)
                : Make(EditkinStatus.Outdated, version, $"Editkin 版本偏舊，缺少 {missing.Count} 個工具。", missing, names.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (McpTimeoutException ex)
        {
            return Make(EditkinStatus.Unknown, version, $"Editkin 在 {ex.Timeout.TotalSeconds:0.#} 秒內沒有回應，無法確認。");
        }
        catch (McpServerExitedException ex)
        {
            return Make(EditkinStatus.Unknown, version,
                ex.ExitCode is { } code ? $"Editkin 的 MCP 程序提前結束（結束碼 {code}），無法確認。" : "Editkin 的 MCP 程序提前結束，無法確認。");
        }
        catch (McpStartException)
        {
            return Make(EditkinStatus.Unknown, version, "無法啟動 Editkin 的 MCP 程序，無法確認。");
        }
        catch (McpProtocolException ex)
        {
            return Make(EditkinStatus.Unknown, version, $"Editkin 的 MCP 回報錯誤（{ex.Code}），無法確認。");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Make(EditkinStatus.Unknown, version, "探測 Editkin 時發生未預期的錯誤，無法確認。");
        }
        finally
        {
            if (client is not null)
            {
                try { await client.DisposeAsync().ConfigureAwait(false); } catch (Exception) { /* nothing more to do */ }
            }
        }
    }

    private McpEndpoint BuildEndpoint(EditkinInstall install)
    {
        var env = new Dictionary<string, string>
        {
            ["ELECTRON_RUN_AS_NODE"] = "1",
            [install.StateEnvKey] = install.StateRoot,
        };
        if (!string.IsNullOrWhiteSpace(_options.ScratchRoot))
        {
            env["EDITKIN_WORKSPACE"] = Path.Combine(_options.ScratchRoot, "editkin-workspace");
            env["EDITKIN_CACHE_ROOT"] = Path.Combine(_options.ScratchRoot, "editkin-cache");
        }
        return new McpEndpoint("editkin", install.NodePath!, [install.LauncherPath!, .. install.LauncherArguments], env);
    }

    private EditkinPreflightResult Make(EditkinStatus status, string? version, string reason,
        IReadOnlyList<string>? missing = null, int? toolCount = null) =>
        new(status, version, missing ?? [], toolCount, reason, _clock.GetUtcNow());
}

/// <summary>
/// Remembers the last answer for a short while so that opening the window (or several windows) does not start
/// Editkin's MCP server each time. Concurrent callers share one probe.
/// </summary>
public sealed class EditkinStatusCache(IEditkinPreflight inner, TimeProvider? clock = null, TimeSpan? ttl = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly TimeSpan _ttl = ttl ?? TimeSpan.FromSeconds(60);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private EditkinPreflightResult? _last;

    public async Task<EditkinPreflightResult> GetAsync(bool refresh = false, CancellationToken cancellationToken = default)
    {
        if (!refresh && Fresh(_last) is { } cached) return cached;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Someone else may have finished a probe while we waited.
            if (Fresh(_last) is { } again && (!refresh || _clock.GetUtcNow() - again.CheckedAt < TimeSpan.FromSeconds(2)))
                return again;
            return _last = await inner.CheckAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private EditkinPreflightResult? Fresh(EditkinPreflightResult? r) =>
        r is not null && _clock.GetUtcNow() - r.CheckedAt < _ttl ? r : null;
}
