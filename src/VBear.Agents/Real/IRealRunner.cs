namespace VBear.Agents.Real;

/// <summary>
/// A runner that would do real work through an outside tool. It never runs by itself: <see cref="RealModeRunner"/> gates it,
/// and <see cref="DryRunRunner"/> only reads <see cref="DescribePlan"/>.
/// </summary>
public interface IRealRunner : IAgentRunner
{
    /// <summary>What kind of work this is, for the dry-run plan file (a short zh-TW label).</summary>
    string Title { get; }

    /// <summary>Why this runner cannot run on this computer right now (a tool is missing, the flow is not built yet). Null when it can.</summary>
    string? NotReadyReason();

    /// <summary>The steps this runner would take for the request, in plain zh-TW. Must not call anything outside this process.</summary>
    IReadOnlyList<string> DescribePlan(AgentRunRequest request);
}
