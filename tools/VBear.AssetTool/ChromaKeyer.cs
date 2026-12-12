namespace VBear.AssetTool;

/// <summary>Parameters of the background removal. Every value ends up in report.json.</summary>
public sealed class KeyingOptions
{
    /// <summary>Flow blue screen used by the built-in bears.</summary>
    public static readonly Rgb DefaultBackground = new(0x00, 0x47, 0xBB);

    /// <summary>Background colour. Ignored when <see cref="EstimateBackground"/> is true.</summary>
    public Rgb Background { get; set; } = DefaultBackground;

    /// <summary>Estimate the background colour from the four image corners.</summary>
    public bool EstimateBackground { get; set; }

    /// <summary>RGB distance up to and including this value is background (alpha 0), image-wide.</summary>
    public double LowThreshold { get; set; } = 60;

    /// <summary>
    /// Edge pixels (within <see cref="EdgeRadius"/> of background) farther than this from the
    /// background colour are treated as solid and left untouched. Keeps the glowing V mark intact.
    /// </summary>
    public double HighThreshold { get; set; } = 140;

    /// <summary>How many pixels from the background the soft-edge band reaches.</summary>
    public int EdgeRadius { get; set; } = 2;

    /// <summary>Clamp the screen colour's dominant channel on silhouette pixels (see ChromaKeyer.Despill).</summary>
    public bool Despill { get; set; } = true;

    /// <summary>Window radius used to estimate the foreground colour next to an edge pixel.</summary>
    public int SamplingRadius { get; set; } = 4;

    public void Validate()
    {
        if (LowThreshold < 0 || LowThreshold > 441) throw new ArgumentException("low must be between 0 and 441.");
        if (HighThreshold < LowThreshold || HighThreshold > 442) throw new ArgumentException("high must be between low and 442.");
        if (EdgeRadius < 0 || EdgeRadius > 8) throw new ArgumentException("radius must be between 0 and 8.");
        if (SamplingRadius < 1 || SamplingRadius > 16) throw new ArgumentException("sampling radius must be between 1 and 16.");
    }
}

/// <summary>Measurements for one keyed image, written into report.json.</summary>
public sealed class KeyingStats
{
    public required string BackgroundHex { get; init; }
    public required string BackgroundSource { get; init; }
    public double? CornerSpread { get; init; }
    public double TransparentRatio { get; init; }
    public double PartialRatio { get; init; }
    public double OpaqueRatio { get; init; }
    public int BackgroundRegions { get; init; }
    public int EnclosedBackgroundRegions { get; init; }
    public int EnclosedBackgroundPixels { get; init; }
    public int LargestEnclosedRegionPixels { get; init; }
    public double? MinDistanceOfOpaquePixels { get; init; }
    public int GlowPixels { get; init; }
    public int GlowPixelsLost { get; init; }
    public bool GlowHoleHint { get; init; }
    /// <summary>Up to five "x,y" positions of glow pixels that lost opacity, to find the hole.</summary>
    public List<string> GlowLostExamples { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
}

public sealed record KeyingResult(RgbaImage Image, KeyingStats Stats);

/// <summary>
/// Whole-image colour distance keying. Every pixel is classified by its RGB distance to the
/// background colour, so background trapped between chair legs is removed too (this is not a
/// flood fill from the border). Pixels next to the background get a soft alpha and the
/// background colour is un-mixed from them (despill).
/// </summary>
public static class ChromaKeyer
{
    public static KeyingResult Key(RgbaImage src, KeyingOptions options)
    {
        options.Validate();
        int w = src.Width, h = src.Height, n = w * h;
        var px = src.Pixels;

        Rgb bg;
        string source;
        double? spread = null;
        var warnings = new List<string>();
        if (options.EstimateBackground)
        {
            (bg, spread) = EstimateFromCorners(src);
            source = "corners";
            if (spread > 30)
                warnings.Add($"四角顏色差 {spread:F0}，底色估計不可靠。");
        }
        else
        {
            bg = options.Background;
            source = bg == KeyingOptions.DefaultBackground ? "default" : "explicit";
        }

        // 1. Distance of every pixel to the background colour.
        var dist = new float[n];
        for (int i = 0; i < n; i++)
        {
            int o = i * 4;
            double dr = px[o] - bg.R, dg = px[o + 1] - bg.G, db = px[o + 2] - bg.B;
            dist[i] = (float)Math.Sqrt(dr * dr + dg * dg + db * db);
        }

        // 2. Core background: image-wide, not only from the border.
        var core = new bool[n];
        for (int i = 0; i < n; i++)
            core[i] = dist[i] <= options.LowThreshold || px[i * 4 + 3] == 0;

        // 3. Soft-edge band: within EdgeRadius (8-neighbourhood) of the core.
        var steps = new sbyte[n];
        Array.Fill(steps, (sbyte)-1);
        var queue = new Queue<int>();
        for (int i = 0; i < n; i++)
            if (core[i]) { steps[i] = 0; queue.Enqueue(i); }
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            if (steps[i] >= options.EdgeRadius) continue;
            int x = i % w, y = i / w;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if ((dx == 0 && dy == 0) || nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    int j = ny * w + nx;
                    if (steps[j] >= 0) continue;
                    steps[j] = (sbyte)(steps[i] + 1);
                    queue.Enqueue(j);
                }
        }

        var zone = new bool[n];
        var solid = new bool[n];
        for (int i = 0; i < n; i++)
        {
            if (core[i]) continue;
            bool inBand = steps[i] > 0;
            if (inBand && dist[i] <= options.HighThreshold) zone[i] = true;
            else if (dist[i] > options.HighThreshold) solid[i] = true;
        }

        // 4. Build the output.
        var outImg = new RgbaImage(w, h);
        var op = outImg.Pixels;
        for (int i = 0; i < n; i++)
        {
            int o = i * 4;
            if (core[i]) continue; // RGBA all zero
            byte srcA = px[o + 3];
            if (!zone[i])
            {
                op[o] = px[o]; op[o + 1] = px[o + 1]; op[o + 2] = px[o + 2]; op[o + 3] = srcA;
                // Solid pixels right at the silhouette still carry a little of the screen colour.
                if (options.Despill && steps[i] > 0) Despill(op, o, bg);
                continue;
            }

            int x = i % w, y = i / w;
            double a;
            double fr = 0, fg = 0, fb = 0;
            int cnt = 0;
            int r = options.SamplingRadius;
            for (int yy = Math.Max(0, y - r); yy <= Math.Min(h - 1, y + r); yy++)
                for (int xx = Math.Max(0, x - r); xx <= Math.Min(w - 1, x + r); xx++)
                {
                    int j = yy * w + xx;
                    if (!solid[j]) continue;
                    fr += px[j * 4]; fg += px[j * 4 + 1]; fb += px[j * 4 + 2];
                    cnt++;
                }

            double cr = px[o] - bg.R, cg = px[o + 1] - bg.G, cb = px[o + 2] - bg.B;
            if (cnt > 0)
            {
                double vr = fr / cnt - bg.R, vg = fg / cnt - bg.G, vb = fb / cnt - bg.B;
                double denom = vr * vr + vg * vg + vb * vb;
                a = denom > 1e-6 ? (cr * vr + cg * vg + cb * vb) / denom : 1;
            }
            else
            {
                a = (dist[i] - options.LowThreshold) / Math.Max(1e-6, options.HighThreshold - options.LowThreshold);
            }
            a = Math.Clamp(a, 0, 1);
            if (a < 0.04) continue;           // effectively background
            if (a > 0.98) a = 1;

            double inv = 1 - a;
            op[o] = ToByte((px[o] - inv * bg.R) / a);
            op[o + 1] = ToByte((px[o + 1] - inv * bg.G) / a);
            op[o + 2] = ToByte((px[o + 2] - inv * bg.B) / a);
            op[o + 3] = (byte)Math.Min((int)srcA, (int)Math.Round(a * 255));
            if (options.Despill) Despill(op, o, bg);
        }

        return new KeyingResult(outImg, Measure(src, outImg, dist, bg, source, spread, warnings));
    }

    /// <summary>
    /// Suppress the screen colour on silhouette pixels: the screen's dominant channel may not exceed the
    /// larger of the other two (blue or green rim), and for a green screen it may not fall below the
    /// smaller of them either (the magenta rim that over-subtracting green leaves behind). The bears' fur and
    /// outline are neutral or brown, so they are never touched; only band pixels next to the background are.
    /// </summary>
    private static void Despill(byte[] p, int o, Rgb bg)
    {
        int[] bgc = [bg.R, bg.G, bg.B];
        int d = 0;
        for (int c = 1; c < 3; c++) if (bgc[c] > bgc[d]) d = c;
        int e1 = (d + 1) % 3, e2 = (d + 2) % 3;
        if (bgc[d] - Math.Max(bgc[e1], bgc[e2]) < 60) return; // no clearly dominant channel, nothing to suppress
        int hi = Math.Max(p[o + e1], p[o + e2]), lo = Math.Min(p[o + e1], p[o + e2]);
        if (p[o + d] > hi) p[o + d] = (byte)hi;
        else if (d == 1 && p[o + d] < lo) p[o + d] = (byte)lo;
    }

    private static byte ToByte(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);

    /// <summary>Median colour of an 8x8 block in each corner; spread is the largest distance between corners.</summary>
    public static (Rgb Colour, double Spread) EstimateFromCorners(RgbaImage img)
    {
        int bs = Math.Max(1, Math.Min(8, Math.Min(img.Width, img.Height) / 4));
        var rs = new List<int>(); var gs = new List<int>(); var bsList = new List<int>();
        var corners = new List<(double r, double g, double b)>();
        int[] xs = [0, img.Width - bs];
        int[] ys = [0, img.Height - bs];
        foreach (var cy in ys)
            foreach (var cx in xs)
            {
                var cr = new List<int>(); var cg = new List<int>(); var cb = new List<int>();
                for (int y = cy; y < cy + bs; y++)
                    for (int x = cx; x < cx + bs; x++)
                    {
                        var p = img.Get(x, y);
                        cr.Add(p.R); cg.Add(p.G); cb.Add(p.B);
                    }
                corners.Add((Median(cr), Median(cg), Median(cb)));
                rs.AddRange(cr); gs.AddRange(cg); bsList.AddRange(cb);
            }
        double spread = 0;
        for (int i = 0; i < corners.Count; i++)
            for (int j = i + 1; j < corners.Count; j++)
            {
                double dr = corners[i].r - corners[j].r, dg = corners[i].g - corners[j].g, db = corners[i].b - corners[j].b;
                spread = Math.Max(spread, Math.Sqrt(dr * dr + dg * dg + db * db));
            }
        return (new Rgb((byte)Median(rs), (byte)Median(gs), (byte)Median(bsList)), spread);
    }

    private static double Median(List<int> v)
    {
        v.Sort();
        return v[v.Count / 2];
    }

    // ---------- measurements ----------
    private static KeyingStats Measure(RgbaImage src, RgbaImage dst, float[] dist, Rgb bg,
        string source, double? spread, List<string> warnings)
    {
        int w = dst.Width, h = dst.Height, n = w * h;
        var op = dst.Pixels;
        var sp = src.Pixels;
        int transparent = 0, partial = 0, opaque = 0;
        double minOpaque = double.MaxValue;
        for (int i = 0; i < n; i++)
        {
            byte a = op[i * 4 + 3];
            if (a == 0) transparent++;
            else if (a == 255) { opaque++; if (dist[i] < minOpaque) minOpaque = dist[i]; }
            else partial++;
        }

        // Connected regions (4-neighbourhood) of fully transparent pixels.
        var label = new int[n];
        int regions = 0, enclosed = 0, enclosedPixels = 0, largestEnclosed = 0;
        var outer = new bool[n];
        var stack = new Stack<int>();
        for (int s = 0; s < n; s++)
        {
            if (op[s * 4 + 3] != 0 || label[s] != 0) continue;
            regions++;
            int id = regions, size = 0;
            bool touchesBorder = false;
            var members = new List<int>();
            label[s] = id; stack.Push(s);
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                size++; members.Add(i);
                int x = i % w, y = i / w;
                if (x == 0 || y == 0 || x == w - 1 || y == h - 1) touchesBorder = true;
                if (x > 0) Visit(i - 1);
                if (x < w - 1) Visit(i + 1);
                if (y > 0) Visit(i - w);
                if (y < h - 1) Visit(i + w);
            }
            if (touchesBorder) foreach (var m in members) outer[m] = true;
            else
            {
                enclosed++; enclosedPixels += size;
                largestEnclosed = Math.Max(largestEnclosed, size);
            }

            void Visit(int j)
            {
                if (op[j * 4 + 3] == 0 && label[j] == 0) { label[j] = id; stack.Push(j); }
            }
        }

        // Pixels within 3 px of the outer background are silhouette edge, not "holes".
        var nearOuter = new bool[n];
        const int exempt = 3;
        for (int i = 0; i < n; i++)
        {
            if (!outer[i]) continue;
            int x = i % w, y = i / w;
            for (int yy = Math.Max(0, y - exempt); yy <= Math.Min(h - 1, y + exempt); yy++)
                for (int xx = Math.Max(0, x - exempt); xx <= Math.Min(w - 1, x + exempt); xx++)
                    nearOuter[yy * w + xx] = true;
        }

        // Glow = bright, saturated pixels whose hue differs from the background (the V mark).
        double bgHue = Hue(bg.R, bg.G, bg.B, out _, out _);
        int glow = 0, lost = 0;
        var lostExamples = new List<string>();
        for (int i = 0; i < n; i++)
        {
            if (nearOuter[i]) continue;
            int o = i * 4;
            int r = sp[o], g = sp[o + 1], b = sp[o + 2];
            int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            if (max < 190 || (max - min) < 0.4 * max) continue;
            double hue = Hue(r, g, b, out _, out _);
            double dh = Math.Abs(hue - bgHue); if (dh > 180) dh = 360 - dh;
            if (dh < 20 && dist[i] <= 100) continue;
            glow++;
            if (op[o + 3] != 255)
            {
                lost++;
                if (lostExamples.Count < 5) lostExamples.Add($"{i % w},{i / w}");
            }
        }

        if ((double)transparent / n < 0.2)
            warnings.Add("透明比例低於 20%，底色可能設錯或這張不是純色底。");
        if ((double)transparent / n > 0.9)
            warnings.Add("透明比例高於 90%，主體可能被吃掉。");

        return new KeyingStats
        {
            BackgroundHex = bg.ToHex(),
            BackgroundSource = source,
            CornerSpread = spread,
            TransparentRatio = Math.Round((double)transparent / n, 4),
            PartialRatio = Math.Round((double)partial / n, 4),
            OpaqueRatio = Math.Round((double)opaque / n, 4),
            BackgroundRegions = regions,
            EnclosedBackgroundRegions = enclosed,
            EnclosedBackgroundPixels = enclosedPixels,
            LargestEnclosedRegionPixels = largestEnclosed,
            MinDistanceOfOpaquePixels = opaque > 0 ? Math.Round(minOpaque, 1) : null,
            GlowPixels = glow,
            GlowPixelsLost = lost,
            GlowHoleHint = lost > 0,
            GlowLostExamples = lostExamples,
            Warnings = warnings
        };
    }

    private static double Hue(int r, int g, int b, out double s, out double v)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf)), min = Math.Min(rf, Math.Min(gf, bf));
        double d = max - min;
        v = max; s = max <= 0 ? 0 : d / max;
        if (d <= 1e-9) return 0;
        double hh = max == rf ? ((gf - bf) / d) % 6 : max == gf ? (bf - rf) / d + 2 : (rf - gf) / d + 4;
        hh *= 60; if (hh < 0) hh += 360;
        return hh;
    }
}
