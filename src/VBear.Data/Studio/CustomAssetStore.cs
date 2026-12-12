using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace VBear.Data.Studio;

/// <summary>
/// The pictures the owner uploaded, kept under <c>$VBEAR2_HOME/assets/custom/</c> as <c>custom-&lt;12 hex&gt;.png|webp</c>.
/// The id is generated here, never taken from the upload, so a file name can never reach the disk. Every read checks
/// the bytes again.
/// </summary>
public sealed partial class CustomAssetStore(string home)
{
    public const string IdPrefix = "custom-";

    [GeneratedRegex("^custom-[0-9a-f]{12}$")]
    private static partial Regex IdPattern();

    public string Folder { get; } = Path.Combine(home, "assets", "custom");

    public static bool IsCustomId(string assetId) => IdPattern().IsMatch(assetId);

    /// <summary>Checks and stores the picture. On failure nothing is written and <paramref name="error"/> says why.</summary>
    public string? Save(byte[] data, out ImageInfo? info, out string error)
    {
        info = CustomImage.Inspect(data, out error);
        if (info is null) return null;

        Directory.CreateDirectory(Folder);
        var id = IdPrefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
        var target = Path.Combine(Folder, id + info.Extension);
        var temp = Path.Combine(Folder, $".{id}.tmp");
        File.WriteAllBytes(temp, data);
        File.Move(temp, target);
        return id;
    }

    /// <summary>The stored file for an id, or null if the id is malformed, the file is gone, a link, or no longer a real picture.</summary>
    public ResolvedAsset? Resolve(string assetId)
    {
        if (!IsCustomId(assetId)) return null;
        // Checking the file for a link is not enough: if assets/ or assets/custom/ itself became a link, every file
        // below it looks like a plain file but lives somewhere else. Pictures are only served from the real folder.
        if (!FolderIsReal()) return null;
        foreach (var ext in new[] { ".png", ".webp" })
        {
            var path = Path.Combine(Folder, assetId + ext);
            var file = new FileInfo(path);
            if (!file.Exists || file.LinkTarget is not null || file.Length > CustomImage.MaxBytes) continue;
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (IOException) { continue; }
            if (CustomImage.Inspect(bytes, out _) is { } info && info.Extension == ext)
                return new ResolvedAsset(path, info.ContentType);
        }
        return null;
    }

    /// <summary>False when <c>assets/custom</c> or its parent <c>assets</c> (below the home folder) is a link or a reparse point.</summary>
    private bool FolderIsReal()
    {
        var custom = new DirectoryInfo(Folder);
        if (!custom.Exists || custom.LinkTarget is not null) return false;
        var assets = custom.Parent;
        return assets is { Exists: true } && assets.LinkTarget is null
            && (assets.Attributes & FileAttributes.ReparsePoint) == 0
            && (custom.Attributes & FileAttributes.ReparsePoint) == 0;
    }

    /// <summary>Removes a stored picture (used when the layout could not be saved after the upload).</summary>
    public void Discard(string assetId)
    {
        if (!IsCustomId(assetId)) return;
        foreach (var ext in new[] { ".png", ".webp" })
            try { File.Delete(Path.Combine(Folder, assetId + ext)); } catch (IOException) { }
    }
}
