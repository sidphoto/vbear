using VBear.Core.Handoff;

namespace VBear.Agents;

/// <summary>
/// A stand-in publish bear. It drafts a publish plan (which platforms, when, what to say) and stops: the orchestrator
/// holds the job at the approval lock. It sends nothing anywhere and has no network code. The copy comes from the design
/// bear's caption when there is one, otherwise from the video's name.
/// </summary>
public sealed class FakePublishRunner(TimeSpan delay, TimeProvider? clock = null) : IAgentRunner
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public decimal? EstimateCostNtd(AgentRunRequest request) => 0m;

    public async Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct)
    {
        if (delay > TimeSpan.Zero) await Task.Delay(delay, _clock, ct);
        var copy = RunnerFiles.ReadUpstream<DesignCopy>(request, FakeDesignRunner.CopyName);
        var text = copy is { Caption.Length: > 0 }
            ? TextRules.Cut($"{copy.Caption} {string.Join(' ', copy.Hashtags ?? [])}".Trim(), TextRules.MaxCopySummary)
            : $"（模擬文案）{TextRules.Cut(RunnerFiles.TitleOf(request), 60)}";
        // Tomorrow, on the hour: a suggestion the person can change.
        var now = _clock.GetUtcNow();
        var at = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero).AddDays(1);
        var draft = new PublishDraft(PublishPlatforms.Default, at, text, Simulated: true);
        await RunnerFiles.WriteJsonAsync(request, ApprovalGate.DraftName, draft, ct);
        return [new ProducedFile(ApprovalGate.DraftName)];
    }
}
