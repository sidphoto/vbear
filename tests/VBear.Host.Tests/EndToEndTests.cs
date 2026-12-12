using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using VBear.Agents;
using VBear.Core;
using VBear.Core.Bears;
using VBear.Core.Handoff;
using VBear.Core.Jobs;
using VBear.Core.Studio;
using VBear.Data.Guard;
using VBear.Data.Jobs;

namespace VBear.Host.Tests;

/// <summary>
/// P3-d: the whole media pipeline through the real HTTP API and a real SignalR client, with the fake runners:
/// upload → editor bear → design bear → publish bear → stop at the approval lock → human approval → support bear → archive,
/// and the spend stop end to end. Nothing here touches the network, an AI or the user's own files.
/// </summary>
public class EndToEndTests
{
    private static readonly JsonSerializerOptions Json = StudioJson.Create();

    private static StudioFixture Fixture(decimal? cap = null, Action<IServiceCollection>? services = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Studio:Jobs:FakeDelayMs"] = "0",
            ["Studio:Jobs:HandoffDelayMs"] = "0",
            ["Studio:Jobs:MaxUploadBytes"] = "50000000",
        };
        if (cap is { } c) settings["Studio:Guard:DailySpendCap"] = c.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new(settings: settings, services: services);
    }

    private static string OutputDir(StudioFixture fx, string id) => Path.Combine(fx.Home, "jobs", id, "output");

    private static async Task<JobView> UploadMp4(StudioFixture fx, string name = "demo.mp4")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/jobs?bear=editor-bear&name={Uri.EscapeDataString(name)}")
        {
            Content = new ByteArrayContent(JobStoreBytes.Mp4()),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var response = await fx.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await StudioFixture.Read<JobView>(response);
    }

    private static Task<HttpResponseMessage> Deliver(StudioFixture fx, string id, string to) =>
        fx.Client.PostAsJsonAsync($"/api/jobs/{id}/deliver", new { toBearId = to });

    private static async Task<JobView> Get(StudioFixture fx, string id) =>
        (await fx.Client.GetFromJsonAsync<JobView>($"/api/jobs/{id}", Json))!;

    private static async Task<JobView> WaitFor(StudioFixture fx, string id, Func<JobView, bool> done, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            var job = await Get(fx, id);
            if (done(job)) return job;
            if (DateTime.UtcNow > until) throw new TimeoutException($"{what}: job is {job.BearId}/{job.Status}");
            await Task.Delay(20);
        }
    }

    /// <summary>Every push the window would receive, in the order it arrived, as one short line each.</summary>
    private sealed class Tape
    {
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines
        {
            get { lock (_lines) return [.. _lines]; }
        }

        public async Task<HubConnection> StartAsync(StudioFixture fx)
        {
            var hub = fx.Connect();
            hub.On<JobView>(StudioHub.JobChangedEvent, j => Add($"job {j.BearId} {j.Status.ToString().ToLowerInvariant()}"));
            hub.On<HandoffRequested>(StudioHub.HandoffRequestedEvent, h => Add($"handoff {h.FromBearId}>{h.ToBearId}"));
            hub.On<HandoffAcknowledged>(StudioHub.HandoffAcknowledgedEvent, a => Add($"ack {a.ToBearId}"));
            hub.On<GuardBlocked>(StudioHub.GuardBlockedEvent, g => Add($"guard {g.Kind.ToString().ToLowerInvariant()}"));
            hub.On<BearStateChanged>(StudioHub.BearStateChangedEvent, c => Add($"bear {c.BearId} {c.State.ToString().ToLowerInvariant()}"));
            await hub.StartAsync();
            return hub;
        }

        private void Add(string line)
        {
            lock (_lines) _lines.Add(line);
        }
    }

    /// <summary>Asserts that <paramref name="expected"/> appear in <paramref name="actual"/> in this order (other lines may sit between).</summary>
    private static void AssertInOrder(IReadOnlyList<string> actual, params string[] expected)
    {
        var from = 0;
        foreach (var line in expected)
        {
            var at = -1;
            for (var i = from; i < actual.Count; i++)
                if (actual[i] == line) { at = i; break; }
            Assert.True(at >= 0, $"missing or out of order: \"{line}\" after position {from}.\nGot:\n{string.Join("\n", actual)}");
            from = at + 1;
        }
    }

    private static async Task Settled(Tape tape, string lastLine)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (!tape.Lines.Contains(lastLine))
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"never saw \"{lastLine}\"\n{string.Join("\n", tape.Lines)}");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task The_media_pipeline_runs_end_to_end_and_stops_at_the_human_approval_before_anything_is_published()
    {
        using var fx = Fixture();
        var tape = new Tape();
        await using var hub = await tape.StartAsync(fx);

        // 1. an mp4 is dropped on the editor bear
        var created = await UploadMp4(fx);
        var edited = await WaitFor(fx, created.Id, j => j.Status == JobStatus.WaitingReview, "editor");
        Assert.Equal("editor-bear", edited.BearId);
        Assert.Contains("preview.mp4", edited.Artifacts.Select(a => a.Name));

        // 2. editor → design: three simulated files, and the caption can be fine-tuned before it moves on
        Assert.Equal(HttpStatusCode.Accepted, (await Deliver(fx, created.Id, "design-bear")).StatusCode);
        var designed = await WaitFor(fx, created.Id, j => j is { BearId: "design-bear", Status: JobStatus.WaitingReview }, "design");
        Assert.Equal(["design-carousel.json", "design-copy.json", "design-cover.json", "design-cover.png"], designed.Artifacts.Select(a => a.Name).Order());
        var put = await fx.Client.PutAsJsonAsync($"/api/jobs/{created.Id}/artifacts/{FakeDesignRunner.CopyName}",
            new { caption = "端對端測試的文案", hashtags = new[] { "小黑熊" } });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        // 3. design → publish: the job must stop at the lock, with a draft and no plan
        Assert.Equal(HttpStatusCode.Accepted, (await Deliver(fx, created.Id, "publish-bear")).StatusCode);
        var held = await WaitFor(fx, created.Id, j => j.Status == JobStatus.AwaitingApproval, "publish");
        Assert.Equal("publish-bear", held.BearId);
        Assert.False(string.IsNullOrEmpty(held.ContentHash));
        Assert.False(File.Exists(Path.Combine(OutputDir(fx, created.Id), ApprovalGate.PlanName)), "nothing may be planned before a human approves");
        Assert.DoesNotContain(ApprovalGate.PlanName, held.Artifacts.Select(a => a.Name));
        var draft = JsonSerializer.Deserialize<PublishDraft>(File.ReadAllText(Path.Combine(OutputDir(fx, created.Id), ApprovalGate.DraftName)), Json)!;
        Assert.Contains("端對端測試的文案", draft.CopySummary); // the edit made at the design bear travelled on
        await Settled(tape, "guard approval");

        // a delivery is refused while the lock is closed, and so is a wrong hash
        Assert.Equal(HttpStatusCode.Conflict, (await Deliver(fx, created.Id, "support-bear")).StatusCode);
        var wrong = await fx.Client.PostAsJsonAsync($"/api/jobs/{created.Id}/approve", new { confirm = true, contentHash = "0000" });
        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        Assert.False(File.Exists(Path.Combine(OutputDir(fx, created.Id), ApprovalGate.PlanName)));

        // 4. a human approves with the hash that was shown
        var approve = await fx.Client.PostAsJsonAsync($"/api/jobs/{created.Id}/approve", new { confirm = true, contentHash = held.ContentHash });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        var approved = await StudioFixture.Read<JobView>(approve);
        Assert.Equal((JobStatus.WaitingReview, true, "human"), (approved.Status, approved.Approval!.Simulated, approved.Approval.ApprovedBy));
        Assert.Contains("模擬", approved.Approval.Label);
        Assert.True(File.Exists(Path.Combine(OutputDir(fx, created.Id), ApprovalGate.PlanName)));

        // 5. publish → support → archive
        Assert.Equal(HttpStatusCode.Accepted, (await Deliver(fx, created.Id, "support-bear")).StatusCode);
        await WaitFor(fx, created.Id, j => j is { BearId: "support-bear", Status: JobStatus.WaitingReview }, "support");
        Assert.Equal(HttpStatusCode.Accepted, (await Deliver(fx, created.Id, "archive")).StatusCode);
        var closed = await WaitFor(fx, created.Id, j => j.Status == JobStatus.Delivered, "archive");
        Assert.Equal("archived", closed.Stage);
        Assert.Equal(["design-bear", "publish-bear", "support-bear", "archive"], closed.History.Select(h => h.To));
        Assert.All(closed.History, h => Assert.Equal("human", h.ApprovedBy));
        await Settled(tape, "handoff support-bear>archive");
        await Settled(tape, "job support-bear delivered");   // pushed separately from the handoff line, so it can land a moment later

        // The pushes came in the order the story happened (other lines may sit between these).
        AssertInOrder(tape.Lines,
            "job editor-bear running", "job editor-bear waitingreview",
            "handoff editor-bear>design-bear", "ack design-bear", "job design-bear running", "job design-bear waitingreview",
            "handoff design-bear>publish-bear", "ack publish-bear", "job publish-bear running", "job publish-bear awaitingapproval", "guard approval",
            "job publish-bear waitingreview",
            "handoff publish-bear>support-bear", "ack support-bear", "job support-bear running", "job support-bear waitingreview",
            "handoff support-bear>archive", "job support-bear delivered");
        Assert.Single(tape.Lines, l => l == "job publish-bear awaitingapproval");
        Assert.DoesNotContain(tape.Lines, l => l.StartsWith("guard spend"));

        // All four runs were fake, so the ledger the HUD reads has four entries of NT$0, and the HUD says so.
        var ledger = JsonSerializer.Deserialize<SpendLedger>(
            File.ReadAllText(fx.Services.GetRequiredService<SpendGuard>().LedgerPath(DateTimeOffset.UtcNow)), Json)!;
        Assert.Equal(["editor-bear", "design-bear", "publish-bear", "support-bear"], ledger.Entries.Select(e => e.BearId));
        Assert.All(ledger.Entries, e => Assert.Equal(0m, e.EstimateNtd));
        var spend = (await fx.Client.GetFromJsonAsync<HudSnapshot>("/api/studio/hud", Json))!.Metrics[0];
        Assert.Equal(("NT$0", "本機帳本"), (spend.Value, spend.Source));
        Assert.Contains("上限未設定", spend.Note);
        Assert.DoesNotContain("被擋", spend.Note);
    }

    // A runner that says it will cost money, to prove the spend stop is in the way before anything starts.
    private sealed class CostlyRunner(decimal cost) : IAgentRunner
    {
        public int Runs;
        public decimal? EstimateCostNtd(AgentRunRequest request) => cost;
        public Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref Runs);
            return Task.FromResult<IReadOnlyList<ProducedFile>>([]);
        }
    }

    private static Action<IServiceCollection> WithCostlyDesignBear(CostlyRunner runner) => services =>
        services.AddSingleton(sp =>
        {
            var clock = sp.GetRequiredService<TimeProvider>();
            var runners = new Dictionary<string, IAgentRunner>
            {
                [JobRules.BearIdForEditing] = new FakeEditorRunner(TimeSpan.Zero, clock),
                ["design-bear"] = runner,
                ["publish-bear"] = new FakePublishRunner(TimeSpan.Zero, clock),
                ["support-bear"] = new FakeSupportRunner(TimeSpan.Zero, clock),
            };
            return new Orchestrator(sp.GetRequiredService<JobStore>(), runners, sp.GetRequiredService<IOrchestratorSink>(),
                sp.GetRequiredService<SpendGuard>(), clock, TimeSpan.Zero);
        });

    [Fact]
    public async Task With_the_cap_at_zero_a_run_that_costs_money_is_blocked_announced_and_the_HUD_says_so()
    {
        var runner = new CostlyRunner(5m);
        using var fx = Fixture(cap: 0m, services: WithCostlyDesignBear(runner));
        var tape = new Tape();
        await using var hub = await tape.StartAsync(fx);

        var created = await UploadMp4(fx);
        await WaitFor(fx, created.Id, j => j.Status == JobStatus.WaitingReview, "editor"); // the free fake editor still runs under a zero cap
        Assert.Equal(HttpStatusCode.Accepted, (await Deliver(fx, created.Id, "design-bear")).StatusCode);

        var blocked = await WaitFor(fx, created.Id, j => j.Status == JobStatus.Blocked, "spend stop");
        Assert.Contains("超過", blocked.Error);
        Assert.Contains("NT$0", blocked.Error);
        Assert.Equal(0, runner.Runs);
        await Settled(tape, "guard spend");
        AssertInOrder(tape.Lines, "job editor-bear waitingreview", "handoff editor-bear>design-bear", "ack design-bear", "job design-bear blocked", "guard spend");
        Assert.DoesNotContain("job design-bear running", tape.Lines);

        // blocked work cannot be pushed on, and nothing was added to the ledger for the refused run
        Assert.Equal(HttpStatusCode.Conflict, (await Deliver(fx, created.Id, "publish-bear")).StatusCode);
        var spend = (await fx.Client.GetFromJsonAsync<SpendSnapshot>("/api/guard/spend", Json))!;
        Assert.Equal((0m, 0m, "本機帳本", "ok"), (spend.TotalNtd, spend.CapNtd, spend.Source, spend.Status));
        var hud = (await fx.Client.GetFromJsonAsync<HudSnapshot>("/api/studio/hud", Json))!.Metrics[0];
        Assert.Equal("NT$0", hud.Value);
        Assert.Contains("上限 NT$0", hud.Note);
        Assert.Contains("1 項被擋", hud.Note);
    }

    [Fact]
    public async Task A_damaged_ledger_makes_the_HUD_say_unknown_instead_of_zero_and_costly_runs_stay_blocked()
    {
        var runner = new CostlyRunner(5m);
        using var fx = Fixture(cap: 100m, services: WithCostlyDesignBear(runner));
        var guard = fx.Services.GetRequiredService<SpendGuard>();
        Directory.CreateDirectory(guard.LedgerDirectory);
        File.WriteAllText(guard.LedgerPath(DateTimeOffset.UtcNow), "{ this is not a ledger");

        var hud = (await fx.Client.GetFromJsonAsync<HudSnapshot>("/api/studio/hud", Json))!.Metrics[0];
        Assert.Null(hud.Value);
        Assert.Null(hud.Source);
        Assert.Contains("未知", hud.Note);
        var spend = (await fx.Client.GetFromJsonAsync<SpendSnapshot>("/api/guard/spend", Json))!;
        Assert.Null(spend.TotalNtd);
        Assert.Equal("unknown", spend.Status);

        // free runs still go, but the run that wants money is stopped because today's total cannot be trusted
        var created = await UploadMp4(fx);
        await WaitFor(fx, created.Id, j => j.Status == JobStatus.WaitingReview, "editor");
        await Deliver(fx, created.Id, "design-bear");
        var blocked = await WaitFor(fx, created.Id, j => j.Status == JobStatus.Blocked, "spend stop");
        Assert.Contains("帳本", blocked.Error);
        Assert.Equal(0, runner.Runs);
    }

    [Fact]
    public async Task With_a_cap_set_the_HUD_shows_the_cap_and_the_running_total()
    {
        var runner = new CostlyRunner(3m);
        using var fx = Fixture(cap: 10m, services: WithCostlyDesignBear(runner));
        var created = await UploadMp4(fx);
        await WaitFor(fx, created.Id, j => j.Status == JobStatus.WaitingReview, "editor");
        await Deliver(fx, created.Id, "design-bear");
        var until = DateTime.UtcNow.AddSeconds(15);
        while (runner.Runs < 1) { if (DateTime.UtcNow > until) throw new TimeoutException("costly run never started"); await Task.Delay(20); }

        var hud = (await fx.Client.GetFromJsonAsync<HudSnapshot>("/api/studio/hud", Json))!.Metrics[0];
        Assert.Equal(("NT$3", "本機帳本"), (hud.Value, hud.Source));
        Assert.Contains("上限 NT$10", hud.Note);
    }
}
