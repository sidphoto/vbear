using VBear.Agents;
using VBear.Agents.Real;
using VBear.Mcp;

namespace VBear.Host;

/// <summary>
/// The editor bear's real runner, the seam for Editkin. Editkin is only ever reached from outside, through the locator and the MCP
/// client the preflight uses; none of its source is part of VBear. The real editing flow is not built yet, so this runner is never
/// "ready": <see cref="NotReadyReason"/> says why (Editkin missing, or flow not built), and a refused job stays Blocked with that reason.
/// It never falls back to the fake editor: a missing Editkin is a refusal, not a pretend run.
/// </summary>
public sealed class EditkinEditorRunner(IEditkinLocator locator, IEditkinPreflight preflight) : IRealRunner
{
    public string Title => "Editkin 剪輯";

    public string? NotReadyReason()
    {
        EditkinLocateResult located;
        try { located = locator.Locate(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return "尋找 Editkin 時發生錯誤，無法確認它在不在。";
        }
        return located.Status switch
        {
            EditkinLocateStatus.NotInstalled => "這台電腦找不到 Editkin，不會改用假執行器假裝剪完。",
            EditkinLocateStatus.Unreadable => "Editkin 存在但看不懂它的內容，無法使用。",
            _ => "找到 Editkin，但 VBear 真實剪輯流程還沒做（目前只能確認 Editkin 在，不能叫它剪）。",
        };
    }

    public IReadOnlyList<string> DescribePlan(AgentRunRequest request) =>
    [
        "確認 Editkin 已安裝並就緒（只讀取它的資訊）。",
        $"透過外部 MCP 把影片「{request.Job.OriginalName}」交給 Editkin 開成專案。",
        "請 Editkin 產生剪輯草稿與預覽影格，等人看過。",
        "人核准後才請 Editkin 封存並輸出成片；輸出檔放回這個工作的資料夾。",
        "全程只透過 MCP 呼叫外部的 Editkin；VBear 不含 Editkin 的原始碼。",
    ];

    /// <summary>Unknown on purpose: the real cost is not known until the flow exists. The gate uses the configured estimate instead.</summary>
    public decimal? EstimateCostNtd(AgentRunRequest request) => null;

    public async Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct)
    {
        // Only the same read-only handshake the status lamp does (initialize + list tools); never a tool call that edits or renders.
        var probe = await preflight.CheckAsync(ct);
        throw new InvalidOperationException($"真實剪輯流程尚未實作（Editkin 狀態：{probe.Status}）。沒有呼叫任何會剪輯或輸出的工具。");
    }
}
