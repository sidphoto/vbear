using VBear.Core.Jobs;

namespace VBear.Agents;

/// <summary>A file an earlier bear made, as the next runner can read it: where it is and who made it.</summary>
public sealed record UpstreamFile(string Name, string Path, string FromBearId);

/// <summary>What a runner gets: where the upload is, the files of earlier bears, and the one folder it may write results into.</summary>
public sealed record AgentRunRequest(Job Job, string InputPath, string OutputDirectory, IReadOnlyList<UpstreamFile>? Upstream = null)
{
    public IReadOnlyList<UpstreamFile> Files => Upstream ?? [];
}

/// <summary>A file the runner wrote into <see cref="AgentRunRequest.OutputDirectory"/>. The orchestrator checks it before it is registered.</summary>
public sealed record ProducedFile(string Name);

/// <summary>
/// Does the work for one kind of bear. Every runner so far is a fake; the real Editkin runner replaces
/// <see cref="FakeEditorRunner"/> later without changing the orchestrator, the queue or the front end.
/// </summary>
public interface IAgentRunner
{
    /// <summary>
    /// What this run is expected to cost, in NT$. Asked before <see cref="RunAsync"/>; the spend stop blocks the run
    /// when the answer is null (unknown) or more than the daily cap allows. A runner must answer for itself: there is no default.
    /// </summary>
    decimal? EstimateCostNtd(AgentRunRequest request);

    /// <summary>
    /// A reason this runner will not run this request at all, asked before the cost estimate. Null (the default) means "no objection".
    /// A real runner that is not ready, or has no usable cost estimate, answers here: the job is Blocked with this sentence, nothing is
    /// reserved against the daily cap and nothing is started. A throw counts as a refusal ("unknown is a no").
    /// </summary>
    string? RefuseReason(AgentRunRequest request) => null;

    Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct);
}
