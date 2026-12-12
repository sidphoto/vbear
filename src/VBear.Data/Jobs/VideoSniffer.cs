using System.Text;

namespace VBear.Data.Jobs;

/// <summary>
/// Decides from the first bytes whether a file really is an MP4 or a QuickTime movie. The file name is only a hint
/// from the browser; this check is the one that counts.
/// </summary>
public static class VideoSniffer
{
    public const string Mp4 = ".mp4";
    public const string Mov = ".mov";

    /// <summary>How many leading bytes <see cref="Inspect"/> needs.</summary>
    public const int HeaderBytes = 12;

    private static readonly string[] ClassicMovAtoms = ["moov", "mdat", "wide", "free", "skip", "pnot"];

    /// <summary>The extension to store the file under (".mp4" or ".mov"), or null with a reason in <paramref name="error"/>.</summary>
    public static string? Inspect(ReadOnlySpan<byte> header, string claimedExtension, out string error)
    {
        error = "";
        var claimed = claimedExtension.ToLowerInvariant();
        if (claimed is not (Mp4 or Mov))
        {
            error = "只收 .mp4 和 .mov。";
            return null;
        }
        if (header.Length < 8)
        {
            error = "檔案太短，不是影片。";
            return null;
        }

        // Every box starts with a 4-byte size (0 = to the end, 1 = 64-bit size follows, otherwise at least 8) and a 4-byte type.
        var size = (uint)(header[0] << 24 | header[1] << 16 | header[2] << 8 | header[3]);
        if (size is not (0 or 1) && size < 8)
        {
            error = "檔頭不是 mp4／mov。";
            return null;
        }
        var type = Encoding.ASCII.GetString(header[4..8]);
        if (type == "ftyp") return claimed;
        // Old QuickTime files have no ftyp box and start with their first atom. MP4 always has ftyp.
        if (claimed == Mov && ClassicMovAtoms.Contains(type)) return claimed;
        error = "檔案內容不是 " + claimed + " 影片（檔名可以改，內容不能）。";
        return null;
    }
}
