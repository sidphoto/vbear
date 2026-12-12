using System.Text.Json;
using System.Text.RegularExpressions;
using VBear.Core.Bears;
using VBear.Core.Studio;
using VBear.Data.Studio;
using VBear.Mcp;

namespace VBear.Host;

/// <summary>REST endpoints of the office: layout, object moves, bears, assets, and the Development-only bear switch.</summary>
public static partial class StudioEndpoints
{
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex AssetIdPattern();

    /// <summary>A whole upload request may be a little larger than the 10 MB picture (multipart framing).</summary>
    public const long MaxUploadRequestBytes = CustomImage.MaxBytes + 1024 * 1024;

    internal static readonly string[] LoopbackNames = ["127.0.0.1", "localhost"];

    public static void MapStudioApi(this WebApplication app)
    {
        app.MapGet("/api/studio/layout", (StudioLayoutService layouts) => Results.Ok(layouts.Current));

        app.MapPut("/api/studio/objects/{id}/position", async (
            string id, HttpRequest request, StudioLayoutService layouts, StudioNotifier notifier) =>
        {
            MoveObjectRequest? body;
            try
            {
                body = await request.ReadFromJsonAsync<MoveObjectRequest>(request.HttpContext.RequestAborted);
            }
            catch (JsonException)
            {
                return Error(400, "請求內容不是正確的 JSON，需要 {\"gridX\": 數字, \"gridY\": 數字}。");
            }
            if (body is not { GridX: { } x, GridY: { } y })
                return Error(400, "請提供整數的 gridX 與 gridY。");

            var result = layouts.Move(id, x, y);
            if (result.IsNotFound) return Error(404, result.Errors[0]);
            if (!result.Succeeded) return Error(400, result.Errors[0], result.Errors);

            await notifier.LayoutChangedAsync(result.Layout!);
            return Results.Ok(result.Layout);
        });

        // What the installed Editkin can do right now: ready / outdated (missing tools) / not installed / unknown.
        // Read-only. The answer is cached for a minute; ?refresh=1 asks again. A page from another origin gets 403,
        // so a web page cannot make this machine start Editkin's server.
        app.MapGet("/api/integrations/editkin", async (HttpRequest request, EditkinStatusCache cache, CancellationToken ct) =>
        {
            if (request.Headers.Origin.Count > 0
                && !(Uri.TryCreate(request.Headers.Origin.ToString(), UriKind.Absolute, out var origin) && LoopbackNames.Contains(origin.Host)))
                return Error(403, "只接受本機視窗的請求。");
            var refresh = request.Query["refresh"].ToString() is "1" or "true";
            return Results.Ok(await cache.GetAsync(refresh, ct));
        });

        // Which runner each bear uses (fake / dry-run / real) and, for a real one, whether it would refuse. Read-only; same origin rule.
        app.MapGet("/api/runners", (HttpRequest request, RunnerSetup runners) =>
        {
            if (request.Headers.Origin.Count > 0
                && !(Uri.TryCreate(request.Headers.Origin.ToString(), UriKind.Absolute, out var origin) && LoopbackNames.Contains(origin.Host)))
                return Error(403, "只接受本機視窗的請求。");
            return Results.Ok(runners.Report());
        });

        app.MapJobApi();

        app.MapGet("/api/studio/hud", (HudProvider hud) => Results.Ok(hud.Snapshot()));

        app.MapPost("/api/studio/custom-objects", async (
            HttpRequest request, StudioLayoutService layouts, CustomAssetStore customAssets, StudioNotifier notifier) =>
        {
            // A web page on another site can post a form to localhost without any preflight; only our own pages may upload.
            if (request.Headers.Origin.Count > 0
                && !(Uri.TryCreate(request.Headers.Origin.ToString(), UriKind.Absolute, out var origin) && LoopbackNames.Contains(origin.Host)))
                return Error(403, "只接受來自本機辦公室畫面的上傳。");
            if (!request.HasFormContentType || !request.ContentType!.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
                return Error(415, "請用 multipart/form-data 上傳，欄位 file 放圖片。");
            if (request.ContentLength > MaxUploadRequestBytes)
                return Error(413, "檔案超過 10 MB。");
            // A chunked request has no Content-Length to check up front: cap what the server will read, so the answer
            // does not depend on Kestrel's own default body limit.
            if (request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } cap)
                cap.MaxRequestBodySize = MaxUploadRequestBytes;

            IFormCollection form;
            try
            {
                form = await request.ReadFormAsync(request.HttpContext.RequestAborted);
            }
            catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException or IOException)
            {
                return Error(413, "檔案超過 10 MB，或上傳內容不完整。");
            }

            if (form.Files.GetFile("file") is not { } file) return Error(400, "沒有收到圖片，請把檔案放在欄位 file。");
            if (file.Length > CustomImage.MaxBytes) return Error(413, "檔案超過 10 MB。");

            var extension = Path.GetExtension(file.FileName ?? "").ToLowerInvariant();
            if (extension is not (".png" or ".webp"))
                return Error(400, "只收 PNG 或 WebP 圖片（副檔名必須是 .png 或 .webp；SVG 不接受）。");

            byte[] bytes;
            await using (var input = file.OpenReadStream())
            {
                using var buffer = new MemoryStream();
                await input.CopyToAsync(buffer, request.HttpContext.RequestAborted);
                bytes = buffer.ToArray();
            }
            if (CustomImage.Inspect(bytes, out var problem) is not { } info) return Error(400, problem);
            if (info.Extension != extension)
                return Error(400, $"副檔名是 {extension}，但檔案內容其實是 {info.Extension} 圖片，請改用正確的副檔名。");

            if (!TryReadCells(form["widthCells"], out var width) || !TryReadCells(form["heightCells"], out var height))
                return Error(400, "widthCells 與 heightCells 必須是 1 到 8 的整數。");
            var behaviorText = form["behavior"].ToString();
            var behavior = AnchorBehavior.None;
            if (!string.IsNullOrWhiteSpace(behaviorText)
                && !Enum.GetNames<AnchorBehavior>().Any(n => string.Equals(n, behaviorText, StringComparison.OrdinalIgnoreCase)
                    && Enum.TryParse(n, out behavior)))
                return Error(400, $"不認得的互動行為。可用：{string.Join("、", Enum.GetNames<AnchorBehavior>())}。");

            var name = CleanName(form["name"].ToString(), file.FileName);
            var assetId = customAssets.Save(bytes, out _, out var saveError);
            if (assetId is null) return Error(400, saveError);

            var result = layouts.AddCustomObject("obj-" + assetId[CustomAssetStore.IdPrefix.Length..], name, behavior, assetId, width, height);
            if (!result.Succeeded)
            {
                customAssets.Discard(assetId);
                return Error(409, result.Errors[0], result.Errors);
            }

            await notifier.LayoutChangedAsync(result.Layout!);
            return Results.Json(result.Layout, statusCode: 201);
        });

        app.MapGet("/api/studio/bears", (BearRoster roster) => Results.Ok(roster.Summaries()));

        app.MapGet("/api/studio/assets/{assetId}", (string assetId, StudioAssetCatalog catalog, CustomAssetStore customAssets, HttpContext http) =>
        {
            if (!AssetIdPattern().IsMatch(assetId) || (catalog.Resolve(assetId) ?? customAssets.Resolve(assetId)) is not { } asset)
                return Error(404, $"找不到圖片 {assetId}。");

            var info = new FileInfo(asset.FullPath);
            var etag = new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{info.Length:x}-{info.LastWriteTimeUtc.Ticks:x}\"");
            http.Response.Headers.CacheControl = "no-cache";          // real art dropped into keyed/ shows up on the next request
            http.Response.Headers.XContentTypeOptions = "nosniff";
            // SVG placeholders are our own files, but never let a picture run script or load anything.
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
            return Results.File(asset.FullPath, asset.ContentType, lastModified: info.LastWriteTimeUtc, entityTag: etag);
        });

        if (app.Environment.IsDevelopment())
        {
            // Lets the front end and reviewers flip a bear's state by hand. Not mapped outside Development, so it is a 404 there.
            app.MapPost("/api/dev/bears/{id}/state", async (
                string id, HttpRequest request, BearRoster roster, StudioNotifier notifier) =>
            {
                DevBearStateRequest? body;
                try
                {
                    body = await request.ReadFromJsonAsync<DevBearStateRequest>(request.HttpContext.RequestAborted);
                }
                catch (JsonException)
                {
                    return Error(400, "請求內容不是正確的 JSON，需要 {\"state\": \"working\"}。");
                }
                if (body?.State is null || !TryParseStateName(body.State, out var state))
                    return Error(400, $"不認得的狀態。可用：{string.Join("、", Enum.GetNames<BearState>())}。");

                try
                {
                    var change = roster.Transition(id, state, body.AnchorId, body.Path);
                    await notifier.BearStateChangedAsync(change);
                    return Results.Ok(change);
                }
                catch (KeyNotFoundException ex)
                {
                    return Error(404, ex.Message);
                }
                catch (InvalidBearTransitionException ex)
                {
                    var next = string.Join("、", BearStateMachine.NextStates(ex.From));
                    return Error(409, $"{ex.Message}目前可以去：{next}。");
                }
            });
        }
    }

    /// <summary>Only the state names count. A numeric string such as "0" would otherwise parse to an enum value.</summary>
    private static bool TryParseStateName(string text, out BearState state)
    {
        state = default;
        var name = Enum.GetNames<BearState>().FirstOrDefault(n => string.Equals(n, text, StringComparison.OrdinalIgnoreCase));
        return name is not null && Enum.TryParse(name, out state);
    }

    private static bool TryReadCells(Microsoft.Extensions.Primitives.StringValues text, out int cells)
    {
        cells = 2;
        if (text.Count == 0 || string.IsNullOrWhiteSpace(text.ToString())) return true;
        return int.TryParse(text.ToString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out cells)
               && cells is >= 1 and <= 8;
    }

    /// <summary>The label shown in edit mode: the typed name, else the file name without extension, trimmed and without control characters.</summary>
    private static string CleanName(string typed, string? fileName)
    {
        static string Clean(string text) => new string([.. text.Where(c => !char.IsControl(c))]).Trim();
        var name = Clean(typed);
        if (name.Length == 0) name = Clean(Path.GetFileNameWithoutExtension(fileName ?? ""));
        if (name.Length == 0) name = "自訂物件";
        return name.Length > 24 ? name[..24] : name;
    }

    internal static IResult Error(int status, string message, IReadOnlyList<string>? details = null) =>
        Results.Json(new ApiError(message, details), statusCode: status);
}
