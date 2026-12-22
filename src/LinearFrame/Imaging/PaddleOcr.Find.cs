using System.Buffers;
using System.Diagnostics;
using System.Windows;

namespace LinearFrame.Imaging;

/// <summary>Finding the lines of text in a picture (PP-OCR's detector) and cutting them out straight.</summary>
internal static partial class PaddleOcr
{
    // How big the detector sees the picture: small ones enlarged (up to three times: letters as tall as a hand are no lines
    // of text to it any more), big ones shrunk - a photo to 2000 px (its letters are big enough then, and the small print
    // of a label is still there), a screen not below its own size up to 4K (13 px letters on a 4K screen would be gone at
    // half the size). A big screen goes through in stripes: no more memory than for a small one.
    private const int FindMinSide = 736, FindMaxGrow = 3, FindMaxPhoto = 2000, FindMaxScreen = 4000;
    private const int StripeArea = 1_600_000, StripeOverlap = 96;
    // thresholds of the detector (from its own configuration file)
    private const float BinThresh = 0.2f, BoxThresh = 0.4f;
    private const double UnclipRatio = 1.4;
    private const int MinBoxSide = 2, MaxLines = 3000;

    private static readonly float[] FindMean = { 0.485f, 0.456f, 0.406f }, FindStd = { 0.229f, 0.224f, 0.225f };

    /// <summary>Transparent pixels on white (a logo, a sticker) - the models read opaque pictures.</summary>
    private static PixelBuffer Opaque(PixelBuffer px)
    {
        var d = px.Data;
        bool clear = false;
        for (int i = 3; i < d.Length; i += 4) if (d[i] != 255) { clear = true; break; }
        if (!clear) return px;
        var o = new PixelBuffer(px.Width, px.Height);
        var e = o.Data;
        for (int i = 0; i < d.Length; i += 4)
        {
            int a = d[i + 3], na = 255 - a;
            e[i] = (byte)((d[i] * a + 255 * na + 127) / 255);
            e[i + 1] = (byte)((d[i + 1] * a + 255 * na + 127) / 255);
            e[i + 2] = (byte)((d[i + 2] * a + 255 * na + 127) / 255);
            e[i + 3] = 255;
        }
        return o;
    }

    /// <summary>
    /// The picture's colour at (<paramref name="x"/>, <paramref name="y"/>) - pixel centres at .5 - averaged over a
    /// footprint of <paramref name="fx"/>×<paramref name="fy"/> source pixels when shrinking (no shimmer on small text).
    /// Outside the picture its edge continues.
    /// </summary>
    private static void Sample(PixelBuffer px, double x, double y, double fx, double fy, out float b, out float g, out float r)
    {
        int nx = fx > 1.5 ? Math.Min(4, (int)Math.Ceiling(fx)) : 1, ny = fy > 1.5 ? Math.Min(4, (int)Math.Ceiling(fy)) : 1;
        float sb = 0, sg = 0, sr = 0;
        var d = px.Data;
        int w = px.Width, h = px.Height;
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                double sx = x + (nx == 1 ? 0 : ((i + 0.5) / nx - 0.5) * fx) - 0.5;
                double sy = y + (ny == 1 ? 0 : ((j + 0.5) / ny - 0.5) * fy) - 0.5;
                if (sx < 0) sx = 0; else if (sx > w - 1) sx = w - 1;
                if (sy < 0) sy = 0; else if (sy > h - 1) sy = h - 1;
                int x0 = (int)sx, y0 = (int)sy;
                int x1 = x0 + 1 < w ? x0 + 1 : x0, y1 = y0 + 1 < h ? y0 + 1 : y0;
                float ax = (float)(sx - x0), ay = (float)(sy - y0);
                int i00 = (y0 * w + x0) * 4, i10 = (y0 * w + x1) * 4, i01 = (y1 * w + x0) * 4, i11 = (y1 * w + x1) * 4;
                float w00 = (1 - ax) * (1 - ay), w10 = ax * (1 - ay), w01 = (1 - ax) * ay, w11 = ax * ay;
                sb += d[i00] * w00 + d[i10] * w10 + d[i01] * w01 + d[i11] * w11;
                sg += d[i00 + 1] * w00 + d[i10 + 1] * w10 + d[i01 + 1] * w01 + d[i11 + 1] * w11;
                sr += d[i00 + 2] * w00 + d[i10 + 2] * w10 + d[i01 + 2] * w01 + d[i11 + 2] * w11;
            }
        float n = nx * ny;
        b = sb / n;
        g = sg / n;
        r = sr / n;
    }

    // ------------------------------------------------------------------ the detector

    /// <summary>
    /// A text line in the picture: its corners (picture pixels) as its reader sees them - top-left, top-right, bottom-right,
    /// bottom-left of the letters. For a line running down the page "top-left" is a corner on its right side.
    /// </summary>
    private readonly record struct Quad(Point TL, Point TR, Point BR, Point BL);

    /// <summary>A found line: a rectangle at any angle - centre, its long axis, half length and half width.</summary>
    private readonly record struct RotRect(Point Centre, Vector Axis, double HalfLong, double HalfShort);

    /// <summary>
    /// Every line of text in the picture. A line running up or down the page comes both ways round (which way its letters
    /// stand shows only when they are read).
    /// </summary>
    private static List<(Quad Main, Quad? Flipped)> Find(PixelBuffer px, bool screen, CancellationToken ct, out string info)
    {
        var sw = Stopwatch.StartNew();
        int w = px.Width, h = px.Height;
        // a margin around the picture (its edge pixels continued): text at the very edge of a tight selection is still found
        int pad = Math.Clamp(Math.Min(w, h) / 16, 16, 32);
        int pw = w + 2 * pad, ph = h + 2 * pad;
        int maxSide = screen ? FindMaxScreen : FindMaxPhoto;
        double k = Math.Min(pw, ph) < FindMinSide ? (double)FindMinSide / Math.Min(pw, ph) : 1;
        // (a long thin strip is not blown up beyond what a photo gets)
        if (k > 1) k = Math.Max(1, Math.Min(Math.Min(k, FindMaxGrow), (double)FindMaxPhoto / Math.Max(pw, ph)));
        if (Math.Max(pw, ph) * k > maxSide) k = (double)maxSide / Math.Max(pw, ph);
        int W = Math.Max(32, (int)Math.Round(pw * k / 32) * 32), H = Math.Max(32, (int)Math.Round(ph * k / 32) * 32);
        double sx = (double)pw / W, sy = (double)ph / H; // detector pixel → padded picture pixel

        var prob = ArrayPool<float>.Shared.Rent(W * H);
        try
        {
            // stripes across the picture, each seeing a bit of its neighbours: a line on a border is whole in one of them
            // (not for photos: their letters can be taller than that bit)
            int stripes = screen ? Math.Max(1, (int)Math.Ceiling((double)W * H / StripeArea)) : 1;
            int step = Math.Max(StripeOverlap * 2, (H + stripes * 32 - 1) / stripes / 32 * 32);
            for (int top = 0; top < H; top += step)
            {
                ct.ThrowIfCancellationRequested();
                int bottom = top + step >= H - StripeOverlap ? H : top + step; // no thin rest
                int from = Math.Max(0, top - StripeOverlap), to = Math.Min(H, bottom + StripeOverlap);
                FindStripe(px, prob, W, from, to, top, bottom, sx, sy, pad, last: bottom == H);
                if (bottom == H) break;
            }
            long modelMs = sw.ElapsedMilliseconds;
            if (DumpDir != null) DumpMap(prob, W, H, $"find-{W}x{H}.png");
            ct.ThrowIfCancellationRequested();
            var quads = Boxes(prob, W, H, (sx + sy) / 2, p => new Point(p.X * sx - pad, p.Y * sy - pad));
            info = $"{W}×{H}: {modelMs} ms, boxes {sw.ElapsedMilliseconds - modelMs} ms";
            return quads;
        }
        finally { ArrayPool<float>.Shared.Return(prob); }
    }

    /// <summary>Rows <paramref name="from"/>..<paramref name="to"/> go through the detector; of the answer the rows <paramref name="top"/>..<paramref name="bottom"/> are kept.</summary>
    private static void FindStripe(PixelBuffer px, float[] prob, int W, int from, int to, int top, int bottom, double sx, double sy, int pad, bool last)
    {
        int rows = to - from, plane = W * rows;
        var input = ArrayPool<float>.Shared.Rent(3 * plane);
        try
        {
            Parallel.For(0, rows, new ParallelOptions { MaxDegreeOfParallelism = Cores }, y =>
            {
                for (int x = 0; x < W; x++)
                {
                    Sample(px, (x + 0.5) * sx - pad, (from + y + 0.5) * sy - pad, sx, sy, out float b, out float g, out float r);
                    int o = y * W + x;
                    // BGR planes, ImageNet mean / std per plane - how PaddleOCR feeds its detector
                    input[o] = (b / 255f - FindMean[0]) / FindStd[0];
                    input[plane + o] = (g / 255f - FindMean[1]) / FindStd[1];
                    input[2 * plane + o] = (r / 255f - FindMean[2]) / FindStd[2];
                }
            });
            _find!.Run(input, new long[] { 1, 3, rows, W }, (data, shape) =>
            {
                if (shape[^1] != W || shape[^2] != rows) throw new InvalidOperationException("The detector's answer has another size than its question");
                data.Slice((top - from) * W, (bottom - top) * W).CopyTo(prob.AsSpan(top * W));
            }, tidy: last);
        }
        finally { ArrayPool<float>.Shared.Return(input); }
    }

    /// <summary>The blobs of text pixels as rectangles in the picture (<paramref name="back"/>: detector pixel → picture pixel).</summary>
    private static List<(Quad Main, Quad? Flipped)> Boxes(float[] prob, int W, int H, double scale, Func<Point, Point> back)
    {
        var mask = new byte[W * H];
        for (int i = 0; i < mask.Length; i++) mask[i] = prob[i] > BinThresh ? (byte)1 : (byte)0;
        var quads = new List<(Quad Main, Quad? Flipped)>();
        var stack = new Stack<int>();
        var pixels = new List<int>();
        for (int start = 0; start < mask.Length && quads.Count < MaxLines; start++)
        {
            if (mask[start] == 0) continue;
            // one connected blob (8 neighbours); visited pixels are cleared
            pixels.Clear();
            mask[start] = 0;
            stack.Push(start);
            while (stack.Count > 0)
            {
                int p = stack.Pop();
                pixels.Add(p);
                int py = p / W, pxx = p - py * W;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int yy = py + dy;
                    if (yy < 0 || yy >= H) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int xx = pxx + dx;
                        if (xx < 0 || xx >= W) continue;
                        int q = yy * W + xx;
                        if (mask[q] == 0) continue;
                        mask[q] = 0;
                        stack.Push(q);
                    }
                }
            }
            if (pixels.Count < 6 || !BoxOf(pixels, W, prob, out var rect)) continue;
            var (main, flipped) = Orient(rect, back);
            if (Dist(main.TL, main.TR) <= 3 || Dist(main.TL, main.BL) <= 3) continue;
            quads.Add((main, flipped));
        }
        return quads;
    }

    /// <summary>
    /// The blob's smallest rotated rectangle, grown back to the size of the text (DB "unclip": the detector marks a shrunk
    /// core of each line). False for specks and weak finds - scored by the mean text probability of the blob itself
    /// (PaddleOCR's "slow" score), so a bent line - small digits along a barcode, bigger ones after them - isn't punished
    /// for the empty corners of its rectangle.
    /// </summary>
    private static bool BoxOf(List<int> pixels, int W, float[] prob, out RotRect rect)
    {
        rect = default;
        // the blob's outline is enough for its hull: the leftmost and rightmost pixel of every row
        int minY = int.MaxValue, maxY = int.MinValue;
        double sum = 0;
        foreach (int p in pixels)
        {
            int y = p / W;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
            sum += prob[p];
        }
        if (sum / pixels.Count < BoxThresh) return false;
        int rows = maxY - minY + 1;
        var left = new int[rows];
        var right = new int[rows];
        Array.Fill(left, int.MaxValue);
        Array.Fill(right, int.MinValue);
        foreach (int p in pixels)
        {
            int y = p / W, x = p - y * W, r = y - minY;
            if (x < left[r]) left[r] = x;
            if (x > right[r]) right[r] = x;
        }
        var pts = new List<Point>(rows * 2);
        for (int r = 0; r < rows; r++)
        {
            if (left[r] == int.MaxValue) continue;
            pts.Add(new Point(left[r], minY + r));
            if (right[r] != left[r]) pts.Add(new Point(right[r], minY + r));
        }
        var hull = Hull(pts);
        if (hull.Count < 3) return false;

        // rotating calipers: the hull edge whose direction gives the smallest rectangle
        double best = double.MaxValue;
        Vector bu = default, bv = default;
        double a0 = 0, a1 = 0, b0 = 0, b1 = 0;
        for (int i = 0; i < hull.Count; i++)
        {
            var e = hull[(i + 1) % hull.Count] - hull[i];
            double len = e.Length;
            if (len < 1e-9) continue;
            var u = e / len;
            var v = new Vector(-u.Y, u.X);
            Extent(hull, u, out double mina, out double maxa);
            Extent(hull, v, out double minb, out double maxb);
            double area = (maxa - mina) * (maxb - minb);
            if (area < best) { best = area; bu = u; bv = v; a0 = mina; a1 = maxa; b0 = minb; b1 = maxb; }
        }
        // A line that lies level but for a pixel or two at one end (a "g" there, an icon) is level: the smallest rectangle
        // would lean, and a leaning cut trims the letters at the other end.
        double tilt = Math.Min(Math.Abs(bu.X), Math.Abs(bu.Y));
        if (tilt > 0 && tilt * Math.Max(a1 - a0, b1 - b0) <= 2.0)
        {
            bu = new Vector(1, 0);
            bv = new Vector(0, 1);
            Extent(hull, bu, out a0, out a1);
            Extent(hull, bv, out b0, out b1);
        }
        double rw = a1 - a0, rh = b1 - b0;
        if (Math.Min(rw, rh) < MinBoxSide) return false;

        // unclip: grow every side by area × ratio / perimeter
        double d = rw * rh * UnclipRatio / (2 * (rw + rh));
        a0 -= d; a1 += d; b0 -= d; b1 += d;
        if (Math.Min(a1 - a0, b1 - b0) < MinBoxSide + 2) return false;
        // pixel centres → pixel corners (+0.5)
        var centre = (Point)(bu * ((a0 + a1) / 2) + bv * ((b0 + b1) / 2)) + new Vector(0.5, 0.5);
        rect = a1 - a0 >= b1 - b0
            ? new RotRect(centre, bu, (a1 - a0) / 2, (b1 - b0) / 2)
            : new RotRect(centre, bv, (b1 - b0) / 2, (a1 - a0) / 2);
        return true;
    }

    private static void Extent(List<Point> hull, Vector along, out double min, out double max)
    {
        min = double.MaxValue;
        max = double.MinValue;
        foreach (var p in hull)
        {
            double a = p.X * along.X + p.Y * along.Y;
            if (a < min) min = a;
            if (a > max) max = a;
        }
    }

    /// <summary>
    /// A found rectangle's corners in reading order, mapped by <paramref name="back"/>: left to right for a line lying across
    /// the page; for one standing up the page downwards (a line turned clockwise), plus the other way round (turned
    /// counter-clockwise) - only reading it tells which one is right.
    /// </summary>
    private static (Quad Main, Quad? Flipped) Orient(RotRect r, Func<Point, Point> back)
    {
        var u = r.Axis;
        bool upright = r.HalfLong >= 1.5 * r.HalfShort && Math.Abs(u.Y) > Math.Abs(u.X);
        Vector along;
        double ha, hd;
        if (upright)
        {
            along = u.Y >= 0 ? u : -u;
            ha = r.HalfLong;
            hd = r.HalfShort;
        }
        else
        {
            // the axis nearer the horizontal reads left to right
            var v = new Vector(-u.Y, u.X);
            if (Math.Abs(u.X) >= Math.Abs(v.X)) { along = u.X >= 0 ? u : -u; ha = r.HalfLong; hd = r.HalfShort; }
            else { along = v.X >= 0 ? v : -v; ha = r.HalfShort; hd = r.HalfLong; }
        }
        Quad Make(Vector a)
        {
            var down = new Vector(-a.Y, a.X); // the letters' "down": a quarter turn clockwise from the reading direction
            return new Quad(back(r.Centre - a * ha - down * hd), back(r.Centre + a * ha - down * hd),
                back(r.Centre + a * ha + down * hd), back(r.Centre - a * ha + down * hd));
        }
        return (Make(along), upright ? Make(-along) : null);
    }

    /// <summary>Convex hull (Andrew's monotone chain), counter-clockwise.</summary>
    private static List<Point> Hull(List<Point> pts)
    {
        pts.Sort((p, q) => p.X != q.X ? p.X.CompareTo(q.X) : p.Y.CompareTo(q.Y));
        if (pts.Count < 3) return pts;
        static double Cross(Point o, Point a, Point b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var h = new Point[pts.Count * 2];
        int k = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            while (k >= 2 && Cross(h[k - 2], h[k - 1], pts[i]) <= 0) k--;
            h[k++] = pts[i];
        }
        for (int i = pts.Count - 2, t = k + 1; i >= 0; i--)
        {
            while (k >= t && Cross(h[k - 2], h[k - 1], pts[i]) <= 0) k--;
            h[k++] = pts[i];
        }
        return h.Take(k - 1).ToList();
    }

    private static double Dist(Point a, Point b) => (a - b).Length;

    // ------------------------------------------------------------------ a line, cut out

    /// <summary>
    /// A line cut out of the picture, upright, with a little room around it (marks above capitals, tails below): <c>Map(u, v)</c>
    /// - u along the reading direction (0..W), v down the letters (0..H) - gives the picture point.
    /// </summary>
    private sealed class Crop
    {
        /// <summary>Room on every side, as a share of the found line's height.</summary>
        private const double Room = 0.12;

        public readonly Quad Q;
        public readonly double W, H;
        private readonly double _trim; // the room above and below, in crop units: word boxes are drawn without it
        private readonly int _picW, _picH;

        public Crop(Quad found, PixelBuffer px)
        {
            double w = Math.Max(Dist(found.TL, found.TR), Dist(found.BL, found.BR)), h = Math.Max(Dist(found.TL, found.BL), Dist(found.TR, found.BR));
            Vector along = (found.TR - found.TL + (found.BR - found.BL)) / 2, down = (found.BL - found.TL + (found.BR - found.TR)) / 2;
            along *= h * Room / Math.Max(1e-9, along.Length);
            down *= h * Room / Math.Max(1e-9, down.Length);
            Q = new Quad(found.TL - along - down, found.TR + along - down, found.BR + along + down, found.BL - along + down);
            W = w + 2 * h * Room;
            H = h * (1 + 2 * Room);
            _trim = h * Room;
            _picW = px.Width;
            _picH = px.Height;
        }

        /// <summary>A stretch of another line.</summary>
        private Crop(Crop line, double u0, double u1)
        {
            Q = new Quad(line.Map(u0, 0), line.Map(u1, 0), line.Map(u1, line.H), line.Map(u0, line.H));
            W = u1 - u0;
            H = line.H;
            _trim = line._trim;
            _picW = line._picW;
            _picH = line._picH;
        }

        public Crop Part(double u0, double u1) => new(this, Math.Max(0, u0), Math.Min(W, u1));

        /// <summary>The same line without the room above and below.</summary>
        private Crop(Crop line)
        {
            double v0 = line._trim, v1 = line.H - line._trim;
            Q = new Quad(line.Map(0, v0), line.Map(line.W, v0), line.Map(line.W, v1), line.Map(0, v1));
            W = line.W;
            H = v1 - v0;
            _picW = line._picW;
            _picH = line._picH;
        }

        public Crop Tight() => new(this);

        /// <summary>
        /// The middle of the empty stretch between two letters (their middles given), where the line can be cut - or null
        /// when there is none: no column that is about as plain as the paper.
        /// </summary>
        public double? Gap(PixelBuffer px, double from, double to)
        {
            double step = H / ReadHeight;
            int n = (int)((to - from) / step);
            if (n < 5) return null;
            Span<float> ink = n <= 256 ? stackalloc float[n] : new float[n];
            float most = 0, least = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                float lo = float.MaxValue, hi = 0;
                for (int j = 0; j < 20; j++)
                {
                    var p = Map(from + (i + 0.5) * step, H * (0.1 + 0.8 * (j + 0.5) / 20));
                    Sample(px, p.X, p.Y, step, step, out float b, out float g, out float r);
                    float v = 0.11f * b + 0.59f * g + 0.3f * r;
                    if (v < lo) lo = v;
                    if (v > hi) hi = v;
                }
                ink[i] = hi - lo;
                if (ink[i] > most) most = ink[i];
                if (ink[i] < least) least = ink[i];
            }
            if (least > 0.25f * most) return null;
            float plain = least + 0.12f * (most - least);
            int best = 0, at = 0;
            for (int i = 0, run = 0; i < n; i++)
            {
                run = ink[i] <= plain ? run + 1 : 0;
                if (run > best) { best = run; at = i; }
            }
            return best < 3 ? null : from + (at + 1 - best / 2.0) * step;
        }

        /// <summary>How long the line is, measured in its own height.</summary>
        public double Ratio => W / H;

        public Point Map(double u, double v)
        {
            double s = u / W, t = v / H;
            double x = (1 - s) * (1 - t) * Q.TL.X + s * (1 - t) * Q.TR.X + s * t * Q.BR.X + (1 - s) * t * Q.BL.X;
            double y = (1 - s) * (1 - t) * Q.TL.Y + s * (1 - t) * Q.TR.Y + s * t * Q.BR.Y + (1 - s) * t * Q.BL.Y;
            return new Point(x, y);
        }

        public Point Centre => Map(W / 2, H / 2);

        /// <summary>The reading direction in the picture (unit length).</summary>
        public Vector Along
        {
            get
            {
                var d = Map(W, H / 2) - Map(0, H / 2);
                return d.Length < 1e-9 ? new Vector(1, 0) : d / d.Length;
            }
        }

        /// <summary>A stretch of the line as a box in the picture (inside it), the height of the letters.</summary>
        public Rect Box(double u0, double u1)
        {
            double v0 = _trim, v1 = H - _trim;
            u0 = Math.Clamp(u0, Math.Min(_trim, W / 2), Math.Max(W / 2, W - _trim));
            u1 = Math.Clamp(u1, u0, Math.Max(u0, W - _trim));
            var pts = new[] { Map(u0, v0), Map(u1, v0), Map(u1, v1), Map(u0, v1) };
            double l = Math.Clamp(pts.Min(p => p.X), 0, _picW), t = Math.Clamp(pts.Min(p => p.Y), 0, _picH);
            double r = Math.Clamp(pts.Max(p => p.X), 0, _picW), b = Math.Clamp(pts.Max(p => p.Y), 0, _picH);
            return new Rect(l, t, Math.Max(0, r - l), Math.Max(0, b - t));
        }
    }

    // ------------------------------------------------------------------ dev tools

    /// <summary>LF_OCR_DUMP=folder: the dev tools save what the models get and answer.</summary>
    private static readonly string? DumpDir = Environment.GetEnvironmentVariable("LF_OCR_DUMP");

    /// <summary>The detector's text probability as a grey picture.</summary>
    private static void DumpMap(float[] prob, int w, int h, string name)
    {
        try
        {
            Directory.CreateDirectory(DumpDir!);
            var o = new PixelBuffer(w, h);
            for (int i = 0; i < w * h; i++)
            {
                byte v = (byte)Math.Clamp(prob[i] * 255, 0, 255);
                o.Data[i * 4] = o.Data[i * 4 + 1] = o.Data[i * 4 + 2] = v;
                o.Data[i * 4 + 3] = 255;
            }
            File.WriteAllBytes(Path.Combine(DumpDir!, name), ImageIO.EncodePng(o.ToBitmap()));
        }
        catch (Exception ex) { Core.Log.Warn("OCR dump: " + ex.Message); }
    }
}
