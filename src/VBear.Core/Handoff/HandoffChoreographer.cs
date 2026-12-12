using VBear.Core.Bears;
using VBear.Core.Studio;

namespace VBear.Core.Handoff;

/// <summary>Where the choreographer's output goes (the host turns these into SignalR pushes).</summary>
public interface IHandoffEvents
{
    Task BearChangedAsync(BearStateChanged change, CancellationToken ct);
    Task AcknowledgedAsync(HandoffAcknowledged ack, CancellationToken ct);
}

/// <summary>A handoff gave up waiting: a bear stayed busy for longer than <see cref="HandoffChoreographer.MaxBusyWait"/>. The message is for people.</summary>
public sealed class HandoffBusyException(string bearId)
    : InvalidOperationException($"交接等了超過 {(int)HandoffChoreographer.MaxBusyWait.TotalSeconds} 秒，{bearId} 還在忙，這次交接沒有送出。")
{
    public string BearId { get; } = bearId;
}

/// <summary>
/// The walk of a handoff, from the sender's desk to the receiver's desk and back. It owns no job logic: the orchestrator
/// says "depart" when a job reaches the front of its queue and "arrive" when the walk time has passed, and this class
/// moves the two bears through the state table and tells the windows.
/// <list type="number">
/// <item><see cref="DepartAsync"/>: waits until the sender and the receiver are free (a bear that is working, mid-handoff
/// or walking home is never interrupted; the job simply waits, first come first served), sends an idle bear that was
/// wandering back to its desk, then the sender goes <c>WalkingHandoff</c> along the shortest route of the waypoint graph
/// from its desk to the receiver's desk.</item>
/// <item><see cref="ArriveAsync"/>: the receiver answers <see cref="HandoffAcknowledged"/>, and the sender walks home
/// (<c>WalkingToAnchor</c> to its own desk). When the walk home is over it is <c>WaitingReview</c> if it still holds other
/// finished work and <c>Idle</c> otherwise. The walk home runs on its own timer, so the receiver starts working at once.</item>
/// </list>
/// All waiting uses the <see cref="TimeProvider"/>, so tests move time by hand.
/// </summary>
public sealed class HandoffChoreographer : IAsyncDisposable
{
    /// <summary>How long a receiver shows 「收到！」. The front end hides the bubble after the same time.</summary>
    public const int AckMs = 2000;

    /// <summary>How often a bear that is busy (working) is looked at again.</summary>
    public static readonly TimeSpan BusyPoll = TimeSpan.FromMilliseconds(250);

    /// <summary>The longest a handoff waits for a busy bear; after that <see cref="DepartAsync"/> throws <see cref="HandoffBusyException"/> and the job fails.</summary>
    public static readonly TimeSpan MaxBusyWait = TimeSpan.FromSeconds(60);

    private sealed record Trip(string SenderDeskId, IReadOnlyList<string> Path, double Length);

    private readonly BearRoster _roster;
    private readonly Func<StudioLayout> _layout;
    private readonly TimeProvider _clock;
    private readonly IHandoffEvents _events;
    private readonly Func<string, bool> _holdsOtherWork;
    private readonly Action<string, Exception?>? _onProblem;
    private readonly CancellationTokenSource _stopping = new();
    private readonly object _gate = new();
    private readonly SemaphoreSlim _departGate = new(1, 1);
    // Keyed by job: several handoffs may be under way at once (P4-a), and one that never walked must not take another's trip.
    private readonly Dictionary<string, Trip> _trips = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task> _returns = new(StringComparer.Ordinal);
    private WaypointGraph? _graph;
    private long _graphRevision = -1;

    /// <param name="holdsOtherWork">True if the bear still holds finished work that waits for a human (then it sits down again instead of standing idle).</param>
    public HandoffChoreographer(
        BearRoster roster, Func<StudioLayout> layout, TimeProvider clock, IHandoffEvents events,
        Func<string, bool>? holdsOtherWork = null, Action<string, Exception?>? onProblem = null)
    {
        _roster = roster;
        _layout = layout;
        _clock = clock;
        _events = events;
        _holdsOtherWork = holdsOtherWork ?? (_ => false);
        _onProblem = onProblem;
    }

    /// <summary>Bears that are walking home after a handoff right now.</summary>
    public bool IsReturning(string bearId)
    {
        lock (_gate) return _returns.ContainsKey(bearId);
    }

    /// <summary>
    /// Starts the sender's walk. Returns how long it takes, or null if there is nothing to walk (the sender or the
    /// receiver has no desk or no route between them, or the sender is in a state that cannot walk). Throws
    /// <see cref="HandoffBusyException"/> when a bear stays busy for longer than <see cref="MaxBusyWait"/>: nobody is moved.
    /// </summary>
    public async Task<TimeSpan?> DepartAsync(string jobId, string fromBearId, string toBearId, CancellationToken ct)
    {
        var layout = _layout();
        var senderDesk = DeskOf(layout, fromBearId);
        var receiverDesk = DeskOf(layout, toBearId);
        if (senderDesk is null || receiverDesk is null) return null;
        var route = GraphFor(layout).ShortestPath(
            WaypointGraphBuilder.DeskNodeId(fromBearId), WaypointGraphBuilder.DeskNodeId(toBearId));
        if (route is null) return null;

        // Several lanes may depart at the same moment (P4-a). Waiting happens outside the gate; the check and the move do
        // not, so two jobs can never both take the same sender.
        var deadline = _clock.GetUtcNow() + MaxBusyWait;
        while (true)
        {
            if (!await WaitUntilFreeAsync(toBearId, waitForWork: true, deadline, ct)) throw new HandoffBusyException(toBearId);
            // A sender that is working on another job cannot walk: the job simply arrives, the sender is not interrupted.
            if (!await WaitUntilFreeAsync(fromBearId, waitForWork: false, deadline, ct)) throw new HandoffBusyException(fromBearId);

            await _departGate.WaitAsync(ct);
            try
            {
                if (IsBusy(toBearId, waitForWork: true) || IsBusy(fromBearId, waitForWork: false)) continue; // someone else got there first

                // A bear that was sent off to the coffee machine is called back: its wander is dropped (the behaviour engine
                // sees the state change and forgets its plan).
                await CancelWanderAsync(toBearId, ct);
                await CancelWanderAsync(fromBearId, ct);

                var sender = _roster.Summaries().FirstOrDefault(b => b.Id == fromBearId);
                if (sender is null || sender.State is not (BearState.WaitingReview or BearState.Idle)) return null;
                var change = _roster.TryTransitionIf(
                    fromBearId, sender.State, sender.StateSince, BearState.WalkingHandoff, receiverDesk.Id, route.Ids);
                if (change is null) return null;

                lock (_gate) _trips[jobId] = new Trip(senderDesk.Id, route.Ids, route.Length);
                await PublishAsync(change, ct);
                return BearBehaviorEngine.WalkTime(route);
            }
            finally
            {
                _departGate.Release();
            }
        }
    }

    /// <summary>
    /// The job is at the receiver's desk. The receiver says 「收到！」 (not for an archive) and the sender is sent home or,
    /// when it never walked, simply released.
    /// </summary>
    public async Task ArriveAsync(string jobId, string fromBearId, string toBearId, CancellationToken ct)
    {
        if (toBearId != HandoffGraph.Archive)
            await PublishAckAsync(new HandoffAcknowledged(jobId, fromBearId, toBearId, _clock.GetUtcNow(), AckMs), ct);

        Trip? trip;
        lock (_gate)
        {
            _trips.Remove(jobId, out trip);
        }
        var sender = _roster.Summaries().FirstOrDefault(b => b.Id == fromBearId);
        if (sender is null) return;

        if (trip is not null && sender.State == BearState.WalkingHandoff)
        {
            var home = trip.Path.Reverse().ToList();
            var change = _roster.TryTransitionIf(
                fromBearId, BearState.WalkingHandoff, sender.StateSince, BearState.WalkingToAnchor, trip.SenderDeskId, home);
            if (change is null) return;
            await PublishAsync(change, ct);
            StartReturn(fromBearId, change, BearBehaviorEngine.WalkTime(new GraphPath(home, trip.Length)));
            return;
        }

        // The sender did not walk (no route, or an archive): it is free as soon as the job has gone.
        if (sender.State == BearState.WaitingReview && !_holdsOtherWork(fromBearId))
        {
            var idle = _roster.TryTransitionIf(fromBearId, BearState.WaitingReview, sender.StateSince, BearState.Idle);
            if (idle is not null) await PublishAsync(idle, ct);
        }
    }

    /// <summary>Completes when every walk home that is under way has ended. For tests and for a clean shutdown.</summary>
    public Task WhenIdleAsync()
    {
        Task[] pending;
        lock (_gate) pending = [.. _returns.Values];
        return Task.WhenAll(pending);
    }

    /// <summary>Waits out the walk home on the clock, then sits the sender down or lets it stand idle.</summary>
    private void StartReturn(string bearId, BearStateChanged walking, TimeSpan walkHome)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _returns[bearId] = finished.Task;
        // The timer is armed here, before the background task starts, so that "the bear is walking home" and "the walk-home
        // timer exists" become true together: a caller (or a test moving a manual clock) that sees the bear returning can
        // never move time past a timer that is not there yet.
        var timer = walkHome > TimeSpan.Zero ? Task.Delay(walkHome, _clock, _stopping.Token) : Task.CompletedTask;
        _ = Task.Run(async () =>
        {
            try
            {
                await timer;
                var next = _holdsOtherWork(bearId) ? BearState.WaitingReview : BearState.Idle;
                // Only if nothing else moved the bear meanwhile (for example a new job sent it to work).
                var change = _roster.TryTransitionIf(bearId, BearState.WalkingToAnchor, walking.UtcTime, next);
                if (change is not null) await _events.BearChangedAsync(change, _stopping.Token);
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _onProblem?.Invoke($"bear {bearId}: walking home after a handoff failed", ex);
            }
            finally
            {
                lock (_gate) _returns.Remove(bearId);
                finished.SetResult();
            }
        });
    }

    /// <summary>
    /// A bear is busy while it is walking a handoff or walking home from one, and (when <paramref name="waitForWork"/>) while it is working.
    /// A sender passes <c>false</c>: working is not a reason to wait for it, only not to walk it.
    /// </summary>
    private bool IsBusy(string bearId, bool waitForWork)
    {
        lock (_gate)
        {
            if (_returns.ContainsKey(bearId)) return true;
        }
        var state = _roster.Summaries().FirstOrDefault(b => b.Id == bearId)?.State;
        return state == BearState.WalkingHandoff || (waitForWork && state == BearState.Working);
    }

    /// <summary>
    /// Waits until the bear is not mid-handoff (<c>WalkingHandoff</c>), the only walking state from which it cannot start work.
    /// A bear walking home may start at once. Throws <see cref="HandoffBusyException"/> after <see cref="MaxBusyWait"/>.
    /// </summary>
    public async Task WaitUntilCanWorkAsync(string bearId, CancellationToken ct)
    {
        var deadline = _clock.GetUtcNow() + MaxBusyWait;
        while (_roster.Summaries().FirstOrDefault(b => b.Id == bearId)?.State == BearState.WalkingHandoff)
        {
            if (_clock.GetUtcNow() >= deadline) throw new HandoffBusyException(bearId);
            await Task.Delay(BusyPoll, _clock, ct);
        }
    }

    private async Task<bool> WaitUntilFreeAsync(string bearId, bool waitForWork, DateTimeOffset deadline, CancellationToken ct)
    {
        while (_clock.GetUtcNow() < deadline)
        {
            Task? returning;
            lock (_gate) _returns.TryGetValue(bearId, out returning);
            if (returning is not null)
            {
                await returning.WaitAsync(ct);
                continue;
            }
            if (!IsBusy(bearId, waitForWork)) return true;
            await Task.Delay(BusyPoll, _clock, ct);
        }
        return false;
    }

    private async Task CancelWanderAsync(string bearId, CancellationToken ct)
    {
        var bear = _roster.Summaries().FirstOrDefault(b => b.Id == bearId);
        if (bear is null || bear.State is not (BearState.WalkingToAnchor or BearState.AtAnchor) || IsReturning(bearId)) return;
        var change = _roster.TryTransitionIf(bearId, bear.State, bear.StateSince, BearState.Idle);
        if (change is not null) await PublishAsync(change, ct);
    }

    private async Task PublishAsync(BearStateChanged change, CancellationToken ct)
    {
        try { await _events.BearChangedAsync(change, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { _onProblem?.Invoke($"bear {change.BearId}: could not tell the windows", ex); }
    }

    private async Task PublishAckAsync(HandoffAcknowledged ack, CancellationToken ct)
    {
        try { await _events.AcknowledgedAsync(ack, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { _onProblem?.Invoke($"job {ack.JobId}: could not tell the windows", ex); }
    }

    private static StudioObject? DeskOf(StudioLayout layout, string bearId) =>
        layout.Objects.FirstOrDefault(o => o.Kind == ObjectKind.Workstation && o.AssignedBotId == bearId);

    private WaypointGraph GraphFor(StudioLayout layout)
    {
        lock (_gate)
        {
            if (_graph is null || _graphRevision != layout.Revision)
            {
                _graph = new WaypointGraph(layout.Waypoints);
                _graphRevision = layout.Revision;
            }
            return _graph;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        try { await WhenIdleAsync(); } catch { /* shutting down */ }
        _stopping.Dispose();
        _departGate.Dispose();
    }
}
