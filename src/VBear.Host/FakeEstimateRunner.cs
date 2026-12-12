using VBear.Agents;

namespace VBear.Host;

/// <summary>
/// A fake runner that claims a different cost (<c>Studio:Jobs:FakeEstimateNtd</c>), so the spend stop can be seen blocking
/// a run in a demo. It only changes the estimate; the work, and the real cost, are still the fake runner's: nothing is spent.
/// </summary>
public sealed class FakeEstimateRunner(IAgentRunner inner, decimal estimateNtd) : IAgentRunner
{
    public decimal? EstimateCostNtd(AgentRunRequest request) => estimateNtd;

    public Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct) => inner.RunAsync(request, ct);
}
