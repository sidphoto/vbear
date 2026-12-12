using System.Buffers;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using VBear.Agents;
using VBear.Core.Bears;
using VBear.Core.Jobs;
using VBear.Data.Jobs;

namespace VBear.Host;

/// <summary>An artifact as the windows see it: the name and a URL, never a path.</summary>
public sealed record ArtifactView(string Name, string ContentType, long Bytes, string Url);

/// <summary>A job as the windows see it. The upload's own file name is shown, but only as text.</summary>
public sealed record JobView(
    string Id,
    string BearId,
    string OriginalName,
    JobStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? Error,
    IReadOnlyList<ArtifactView> Artifacts)
{
    public static JobView From(Job job) => new(
        job.Id, job.BearId, job.OriginalName, job.Status, job.CreatedAt, job.UpdatedAt, job.Error,
        [.. job.Artifacts.Select(a => new ArtifactView(a.Name, a.ContentType, a.Bytes, $"/api/jobs/{job.Id}/artifacts/{a.Name}"))]);
}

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
            if (request.Headers.Origin.Count > 0
                && !(Uri.TryCreate(request.Headers.Origin.ToString(), UriKind.Absolute, out var origin) && StudioEndpoints.LoopbackNames.Contains(origin.Host)))
                return StudioEndpoints.Error(403, "只接受來自本機辦公室畫面的上傳。");

            var bearId = request.Query["bear"].ToString();
            if (!roster.Summaries().Any(b => b.Id == bearId)) return StudioEndpoints.Error(404, $"找不到熊 {bearId}。");
            if (bearId != JobRules.BearIdForEditing) return StudioEndpoints.Error(400, "目前只有剪輯熊收影片。");

            var name = request.Query["name"].ToString();
            var extension = Path.GetExtension(name).ToLowerInvariant();
            if (extension is not (VideoSniffer.Mp4 or VideoSniffer.Mov)) return StudioEndpoints.Error(415, "只收 .mp4 和 .mov。");

            var max = Math.Max(1, options.Value.MaxUploadBytes);
            if (request.ContentLength > max) return StudioEndpoints.Error(413, $"檔案超過上限 {max / (1024 * 1024)} MB。");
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
                            return StudioEndpoints.Error(413, $"檔案超過上限 {max / (1024 * 1024)} MB。");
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
            var jobs = store.List().Where(j => bear.Length == 0 || j.BearId == bear).Take(20);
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

        // Skeleton: the walking handoff and the approval lock arrive in Phase 3. Until then the answer is always 501,
        // so nothing can look delivered when it was not.
        app.MapPost("/api/jobs/{id}/deliver", (string id, JobStore store) =>
        {
            if (store.Get(id) is not { } job) return StudioEndpoints.Error(404, $"找不到工作 {id}。");
            if (job.Status != JobStatus.WaitingReview) return StudioEndpoints.Error(409, "只有等待審查的工作可以交付。");
            return StudioEndpoints.Error(501, "「交付下一位」還沒接上，第 3 階段才會做。");
        });
    }
}
