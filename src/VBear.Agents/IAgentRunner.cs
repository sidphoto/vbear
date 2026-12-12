using VBear.Core.Jobs;

namespace VBear.Agents;

/// <summary>What a runner gets: where the upload is and the one folder it may write results into.</summary>
public sealed record AgentRunRequest(Job Job, string InputPath, string OutputDirectory);

/// <summary>A file the runner wrote into <see cref="AgentRunRequest.OutputDirectory"/>. The orchestrator checks it before it is registered.</summary>
public sealed record ProducedFile(string Name);

/// <summary>
/// Does the work for one kind of bear. P2-b only has <see cref="FakeEditorRunner"/>; the real Editkin runner replaces
/// it later without changing the orchestrator, the queue or the front end.
/// </summary>
public interface IAgentRunner
{
    Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct);
}
