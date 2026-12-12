using System.Globalization;
using VBear.Agents;
using VBear.Agents.Real;

namespace VBear.Host;

/// <summary>One bear's line in the "which runner is this" answer.</summary>
public sealed record RunnerBearLine(string BearId, string Kind, string Note);

/// <summary>What the status bar shows about runners. <c>Mode</c> is fake / dryrun / real as configured.</summary>
public sealed record RunnerStatusReport(string Mode, string Label, bool RealEnabled, IReadOnlyList<RunnerBearLine> Bears, string? Problem);

/// <summary>
/// Chooses the runner for each bear from the setting. Fake is the default. A bear with no real runner (everything but the editor
/// bear so far) always keeps its fake runner and the status says so; nothing is silently upgraded.
/// </summary>
public sealed class RunnerSetup
{
    private readonly RunnerMode _mode;
    private readonly string? _problem;
    private readonly IReadOnlyDictionary<string, IRealRunner> _reals;
    private readonly IReadOnlyCollection<string> _fakeBears;

    public RunnerSetup(string? modeText, IReadOnlyDictionary<string, string> estimates, IReadOnlyDictionary<string, IAgentRunner> fakes,
        IReadOnlyDictionary<string, IRealRunner> reals, TimeProvider clock)
    {
        _mode = RunnerModes.Parse(modeText, out var problem);
        _reals = reals;
        _fakeBears = [.. fakes.Keys];
        var problems = new List<string>();
        if (problem is not null) problems.Add(problem);

        var runners = new Dictionary<string, IAgentRunner>(fakes);
        foreach (var (bearId, real) in reals)
        {
            switch (_mode)
            {
                case RunnerMode.DryRun:
                    runners[bearId] = new DryRunRunner(real, clock);
                    break;
                case RunnerMode.Real:
                    decimal? estimate = null;
                    if (estimates.TryGetValue(bearId, out var text))
                    {
                        if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)) estimate = parsed;
                        else problems.Add($"Studio:Runners:EstimateNtd:{bearId} 的值看不懂，當作沒有設定。");
                    }
                    runners[bearId] = new RealModeRunner(real, estimate);
                    break;
            }
        }
        Runners = runners;
        _problem = problems.Count == 0 ? null : string.Join(" ", problems);
    }

    /// <summary>The runner for each bear id. The fake ones are the caller's own objects, so their wrappers (demo estimates) stay theirs.</summary>
    public IReadOnlyDictionary<string, IAgentRunner> Runners { get; }

    public RunnerMode Mode => _mode;

    public RunnerStatusReport Report()
    {
        var lines = new List<RunnerBearLine>();
        foreach (var bearId in _fakeBears.Order(StringComparer.Ordinal))
        {
            if (_reals.TryGetValue(bearId, out var real))
            {
                lines.Add(_mode switch
                {
                    RunnerMode.DryRun => new RunnerBearLine(bearId, "dryrun", "只寫計畫檔，不呼叫外部。"),
                    RunnerMode.Real => new RunnerBearLine(bearId, "real", real.NotReadyReason() is { } why ? $"會拒絕執行：{why}" : "可執行（仍須花費停損與核准）。"),
                    _ => new RunnerBearLine(bearId, "fake", "假執行器，不花錢。"),
                });
            }
            else
            {
                lines.Add(new RunnerBearLine(bearId, "fake", _mode == RunnerMode.Fake ? "假執行器，不花錢。" : "這隻熊還沒有真實執行器，維持假執行器。"));
            }
        }
        var label = _mode switch
        {
            RunnerMode.DryRun => "真實執行器：dry-run（只產生計畫，不呼叫外部）",
            RunnerMode.Real => lines.Any(l => l.Kind == "real" && !l.Note.StartsWith("會拒絕", StringComparison.Ordinal))
                ? "真實執行器：啟用" : "真實執行器：已設為真實，但目前全部拒絕執行",
            _ => "真實執行器：停用",
        };
        var modeName = _mode switch { RunnerMode.DryRun => "dryrun", RunnerMode.Real => "real", _ => "fake" };
        return new RunnerStatusReport(modeName, label, _mode == RunnerMode.Real, lines, _problem);
    }
}
