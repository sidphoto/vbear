using VBear.Agents;
using VBear.Core.Bears;
using VBear.Core.Handoff;
using VBear.Core.Jobs;

namespace VBear.Host;

/// <summary>Moves the bear and tells the windows when the orchestrator starts, finishes or changes a job.</summary>
public sealed class BearWorkSink(BearRoster roster, StudioNotifier notifier, HandoffChoreographer walk) : IOrchestratorSink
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

    public Task WaitUntilBearCanWorkAsync(string bearId, CancellationToken ct) => walk.WaitUntilCanWorkAsync(bearId, ct);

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

    /// <summary>The job was accepted and is queued. Windows hear about it; nobody walks until the job reaches the front of the queue.</summary>
    public Task HandoffRequestedAsync(Job job, string fromBearId, string toBearId, CancellationToken ct) =>
        notifier.HandoffRequestedAsync(new HandoffRequested(job.Id, fromBearId, toBearId, job.UpdatedAt), ct);

    /// <summary>The job is at the front of the queue: the sender walks along the corridor to the receiver's desk.</summary>
    public Task<TimeSpan?> HandoffDepartedAsync(Job job, string fromBearId, string toBearId, CancellationToken ct) =>
        walk.DepartAsync(job.Id, fromBearId, toBearId, ct);

    /// <summary>The job arrived: the receiver says 「收到！」 and the sender walks home. The receiver starts working through <see cref="BearStartedAsync"/>.</summary>
    public Task HandoffArrivedAsync(Job job, string fromBearId, string toBearId, CancellationToken ct) =>
        walk.ArriveAsync(job.Id, fromBearId, toBearId, ct);

    public Task GuardBlockedAsync(Job job, string reason, GuardKind kind, CancellationToken ct) =>
        notifier.GuardBlockedAsync(new GuardBlocked(job.Id, reason, kind), ct);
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
