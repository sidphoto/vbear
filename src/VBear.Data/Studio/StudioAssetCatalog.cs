using System.Text.Json;
using System.Text.Json.Serialization;

namespace VBear.Data.Studio;

/// <summary>A file chosen for an asset id, with its HTTP content type.</summary>
public sealed record ResolvedAsset(string FullPath, string ContentType);

/// <summary>
/// Maps asset ids to picture files under <c>assets/studio</c> using <c>manifest.json</c>. Each id lists candidate
/// files in priority order (keyed real art first, then the placeholder), so dropping real art into
/// <c>builtin/keyed/</c> replaces the placeholder without any code change. Only manifest-registered files that stay
/// inside the root (after resolving symlinks) are ever returned.
/// </summary>
public sealed class StudioAssetCatalog
{
    public const string ManifestFileName = "manifest.json";

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".svg"] = "image/svg+xml",
        [".webp"] = "image/webp",
    };

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly string _root;
    private readonly Dictionary<string, string[]> _candidates;

    private StudioAssetCatalog(string root, Dictionary<string, string[]> candidates)
    {
        _root = root;
        _candidates = candidates;
    }

    public string Root => _root;
    public IReadOnlyCollection<string> AssetIds => _candidates.Keys;

    /// <summary>Loads <c>manifest.json</c> from <paramref name="assetsRoot"/> (the <c>assets/studio</c> folder). Missing or unreadable manifest gives an empty catalog.</summary>
    public static StudioAssetCatalog Load(string assetsRoot, Action<string>? warn = null)
    {
        var root = Path.GetFullPath(assetsRoot);
        var manifestPath = Path.Combine(root, ManifestFileName);
        var map = new Dictionary<string, string[]>(StringComparer.Ordinal);
        try
        {
            var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestPath), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            foreach (var entry in manifest?.Assets ?? [])
            {
                if (string.IsNullOrWhiteSpace(entry.Id)) continue;
                var safe = new List<string>();
                foreach (var candidate in entry.Candidates ?? [])
                {
                    if (IsInsideRoot(root, candidate)) safe.Add(candidate);
                    else warn?.Invoke($"素材清單中 {entry.Id} 的候選檔 {candidate} 不在 assets/studio 之內，已忽略。");
                }
                map[entry.Id] = [.. safe];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            warn?.Invoke($"讀不到素材清單 {manifestPath}（{ex.Message}），所有圖片會回 404。");
        }
        return new StudioAssetCatalog(root, map);
    }

    /// <summary>The first candidate that exists, is a real image of its type and lies inside the root; null if none.</summary>
    public ResolvedAsset? Resolve(string assetId)
    {
        if (!_candidates.TryGetValue(assetId, out var candidates)) return null;
        foreach (var relative in candidates)
        {
            if (!IsInsideRoot(_root, relative)) continue;
            var full = Path.GetFullPath(Path.Combine(_root, relative));
            if (!File.Exists(full) || !ContentTypes.TryGetValue(Path.GetExtension(full), out var type)) continue;
            if (!ResolvesInsideRoot(full)) continue;
            if (type == "image/png" && !HasPngSignature(full)) continue;
            return new ResolvedAsset(full, type);
        }
        return null;
    }

    private static bool IsInsideRoot(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains('\0')) return false;
        var full = Path.GetFullPath(Path.Combine(root, relative));
        return full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>A symlink inside the root must not point outside it.</summary>
    private bool ResolvesInsideRoot(string full)
    {
        var realRoot = RealPath(new DirectoryInfo(_root));
        var info = new FileInfo(full);
        var target = info.ResolveLinkTarget(returnFinalTarget: true);
        var real = target is null ? Path.GetFullPath(full) : target.FullName;
        // A parent directory may itself be a link: compare real directory paths too.
        var dir = RealPath(new DirectoryInfo(Path.GetDirectoryName(real)!));
        var prefix = realRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return (dir + Path.DirectorySeparatorChar).StartsWith(prefix, StringComparison.Ordinal);
    }

    private static string RealPath(DirectoryInfo dir)
    {
        var target = dir.ResolveLinkTarget(returnFinalTarget: true);
        var path = target?.FullName ?? dir.FullName;
        // Resolve links in ancestors (e.g. /var -> /private/var on macOS) by walking up.
        var parent = Directory.GetParent(path);
        if (parent is null) return path;
        return Path.Combine(RealPath(parent), Path.GetFileName(path));
    }

    private static bool HasPngSignature(string path)
    {
        try
        {
            using var s = File.OpenRead(path);
            var head = new byte[PngSignature.Length];
            return s.Read(head, 0, head.Length) == head.Length && head.AsSpan().SequenceEqual(PngSignature);
        }
        catch (IOException) { return false; }
    }

    private sealed record Manifest(int SchemaVersion, List<ManifestEntry>? Assets);

    private sealed record ManifestEntry(string Id, string? Kind, string? Label, string[]? Candidates);
}
