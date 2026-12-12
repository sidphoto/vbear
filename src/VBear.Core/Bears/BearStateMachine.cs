namespace VBear.Core.Bears;

public sealed class InvalidBearTransitionException(string bearId, BearState from, BearState to)
    : InvalidOperationException($"熊 {bearId} 不能從 {from} 直接變成 {to}。")
{
    public string BearId { get; } = bearId;
    public BearState From { get; } = from;
    public BearState To { get; } = to;
}

/// <summary>
/// Pushed to every client when a bear changes state. <see cref="FromState"/> is null for the first report
/// (boot or a new client connecting). <see cref="AnchorId"/> and <see cref="Path"/> (waypoint ids) are set for
/// the walking states.
/// </summary>
public sealed record BearStateChanged(
    string BearId,
    BearState State,
    BearState? FromState,
    string? AnchorId,
    IReadOnlyList<string>? Path,
    DateTimeOffset UtcTime);

/// <summary>One bear's state with an explicit transition table; illegal moves throw. Time comes from a <see cref="TimeProvider"/>.</summary>
public sealed class BearStateMachine
{
    private static readonly IReadOnlyDictionary<BearState, BearState[]> Allowed = new Dictionary<BearState, BearState[]>
    {
        [BearState.Idle] = [BearState.Working, BearState.WalkingToAnchor, BearState.WalkingHandoff],
        [BearState.Working] = [BearState.WaitingReview, BearState.Idle],
        [BearState.WaitingReview] = [BearState.WalkingHandoff, BearState.Working, BearState.Idle],
        [BearState.WalkingHandoff] = [BearState.Idle, BearState.WalkingToAnchor],
        [BearState.WalkingToAnchor] = [BearState.AtAnchor, BearState.Idle, BearState.Working, BearState.WaitingReview],
        [BearState.AtAnchor] = [BearState.Idle, BearState.Working, BearState.WalkingToAnchor],
    };

    private readonly TimeProvider _clock;

    public BearStateMachine(string bearId, TimeProvider? clock = null)
    {
        BearId = bearId;
        _clock = clock ?? TimeProvider.System;
        State = BearState.Idle;
        Since = _clock.GetUtcNow();
    }

    public string BearId { get; }
    public BearState State { get; private set; }
    public DateTimeOffset Since { get; private set; }

    /// <summary>For the walking states (and AtAnchor): the target object or bear, and the waypoint route. Otherwise null.</summary>
    public string? AnchorId { get; private set; }
    public IReadOnlyList<string>? Path { get; private set; }

    public static bool CanTransition(BearState from, BearState to) => Allowed[from].Contains(to);

    public static IReadOnlyList<BearState> NextStates(BearState from) => Allowed[from];

    /// <summary>
    /// The first report for this bear: current state and, mid-walk, where it is going, so a window that connects
    /// part-way through a walk can place the bear on its route instead of at its desk.
    /// </summary>
    public BearStateChanged Snapshot() => new(BearId, State, null, AnchorId, Path, Since);

    public BearStateChanged Transition(BearState to, string? anchorId = null, IReadOnlyList<string>? path = null)
    {
        if (!CanTransition(State, to)) throw new InvalidBearTransitionException(BearId, State, to);
        var from = State;
        State = to;
        Since = _clock.GetUtcNow();
        var walking = to is BearState.WalkingToAnchor or BearState.WalkingHandoff or BearState.AtAnchor;
        AnchorId = walking ? anchorId : null;
        Path = walking && path is not null ? [.. path] : null;
        return new BearStateChanged(BearId, to, from, AnchorId, Path, Since);
    }
}

/// <summary>All bears' machines, safe to use from several requests at once.</summary>
public sealed class BearRoster
{
    private readonly object _gate = new();
    private readonly Dictionary<string, BearStateMachine> _machines;

    public BearRoster(TimeProvider? clock = null)
    {
        _machines = BearCatalog.All.ToDictionary(b => b.Id, b => new BearStateMachine(b.Id, clock));
    }

    public IReadOnlyList<BearStateChanged> Snapshots()
    {
        lock (_gate) return [.. BearCatalog.All.Select(b => _machines[b.Id].Snapshot())];
    }

    public IReadOnlyList<BearSummary> Summaries()
    {
        lock (_gate)
            return [.. BearCatalog.All.Select(b =>
            {
                var m = _machines[b.Id];
                return new BearSummary(b.Id, b.Name, b.VColor, b.SittingAssetId, b.StandingAssetId, m.State, m.Since, m.AnchorId, m.Path);
            })];
    }

    /// <summary>
    /// Moves a bear only if it is still in the state it was in when the caller looked (same state, same start time).
    /// Returns null when something else changed it in between, or when the move is not allowed.
    /// </summary>
    public BearStateChanged? TryTransitionIf(
        string bearId, BearState expected, DateTimeOffset expectedSince, BearState to,
        string? anchorId = null, IReadOnlyList<string>? path = null)
    {
        lock (_gate)
        {
            if (!_machines.TryGetValue(bearId, out var m)) return null;
            if (m.State != expected || m.Since != expectedSince || !BearStateMachine.CanTransition(m.State, to)) return null;
            return m.Transition(to, anchorId, path);
        }
    }

    /// <summary>Throws <see cref="KeyNotFoundException"/> for an unknown bear and <see cref="InvalidBearTransitionException"/> for an illegal move.</summary>
    public BearStateChanged Transition(string bearId, BearState to, string? anchorId = null, IReadOnlyList<string>? path = null)
    {
        lock (_gate)
        {
            if (!_machines.TryGetValue(bearId, out var machine)) throw new KeyNotFoundException($"找不到熊 {bearId}。");
            return machine.Transition(to, anchorId, path);
        }
    }
}

/// <summary>What <c>GET /api/studio/bears</c> returns for one bear.</summary>
public sealed record BearSummary(
    string Id,
    string Name,
    string VColor,
    string SittingAssetId,
    string StandingAssetId,
    BearState State,
    DateTimeOffset StateSince,
    string? AnchorId = null,
    IReadOnlyList<string>? Path = null);
