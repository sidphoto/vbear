namespace VBear.AssetTool;

public enum OverviewBackdrop { Checker, Magenta }

/// <summary>Contact sheet of keyed images over a checkerboard or magenta, with a tiny built-in label font.</summary>
public static class Overview
{
    public static RgbaImage Compose(IReadOnlyList<(string Label, RgbaImage Image)> items,
        OverviewBackdrop backdrop, int tile = 320, int columns = 4, int gap = 8)
    {
        if (items.Count == 0) throw new ArgumentException("No images to lay out.", nameof(items));
        columns = Math.Clamp(columns, 1, items.Count);
        int rows = (items.Count + columns - 1) / columns;
        int w = columns * tile + (columns + 1) * gap;
        int h = rows * tile + (rows + 1) * gap;
        var sheet = new RgbaImage(w, h);
        sheet.Fill(32, 32, 36);

        for (int k = 0; k < items.Count; k++)
        {
            int tx = gap + (k % columns) * (tile + gap);
            int ty = gap + (k / columns) * (tile + gap);
            DrawTile(sheet, items[k].Image, tx, ty, tile, backdrop);
            DrawLabel(sheet, items[k].Label.ToUpperInvariant(), tx + 6, ty + 6);
        }
        return sheet;
    }

    private static void DrawTile(RgbaImage sheet, RgbaImage img, int tx, int ty, int size, OverviewBackdrop backdrop)
    {
        double scale = Math.Max(img.Width, img.Height) / (double)size;
        int dw = Math.Max(1, (int)Math.Round(img.Width / scale));
        int dh = Math.Max(1, (int)Math.Round(img.Height / scale));
        int ox = (size - dw) / 2, oy = (size - dh) / 2;

        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                (byte r, byte g, byte b) = backdrop == OverviewBackdrop.Magenta
                    ? ((byte)255, (byte)0, (byte)255)
                    : (((x / 16 + y / 16) & 1) == 0 ? ((byte)204, (byte)204, (byte)204) : ((byte)150, (byte)150, (byte)150));
                if (x >= ox && x < ox + dw && y >= oy && y < oy + dh)
                {
                    // Area average of the source box, premultiplied, then composite over the backdrop.
                    int sx0 = (int)Math.Floor((x - ox) * scale), sx1 = Math.Max(sx0 + 1, (int)Math.Ceiling((x - ox + 1) * scale));
                    int sy0 = (int)Math.Floor((y - oy) * scale), sy1 = Math.Max(sy0 + 1, (int)Math.Ceiling((y - oy + 1) * scale));
                    sx1 = Math.Min(sx1, img.Width); sy1 = Math.Min(sy1, img.Height);
                    double pr = 0, pg = 0, pb = 0, pa = 0; int cnt = 0;
                    for (int sy = sy0; sy < sy1; sy++)
                        for (int sx = sx0; sx < sx1; sx++)
                        {
                            int o = img.Offset(sx, sy);
                            double a = img.Pixels[o + 3] / 255.0;
                            pr += img.Pixels[o] * a; pg += img.Pixels[o + 1] * a; pb += img.Pixels[o + 2] * a; pa += a;
                            cnt++;
                        }
                    if (cnt > 0)
                    {
                        pr /= cnt; pg /= cnt; pb /= cnt; pa /= cnt;
                        r = (byte)Math.Round(pr + r * (1 - pa));
                        g = (byte)Math.Round(pg + g * (1 - pa));
                        b = (byte)Math.Round(pb + b * (1 - pa));
                    }
                }
                sheet.Set(tx + x, ty + y, r, g, b);
            }
    }

    private static void DrawLabel(RgbaImage sheet, string text, int x, int y)
    {
        const int scale = 3;
        int width = text.Length * 4 * scale + 4;
        for (int yy = y - 2; yy < y + 5 * scale + 2; yy++)
            for (int xx = x - 2; xx < x - 2 + width + 2; xx++)
                if (xx >= 0 && yy >= 0 && xx < sheet.Width && yy < sheet.Height)
                    sheet.Set(xx, yy, 0, 0, 0);
        int cx = x;
        foreach (char ch in text)
        {
            if (Glyphs.TryGetValue(ch, out var rows))
                for (int ry = 0; ry < 5; ry++)
                    for (int rx = 0; rx < 3; rx++)
                        if (rows[ry][rx] == '#')
                            for (int sy = 0; sy < scale; sy++)
                                for (int sx = 0; sx < scale; sx++)
                                {
                                    int px = cx + rx * scale + sx, py = y + ry * scale + sy;
                                    if (px < sheet.Width && py < sheet.Height) sheet.Set(px, py, 255, 255, 255);
                                }
            cx += 4 * scale;
        }
    }

    private static readonly Dictionary<char, string[]> Glyphs = Build();

    private static Dictionary<char, string[]> Build()
    {
        var d = new Dictionary<char, string[]>();
        void G(char c, string a, string b, string cc, string dd, string e) => d[c] = [a, b, cc, dd, e];
        G('A', ".#.", "#.#", "###", "#.#", "#.#"); G('B', "##.", "#.#", "##.", "#.#", "##.");
        G('C', ".##", "#..", "#..", "#..", ".##"); G('D', "##.", "#.#", "#.#", "#.#", "##.");
        G('E', "###", "#..", "##.", "#..", "###"); G('F', "###", "#..", "##.", "#..", "#..");
        G('G', ".##", "#..", "#.#", "#.#", ".##"); G('H', "#.#", "#.#", "###", "#.#", "#.#");
        G('I', "###", ".#.", ".#.", ".#.", "###"); G('J', "..#", "..#", "..#", "#.#", ".#.");
        G('K', "#.#", "#.#", "##.", "#.#", "#.#"); G('L', "#..", "#..", "#..", "#..", "###");
        G('M', "#.#", "###", "###", "#.#", "#.#"); G('N', "##.", "#.#", "#.#", "#.#", "#.#");
        G('O', ".#.", "#.#", "#.#", "#.#", ".#."); G('P', "##.", "#.#", "##.", "#..", "#..");
        G('Q', ".#.", "#.#", "#.#", "##.", ".##"); G('R', "##.", "#.#", "##.", "#.#", "#.#");
        G('S', ".##", "#..", ".#.", "..#", "##."); G('T', "###", ".#.", ".#.", ".#.", ".#.");
        G('U', "#.#", "#.#", "#.#", "#.#", "###"); G('V', "#.#", "#.#", "#.#", "#.#", ".#.");
        G('W', "#.#", "#.#", "###", "###", "#.#"); G('X', "#.#", "#.#", ".#.", "#.#", "#.#");
        G('Y', "#.#", "#.#", ".#.", ".#.", ".#."); G('Z', "###", "..#", ".#.", "#..", "###");
        G('0', "###", "#.#", "#.#", "#.#", "###"); G('1', ".#.", "##.", ".#.", ".#.", "###");
        G('2', "##.", "..#", ".#.", "#..", "###"); G('3', "##.", "..#", ".#.", "..#", "##.");
        G('4', "#.#", "#.#", "###", "..#", "..#"); G('5', "###", "#..", "##.", "..#", "##.");
        G('6', ".##", "#..", "###", "#.#", "###"); G('7', "###", "..#", ".#.", ".#.", ".#.");
        G('8', "###", "#.#", "###", "#.#", "###"); G('9', "###", "#.#", "###", "..#", "##.");
        G('-', "...", "...", "###", "...", "..."); G('_', "...", "...", "...", "...", "###");
        G('.', "...", "...", "...", "...", ".#."); G(' ', "...", "...", "...", "...", "...");
        return d;
    }
}
