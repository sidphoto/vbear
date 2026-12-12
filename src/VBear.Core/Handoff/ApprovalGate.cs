using System.Security.Cryptography;
using System.Text;
using VBear.Core.Jobs;

namespace VBear.Core.Handoff;

/// <summary>What the publish bear would send, as drafted by its runner. Phase 3 only drafts; nothing is sent.</summary>
public sealed record PublishDraft(IReadOnlyList<string> Platforms, DateTimeOffset SuggestedAtUtc, string CopySummary, bool Simulated = true);

/// <summary>The only thing an approved publish job writes. <see cref="Status"/> always says it was simulated.</summary>
public sealed record PublishPlan(
    IReadOnlyList<string> Platforms,
    DateTimeOffset ScheduledAtUtc,
    string CopySummary,
    string Status,
    bool Simulated,
    string ApprovedBy,
    DateTimeOffset ApprovedAtUtc,
    string ContentHash);

/// <summary>
/// The approval lock. A publish job waits in <see cref="JobStatus.AwaitingApproval"/> until a human posts the hash of
/// what they saw; if the content differs from that hash the lock stays shut. There is no auto-approve and no bulk approve.
/// </summary>
public static class ApprovalGate
{
    public const string ApprovedBy = "human";
    public const string DraftName = "publish-draft.json";
    public const string PlanName = "publish-plan.json";

    /// <summary>A plan that was approved and then taken back is kept under <c>publish-plan.revoked-&lt;time&gt;.json</c>, never deleted.</summary>
    public const string RevokedPlanPrefix = "publish-plan.revoked-";

    public static bool IsRevokedPlan(string artifactName) => artifactName.StartsWith(RevokedPlanPrefix, StringComparison.Ordinal);

    /// <summary>The words every window must use. Phase 3 never publishes anything, so it must never say it did.</summary>
    public const string SimulatedLabel = "已核准（模擬，未實際發布）";

    public const string AwaitingReason = "發布前需要你核准；系統不會自動核准。";

    /// <summary>
    /// A fingerprint of what the owner is asked to approve: the job, its holder, and every file it holds (name, size
    /// and, when known, the content hash). A change to any of them changes this value.
    /// </summary>
    public static string ContentHash(Job job)
    {
        var text = new StringBuilder("vbear-approval-v1\n");
        text.Append(job.Id).Append('\n').Append(job.Owner).Append('\n').Append(job.OriginalName).Append('\n');
        foreach (var a in job.Inherited.OrderBy(i => i.Artifact.Name, StringComparer.Ordinal))
            text.Append("in|").Append(a.FromBearId).Append('|').Append(a.Artifact.Name).Append('|').Append(a.Artifact.Bytes).Append('|').Append(a.Artifact.Sha256).Append('\n');
        foreach (var a in job.Artifacts.OrderBy(a => a.Name, StringComparer.Ordinal))
            text.Append("out|").Append(a.Name).Append('|').Append(a.Bytes).Append('|').Append(a.Sha256).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
    }

    /// <summary>True when <paramref name="presented"/> is the job's current hash. Compared in constant time.</summary>
    public static bool Matches(Job job, string? presented)
    {
        if (string.IsNullOrEmpty(presented)) return false;
        var expected = Encoding.ASCII.GetBytes(ContentHash(job));
        var given = Encoding.ASCII.GetBytes(presented.Trim().ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    public static PublishPlan Plan(PublishDraft draft, string contentHash, DateTimeOffset now) =>
        new(draft.Platforms, draft.SuggestedAtUtc, draft.CopySummary, SimulatedLabel, Simulated: true, ApprovedBy, now, contentHash);
}
