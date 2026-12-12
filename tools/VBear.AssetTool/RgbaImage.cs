namespace VBear.AssetTool;

/// <summary>An 8-bit RGBA image, row-major, straight (non-premultiplied) alpha.</summary>
public sealed class RgbaImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public RgbaImage(int width, int height, byte[]? pixels = null)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Image size must be positive.");
        if ((long)width * height * 4 > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(width), "Image is too large.");
        Width = width;
        Height = height;
        Pixels = pixels ?? new byte[width * height * 4];
        if (Pixels.Length != width * height * 4)
            throw new ArgumentException("Pixel buffer length does not match the image size.", nameof(pixels));
    }

    public int Offset(int x, int y) => (y * Width + x) * 4;

    public (byte R, byte G, byte B, byte A) Get(int x, int y)
    {
        int o = Offset(x, y);
        return (Pixels[o], Pixels[o + 1], Pixels[o + 2], Pixels[o + 3]);
    }

    public void Set(int x, int y, byte r, byte g, byte b, byte a = 255)
    {
        int o = Offset(x, y);
        Pixels[o] = r;
        Pixels[o + 1] = g;
        Pixels[o + 2] = b;
        Pixels[o + 3] = a;
    }

    public void Fill(byte r, byte g, byte b, byte a = 255)
    {
        for (int i = 0; i < Pixels.Length; i += 4)
        {
            Pixels[i] = r;
            Pixels[i + 1] = g;
            Pixels[i + 2] = b;
            Pixels[i + 3] = a;
        }
    }
}

/// <summary>An opaque RGB colour with hex parsing.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static Rgb Parse(string text)
    {
        var s = text.Trim().TrimStart('#');
        if (s.Length != 6 || !int.TryParse(s, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out int v))
            throw new FormatException($"Not a #RRGGBB colour: '{text}'.");
        return new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";
}
