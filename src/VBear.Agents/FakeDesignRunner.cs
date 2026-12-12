using VBear.Agents.Cover;
using VBear.Core.Handoff;

namespace VBear.Agents;

/// <summary>
/// A stand-in design bear. From the file name of the video it was handed it makes three things, all marked simulated:
/// a cover picture, three carousel cards and a caption with hashtags. It calls no AI and no network, so it costs nothing.
/// The cover is a real frame of the video when a local ffmpeg can take one (<see cref="ICoverFrameSource"/>, the only
/// outside program it ever runs), and otherwise the generated placeholder; <c>design-cover.json</c> says which, and why.
/// The names it writes are fixed; the video's own name appears only inside the text.
/// </summary>
public sealed class FakeDesignRunner(TimeSpan delay, TimeProvider? clock = null, ICoverFrameSource? coverFrames = null) : IAgentRunner
{
    public const string CoverName = "design-cover.png";
    public const string CarouselName = "design-carousel.json";
    public const string CopyName = "design-copy.json";
    public const string CoverInfoName = "design-cover.json";

    /// <summary>Said when no frame source was given at all (the runner built without one).</summary>
    public const string NoSourceReason = "沒有設定影格來源，用佔位圖。";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public decimal? EstimateCostNtd(AgentRunRequest request) => 0m;

    public async Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct)
    {
        if (delay > TimeSpan.Zero) await Task.Delay(delay, _clock, ct);
        var title = TextRules.Cut(RunnerFiles.TitleOf(request), 40);

        var frame = coverFrames is null
            ? CoverFrameResult.Fail(NoSourceReason)
            : await coverFrames.ExtractAsync(request.InputPath, request.OutputDirectory, CoverName, ct);
        if (!frame.Ok) await File.WriteAllBytesAsync(Path.Combine(request.OutputDirectory, CoverName), PlaceholderPng.Cover(), ct);
        await RunnerFiles.WriteJsonAsync(request, CoverInfoName, frame.Ok
            ? new DesignCoverInfo(CoverFrameSources.Ffmpeg, frame.FfmpegVersion, frame.AtSeconds, null)
            : new DesignCoverInfo(CoverFrameSources.Placeholder, null, null, frame.Reason), ct);
        await RunnerFiles.WriteJsonAsync(request, CarouselName, new DesignCarousel(
            true,
            [
                new CarouselCard($"{title}：重點一", "（模擬內文）用一句話說出這支影片最想讓人記住的事。"),
                new CarouselCard($"{title}：重點二", "（模擬內文）補一個例子，讓看的人知道怎麼用。"),
                new CarouselCard("下一步", "（模擬內文）邀請大家留言，或收藏之後再看。"),
            ],
            "模擬輸出：沒有呼叫任何 AI，圖卡文字是範本。"), ct);
        await RunnerFiles.WriteJsonAsync(request, CopyName, new DesignCopy(
            true,
            $"（模擬文案）{title}。看完如果有幫助，記得收藏，之後找起來比較快。",
            ["#VBear", "#小黑熊", "#模擬"]), ct);
        return [new ProducedFile(CoverName), new ProducedFile(CarouselName), new ProducedFile(CopyName), new ProducedFile(CoverInfoName)];
    }
}
