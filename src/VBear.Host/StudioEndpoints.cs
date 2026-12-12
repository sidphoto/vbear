using System.Text.Json;
using System.Text.RegularExpressions;
using VBear.Core.Bears;
using VBear.Core.Studio;
using VBear.Data.Studio;

namespace VBear.Host;

/// <summary>REST endpoints of the office: layout, object moves, bears, assets, and the Development-only bear switch.</summary>
public static partial class StudioEndpoints
{
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex AssetIdPattern();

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

        app.MapGet("/api/studio/bears", (BearRoster roster) => Results.Ok(roster.Summaries()));

        app.MapGet("/api/studio/assets/{assetId}", (string assetId, StudioAssetCatalog catalog, HttpContext http) =>
        {
            if (!AssetIdPattern().IsMatch(assetId) || catalog.Resolve(assetId) is not { } asset)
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

    private static IResult Error(int status, string message, IReadOnlyList<string>? details = null) =>
        Results.Json(new ApiError(message, details), statusCode: status);
}
