namespace VBear.Agents.Real;

/// <summary>Which kind of runner a bear gets. Only <see cref="Fake"/> is the default; nothing real runs unless a person sets it.</summary>
public enum RunnerMode
{
    /// <summary>Every bear uses its fake runner: no AI, no network, no cost.</summary>
    Fake,
    /// <summary>A real runner is only asked what it would do; the plan is written into the job's folder and nothing is called.</summary>
    DryRun,
    /// <summary>A real runner may run, but only after it is ready, has a non-zero cost estimate, and the spend stop and approval gate say yes.</summary>
    Real,
}

public static class RunnerModes
{
    /// <summary>Reads the setting text. Empty means the default (fake). Anything unknown also means fake, and says so in <paramref name="problem"/>.</summary>
    public static RunnerMode Parse(string? text, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(text)) return RunnerMode.Fake;
        switch (text.Trim().ToLowerInvariant())
        {
            case "fake": return RunnerMode.Fake;
            case "dryrun" or "dry-run" or "dry_run": return RunnerMode.DryRun;
            case "real": return RunnerMode.Real;
            default:
                problem = "Studio:Runners:Mode 的值看不懂，已改用假執行器（fake）。可用值：fake、dryrun、real。";
                return RunnerMode.Fake;
        }
    }
}
