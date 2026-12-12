using System.Text.Json;
using VBear.Core;
using VBear.Core.Studio;

namespace VBear.Data.Studio;

/// <summary>
/// Reads and writes <c>studio-layout.json</c> under the VBear 2.0 home folder. Writes go to a temp file in the
/// same folder and are then renamed over the target, so a crash never leaves half a file. A file that cannot be
/// read or fails validation is renamed to <c>.corrupt-&lt;time&gt;</c> (kept, never overwritten) and the default
/// layout is used instead.
/// </summary>
public sealed class StudioLayoutStore
{
    public const string FileName = "studio-layout.json";

    private static readonly JsonSerializerOptions Json = StudioJson.Create(indented: true);

    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly Action<string> _warn;

    public StudioLayoutStore(string homeDir, TimeProvider? clock = null, Action<string>? warn = null)
    {
        HomeDir = homeDir;
        _path = Path.Combine(homeDir, FileName);
        _clock = clock ?? TimeProvider.System;
        _warn = warn ?? (_ => { });
    }

    public string HomeDir { get; }
    public string FilePath => _path;

    public StudioLayout Load()
    {
        if (!File.Exists(_path)) return DefaultStudioLayout.Create();

        string? problem;
        try
        {
            var layout = JsonSerializer.Deserialize<StudioLayout>(File.ReadAllText(_path), Json);
            var errors = StudioLayoutValidator.Validate(layout);
            if (errors.Count == 0) return layout!;
            problem = string.Join(" ", errors);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            problem = ex.Message;
        }

        var kept = Quarantine();
        _warn($"辦公室佈局檔無法使用（{problem}），已保留為 {kept ?? "（無法改名，原檔未動）"}，改用預設佈局。");
        return DefaultStudioLayout.Create();
    }

    public void Save(StudioLayout layout)
    {
        var errors = StudioLayoutValidator.Validate(layout);
        if (errors.Count > 0) throw new ArgumentException("佈局不合法，未儲存：" + string.Join(" ", errors), nameof(layout));

        Directory.CreateDirectory(HomeDir);
        var temp = Path.Combine(HomeDir, $".{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(layout, Json));
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private string? Quarantine()
    {
        var stamp = _clock.GetUtcNow().ToString("yyyyMMdd'T'HHmmssfff'Z'");
        var target = $"{_path}.corrupt-{stamp}";
        for (var n = 1; File.Exists(target); n++) target = $"{_path}.corrupt-{stamp}-{n}";
        try
        {
            File.Move(_path, target);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
