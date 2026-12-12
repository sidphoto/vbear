namespace VBear.Agents.Real;

/// <summary>
/// The gate in front of a real runner. It fails closed: the run is refused, with a reason, when the runner is not ready or when
/// there is no configured cost estimate above 0. The estimate it reports is the configured one, so the spend stop and the
/// approval gate still decide whether the run may start (the reservation mechanism of P4-a is unchanged).
/// </summary>
public sealed class RealModeRunner(IRealRunner inner, decimal? configuredEstimateNtd) : IAgentRunner
{
    public decimal? EstimateCostNtd(AgentRunRequest request) => configuredEstimateNtd;

    public string? RefuseReason(AgentRunRequest request)
    {
        // Every reason is reported, not only the first, so one fix is not followed by a surprise second refusal.
        var reasons = new List<string>();
        if (inner.NotReadyReason() is { } notReady) reasons.Add(notReady);
        if (configuredEstimateNtd is null)
            reasons.Add("沒有設定費用預估（Studio:Runners:EstimateNtd），不知道會花多少");
        else if (configuredEstimateNtd <= 0)
            reasons.Add("費用預估是 0，真實執行不可能不花錢，請填實際預估");
        return reasons.Count == 0 ? null : $"真實執行器不能執行：{string.Join("；", reasons)}。";
    }

    public Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct)
    {
        // Belt and braces: the orchestrator asks RefuseReason first, but nothing may reach the real runner around it.
        if (RefuseReason(request) is { } reason) throw new InvalidOperationException(reason);
        return inner.RunAsync(request, ct);
    }
}
