namespace VBear.Agents;

/// <summary>
/// A stand-in editor: waits a little, then copies the upload to <c>preview.mp4</c>/<c>preview.mov</c>. It calls no AI,
/// no network and no other program, so it costs nothing. The "preview" is the input itself, not an edit.
/// </summary>
public sealed class FakeEditorRunner(TimeSpan delay, TimeProvider? clock = null) : IAgentRunner
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Calls nothing that costs money.</summary>
    public decimal? EstimateCostNtd(AgentRunRequest request) => 0m;

    public async Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct)
    {
        if (delay > TimeSpan.Zero) await Task.Delay(delay, _clock, ct);
        var name = "preview" + Path.GetExtension(request.InputPath).ToLowerInvariant();
        File.Copy(request.InputPath, Path.Combine(request.OutputDirectory, name), overwrite: true);
        return [new ProducedFile(name)];
    }
}
