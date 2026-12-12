using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using VBear.Core;
using VBear.Core.Handoff;
using VBear.Core.Jobs;

namespace VBear.Host.Tests;

/// <summary>P4-b: an approval can be taken back while the job still sits with the publish bear, and approved again.</summary>
public class RevokeApprovalTests
{
    private static readonly JsonSerializerOptions Json = StudioJson.Create();

    private static StudioFixture Fixture(string? home = null, string? assets = null) =>
        new(home: home, assetsRoot: assets, settings: new Dictionary<string, string?>
        {
            ["Studio:Jobs:FakeDelayMs"] = "0",
            ["Studio:Jobs:HandoffDelayMs"] = "0",
            ["Studio:Jobs:MaxUploadBytes"] = "50000000",
        });

    private static Task<HttpResponseMessage> Send(StudioFixture fx, string id, string action, object? body, string? origin = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/jobs/{id}/{action}")
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        if (origin is not null) request.Headers.Add("Origin", origin);
        return fx.Client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> Revoke(StudioFixture fx, string id, string? origin = null) =>
        Send(fx, id, "revoke", new { confirm = true }, origin);

    private static Task<HttpResponseMessage> Approve(StudioFixture fx, JobView held) =>
        Send(fx, held.Id, "approve", new { confirm = true, contentHash = held.ContentHash });

    private static Task<HttpResponseMessage> Deliver(StudioFixture fx, string id, string to) =>
        Send(fx, id, "deliver", new { toBearId = to });

    private static async Task<JobView> Get(StudioFixture fx, string id) =>
        (await fx.Client.GetFromJsonAsync<JobView>($"/api/jobs/{id}", Json))!;

    private static async Task<JobView> WaitFor(StudioFixture fx, string id, Func<JobView, bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var job = await Get(fx, id);
            if (condition(job)) return job;
            if (DateTime.UtcNow > until) throw new TimeoutException($"job stayed {job.Status} at {job.BearId}");
            await Task.Delay(20);
        }
    }

    private static string OutputDir(StudioFixture fx, string id) => Path.Combine(fx.Home, "jobs", id, "output");

    /// <summary>Editor bear → publish bear, waiting at the lock.</summary>
    private static async Task<JobView> AtTheLock(StudioFixture fx)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/jobs?bear=editor-bear&name=clip.mp4")
        {
            Content = new ByteArrayContent(JobStoreBytes.Mp4(200)),
        };
        var created = await StudioFixture.Read<JobView>(await fx.Client.SendAsync(request));
        await WaitFor(fx, created.Id, j => j.Status == JobStatus.WaitingReview);
        Assert.Equal(HttpStatusCode.Accepted, (await Deliver(fx, created.Id, "publish-bear")).StatusCode);
        return await WaitFor(fx, created.Id, j => j.Status == JobStatus.AwaitingApproval);
    }

    private static async Task<JobView> Approved(StudioFixture fx)
    {
        var held = await AtTheLock(fx);
        var response = await Approve(fx, held);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await StudioFixture.Read<JobView>(response);
    }

    private static Task<HttpResponseMessage> Edit(StudioFixture fx, string id, string text) =>
        fx.Client.PutAsJsonAsync($"/api/jobs/{id}/artifacts/{ApprovalGate.DraftName}",
            new { platforms = new[] { "instagram" }, suggestedAtUtc = DateTimeOffset.UtcNow.AddDays(3), copySummary = text });

    [Fact]
    public async Task Approve_then_revoke_then_edit_then_approve_again_needs_the_new_hash_and_keeps_the_old_plan_as_a_record()
    {
        using var fx = Fixture();
        var held = await AtTheLock(fx);
        var oldHash = held.ContentHash;
        var approved = await StudioFixture.Read<JobView>(await Approve(fx, held));
        var plan = Path.Combine(OutputDir(fx, held.Id), ApprovalGate.PlanName);
        var planText = File.ReadAllText(plan);

        var revoked = await Revoke(fx, held.Id);
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        var view = await StudioFixture.Read<JobView>(revoked);
        Assert.Equal((JobStatus.AwaitingApproval, "publish-bear"), (view.Status, view.BearId));
        Assert.Null(view.Approval);
        Assert.False(string.IsNullOrEmpty(view.ContentHash));
        Assert.NotEqual(oldHash, view.ContentHash);                       // new hash even with no edit

        // the approved plan was kept, under a new name, and the file list says so
        Assert.False(File.Exists(plan));
        var record = Assert.Single(view.Artifacts, a => ApprovalGate.IsRevokedPlan(a.Name));
        Assert.StartsWith("publish-plan.revoked-", record.Name);
        Assert.Equal(planText, File.ReadAllText(Path.Combine(OutputDir(fx, held.Id), record.Name)));
        Assert.DoesNotContain(view.Artifacts, a => a.Name == ApprovalGate.PlanName);
        Assert.Equal(["approved", "revoked"], view.Log.Select(l => l.Kind));
        Assert.Contains("收回", view.Log[^1].Detail);

        // the old hash (what was approved) opens nothing; the draft can be changed; the new hash approves again
        Assert.Equal(HttpStatusCode.Conflict, (await Send(fx, held.Id, "approve", new { confirm = true, contentHash = oldHash })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Edit(fx, held.Id, "收回後改過的文案")).StatusCode);
        var edited = await Get(fx, held.Id);
        Assert.NotEqual(view.ContentHash, edited.ContentHash);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(fx, held.Id, "approve", new { confirm = true, contentHash = view.ContentHash })).StatusCode);

        var again = await Approve(fx, edited);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var final = await StudioFixture.Read<JobView>(again);
        Assert.Equal(JobStatus.WaitingReview, final.Status);
        Assert.NotNull(final.Approval);
        Assert.Equal(["approved", "revoked", "approved"], final.Log.Select(l => l.Kind));
        var newPlan = JsonSerializer.Deserialize<PublishPlan>(File.ReadAllText(plan), Json)!;
        Assert.Equal("收回後改過的文案", newPlan.CopySummary);
        Assert.NotEqual(oldHash, newPlan.ContentHash);
        Assert.Contains(final.Artifacts, a => ApprovalGate.IsRevokedPlan(a.Name));   // the record stays for good
        Assert.Equal(approved.Approval!.Label, final.Approval!.Label);
    }

    [Fact]
    public async Task While_the_approval_is_taken_back_the_job_cannot_go_to_support_and_the_lock_must_be_opened_again()
    {
        using var fx = Fixture();
        var approved = await Approved(fx);
        Assert.Equal(HttpStatusCode.OK, (await Revoke(fx, approved.Id)).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await Deliver(fx, approved.Id, "support-bear")).StatusCode);
        var still = await Get(fx, approved.Id);
        Assert.Equal((JobStatus.AwaitingApproval, "publish-bear"), (still.Status, still.BearId));
        Assert.Single(still.History);                                      // only the editor → publish handoff

        // and a second revoke has nothing to take back
        Assert.Equal(HttpStatusCode.Conflict, (await Revoke(fx, approved.Id)).StatusCode);
        Assert.Equal(["approved", "revoked"], (await Get(fx, approved.Id)).Log.Select(l => l.Kind));
    }

    [Fact]
    public async Task A_job_that_was_never_approved_has_nothing_to_revoke()
    {
        using var fx = Fixture();
        var held = await AtTheLock(fx);
        Assert.Equal(HttpStatusCode.Conflict, (await Revoke(fx, held.Id)).StatusCode);
        Assert.Equal(JobStatus.AwaitingApproval, (await Get(fx, held.Id)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Revoke(fx, "job-ffffffffffff")).StatusCode);
    }

    [Fact]
    public async Task A_job_handed_to_support_or_archived_can_no_longer_be_revoked()
    {
        using var fx = Fixture();
        var approved = await Approved(fx);
        var planFile = Path.Combine(OutputDir(fx, approved.Id), ApprovalGate.PlanName);

        Assert.Equal(HttpStatusCode.Accepted, (await Deliver(fx, approved.Id, "support-bear")).StatusCode);
        await WaitFor(fx, approved.Id, j => j is { BearId: "support-bear", Status: JobStatus.WaitingReview });
        Assert.Equal(HttpStatusCode.Conflict, (await Revoke(fx, approved.Id)).StatusCode);

        Assert.Equal(HttpStatusCode.Accepted, (await Deliver(fx, approved.Id, "archive")).StatusCode);
        var closed = await Get(fx, approved.Id);
        Assert.Equal(JobStatus.Delivered, closed.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Revoke(fx, approved.Id)).StatusCode);

        Assert.True(File.Exists(planFile));                                // nothing was renamed
        Assert.DoesNotContain(Directory.GetFiles(OutputDir(fx, approved.Id)), f => Path.GetFileName(f).StartsWith("publish-plan.revoked-"));
        Assert.Equal(["approved"], (await Get(fx, approved.Id)).Log.Select(l => l.Kind));
    }

    [Fact]
    public async Task A_page_from_another_site_cannot_revoke_and_an_unconfirmed_request_changes_nothing()
    {
        using var fx = Fixture();
        var approved = await Approved(fx);
        Assert.Equal(HttpStatusCode.Forbidden, (await Revoke(fx, approved.Id, origin: "https://evil.example")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(fx, approved.Id, "revoke", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(fx, approved.Id, "revoke", new { confirm = false })).StatusCode);
        var still = await Get(fx, approved.Id);
        Assert.Equal(JobStatus.WaitingReview, still.Status);
        Assert.NotNull(still.Approval);
        Assert.True(File.Exists(Path.Combine(OutputDir(fx, approved.Id), ApprovalGate.PlanName)));
        Assert.Equal(["approved"], still.Log.Select(l => l.Kind));
        // our own page (a loopback Origin) is fine
        Assert.Equal(HttpStatusCode.OK, (await Revoke(fx, approved.Id, origin: "http://localhost:5173")).StatusCode);
    }

    [Fact]
    public async Task A_plan_file_that_changed_after_approval_is_not_renamed_and_the_revoke_is_refused()
    {
        using var fx = Fixture();
        var approved = await Approved(fx);
        var plan = Path.Combine(OutputDir(fx, approved.Id), ApprovalGate.PlanName);
        var text = File.ReadAllText(plan);
        File.WriteAllText(plan, text.Replace("true", "fals").PadRight(text.Length));  // same size, other content
        Assert.Equal(HttpStatusCode.Conflict, (await Revoke(fx, approved.Id)).StatusCode);
        Assert.True(File.Exists(plan));
        Assert.Equal(JobStatus.WaitingReview, (await Get(fx, approved.Id)).Status);
    }

    [Fact]
    public async Task Revoking_is_pushed_to_the_windows_as_a_job_change()
    {
        using var fx = Fixture();
        var approved = await Approved(fx);
        var seen = new List<JobView>();
        await using var hub = fx.Connect();
        hub.On<JobView>(StudioHub.JobChangedEvent, j => { lock (seen) seen.Add(j); });
        await hub.StartAsync();

        Assert.Equal(HttpStatusCode.OK, (await Revoke(fx, approved.Id)).StatusCode);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            lock (seen) if (seen.Any(j => j.Id == approved.Id && j.Status == JobStatus.AwaitingApproval && j.Approval is null && j.Log.Any(l => l.Kind == "revoked"))) break;
            if (DateTime.UtcNow > until) throw new TimeoutException("no JobChanged for the revoke");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task A_revoke_and_a_handoff_that_arrive_together_cannot_both_win()
    {
        using var fx = Fixture();
        var job = await Approved(fx);
        // One job, as many rounds as it takes: while the revoke wins the job is approved again and the race repeats;
        // once the handoff wins the job has left and the rounds stop. Every round must have exactly one winner.
        for (var round = 1; round <= 12; round++)
        {
            var gate = new TaskCompletionSource();
            var revoke = Task.Run(async () => { await gate.Task; return (await Revoke(fx, job.Id)).StatusCode; });
            var deliver = Task.Run(async () => { await gate.Task; return (await Deliver(fx, job.Id, "support-bear")).StatusCode; });
            gate.SetResult();
            var codes = (Revoke: await revoke, Deliver: await deliver);

            var revokeWon = codes is { Revoke: HttpStatusCode.OK, Deliver: HttpStatusCode.Conflict };
            var deliverWon = codes is { Revoke: HttpStatusCode.Conflict, Deliver: HttpStatusCode.Accepted };
            Assert.True(revokeWon ^ deliverWon, $"round {round}: exactly one may win, got {codes}");

            if (deliverWon)
            {
                var after = await WaitFor(fx, job.Id, j => j is { BearId: "support-bear", Status: JobStatus.WaitingReview });
                Assert.Equal(2, after.History.Count);
                Assert.True(File.Exists(Path.Combine(OutputDir(fx, job.Id), ApprovalGate.PlanName)));
                Assert.Equal(round - 1, after.Log.Count(l => l.Kind == "revoked"));   // earlier rounds' revokes only
                return;
            }
            var held = await Get(fx, job.Id);
            Assert.Equal((JobStatus.AwaitingApproval, "publish-bear"), (held.Status, held.BearId));
            Assert.Single(held.History);
            Assert.False(File.Exists(Path.Combine(OutputDir(fx, job.Id), ApprovalGate.PlanName)));
            Assert.Equal(HttpStatusCode.OK, (await Approve(fx, held)).StatusCode);
        }
    }

    [Fact]
    public async Task A_revoked_job_is_still_revoked_after_the_app_restarts_and_can_be_approved_again()
    {
        var home = StudioFixture.NewTemp("restart-revoke");
        string id, assets;
        using (var first = Fixture(home))
        {
            assets = first.AssetsRoot;
            var approved = await Approved(first);
            id = approved.Id;
            Assert.Equal(HttpStatusCode.OK, (await Revoke(first, id)).StatusCode);
        }
        using var second = Fixture(home, assets);
        await Task.Delay(150);
        var after = await Get(second, id);
        Assert.Equal(JobStatus.AwaitingApproval, after.Status);
        Assert.Null(after.Approval);
        Assert.Equal(["approved", "revoked"], after.Log.Select(l => l.Kind));
        Assert.Contains(after.Artifacts, a => ApprovalGate.IsRevokedPlan(a.Name));
        Assert.Equal(HttpStatusCode.OK, (await Approve(second, after)).StatusCode);
    }

    [Fact]
    public async Task A_plan_whose_hash_was_never_recorded_cannot_be_revoked_it_fails_closed()
    {
        var home = StudioFixture.NewTemp("revoke-nohash");
        string id, assets;
        using (var first = Fixture(home))
        {
            assets = first.AssetsRoot;
            id = (await Approved(first)).Id;
        }
        // simulate a job file that lost the plan's recorded hash
        var jobFile = Path.Combine(home, "jobs", id, "job.json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(jobFile))!;
        foreach (var a in node["artifacts"]!.AsArray().Where(a => (string?)a!["name"] == ApprovalGate.PlanName))
            a!.AsObject().Remove("sha256");
        File.WriteAllText(jobFile, node.ToJsonString());

        using var second = Fixture(home, assets);
        await Task.Delay(150);
        var plan = Path.Combine(OutputDir(second, id), ApprovalGate.PlanName);
        Assert.Equal(HttpStatusCode.Conflict, (await Revoke(second, id)).StatusCode);
        Assert.True(File.Exists(plan));
        Assert.Equal(JobStatus.WaitingReview, (await Get(second, id)).Status);
    }
}
