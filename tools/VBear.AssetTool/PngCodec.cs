using System.Buffers.Binary;
using System.IO.Compression;

namespace VBear.AssetTool;

/// <summary>Thrown when a PNG cannot be decoded.</summary>
public sealed class PngFormatException(string message) : Exception(message);

/// <summary>
/// Minimal PNG reader and writer built on the BCL only (ZLibStream for deflate).
/// Reads non-interlaced greyscale, RGB, palette, grey+alpha and RGBA at 8 or 16 bits
/// (1/2/4 bits for greyscale and palette). Writes 8-bit RGBA.
/// </summary>
public static class PngCodec
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private const int MaxPixels = 64 * 1024 * 1024;

    // ---------- CRC32 ----------
    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    public static uint Crc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        uint c = 0xFFFFFFFFu;
        foreach (var b in type) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    // ---------- Read ----------
    public static RgbaImage ReadFile(string path) => Decode(File.ReadAllBytes(path));

    public static RgbaImage Decode(byte[] file)
    {
        if (file.Length < 8 || !file.AsSpan(0, 8).SequenceEqual(Signature))
            throw new PngFormatException("Not a PNG file (bad signature).");

        int pos = 8;
        int width = 0, height = 0, bitDepth = 0, colorType = 0, interlace = 0;
        bool haveHeader = false, haveEnd = false;
        byte[]? palette = null;
        byte[]? trns = null;
        using var idat = new MemoryStream();

        while (pos + 12 <= file.Length && !haveEnd)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(pos, 4));
            if (len > int.MaxValue || pos + 12L + len > file.Length)
                throw new PngFormatException("Truncated PNG chunk.");
            var type = file.AsSpan(pos + 4, 4);
            var data = file.AsSpan(pos + 8, (int)len);
            uint crc = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(pos + 8 + (int)len, 4));
            if (crc != Crc32(type, data))
                throw new PngFormatException($"CRC mismatch in chunk '{System.Text.Encoding.ASCII.GetString(type)}'.");

            string name = System.Text.Encoding.ASCII.GetString(type);
            switch (name)
            {
                case "IHDR":
                    if (len != 13) throw new PngFormatException("Bad IHDR length.");
                    width = (int)BinaryPrimitives.ReadUInt32BigEndian(data[..4]);
                    height = (int)BinaryPrimitives.ReadUInt32BigEndian(data[4..8]);
                    bitDepth = data[8];
                    colorType = data[9];
                    if (data[10] != 0 || data[11] != 0) throw new PngFormatException("Unknown compression or filter method.");
                    interlace = data[12];
                    haveHeader = true;
                    break;
                case "PLTE":
                    palette = data.ToArray();
                    break;
                case "tRNS":
                    trns = data.ToArray();
                    break;
                case "IDAT":
                    idat.Write(data);
                    break;
                case "IEND":
                    haveEnd = true;
                    break;
            }
            pos += 12 + (int)len;
        }

        if (!haveHeader) throw new PngFormatException("Missing IHDR.");
        if (!haveEnd) throw new PngFormatException("Missing IEND (truncated file).");
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels)
            throw new PngFormatException("Unreasonable image size.");
        if (interlace != 0) throw new NotSupportedException("Interlaced PNG is not supported.");

        int channels = colorType switch
        {
            0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4,
            _ => throw new PngFormatException($"Unknown colour type {colorType}.")
        };
        bool depthOk = colorType switch
        {
            0 or 3 => bitDepth is 1 or 2 or 4 or 8 || (colorType == 0 && bitDepth == 16),
            _ => bitDepth is 8 or 16
        };
        if (!depthOk) throw new PngFormatException($"Bit depth {bitDepth} is not valid for colour type {colorType}.");
        if (colorType == 3 && (palette is null || palette.Length % 3 != 0 || palette.Length == 0))
            throw new PngFormatException("Palette PNG without a valid PLTE chunk.");

        int bitsPerPixel = channels * bitDepth;
        int stride = (width * bitsPerPixel + 7) / 8;
        int bpp = Math.Max(1, bitsPerPixel / 8);
        long rawLen = (long)(stride + 1) * height;
        var raw = new byte[rawLen];

        idat.Position = 0;
        try
        {
            using var z = new ZLibStream(idat, CompressionMode.Decompress);
            int read = 0;
            while (read < raw.Length)
            {
                int n = z.Read(raw, read, raw.Length - read);
                if (n == 0) break;
                read += n;
            }
            if (read < raw.Length) throw new PngFormatException("Image data is shorter than the header says.");
        }
        catch (InvalidDataException e)
        {
            throw new PngFormatException("Corrupt image data: " + e.Message);
        }

        // Unfilter in place.
        for (int y = 0; y < height; y++)
        {
            int row = y * (stride + 1);
            byte filter = raw[row];
            int cur = row + 1;
            int prev = y == 0 ? -1 : row - stride;
            for (int i = 0; i < stride; i++)
            {
                int a = i >= bpp ? raw[cur + i - bpp] : 0;
                int b = prev >= 0 ? raw[prev + i] : 0;
                int c = prev >= 0 && i >= bpp ? raw[prev + i - bpp] : 0;
                int x = raw[cur + i];
                raw[cur + i] = filter switch
                {
                    0 => (byte)x,
                    1 => (byte)(x + a),
                    2 => (byte)(x + b),
                    3 => (byte)(x + ((a + b) >> 1)),
                    4 => (byte)(x + Paeth(a, b, c)),
                    _ => throw new PngFormatException($"Unknown filter type {filter}.")
                };
            }
        }

        var img = new RgbaImage(width, height);
        var px = img.Pixels;
        int maxVal = (1 << Math.Min(bitDepth, 8)) - 1;
        for (int y = 0; y < height; y++)
        {
            int row = y * (stride + 1) + 1;
            for (int x = 0; x < width; x++)
            {
                int o = (y * width + x) * 4;
                switch (colorType)
                {
                    case 0:
                    {
                        int v = Sample(raw, row, x, bitDepth);
                        byte g = bitDepth == 16 ? (byte)(v >> 8) : (byte)(v * 255 / maxVal);
                        byte a = 255;
                        if (trns is { Length: >= 2 } && v == (trns[0] << 8 | trns[1])) a = 0;
                        px[o] = px[o + 1] = px[o + 2] = g;
                        px[o + 3] = a;
                        break;
                    }
                    case 2:
                    {
                        int step = bitDepth == 16 ? 2 : 1;
                        int p = row + x * 3 * step;
                        px[o] = raw[p];
                        px[o + 1] = raw[p + step];
                        px[o + 2] = raw[p + 2 * step];
                        px[o + 3] = 255;
                        break;
                    }
                    case 3:
                    {
                        int idx = Sample(raw, row, x, bitDepth);
                        if (idx * 3 + 2 >= palette!.Length) throw new PngFormatException("Palette index out of range.");
                        px[o] = palette[idx * 3];
                        px[o + 1] = palette[idx * 3 + 1];
                        px[o + 2] = palette[idx * 3 + 2];
                        px[o + 3] = trns is not null && idx < trns.Length ? trns[idx] : (byte)255;
                        break;
                    }
                    case 4:
                    {
                        int step = bitDepth == 16 ? 2 : 1;
                        int p = row + x * 2 * step;
                        px[o] = px[o + 1] = px[o + 2] = raw[p];
                        px[o + 3] = raw[p + step];
                        break;
                    }
                    case 6:
                    {
                        int step = bitDepth == 16 ? 2 : 1;
                        int p = row + x * 4 * step;
                        px[o] = raw[p];
                        px[o + 1] = raw[p + step];
                        px[o + 2] = raw[p + 2 * step];
                        px[o + 3] = raw[p + 3 * step];
                        break;
                    }
                }
            }
        }
        return img;
    }

    private static int Sample(byte[] raw, int row, int x, int bitDepth)
    {
        if (bitDepth == 8) return raw[row + x];
        if (bitDepth == 16) return raw[row + x * 2] << 8 | raw[row + x * 2 + 1];
        int perByte = 8 / bitDepth;
        int b = raw[row + x / perByte];
        int shift = 8 - bitDepth * (x % perByte + 1);
        return (b >> shift) & ((1 << bitDepth) - 1);
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    // ---------- Write ----------
    public static void WriteFile(string path, RgbaImage image)
    {
        File.WriteAllBytes(path, Encode(image));
    }

    public static byte[] Encode(RgbaImage image)
    {
        int w = image.Width, h = image.Height;
        int stride = w * 4;
        var filtered = new byte[(stride + 1) * h];
        var candidates = new byte[5][];
        for (int i = 0; i < 5; i++) candidates[i] = new byte[stride];

        for (int y = 0; y < h; y++)
        {
            int rowStart = y * stride;
            int bestFilter = 0;
            long bestScore = long.MaxValue;
            for (int f = 0; f < 5; f++)
            {
                long score = 0;
                var buf = candidates[f];
                for (int i = 0; i < stride; i++)
                {
                    int x = image.Pixels[rowStart + i];
                    int a = i >= 4 ? image.Pixels[rowStart + i - 4] : 0;
                    int b = y > 0 ? image.Pixels[rowStart - stride + i] : 0;
                    int c = y > 0 && i >= 4 ? image.Pixels[rowStart - stride + i - 4] : 0;
                    byte v = f switch
                    {
                        0 => (byte)x,
                        1 => (byte)(x - a),
                        2 => (byte)(x - b),
                        3 => (byte)(x - ((a + b) >> 1)),
                        _ => (byte)(x - Paeth(a, b, c))
                    };
                    buf[i] = v;
                    score += v < 128 ? v : 256 - v;
                }
                if (score < bestScore) { bestScore = score; bestFilter = f; }
            }
            filtered[y * (stride + 1)] = (byte)bestFilter;
            Buffer.BlockCopy(candidates[bestFilter], 0, filtered, y * (stride + 1) + 1, stride);
        }

        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(filtered);

        using var outp = new MemoryStream();
        outp.Write(Signature);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0, 4), (uint)w);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4, 4), (uint)h);
        ihdr[8] = 8; ihdr[9] = 6; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
        WriteChunk(outp, "IHDR"u8, ihdr);
        WriteChunk(outp, "IDAT"u8, compressed.ToArray());
        WriteChunk(outp, "IEND"u8, []);
        return outp.ToArray();
    }

    private static void WriteChunk(Stream s, ReadOnlySpan<byte> type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        s.Write(len);
        s.Write(type);
        s.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(len, Crc32(type, data));
        s.Write(len);
    }
}
