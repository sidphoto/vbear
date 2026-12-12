using System.Buffers.Binary;
using System.IO.Compression;
using VBear.AssetTool;

namespace VBear.AssetTool.Tests;

public class PngCodecTests
{
    [Fact]
    public void RgbaRoundTripKeepsEveryByte()
    {
        var img = new RgbaImage(37, 23);
        var rnd = new Random(42);
        rnd.NextBytes(img.Pixels);
        var back = PngCodec.Decode(PngCodec.Encode(img));
        Assert.Equal(img.Width, back.Width);
        Assert.Equal(img.Height, back.Height);
        Assert.Equal(img.Pixels, back.Pixels);
    }

    [Fact]
    public void SmoothImageRoundTripsAndUsesFilters()
    {
        var img = new RgbaImage(64, 64);
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
                img.Set(x, y, (byte)(x * 4), (byte)(y * 4), (byte)(x + y), 255);
        var bytes = PngCodec.Encode(img);
        Assert.True(bytes.Length < 64 * 64 * 4, "filtered + deflated output should be smaller than raw");
        Assert.Equal(img.Pixels, PngCodec.Decode(bytes).Pixels);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void DecodesRgbPngWithEachFilterType(int filter)
    {
        // 3x3 RGB image, every row uses the same filter.
        const int w = 3, h = 3;
        var pixels = new byte[w * h * 3];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i * 7 + 3);
        var png = BuildPng(w, h, bitDepth: 8, colorType: 2, bytesPerPixel: 3, pixels, filter);
        var img = PngCodec.Decode(png);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var p = img.Get(x, y);
                int o = (y * w + x) * 3;
                Assert.Equal((pixels[o], pixels[o + 1], pixels[o + 2], (byte)255), p);
            }
    }

    [Fact]
    public void DecodesPaletteWithTransparency()
    {
        // 4x1, 2-bit palette: indices 0,1,2,3
        var palette = new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255, 9, 9, 9 };
        var trns = new byte[] { 255, 128 };
        var row = new byte[] { 0b00_01_10_11 };
        var png = BuildPng(4, 1, bitDepth: 2, colorType: 3, bytesPerPixel: 1, row, filter: 0, plte: palette, trns: trns);
        var img = PngCodec.Decode(png);
        Assert.Equal(((byte)255, (byte)0, (byte)0, (byte)255), img.Get(0, 0));
        Assert.Equal(((byte)0, (byte)255, (byte)0, (byte)128), img.Get(1, 0));
        Assert.Equal(((byte)0, (byte)0, (byte)255, (byte)255), img.Get(2, 0));
        Assert.Equal(((byte)9, (byte)9, (byte)9, (byte)255), img.Get(3, 0));
    }

    [Fact]
    public void Decodes16BitRgbToHighByte()
    {
        var px = new byte[] { 0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC };
        var png = BuildPng(1, 1, bitDepth: 16, colorType: 2, bytesPerPixel: 6, px, filter: 0);
        Assert.Equal(((byte)0x12, (byte)0x56, (byte)0x9A, (byte)255), PngCodec.Decode(png).Get(0, 0));
    }

    [Fact]
    public void RejectsBadSignature()
    {
        Assert.Throws<PngFormatException>(() => PngCodec.Decode(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }));
    }

    [Fact]
    public void RejectsCorruptedCrc()
    {
        var bytes = PngCodec.Encode(new RgbaImage(4, 4));
        bytes[^20] ^= 0xFF; // inside IDAT payload or its CRC
        Assert.Throws<PngFormatException>(() => PngCodec.Decode(bytes));
    }

    [Fact]
    public void RejectsTruncatedFile()
    {
        var bytes = PngCodec.Encode(new RgbaImage(8, 8));
        Assert.Throws<PngFormatException>(() => PngCodec.Decode(bytes[..(bytes.Length - 12)]));
    }

    [Fact]
    public void RejectsInterlacedPng()
    {
        var png = BuildPng(1, 1, 8, 2, 3, new byte[] { 1, 2, 3 }, 0, interlace: 1);
        Assert.Throws<NotSupportedException>(() => PngCodec.Decode(png));
    }

    [Fact]
    public void RejectsAbsurdDimensions()
    {
        var png = BuildPng(1, 1, 8, 2, 3, new byte[] { 1, 2, 3 }, 0, widthOverride: 100000, heightOverride: 100000);
        Assert.Throws<PngFormatException>(() => PngCodec.Decode(png));
    }

    // ----- helper: hand-built PNG so the reader is not only tested against our own writer -----
    private static byte[] BuildPng(int w, int h, int bitDepth, int colorType, int bytesPerPixel, byte[] pixels,
        int filter, byte[]? plte = null, byte[]? trns = null, int interlace = 0,
        int? widthOverride = null, int? heightOverride = null)
    {
        int stride = pixels.Length / h;
        var raw = new byte[(stride + 1) * h];
        for (int y = 0; y < h; y++)
        {
            raw[y * (stride + 1)] = (byte)filter;
            for (int i = 0; i < stride; i++)
            {
                int x = pixels[y * stride + i];
                int a = i >= bytesPerPixel ? pixels[y * stride + i - bytesPerPixel] : 0;
                int b = y > 0 ? pixels[(y - 1) * stride + i] : 0;
                int c = y > 0 && i >= bytesPerPixel ? pixels[(y - 1) * stride + i - bytesPerPixel] : 0;
                raw[y * (stride + 1) + 1 + i] = filter switch
                {
                    0 => (byte)x,
                    1 => (byte)(x - a),
                    2 => (byte)(x - b),
                    3 => (byte)(x - ((a + b) >> 1)),
                    _ => (byte)(x - PaethRef(a, b, c))
                };
            }
        }
        using var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, true)) zs.Write(raw);

        using var o = new MemoryStream();
        o.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0), (uint)(widthOverride ?? w));
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)(heightOverride ?? h));
        ihdr[8] = (byte)bitDepth; ihdr[9] = (byte)colorType; ihdr[12] = (byte)interlace;
        Chunk(o, "IHDR", ihdr);
        if (plte is not null) Chunk(o, "PLTE", plte);
        if (trns is not null) Chunk(o, "tRNS", trns);
        Chunk(o, "IDAT", z.ToArray());
        Chunk(o, "IEND", []);
        return o.ToArray();
    }

    private static int PaethRef(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var t = System.Text.Encoding.ASCII.GetBytes(type);
        var buf = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, (uint)data.Length);
        s.Write(buf); s.Write(t); s.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(buf, PngCodec.Crc32(t, data));
        s.Write(buf);
    }
}
