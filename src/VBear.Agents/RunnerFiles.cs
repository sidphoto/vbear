using System.Text.Json;
using VBear.Core;

namespace VBear.Agents;

/// <summary>Reading what an earlier bear left, for the fake runners. Only files the orchestrator listed, small, and valid JSON.</summary>
internal static class RunnerFiles
{
    public static readonly JsonSerializerOptions Json = StudioJson.Create(indented: true);

    private const long MaxBytes = 100_000;

    /// <summary>The upstream file with this exact name, parsed; null when it is not there, too big, a link, or not what was expected.</summary>
    public static T? ReadUpstream<T>(AgentRunRequest request, string name) where T : class
    {
        var file = request.Files.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));
        if (file is null) return null;
        try
        {
            var info = new FileInfo(file.Path);
            if (!info.Exists || info.LinkTarget is not null || info.Length > MaxBytes) return null;
            return JsonSerializer.Deserialize<T>(File.ReadAllText(file.Path), Json);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Writes one JSON result into the output folder under a fixed name. The name never comes from a person.</summary>
    public static async Task WriteJsonAsync(AgentRunRequest request, string name, object body, CancellationToken ct)
    {
        var path = Path.Combine(request.OutputDirectory, name);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(body, Json), ct);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>The title a job shows, without the extension. Display text only: it ends up inside a JSON string, never in a path.</summary>
    public static string TitleOf(AgentRunRequest request)
    {
        var name = request.Job.OriginalName;
        var dot = name.LastIndexOf('.');
        var title = dot > 0 ? name[..dot] : name;
        return title.Trim().Length == 0 ? "未命名" : title.Trim();
    }
}
