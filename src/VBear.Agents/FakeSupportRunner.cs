using VBear.Core.Handoff;

namespace VBear.Agents;

/// <summary>
/// A stand-in support bear. From the publish plan it was handed it writes keyword rules and reply scripts, all marked
/// simulated. It is not connected to any inbox, comment section or messaging service.
/// </summary>
public sealed class FakeSupportRunner(TimeSpan delay, TimeProvider? clock = null) : IAgentRunner
{
    public const string BriefName = "support-brief.json";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public decimal? EstimateCostNtd(AgentRunRequest request) => 0m;

    public async Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct)
    {
        if (delay > TimeSpan.Zero) await Task.Delay(delay, _clock, ct);
        var plan = RunnerFiles.ReadUpstream<PublishPlan>(request, ApprovalGate.PlanName);
        var platforms = plan?.Platforms?.Where(PublishPlatforms.IsKnown).ToList() is { Count: > 0 } known ? known : [.. PublishPlatforms.Default];
        var brief = new SupportBrief(
            true,
            platforms,
            [
                new KeywordRule("價格", "price"),
                new KeywordRule("怎麼買", "how-to-buy"),
                new KeywordRule("合作", "collab"),
            ],
            [
                new ReplyScript("price", "問價格", ["（模擬）先謝謝對方的詢問。", "（模擬）說明目前沒有公開價格，請對方私訊留下需求。", "（模擬）告知會在一個工作天內回覆。"]),
                new ReplyScript("how-to-buy", "問怎麼買", ["（模擬）先謝謝對方的興趣。", "（模擬）告知購買方式還在準備中，開放時會在貼文公告。"]),
                new ReplyScript("collab", "邀約合作", ["（模擬）謝謝邀約。", "（模擬）請對方寄合作簡介，並說明由真人回覆。"]),
            ],
            "模擬輸出：沒有連到任何收件匣或留言區，規則只是範本。");
        await RunnerFiles.WriteJsonAsync(request, BriefName, brief, ct);
        return [new ProducedFile(BriefName)];
    }
}
