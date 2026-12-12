namespace VBear.Host;

/// <summary>
/// Settings under <c>Studio:Runners</c>. The default is <c>fake</c>: nothing real runs unless a person sets another mode.
/// Both values are read as text so an unreadable one can be reported instead of crashing start-up.
/// </summary>
public sealed class RunnerOptions
{
    /// <summary><c>fake</c> (default), <c>dryrun</c> (write a plan only, call nothing) or <c>real</c> (a real runner, only if it is ready and has a cost estimate).</summary>
    public string? Mode { get; set; }

    /// <summary>
    /// What a real run of this bear is expected to cost, in NT$ (<c>Studio:Runners:EstimateNtd:editor-bear=20</c>). Missing, unreadable or 0
    /// means the real runner refuses to run: a real run is never free and never of unknown cost.
    /// </summary>
    public Dictionary<string, string> EstimateNtd { get; set; } = [];
}
