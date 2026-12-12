using VBear.Core.Studio;

namespace VBear.Core.Bears;

/// <summary>How long a bear stays idle before it wanders off, and how long it rests at an anchor.</summary>
public sealed record BehaviorOptions
{
    /// <summary>Walking speed in grid cells per second. The front end animates with the same number (walk.ts).</summary>
    public const double WalkCellsPerSecond = 3.0;

    public TimeSpan IdleBeforeWander { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan AnchorDwell { get; init; } = TimeSpan.FromSeconds(20);
}

/// <summary>
/// Idle behaviour of the bears. Call <see cref="Tick"/> now and then (the time comes from a <see cref="TimeProvider"/>,
/// so tests move it by hand). A bear that has been idle for <see cref="BehaviorOptions.IdleBeforeWander"/> picks an
/// anchor, walks there along the shortest route of the waypoint graph, rests, and walks back to its desk. Each step
/// is a normal state change. A plan is dropped the moment something else changes the bear (for example work arrives).
/// </summary>
public sealed class BearBehaviorEngine(BearRoster roster, TimeProvider clock, BehaviorOptions? options = null)
{
    private enum Phase { Walking, Dwelling, Returning }

    private sealed record Plan(Phase Phase, BearState State, DateTimeOffset Since, DateTimeOffset DueAt, string AnchorId);

    private readonly object _gate = new();
    private readonly BehaviorOptions _options = options ?? new BehaviorOptions();
    private readonly Dictionary<string, Plan> _plans = [];
    private readonly Dictionary<string, DateTimeOffset> _retryAt = [];
    private readonly Dictionary<string, DateTimeOffset> _lastVisit = [];
    private WaypointGraph? _graph;
    private long _graphRevision = -1;

    public static TimeSpan WalkTime(GraphPath path) => TimeSpan.FromSeconds(path.Length / BehaviorOptions.WalkCellsPerSecond);

    /// <summary>Advances every bear's plan and returns the state changes that happened (already applied to the roster).</summary>
    public IReadOnlyList<BearStateChanged> Tick(StudioLayout layout)
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            if (_graph is null || _graphRevision != layout.Revision)
            {
                _graph = new WaypointGraph(layout.Waypoints);
                _graphRevision = layout.Revision;
            }

            var changes = new List<BearStateChanged>();
            foreach (var bear in roster.Summaries())
            {
                if (_plans.TryGetValue(bear.Id, out var plan0) && (plan0.State != bear.State || plan0.Since != bear.StateSince))
                    _plans.Remove(bear.Id);

                if (!_plans.TryGetValue(bear.Id, out var plan))
                {
                    if (bear.State == BearState.Idle && now - bear.StateSince >= _options.IdleBeforeWander
                        && (!_retryAt.TryGetValue(bear.Id, out var retry) || now >= retry))
                        StartWander(layout, bear, now, changes);
                    continue;
                }
                if (now < plan.DueAt) continue;
                Advance(layout, bear, plan, now, changes);
            }
            return changes;
        }
    }

    private void StartWander(StudioLayout layout, BearSummary bear, DateTimeOffset now, List<BearStateChanged> changes)
    {
        var from = WaypointGraphBuilder.DeskNodeId(bear.Id);
        var taken = _plans.Values.Where(p => p.Phase != Phase.Returning).Select(p => p.AnchorId).ToHashSet(StringComparer.Ordinal);

        var choice = layout.Objects
            .Where(o => o.Kind == ObjectKind.InteractiveAnchor
                        && o.Behavior is AnchorBehavior.Coffee or AnchorBehavior.Charge or AnchorBehavior.Lounge
                        && !taken.Contains(o.Id))
            .Select(o => (Anchor: o, Route: _graph!.ShortestPath(from, WaypointGraphBuilder.AnchorNodeId(o.Id))))
            .Where(c => c.Route is not null)
            .OrderBy(c => _lastVisit.GetValueOrDefault(c.Anchor.Id, DateTimeOffset.MinValue))
            .ThenBy(c => c.Route!.Length)
            .ThenBy(c => c.Anchor.Id, StringComparer.Ordinal)
            .Select(c => ((StudioObject Anchor, GraphPath Route)?)(c.Anchor, c.Route!))
            .FirstOrDefault();

        if (choice is null)
        {
            _retryAt[bear.Id] = now + _options.IdleBeforeWander;   // nothing to walk to; look again later
            return;
        }

        var (anchor, route) = choice.Value;
        var change = roster.TryTransitionIf(bear.Id, BearState.Idle, bear.StateSince, BearState.WalkingToAnchor, anchor.Id, route.Ids);
        if (change is null) return;
        _lastVisit[anchor.Id] = now;
        _plans[bear.Id] = new Plan(Phase.Walking, change.State, change.UtcTime, now + WalkTime(route), anchor.Id);
        changes.Add(change);
    }

    private void Advance(StudioLayout layout, BearSummary bear, Plan plan, DateTimeOffset now, List<BearStateChanged> changes)
    {
        _plans.Remove(bear.Id);
        switch (plan.Phase)
        {
            case Phase.Walking:
            {
                var change = roster.TryTransitionIf(bear.Id, plan.State, plan.Since, BearState.AtAnchor, plan.AnchorId);
                if (change is null) return;
                _plans[bear.Id] = new Plan(Phase.Dwelling, change.State, change.UtcTime, now + _options.AnchorDwell, plan.AnchorId);
                changes.Add(change);
                break;
            }
            case Phase.Dwelling:
            {
                var desk = layout.Objects.FirstOrDefault(o => o.Kind == ObjectKind.Workstation && o.AssignedBotId == bear.Id);
                var route = _graph!.ShortestPath(
                    WaypointGraphBuilder.AnchorNodeId(plan.AnchorId), WaypointGraphBuilder.DeskNodeId(bear.Id));
                if (desk is null || route is null)
                {
                    // No way home on the graph: just stand up again where the bear is.
                    var idle = roster.TryTransitionIf(bear.Id, plan.State, plan.Since, BearState.Idle);
                    if (idle is not null) changes.Add(idle);
                    return;
                }
                var change = roster.TryTransitionIf(
                    bear.Id, plan.State, plan.Since, BearState.WalkingToAnchor, desk.Id, route.Ids);
                if (change is null) return;
                _plans[bear.Id] = new Plan(Phase.Returning, change.State, change.UtcTime, now + WalkTime(route), desk.Id);
                changes.Add(change);
                break;
            }
            case Phase.Returning:
            {
                var change = roster.TryTransitionIf(bear.Id, plan.State, plan.Since, BearState.Idle);
                if (change is not null) changes.Add(change);
                break;
            }
        }
    }
}
