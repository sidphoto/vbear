using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using VBear.Agents;
using VBear.Agents.Real;
using VBear.Core;
using VBear.Core.Jobs;
using VBear.Data.Guard;
using VBear.Data.Jobs;
using VBear.Mcp;

namespace VBear.Host.Tests;

/// <summary>P4-d: the real-runner seam. Nothing here starts Editkin, the network or an AI; the MCP client is always a counting fake.</summary>
public sealed class RealRunnerTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = StudioJson.Create();
    private readonly string _home = Path.Combine(Path.GetTempPath(), "vbear2-real-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_home)) Directory.Delete(_home, recursive: true);
    }

    // ---- fakes ----

    private sealed class CountingClient : IMcpClient
    {
        public int Initialize, ListTools, CallTool, Disposed;
        public Task<McpServerInfo> InitializeAsync(CancellationToken cancellationToken = default)
        {
            Initialize++;
            return Task.FromResult(new McpServerInfo("fake", "0", "2024-11-05"));
        }
        public Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(CancellationToken cancellationToken = default)
        {
            ListTools++;
            return Task.FromResult<IReadOnlyList<McpToolInfo>>([new McpToolInfo("make_video", null, null)]);
        }
        public Task<McpToolResult> CallToolAsync(string name, JsonElement? arguments = null, CancellationToken cancellationToken = default)
        {
            CallTool++;
            throw new InvalidOperationException("no tool may be called");
        }
        public ValueTask DisposeAsync()
        {
            Disposed++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeLocator(EditkinLocateResult result) : IEditkinLocator
    {
        public int Calls;
        public EditkinLocateResult Locate()
        {
            Calls++;
            return result;
        }
    }

    private static readonly EditkinInstall Install =
        new("/fake/Editkin.app", "studio.hao.editkin", "0.30.0", "/fake/node", "/fake/launcher.mjs", [], "EDITKIN_AGENT_STATE_ROOT", "/fake/state", true);

    private static FakeLocator Found() => new(new(EditkinLocateStatus.Found, Install, "found"));
    private static FakeLocator Missing() => new(new(EditkinLocateStatus.NotInstalled, null, "not installed"));

    private static EditkinEditorRunner EditkinRunner(FakeLocator locator, CountingClient client, out int[] factoryCalls)
    {
        var calls = new int[1];
        factoryCalls = calls;
        var preflight = new EditkinPreflight(locator, (_, _) => { calls[0]++; return client; },
            new EditkinPreflightOptions { RequiredTools = ["make_video"] });
        return new EditkinEditorRunner(locator, preflight);
    }

    private sealed class ReadyRunner : IRealRunner
    {
        public int Runs;
        public string Title => "ready";
        public string? NotReadyReason() => null;
        public IReadOnlyList<string> DescribePlan(AgentRunRequest request) => ["step"];
        public decimal? EstimateCostNtd(AgentRunRequest request) => null;
        public Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct)
        {
            Runs++;
            return Task.FromResult<IReadOnlyList<ProducedFile>>([]);
        }
    }

    private AgentRunRequest Request()
    {
        var store = new JobStore(_home);
        var pending = store.BeginUpload();
        File.WriteAllBytes(pending.TempPath, JobStoreBytes.Mp4());
        var job = store.Commit(pending, "editor-bear", "demo.mp4", ".mp4");
        var output = store.OutputDirectory(job.Id);
        Directory.CreateDirectory(output);
        return new AgentRunRequest(job, store.InputPath(job)!, output);
    }

    // ---- mode setting ----

    [Theory]
    [InlineData(null, RunnerMode.Fake)]
    [InlineData("", RunnerMode.Fake)]
    [InlineData("fake", RunnerMode.Fake)]
    [InlineData("dryrun", RunnerMode.DryRun)]
    [InlineData("Dry-Run", RunnerMode.DryRun)]
    [InlineData("REAL", RunnerMode.Real)]
    public void Mode_text_is_read_and_only_real_text_turns_real_on(string? text, RunnerMode expected)
    {
        Assert.Equal(expected, RunnerModes.Parse(text, out var problem));
        Assert.Null(problem);
    }

    [Fact]
    public void An_unknown_mode_means_fake_and_says_so()
    {
        Assert.Equal(RunnerMode.Fake, RunnerModes.Parse("banana", out var problem));
        Assert.Contains("fake", problem);
    }

    // ---- default: only fakes ----

    [Fact]
    public void Default_setup_hands_out_only_the_fake_runners_and_never_asks_Editkin()
    {
        var locator = Found();
        var fakes = new Dictionary<string, IAgentRunner> { ["editor-bear"] = new ReadyAsFake(), ["design-bear"] = new ReadyAsFake() };
        var reals = new Dictionary<string, IRealRunner> { ["editor-bear"] = EditkinRunner(locator, new CountingClient(), out _) };

        var setup = new RunnerSetup(null, new Dictionary<string, string>(), fakes, reals, TimeProvider.System);

        Assert.All(setup.Runners, kv => Assert.Same(fakes[kv.Key], kv.Value));
        var report = setup.Report();
        Assert.Equal("fake", report.Mode);
        Assert.False(report.RealEnabled);
        Assert.Equal("真實執行器：停用", report.Label);
        Assert.All(report.Bears, b => Assert.Equal("fake", b.Kind));
        Assert.Equal(0, locator.Calls);            // a fake setup does not even look for Editkin
    }

    private sealed class ReadyAsFake : IAgentRunner
    {
        public decimal? EstimateCostNtd(AgentRunRequest request) => 0m;
        public Task<IReadOnlyList<ProducedFile>> RunAsync(AgentRunRequest request, CancellationToken ct) => Task.FromResult<IReadOnlyList<ProducedFile>>([]);
    }

    // ---- real mode: fail closed on the cost ----

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("-3")]
    public async Task Real_mode_refuses_a_missing_zero_or_negative_cost_estimate(string? estimate)
    {
        var inner = new ReadyRunner();
        decimal? configured = estimate is null ? null : decimal.Parse(estimate, System.Globalization.CultureInfo.InvariantCulture);
        var gate = new RealModeRunner(inner, configured);

        var reason = gate.RefuseReason(Request());

        Assert.NotNull(reason);
        Assert.Contains("費用預估", reason);
        await Assert.ThrowsAsync<InvalidOperationException>(() => gate.RunAsync(Request(), CancellationToken.None));
        Assert.Equal(0, inner.Runs);
    }

    [Fact]
    public async Task Real_mode_with_a_positive_estimate_passes_it_on_for_the_spend_stop_and_runs_the_inner_runner()
    {
        var inner = new ReadyRunner();
        var gate = new RealModeRunner(inner, 12.5m);
        var request = Request();

        Assert.Null(gate.RefuseReason(request));
        Assert.Equal(12.5m, gate.EstimateCostNtd(request));
        await gate.RunAsync(request, CancellationToken.None);
        Assert.Equal(1, inner.Runs);
    }

    [Fact]
    public void Real_mode_refuses_when_the_inner_runner_is_not_ready_even_with_an_estimate()
    {
        var gate = new RealModeRunner(EditkinRunner(Missing(), new CountingClient(), out _), 5m);
        var reason = gate.RefuseReason(Request());
        Assert.Contains("找不到 Editkin", reason);
    }

    [Fact]
    public void An_unreadable_estimate_setting_is_treated_as_missing_and_reported()
    {
        var reals = new Dictionary<string, IRealRunner> { ["editor-bear"] = new ReadyRunner() };
        var fakes = new Dictionary<string, IAgentRunner> { ["editor-bear"] = new ReadyAsFake() };
        var setup = new RunnerSetup("real", new Dictionary<string, string> { ["editor-bear"] = "abc" }, fakes, reals, TimeProvider.System);

        var gate = Assert.IsType<RealModeRunner>(setup.Runners["editor-bear"]);
        Assert.Null(gate.EstimateCostNtd(Request()));
        Assert.Contains("EstimateNtd:editor-bear", setup.Report().Problem);
    }

    // ---- Editkin: only through the locator and IMcpClient ----

    [Fact]
    public void No_Editkin_means_not_found_and_a_refusal_not_a_fake_run()
    {
        var runner = EditkinRunner(Missing(), new CountingClient(), out _);
        Assert.Contains("找不到 Editkin", runner.NotReadyReason());
        Assert.Contains("不會改用假執行器", runner.NotReadyReason());
    }

    [Fact]
    public void Found_Editkin_is_still_not_ready_because_the_editing_flow_is_not_built()
    {
        var runner = EditkinRunner(Found(), new CountingClient(), out _);
        Assert.Contains("還沒做", runner.NotReadyReason());
    }

    [Fact]
    public async Task Editkin_runner_only_does_the_read_only_handshake_and_never_calls_a_tool()
    {
        var client = new CountingClient();
        var runner = EditkinRunner(Found(), client, out var factory);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(Request(), CancellationToken.None));

        Assert.Contains("尚未實作", ex.Message);
        Assert.Equal(1, factory[0]);
        Assert.Equal((1, 1, 0), (client.Initialize, client.ListTools, client.CallTool));
        Assert.Equal(1, client.Disposed);
    }

    // ---- dry-run: a plan file, zero external calls ----

    [Fact]
    public async Task Dry_run_writes_only_a_plan_file_and_makes_zero_external_calls()
    {
        var client = new CountingClient();
        var runner = EditkinRunner(Found(), client, out var factory);
        var dry = new DryRunRunner(runner, TimeProvider.System);
        var request = Request();

        Assert.Equal(0m, dry.EstimateCostNtd(request));
        var produced = await dry.RunAsync(request, CancellationToken.None);

        Assert.Equal([DryRunRunner.PlanFileName], produced.Select(p => p.Name));
        Assert.Equal([DryRunRunner.PlanFileName], Directory.GetFiles(request.OutputDirectory).Select(Path.GetFileName));
        Assert.Equal(0, factory[0]);                                                          // no MCP client was even created
        Assert.Equal((0, 0, 0, 0), (client.Initialize, client.ListTools, client.CallTool, client.Disposed));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(request.OutputDirectory, DryRunRunner.PlanFileName)));
        Assert.Equal(0, doc.RootElement.GetProperty("externalCalls").GetInt32());
        Assert.True(doc.RootElement.GetProperty("simulated").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("steps").GetArrayLength() >= 3);
        Assert.Contains("demo.mp4", doc.RootElement.GetProperty("steps").EnumerateArray().Select(s => s.GetString()).First(s => s!.Contains("demo")));
    }

    // ---- through the whole app ----

    private static StudioFixture Host(string? mode, string? estimate = null, string? cap = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Studio:Jobs:FakeDelayMs"] = "0",
            ["Studio:Jobs:HandoffDelayMs"] = "0",
            ["Studio:Runners:Mode"] = mode,
            ["Studio:Runners:EstimateNtd:editor-bear"] = estimate,
            ["Studio:Guard:DailySpendCap"] = cap,
        };
        return new StudioFixture(settings: settings);
    }

    private static async Task<JobView> UploadAndWait(StudioFixture fx, JobStatus status)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/jobs?bear=editor-bear&name=demo.mp4")
        {
            Content = new ByteArrayContent(JobStoreBytes.Mp4(300)),
        };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        var created = await StudioFixture.Read<JobView>(await fx.Client.SendAsync(request));
        var until = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var job = (await fx.Client.GetFromJsonAsync<JobView>($"/api/jobs/{created.Id}", Json))!;
            if (job.Status == status) return job;
            if (DateTime.UtcNow > until) throw new TimeoutException($"job stayed {job.Status}: {job.Error}");
            await Task.Delay(20);
        }
    }

    private static async Task<RunnerStatusReport> Report(StudioFixture fx) =>
        (await fx.Client.GetFromJsonAsync<RunnerStatusReport>("/api/runners", Json))!;

    [Fact]
    public async Task By_default_the_app_runs_the_fake_editor_and_says_the_real_runner_is_off()
    {
        using var fx = Host(mode: null);

        var report = await Report(fx);
        Assert.Equal("真實執行器：停用", report.Label);
        Assert.Equal("fake", report.Mode);
        Assert.Null(report.Problem);
        Assert.Equal(4, report.Bears.Count);
        Assert.All(report.Bears, b => Assert.Equal("fake", b.Kind));

        var job = await UploadAndWait(fx, JobStatus.WaitingReview);
        Assert.DoesNotContain(job.Artifacts, a => a.Name == DryRunRunner.PlanFileName);
        Assert.All(fx.Services.GetRequiredService<RunnerSetup>().Runners.Values, r =>
        {
            Assert.IsNotType<RealModeRunner>(r);
            Assert.IsNotType<DryRunRunner>(r);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    public async Task Real_mode_without_a_usable_estimate_blocks_the_job_with_the_reason_and_reserves_nothing(string? estimate)
    {
        using var fx = Host(mode: "real", estimate: estimate, cap: "1000");

        var job = await UploadAndWait(fx, JobStatus.Blocked);

        Assert.Contains("費用預估", job.Error);
        Assert.Empty(job.Artifacts);
        Assert.Equal(["blocked"], job.Log.Select(l => l.Kind));
        var report = await Report(fx);
        Assert.Equal("real", report.Mode);
        Assert.Contains("拒絕", report.Label);
    }

    [Fact]
    public async Task Real_mode_with_an_estimate_still_refuses_when_Editkin_is_not_installed()
    {
        using var fx = Host(mode: "real", estimate: "20", cap: "1000");

        var job = await UploadAndWait(fx, JobStatus.Blocked);

        Assert.Contains("找不到 Editkin", job.Error);
        var line = (await Report(fx)).Bears.Single(b => b.BearId == "editor-bear");
        Assert.Equal("real", line.Kind);
        Assert.StartsWith("會拒絕執行", line.Note);
        Assert.Equal("fake", (await Report(fx)).Bears.Single(b => b.BearId == "design-bear").Kind);
    }

    private static async Task<JobView> WaitFor(StudioFixture fx, string id, Func<JobView, bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var job = (await fx.Client.GetFromJsonAsync<JobView>($"/api/jobs/{id}", Json))!;
            if (done(job)) return job;
            if (DateTime.UtcNow > until) throw new TimeoutException($"job {job.Status}: {string.Join(",", job.Log.Select(l => l.Kind))}");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task A_job_blocked_in_real_mode_stays_blocked_on_retry_without_spending_and_can_then_be_cancelled()
    {
        using var fx = Host(mode: "real", estimate: "20", cap: "1000");
        var blocked = await UploadAndWait(fx, JobStatus.Blocked);
        Assert.Contains("找不到 Editkin", blocked.Error);
        Assert.Equal(["blocked"], blocked.Log.Select(l => l.Kind));

        // Retry: accepted, but the real runner refuses again (Editkin is still missing); one more log line, no money moves.
        var retry = await fx.Client.PostAsync($"/api/jobs/{blocked.Id}/retry", null);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        var again = await WaitFor(fx, blocked.Id, j => j.Log.Count == 3);
        Assert.Equal(JobStatus.Blocked, again.Status);
        Assert.Equal(["blocked", "retried", "blocked"], again.Log.Select(l => l.Kind));
        Assert.Contains("找不到 Editkin", again.Error);
        Assert.Empty(again.Artifacts);
        var spend = (await fx.Client.GetFromJsonAsync<SpendSnapshot>("/api/guard/spend", Json))!;
        Assert.Equal(0m, spend.TotalNtd);

        // Cancel: final, and the reason stays.
        var cancel = await fx.Client.PostAsync($"/api/jobs/{blocked.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        var cancelled = await StudioFixture.Read<JobView>(cancel);
        Assert.Equal(JobStatus.Cancelled, cancelled.Status);
        Assert.Equal(["blocked", "retried", "blocked", "cancelled"], cancelled.Log.Select(l => l.Kind));
        Assert.Equal(HttpStatusCode.Conflict, (await fx.Client.PostAsync($"/api/jobs/{blocked.Id}/retry", null)).StatusCode);
        Assert.Equal(0m, (await fx.Client.GetFromJsonAsync<SpendSnapshot>("/api/guard/spend", Json))!.TotalNtd);
    }

    [Fact]
    public async Task Dry_run_mode_leaves_a_plan_file_in_the_job_and_nothing_else()
    {
        using var fx = Host(mode: "dryrun");

        var job = await UploadAndWait(fx, JobStatus.WaitingReview);

        Assert.Equal([DryRunRunner.PlanFileName], job.Artifacts.Select(a => a.Name));
        var report = await Report(fx);
        Assert.Contains("dry-run", report.Label);
        Assert.Equal("dryrun", report.Bears.Single(b => b.BearId == "editor-bear").Kind);
        var plan = await fx.Client.GetStringAsync(job.Artifacts[0].Url);
        Assert.Contains("\"externalCalls\": 0", plan);
    }

    [Fact]
    public async Task An_unknown_mode_falls_back_to_fake_and_the_status_reports_the_problem()
    {
        using var fx = Host(mode: "turbo");

        var report = await Report(fx);
        Assert.Equal("fake", report.Mode);
        Assert.Equal("真實執行器：停用", report.Label);
        Assert.Contains("fake", report.Problem);
    }

    [Fact]
    public async Task The_runner_status_is_refused_for_a_page_from_another_site()
    {
        using var fx = Host(mode: null);
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/runners");
        request.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await fx.Client.SendAsync(request)).StatusCode);
    }
}
