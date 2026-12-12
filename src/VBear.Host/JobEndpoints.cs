using System.Buffers;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using VBear.Agents;
using VBear.Core.Bears;
using VBear.Core.Handoff;
using VBear.Core.Jobs;
using VBear.Data.Guard;
using VBear.Data.Jobs;

namespace VBear.Host;

/// <summary>An artifact as the windows see it: the name and a URL, never a path.</summary>
public sealed record ArtifactView(string Name, string ContentType, long Bytes, string Url);

/// <summary>An earlier bear's file the job still carries, with a URL like any artifact.</summary>
public sealed record InheritedView(string FromBearId, string Name, string ContentType, long Bytes, string Url);

/// <summary>The approval, as shown. <see cref="Label"/> is the one sentence every window must use.</summary>
public sealed record ApprovalView(DateTimeOffset Utc, string ApprovedBy, bool Simulated, string Label);

/// <summary>
/// A job as the windows see it. The upload's own file name is shown, but only as text. <see cref="BearId"/> is the bear
/// that holds the job now. <see cref="ContentHash"/> is set only while the job waits at the approval lock: it is what
/// <c>POST /api/jobs/{id}/approve</c> must send back.
/// </summary>
public sealed record JobView(
    string Id,
    string BearId,
    string OriginalName,
    JobStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? Error,
    IReadOnlyList<ArtifactView> Artifacts,
    string Stage,
    IReadOnlyList<HandoffEntry> History,
    IReadOnlyList<InheritedView> Inherited,
    ApprovalView? Approval,
    string? ContentHash,
    IReadOnlyList<JobLogEntry> Log)
{
    public static JobView From(Job job) => new(
        job.Id, job.Owner, job.OriginalName, job.Status, job.CreatedAt, job.UpdatedAt, job.Error,
        [.. job.Artifacts.Select(a => new ArtifactView(a.Name, a.ContentType, a.Bytes, $"/api/jobs/{job.Id}/artifacts/{a.Name}"))],
        job.CurrentStage,
        job.History,
        [.. job.Inherited.Select(i => new InheritedView(i.FromBearId, i.Artifact.Name, i.Artifact.ContentType, i.Artifact.Bytes, $"/api/jobs/{job.Id}/artifacts/{i.Artifact.Name}"))],
        job.Approval is { } a ? new ApprovalView(a.Utc, a.ApprovedBy, a.Simulated, ApprovalGate.SimulatedLabel) : null,
        job.Status == JobStatus.AwaitingApproval ? ApprovalGate.ContentHash(job) : null,
        job.Log);
}

/// <summary>Body of <c>POST /api/jobs/{id}/deliver</c>.</summary>
public sealed record DeliverRequest(string? ToBearId);

/// <summary>Body of <c>POST /api/jobs/{id}/revoke</c>. <see cref="Confirm"/> must be true.</summary>
public sealed record RevokeRequest(bool Confirm);

/// <summary>Body of <c>POST /api/jobs/{id}/approve</c>. <see cref="Confirm"/> must be true; <see cref="ContentHash"/> is the one the job showed.</summary>
public sealed record ApproveRequest(bool Confirm, string? ContentHash);

/// <summary>REST endpoints for feeding videos to a bear and looking at the result.</summary>
public static class JobEndpoints
{
    public static void MapJobApi(this WebApplication app)
    {
        // The upload is the raw request body (not multipart), so it is streamed straight to disk and never held in memory.
        // The file name travels in ?name=, only to pick .mp4 or .mov and to show; it is never used as a path.
        app.MapPost("/api/jobs", async (
            HttpRequest request, JobStore store, Orchestrator orchestrator, BearRoster roster,
            IOptions<JobOptions> options, IOrchestratorSink sink) =>
        {
            // A page on another site can post to localhost without any preflight; only our own window may feed a bear.
            if (IsForeignOrigin(request)) return StudioEndpoints.Error(403, "只接受來自本機辦公室畫面的上傳。");

            var bearId = request.Query["bear"].ToString();
            if (!roster.Summaries().Any(b => b.Id == bearId)) return StudioEndpoints.Error(404, $"找不到熊 {bearId}。");
            if (bearId != JobRules.BearIdForEditing) return StudioEndpoints.Error(400, "目前只有剪輯熊收影片。");

            var name = request.Query["name"].ToString();
            var extension = Path.GetExtension(name).ToLowerInvariant();
            if (extension is not (VideoSniffer.Mp4 or VideoSniffer.Mov)) return StudioEndpoints.Error(415, "只收 .mp4 和 .mov。");

            var max = Math.Max(1, options.Value.MaxUploadBytes);
            if (request.ContentLength > max) return StudioEndpoints.Error(413, $"檔案超過上限 {SizeText(max)}。");
            if (request.ContentLength == 0) return StudioEndpoints.Error(400, "沒有收到檔案內容。");
            // A chunked request has no Content-Length to check up front; cap what the server will read as well.
            if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } cap)
                cap.MaxRequestBodySize = max;

            PendingUpload upload;
            try { upload = store.BeginUpload(); }
            catch (IOException) { return StudioEndpoints.Error(500, "無法建立工作資料夾。"); }

            var ct = request.HttpContext.RequestAborted;
            var buffer = ArrayPool<byte>.Shared.Rent(81920);
            try
            {
                long total = 0;
                await using (var file = new FileStream(upload.TempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    // The content check needs the first bytes together; a first read can be tiny, so fill the header first.
                    var headerLength = 0;
                    while (headerLength < VideoSniffer.HeaderBytes)
                    {
                        var got = await request.Body.ReadAsync(buffer.AsMemory(headerLength, VideoSniffer.HeaderBytes - headerLength), ct);
                        if (got == 0) break;
                        headerLength += got;
                    }
                    if (headerLength == 0)
                    {
                        await file.DisposeAsync();
                        store.Abort(upload);
                        return StudioEndpoints.Error(400, "沒有收到檔案內容。");
                    }
                    var checkedExtension = VideoSniffer.Inspect(buffer.AsSpan(0, headerLength), extension, out var problem);
                    if (checkedExtension is null)
                    {
                        await file.DisposeAsync();
                        store.Abort(upload);
                        return StudioEndpoints.Error(415, problem);
                    }
                    await file.WriteAsync(buffer.AsMemory(0, headerLength), ct);
                    total = headerLength;

                    int read;
                    while ((read = await request.Body.ReadAsync(buffer.AsMemory(), ct)) > 0)
                    {
                        total += read;
                        if (total > max)
                        {
                            await file.DisposeAsync();
                            store.Abort(upload);
                            return StudioEndpoints.Error(413, $"檔案超過上限 {SizeText(max)}。");
                        }
                        await file.WriteAsync(buffer.AsMemory(0, read), ct);
                    }
                    extension = checkedExtension;
                }

                var job = store.Commit(upload, bearId, name, extension);
                await sink.JobChangedAsync(job, CancellationToken.None);
                orchestrator.Enqueue(job.Id);
                return Results.Json(JobView.From(job), statusCode: 201);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or BadHttpRequestException)
            {
                store.Abort(upload);
                return StudioEndpoints.Error(ex is BadHttpRequestException ? 413 : 400, "上傳中斷，或檔案超過上限。");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        });

        app.MapGet("/api/jobs", (HttpRequest request, JobStore store) =>
        {
            var bear = request.Query["bear"].ToString();
            var jobs = store.List().Where(j => bear.Length == 0 || j.Owner == bear).Take(20);
            return Results.Ok(jobs.Select(JobView.From));
        });

        app.MapGet("/api/jobs/{id}", (string id, JobStore store) =>
            store.Get(id) is { } job ? Results.Ok(JobView.From(job)) : StudioEndpoints.Error(404, $"找不到工作 {id}。"));

        // Only artifacts the orchestrator registered on the job are served; the name is looked up, never joined to a path
        // before it has matched. Range requests are on, so <video> can seek.
        app.MapGet("/api/jobs/{id}/artifacts/{name}", (string id, string name, JobStore store, HttpContext http) =>
        {
            if (store.ResolveArtifact(id, name) is not { } artifact) return StudioEndpoints.Error(404, "找不到這個成品。");
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            http.Response.Headers.CacheControl = "no-store";
            return Results.File(artifact.Path, artifact.ContentType, enableRangeProcessing: true);
        });

        // Hands a reviewed job to the next bear. 409: the job is not waiting for review (or publish work was never
        // approved); 400: the target is not an edge of the handoff graph. Answers 202: the receiving bear starts after the walk.
        app.MapPost("/api/jobs/{id}/deliver", async (string id, HttpRequest request, DeliverRequest? body, JobStore store, Orchestrator orchestrator) =>
        {
            if (IsForeignOrigin(request)) return StudioEndpoints.Error(403, "只接受本機辦公室畫面的請求。");
            if (string.IsNullOrWhiteSpace(body?.ToBearId)) return StudioEndpoints.Error(400, "請用 toBearId 指定要交給誰。");
            var (outcome, job) = await orchestrator.DeliverAsync(id, body.ToBearId, request.HttpContext.RequestAborted);
            return outcome switch
            {
                DeliverOutcome.NotFound => StudioEndpoints.Error(404, $"找不到工作 {id}。"),
                DeliverOutcome.WrongState => StudioEndpoints.Error(409, "只有等待審查的工作可以交付；發布熊的工作要先核准。"),
                DeliverOutcome.IllegalTarget => StudioEndpoints.Error(400, $"不能把這個工作交給 {body.ToBearId}。"),
                _ => Results.Json(JobView.From(job!), statusCode: 202),
            };
        });

        // Fine-tunes the design bear's caption or the publish bear's draft; the body is the edited text as JSON. 400: the text is
        // not acceptable (the message says why); 409: the job is not at the step where that file can be edited; 404: no such job.
        // The job comes back with its new content hash, which is what an approval must send.
        app.MapPut("/api/jobs/{id}/artifacts/{name}", async (string id, string name, HttpRequest request, ArtifactEditService edits) =>
        {
            if (IsForeignOrigin(request)) return StudioEndpoints.Error(403, "只接受本機辦公室畫面的修改。");
            const int max = 64 * 1024;
            if (request.ContentLength > max) return StudioEndpoints.Error(413, "內容太大。");
            if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } cap) cap.MaxRequestBodySize = max;
            System.Text.Json.JsonElement body;
            try
            {
                using var doc = await System.Text.Json.JsonDocument.ParseAsync(request.Body, cancellationToken: request.HttpContext.RequestAborted);
                body = doc.RootElement.Clone();
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or BadHttpRequestException)
            {
                return StudioEndpoints.Error(400, "送來的內容不是正確的 JSON，或太大。");
            }
            var (outcome, job, problem) = await edits.EditAsync(id, name, body, request.HttpContext.RequestAborted);
            return outcome switch
            {
                EditOutcome.NotFound => StudioEndpoints.Error(404, $"找不到工作 {id}。"),
                EditOutcome.NotEditable => StudioEndpoints.Error(400, "這個檔案不能修改。"),
                EditOutcome.WrongState => StudioEndpoints.Error(409, "這個工作現在不能改這個檔案（已經交出去，或已核准）。"),
                EditOutcome.Invalid => StudioEndpoints.Error(400, problem),
                EditOutcome.FileNotTrusted => StudioEndpoints.Error(409, "這個成品檔不見了、被換成連結，或和登記的不一樣，為了安全不能修改。"),
                _ => Results.Ok(JobView.From(job!)),
            };
        });

        // The approval lock. Needs {"confirm": true, "contentHash": "..."}; there is no bulk or automatic approval.
        app.MapPost("/api/jobs/{id}/approve", async (string id, HttpRequest request, ApproveRequest? body, ApprovalService approvals) =>
        {
            if (IsForeignOrigin(request)) return StudioEndpoints.Error(403, "只接受本機辦公室畫面的核准。");
            if (body is not { Confirm: true }) return StudioEndpoints.Error(400, "核准需要明確確認：{\"confirm\": true, \"contentHash\": \"...\"}。");
            var (outcome, job) = await approvals.ApproveAsync(id, body.ContentHash, request.HttpContext.RequestAborted);
            return outcome switch
            {
                ApproveOutcome.NotFound => StudioEndpoints.Error(404, $"找不到工作 {id}。"),
                ApproveOutcome.WrongState => StudioEndpoints.Error(409, "這個工作不在等待核准的狀態。"),
                ApproveOutcome.HashMismatch or ApproveOutcome.ContentChanged =>
                    StudioEndpoints.Error(409, "內容和你核准時看到的不一樣，鎖沒有打開。請重新檢視再核准。"),
                ApproveOutcome.NoDraft => StudioEndpoints.Error(409, "找不到發布草稿，無法核准。"),
                _ => Results.Ok(JobView.From(job!)),
            };
        });

        // Takes an approval back while the job still sits with the publish bear. Needs {"confirm": true}. The job returns to the
        // approval lock (200, with the new content hash); approving again must send that new hash. 409: not approved, already
        // handed to the next bear or archived, or the approved plan file is not what was registered.
        app.MapPost("/api/jobs/{id}/revoke", async (string id, HttpRequest request, RevokeRequest? body, ApprovalService approvals) =>
        {
            if (IsForeignOrigin(request)) return StudioEndpoints.Error(403, "只接受本機辦公室畫面的收回。");
            if (body is not { Confirm: true }) return StudioEndpoints.Error(400, "收回核准需要明確確認：{\"confirm\": true}。");
            var (outcome, job) = await approvals.RevokeAsync(id, request.HttpContext.RequestAborted);
            return outcome switch
            {
                RevokeOutcome.NotFound => StudioEndpoints.Error(404, $"找不到工作 {id}。"),
                RevokeOutcome.WrongState => StudioEndpoints.Error(409, "只有已核准、還沒交給客服熊的發布工作可以收回核准。"),
                RevokeOutcome.FileNotTrusted => StudioEndpoints.Error(409, "已核准的發布計畫檔不見了或和登記的不一樣，為了安全不能收回。"),
                _ => Results.Ok(JobView.From(job!)),
            };
        });

        // A blocked job can be run again (202: it is queued and meets the spend stop once more; it may be blocked again) or
        // given up (200, status cancelled, final). 409: the job is not blocked (so a double click is harmless).
        app.MapPost("/api/jobs/{id}/retry", async (string id, HttpRequest request, Orchestrator orchestrator) =>
        {
            if (IsForeignOrigin(request)) return StudioEndpoints.Error(403, "只接受本機辦公室畫面的請求。");
            var (outcome, job) = await orchestrator.RetryAsync(id, request.HttpContext.RequestAborted);
            return outcome switch
            {
                RecoverOutcome.NotFound => StudioEndpoints.Error(404, $"找不到工作 {id}。"),
                RecoverOutcome.WrongState => StudioEndpoints.Error(409, "只有被花費停損擋下的工作可以重跑。"),
                _ => Results.Json(JobView.From(job!), statusCode: 202),
            };
        });
        app.MapPost("/api/jobs/{id}/cancel", async (string id, HttpRequest request, Orchestrator orchestrator) =>
        {
            if (IsForeignOrigin(request)) return StudioEndpoints.Error(403, "只接受本機辦公室畫面的請求。");
            var (outcome, job) = await orchestrator.CancelAsync(id, request.HttpContext.RequestAborted);
            return outcome switch
            {
                RecoverOutcome.NotFound => StudioEndpoints.Error(404, $"找不到工作 {id}。"),
                RecoverOutcome.WrongState => StudioEndpoints.Error(409, "只有被花費停損擋下的工作可以解除。"),
                _ => Results.Ok(JobView.From(job!)),
            };
        });

        // Today's money, from the local ledger. Null total = unknown (damaged ledger); null cap = not set.
        app.MapGet("/api/guard/spend", (SpendGuard guard) => Results.Ok(guard.Today()));
    }

    /// <summary>A page on another site can post to localhost without any preflight; only our own window may act.</summary>
    internal static bool IsForeignOrigin(HttpRequest request) =>
        request.Headers.Origin.Count > 0
        && !(Uri.TryCreate(request.Headers.Origin.ToString(), UriKind.Absolute, out var origin) && StudioEndpoints.LoopbackNames.Contains(origin.Host));

    /// <summary>A size for people: MB when it is at least 1 MB, otherwise KB, otherwise bytes (never "0 MB").</summary>
    internal static string SizeText(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / (1024 * 1024)} MB"
        : bytes >= 1024 ? $"{bytes / 1024} KB"
        : $"{bytes} bytes";
}
