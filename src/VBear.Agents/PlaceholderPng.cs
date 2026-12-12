using System.Buffers.Binary;
using System.IO.Compression;

namespace VBear.Agents;

/// <summary>
/// Draws the stand-in cover of the design bear: a 9:16 gradient with a play triangle. It uses only the framework
/// (no image library, no ffmpeg, no video decoding), so it works on any machine and the cover is never a frame of the real video.
/// </summary>
public static class PlaceholderPng
{
    public const int Width = 360;
    public const int Height = 640;

    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] Cover()
    {
        var raw = new byte[(Width * 3 + 1) * Height];
        var cx = Width / 2.0;
        var cy = Height / 2.0;
        for (var y = 0; y < Height; y++)
        {
            var row = y * (Width * 3 + 1);
            raw[row] = 0; // filter: none
            var t = y / (double)(Height - 1);
            for (var x = 0; x < Width; x++)
            {
                // Dark violet at the top to warm orange at the bottom, with faint diagonal stripes.
                var r = Lerp(46, 232, t);
                var g = Lerp(38, 140, t);
                var b = Lerp(84, 78, t);
                if (((x + y) / 18) % 2 == 0) { r += 6; g += 6; b += 6; }
                if (InPlayTriangle(x - cx, y - cy)) { r = 255; g = 244; b = 214; }
                var i = row + 1 + x * 3;
                raw[i] = (byte)Math.Clamp(r, 0, 255);
                raw[i + 1] = (byte)Math.Clamp(g, 0, 255);
                raw[i + 2] = (byte)Math.Clamp(b, 0, 255);
            }
        }

        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0), Width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), Height);
        header[8] = 8; // bit depth
        header[9] = 2; // colour type: RGB
        WriteChunk(output, "IHDR", header);
        using (var packed = new MemoryStream())
        {
            using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw);
            WriteChunk(output, "IDAT", packed.ToArray());
        }
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static int Lerp(int a, int b, double t) => (int)Math.Round(a + (b - a) * t);

    /// <summary>A right-pointing triangle about a fifth of the width, centred on the picture.</summary>
    private static bool InPlayTriangle(double dx, double dy)
    {
        const double half = Width * 0.11;
        if (dx < -half * 0.8 || dx > half * 1.2) return false;
        var along = (dx + half * 0.8) / (half * 2.0);          // 0 at the flat side, 1 at the tip
        return Math.Abs(dy) <= half * (1 - along);
    }

    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        output.Write(length);
        var body = new byte[4 + data.Length];
        System.Text.Encoding.ASCII.GetBytes(type, body);
        data.CopyTo(body, 4);
        output.Write(body);
        var crc = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(body));
        output.Write(crc);
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
