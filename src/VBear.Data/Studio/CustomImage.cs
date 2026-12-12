using System.Buffers.Binary;

namespace VBear.Data.Studio;

/// <summary>What <see cref="CustomImage.Inspect"/> found out about an uploaded picture.</summary>
public sealed record ImageInfo(string Extension, string ContentType, int Width, int Height);

/// <summary>
/// Decides from the bytes themselves whether a file is a PNG or WebP picture. The file name and the content type
/// the browser sent are never trusted, and SVG (which can carry script) is never accepted.
/// </summary>
public static class CustomImage
{
    public const long MaxBytes = 10L * 1024 * 1024;
    public const int MaxSide = 4096;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] PngEnd = [0, 0, 0, 0, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82];

    /// <summary>Returns the picture info, or null with a zh-TW reason in <paramref name="error"/>.</summary>
    public static ImageInfo? Inspect(ReadOnlySpan<byte> data, out string error)
    {
        error = "";
        if (data.Length == 0) { error = "檔案是空的。"; return null; }
        if (data.Length > MaxBytes) { error = "檔案超過 10 MB。"; return null; }

        ImageInfo? info = null;
        if (data.StartsWith(PngSignature)) info = Png(data);
        else if (data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8)) info = WebP(data);
        else
        {
            error = "只收 PNG 或 WebP 圖片（檔案內容不是這兩種格式；SVG 不接受）。";
            return null;
        }

        if (info is null) { error = "圖片檔已損壞，或不是完整的 PNG／WebP。"; return null; }
        if (info.Width < 1 || info.Height < 1 || info.Width > MaxSide || info.Height > MaxSide)
        {
            error = $"圖片尺寸 {info.Width}×{info.Height} 不合理（每邊須在 1 到 {MaxSide} 像素之間）。";
            return null;
        }
        return info;
    }

    private static ImageInfo? Png(ReadOnlySpan<byte> d)
    {
        // signature(8) + IHDR chunk: length(4)=13, "IHDR", width(4), height(4) ... and the file must end with IEND.
        if (d.Length < 8 + 25 + PngEnd.Length) return null;
        if (BinaryPrimitives.ReadUInt32BigEndian(d[8..]) != 13 || !d.Slice(12, 4).SequenceEqual("IHDR"u8)) return null;
        if (!d[^PngEnd.Length..].SequenceEqual(PngEnd)) return null;
        var w = BinaryPrimitives.ReadUInt32BigEndian(d[16..]);
        var h = BinaryPrimitives.ReadUInt32BigEndian(d[20..]);
        return new ImageInfo(".png", "image/png", w > int.MaxValue ? 0 : (int)w, h > int.MaxValue ? 0 : (int)h);
    }

    private static ImageInfo? WebP(ReadOnlySpan<byte> d)
    {
        if (d.Length < 30) return null;
        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(d[4..]);
        if (riffSize + 8L != d.Length) return null;

        var kind = d.Slice(12, 4);
        int w, h;
        if (kind.SequenceEqual("VP8X"u8))
        {
            w = 1 + (d[24] | d[25] << 8 | d[26] << 16);
            h = 1 + (d[27] | d[28] << 8 | d[29] << 16);
        }
        else if (kind.SequenceEqual("VP8L"u8))
        {
            if (d[20] != 0x2F) return null;
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(d[21..]);
            w = (int)(bits & 0x3FFF) + 1;
            h = (int)((bits >> 14) & 0x3FFF) + 1;
        }
        else if (kind.SequenceEqual("VP8 "u8))
        {
            if (d[23] != 0x9D || d[24] != 0x01 || d[25] != 0x2A) return null;
            w = BinaryPrimitives.ReadUInt16LittleEndian(d[26..]) & 0x3FFF;
            h = BinaryPrimitives.ReadUInt16LittleEndian(d[28..]) & 0x3FFF;
        }
        else return null;
        return new ImageInfo(".webp", "image/webp", w, h);
    }
}
