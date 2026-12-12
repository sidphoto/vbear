namespace VBear.Agents.Real;

/// <summary>What a dry run leaves in the job's folder: what would be done, and the promise that nothing was called.</summary>
public sealed record DryRunPlan(string Runner, string Summary, IReadOnlyList<string> Steps, string? NotReady, int ExternalCalls, bool Simulated, DateTimeOffset At);

/// <summary>
/// Writes <c>dry-run-plan.json</c> and nothing else: no tool is started, no network, no MCP call. Its cost is 0 because it does no work.
/// </summary>
public sealed class DryRunRunner(IRealRunner inner, TimeProvider clock) : IAgentRunner
{
    public const string PlanFileName = "dry-run-plan.json";

    public decimal? EstimateCostNtd(AgentRunRequest request) => 0m;

    public async Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct)
    {
        var plan = new DryRunPlan(inner.Title, "Dry-run：只列出會做什麼，沒有執行任何事，也沒有呼叫任何外部工具。",
            inner.DescribePlan(request), inner.NotReadyReason(), ExternalCalls: 0, Simulated: true, clock.GetUtcNow());
        await RunnerFiles.WriteJsonAsync(request, PlanFileName, plan, ct);
        return [new ProducedFile(PlanFileName)];
    }
}
