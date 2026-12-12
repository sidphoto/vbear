using VBear.Agents;
using VBear.Core.Bears;
using VBear.Core.Jobs;

namespace VBear.Host;

/// <summary>Moves the bear and tells the windows when the orchestrator starts, finishes or changes a job.</summary>
public sealed class BearWorkSink(BearRoster roster, StudioNotifier notifier) : IOrchestratorSink
{
    public async Task<bool> BearStartedAsync(string bearId, CancellationToken ct)
    {
        try
        {
            var current = roster.Summaries().FirstOrDefault(b => b.Id == bearId);
            if (current is null) return false;
            if (current.State == BearState.Working) return true;
            await notifier.BearStateChangedAsync(roster.Transition(bearId, BearState.Working), ct);
            return true;
        }
        catch (InvalidBearTransitionException)
        {
            return false;
        }
    }

    public async Task BearFinishedAsync(string bearId, bool success, CancellationToken ct)
    {
        try
        {
            var to = success ? BearState.WaitingReview : BearState.Idle;
            await notifier.BearStateChangedAsync(roster.Transition(bearId, to), ct);
        }
        catch (Exception ex) when (ex is InvalidBearTransitionException or KeyNotFoundException)
        {
            // Someone else already moved the bear (a hand switch in Development); nothing to correct.
        }
    }

    public Task JobChangedAsync(Job job, CancellationToken ct) => notifier.JobChangedAsync(JobView.From(job), ct);
}

/// <summary>Runs the orchestrator's queue for the life of the host.</summary>
public sealed class OrchestratorService(Orchestrator orchestrator, ILogger<OrchestratorService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        orchestrator.OnProblem = (message, ex) => log.LogWarning(ex, "{Message}", message);
        // Let the rest of the host finish starting before queued jobs from the last run begin.
        await Task.Yield();
        try
        {
            await orchestrator.RunAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "The job orchestrator stopped");
        }
    }
}
