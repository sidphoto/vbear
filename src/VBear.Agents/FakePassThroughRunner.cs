using System.Text.Json;
using VBear.Core;
using VBear.Core.Handoff;
using VBear.Core.Jobs;

namespace VBear.Agents;

/// <summary>
/// A stand-in for the design, publish and support bears until each gets its own fake runner. It waits a little and
/// writes one small JSON note naming the files it was handed. The publish bear's note is a draft plan. It calls no AI,
/// no network and no other program, so it costs nothing, and everything it writes says it is simulated.
/// </summary>
public sealed class FakePassThroughRunner(string bearId, TimeSpan delay, TimeProvider? clock = null) : IAgentRunner
{
    private static readonly JsonSerializerOptions Json = StudioJson.Create(indented: true);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public decimal? EstimateCostNtd(AgentRunRequest request) => 0m;

    public async Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct)
    {
        if (delay > TimeSpan.Zero) await Task.Delay(delay, _clock, ct);
        var inputs = request.Files.Select(f => f.Name).ToArray();
        var publish = bearId == "publish-bear";
        var name = publish ? ApprovalGate.DraftName : $"{BearRole.StageOf(bearId)}-result.json";
        object body = publish
            ? new PublishDraft(["instagram"], _clock.GetUtcNow().AddDays(1), $"（模擬文案）{request.Job.OriginalName}")
            : new { simulated = true, bear = bearId, inputs, note = "模擬輸出，沒有呼叫任何 AI 或網路。" };
        await File.WriteAllTextAsync(Path.Combine(request.OutputDirectory, name), JsonSerializer.Serialize(body, Json), ct);
        return [new ProducedFile(name)];
    }
}
