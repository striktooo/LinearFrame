using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LinearFrame.Capture;
using LinearFrame.Core;
using LinearFrame.Editor;
using LinearFrame.Imaging;
using LinearFrame.Player;
using LinearFrame.Player.Edit;
using LinearFrame.UI;
using LinearFrame.Viewer;

namespace LinearFrame.Dev;

/// <summary>
/// Developer checks that run without touching the desktop:
///   LinearFrame.exe --make-icon path.ico
///   LinearFrame.exe --selftest outDir
///   LinearFrame.exe --render-ui outDir
/// </summary>
internal static class SelfTest
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr module);
    /// <summary>The next window in the stack of windows (2 = the one below).</summary>
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);

    private static readonly StringBuilder Report = new();
    private static int _failures;

    public static int Run(string[] args)
    {
        try
        {
            switch (args[0])
            {
                case "--make-icon":
                    AppIconArt.WriteIco(args[1]);
                    return 0;
                case "--ocr-exp":
                    return OcrExp(args[1], args[2]);
                case "--ocr-file":
                    return OcrFile(args[1], args[2]);
                case "--ocr-test":
                    return OcrTest(args[1]);
                case "--qr-test":
                    return QrTest(args[1]);
                case "--icon-preview":
                    IconPreview(args[1]);
                    return 0;
                case "--render-ui":
                    RenderUi(args.Length > 1 ? args[1] : ".");
                    return 0;
                case "--marketing":
                    Marketing.Run(args.Length > 1 ? args[1] : ".");
                    return 0;
                case "--compose":
                    Marketing.Compose(args[1], args[2]);
                    return 0;
                default:
                    var dir = args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "linearframe-selftest");
                    Directory.CreateDirectory(dir);
                    RunAll(dir);
                    File.WriteAllText(Path.Combine(dir, "report.txt"), Report.ToString());
                    return _failures;
            }
        }
        catch (Exception ex)
        {
            Report.AppendLine("FATAL " + ex);
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "linearframe-selftest-fatal.txt"), Report.ToString());
            return 99;
        }
    }

    /// <summary>LF_SELFTEST_ONLY="edit,ffmpeg: generate" runs only the checks whose names contain one of the parts.</summary>
    private static readonly string[]? Only = Environment.GetEnvironmentVariable("LF_SELFTEST_ONLY")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static void Check(string name, Func<string> test)
    {
        if (Only != null && !Only.Any(o => name.Contains(o, StringComparison.OrdinalIgnoreCase))) return;
        var sw = Stopwatch.StartNew();
        try
        {
            var info = test();
            Report.AppendLine($"PASS  {name} ({sw.ElapsedMilliseconds} ms) {info}");
        }
        catch (Exception ex)
        {
            _failures++;
            Report.AppendLine($"FAIL  {name} ({sw.ElapsedMilliseconds} ms) {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>A sheet with the app icon and the file icons at several sizes, on light and dark (LinearFrame.exe --icon-preview out.png).</summary>
    private static void IconPreview(string path)
    {
        string[] exts = { ".mp4", ".mkv", ".mov", ".mp3", ".flac", ".m4a", ".jpg", ".png", ".heic", ".gif" };
        int W = 1500, H = 760;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var light = new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF6));
            var dark = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x22));
            dc.DrawRectangle(light, null, new Rect(0, 0, W, H / 2));
            dc.DrawRectangle(dark, null, new Rect(0, H / 2, W, H / 2));
            for (int half = 0; half < 2; half++)
            {
                double y = half * H / 2 + 24;
                double x = 24;
                foreach (int s in new[] { 256, 64, 32, 16 })
                {
                    var bmp = new RenderTargetBitmap(s, s, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(AppIconArt.Draw(s));
                    dc.DrawImage(bmp, new Rect(x, y + (256 - s) / 2.0, s, s));
                    x += s + 18;
                }
                x += 20;
                foreach (var e in exts)
                {
                    foreach (int s in new[] { 96, 32, 16 })
                    {
                        var bmp = new RenderTargetBitmap(s, s, 96, 96, PixelFormats.Pbgra32);
                        bmp.Render(FileTypeIcons.Draw(FileTypeIcons.KindOf(e), e, s));
                        double yy = y + (s == 96 ? 0 : s == 32 ? 110 : 156);
                        double xx = x + (s == 96 ? 0 : (96 - s) / 2.0);
                        dc.DrawImage(bmp, new Rect(xx, yy, s, s));
                    }
                    x += 108;
                    if (x > W - 110) { x = 24 + 256 + 64 + 32 + 16 + 4 * 18 + 20; y += 190; }
                }
            }
        }
        var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        Save(rtb, path);
    }

    /// <summary>Reads every picture listed in dir/cases.json and compares the QR text (LinearFrame.exe --qr-test dir).</summary>
    private static int QrTest(string dir)
    {
        var cases = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(dir, "cases.json")))!;
        var sb = new StringBuilder();
        int ok = 0;
        foreach (var (file, want) in cases)
        {
            var bmp = ImageIO.LoadFull(Path.Combine(dir, file));
            if (bmp == null) { sb.AppendLine($"FAIL  {file}: cannot load"); continue; }
            var px = PixelBuffer.FromBitmap(bmp);
            var sw = Stopwatch.StartNew();
            var codes = QrReader.Read(px);
            long ms = sw.ElapsedMilliseconds;
            string got = string.Join("|", codes.Select(c => c.Text).OrderBy(x => x, StringComparer.Ordinal));
            string expect = string.Join("|", want.Split('|', StringSplitOptions.RemoveEmptyEntries).OrderBy(x => x, StringComparer.Ordinal));
            bool pass = got == expect;
            if (pass) ok++;
            string shown = got.Length > 60 ? got[..60] + "…" : got;
            sb.AppendLine($"{(pass ? "PASS" : "FAIL")}  {file,-18} {px.Width}x{px.Height} {ms,4} ms  {(pass ? shown : $"got '{shown}'")}");
        }
        sb.Insert(0, $"QR: {ok}/{cases.Count}\n");
        File.WriteAllText(Path.Combine(dir, "qr-report.txt"), sb.ToString());
        return cases.Count - ok;
    }

    /// <summary>Renders some text and reads it back (LinearFrame.exe --ocr-test dir).</summary>
    private static int OcrTest(string dir)
    {
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        int fails = 0;
        var samples = new (string Name, string Font, double Size, string Text, int W, int H, double Angle)[]
        {
            ("ui-12px", "Segoe UI", 12, "Plik  Edycja  Widok  Pomoc\nZapisz zmiany przed zamknięciem?\nUstawienia konta: hasło, e-mail, powiadomienia", 520, 90, 0),
            ("doc-pl", "Calibri", 22, "Zażółć gęślą jaźń. Szybki brązowy lis\nprzeskakuje nad leniwym psem 1234.\nKontakt: biuro@example.com, tel. 600 700 800", 760, 150, 0),
            ("code", "Consolas", 15, "var total = items.Sum(x => x.Price * 2);\nif (total > 100) Console.WriteLine(\"ok\");", 640, 70, 0),
            ("tilted", "Segoe UI", 26, "Zdjęcie kartki pod kątem\nteż powinno dać się odczytać", 640, 140, 6),
            ("handwriting-like", "Ink Free", 34, "Kupić mleko i chleb\nspotkanie o 17:30", 620, 160, 0),
            ("arial-14", "Arial", 14, "Faktura VAT nr 2026/11/0457 z dnia 20.11.2026\nNabywca: Jan Kowalski, ul. Długa 15, 00-950 Warszawa\nDo zapłaty: 1 234,56 zł (słownie: tysiąc dwieście)", 620, 80, 0),
            ("times-18", "Times New Roman", 18, "Rozdział pierwszy. Wtedy właśnie poczuł,\nże coś się zmieniło - świat był cichszy niż zwykle.", 600, 70, 0),
            ("condensed", "Bahnschrift SemiCondensed", 20, "Przesyłka kurierska: odbiór w paczkomacie\nKod odbioru 482913, ważny do piątku 23:59", 560, 70, 0),
            ("verdana-11", "Verdana", 11, "Wyślij wiadomość · Odpowiedz wszystkim · Przekaż dalej\nOstatnio widziany: wczoraj o 22:41", 520, 50, 0),
        };
        foreach (var s in samples)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, s.W, s.H));
                if (s.Angle != 0) dc.PushTransform(new RotateTransform(s.Angle, s.W / 2.0, s.H / 2.0));
                var ft = new FormattedText(s.Text, CultureInfo.GetCultureInfo("pl-PL"), FlowDirection.LeftToRight, new Typeface(s.Font), s.Size, Brushes.Black, 1.0);
                dc.DrawText(ft, new Point(16, s.Angle != 0 ? 50 : 8));
                if (s.Angle != 0) dc.Pop();
            }
            var bmp = RenderVisual(dv, s.W, s.H);
            Save(bmp, Path.Combine(dir, s.Name + ".png"));
            var sw = Stopwatch.StartNew();
            var r = TextRecognizer.Recognize(PixelBuffer.FromBitmap(bmp));
            long ms = sw.ElapsedMilliseconds;
            string got = r?.Text.Replace("\r", "") ?? "(no OCR)";
            // a word-level score: how many of the expected words came back exactly
            var want = s.Text.Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var have = got.Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            int hit = want.Count(w => have.Contains(w));
            if (hit < want.Length * 0.8) fails++;
            sb.AppendLine($"== {s.Name}: {hit}/{want.Length} words, {ms} ms, {r?.Lines.Count ?? 0} lines");
            sb.AppendLine(got);
        }
        File.WriteAllText(Path.Combine(dir, "ocr-report.txt"), sb.ToString());
        return fails;
    }

    /// <summary>How many letters have to be changed, added or taken out to get from one text to the other.</summary>
    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int corner = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int up = row[j];
                row[j] = Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1));
                corner = up;
            }
        }
        return row[^1];
    }

    /// <summary>A "photo" of a label: a sheet of paper turned 7° on a brown table, camera noise over it all.</summary>
    private static BitmapSource MakePhotoLabel(string[] lines, string? upright = null)
    {
        const int W = 1200, H = 900;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x6B, 0x5A, 0x4A)), null, new Rect(0, 0, W, H));
            dc.PushTransform(new RotateTransform(-7, W / 2.0, H / 2.0));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF1, 0xEF, 0xEA)), null, new Rect(200, 170, 800, 560));
            double y = 220;
            foreach (var l in lines)
            {
                var ft = new FormattedText(l, CultureInfo.GetCultureInfo("pl-PL"), FlowDirection.LeftToRight, new Typeface("Arial"), 38,
                    new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x26)), 1.0);
                dc.DrawText(ft, new Point(250, y));
                y += 100;
            }
            if (upright != null)
            {
                // a number running down the page, like the one beside a parcel's barcode
                dc.PushTransform(new RotateTransform(90, 950, 200));
                dc.DrawText(new FormattedText(upright, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Arial"), 26,
                    new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x26)), 1.0), new Point(950, 200));
                dc.Pop();
            }
            dc.Pop();
        }
        var px = PixelBuffer.FromBitmap(RenderVisual(dv, W, H));
        var rnd = new Random(7);
        var d = px.Data;
        for (int i = 0; i < d.Length; i += 4)
        {
            int n = rnd.Next(-12, 13);
            for (int c = 0; c < 3; c++) d[i + c] = (byte)Math.Clamp(d[i + c] + n + rnd.Next(-4, 5), 0, 255);
        }
        return px.ToBitmap();
    }

    /// <summary>
    /// OCR of one picture: the text, the time, and a copy with the found words framed (LinearFrame.exe --ocr-file pic outDir).
    /// With a text file that lists pictures, one per line: each one's text in outDir\name\ocr.txt.
    /// </summary>
    private static int OcrFile(string file, string outDir)
    {
        if (file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var pic in File.ReadAllLines(file).Where(l => l.Length > 0)) OcrFile(pic, Path.Combine(outDir, Path.GetFileNameWithoutExtension(pic)));
            return 0;
        }
        Directory.CreateDirectory(outDir);
        var bmp = ImageIO.LoadFull(file) ?? throw new Exception("cannot load " + file);
        var px = PixelBuffer.FromBitmap(bmp);
        TextRecognizer.Recognize(new PixelBuffer(64, 64)); // engine start-up outside the timing
        PaddleOcr.Trace = true;
        var sb = new StringBuilder();
        OcrText? r = null;
        // LF_OCR_RUNS=3: the same picture several times (the first run of a size is slower)
        int runs = int.TryParse(Environment.GetEnvironmentVariable("LF_OCR_RUNS"), out int n) ? Math.Clamp(n, 1, 10) : 1;
        for (int run = 0; run < runs; run++)
        {
            using var self = Process.GetCurrentProcess();
            var cpu = self.TotalProcessorTime;
            var sw = Stopwatch.StartNew();
            r = TextRecognizer.Recognize(px);
            long ms = sw.ElapsedMilliseconds;
            self.Refresh();
            cpu = self.TotalProcessorTime - cpu;
            // what the process keeps afterwards (managed garbage collected first: the rest is the engines' memory)
            GC.Collect();
            GC.WaitForPendingFinalizers();
            self.Refresh();
            sb.AppendLine($"{Path.GetFileName(file)} {px.Width}x{px.Height}: {ms} ms, {cpu.TotalMilliseconds:0} ms CPU, {r?.Lines.Count ?? 0} lines, {r?.Lines.Sum(l => l.Words.Count) ?? 0} words, private {self.PrivateMemorySize64 >> 20} MB after · {PaddleOcr.LastTimings}");
        }
        if (r != null)
            foreach (var l in r.Lines) sb.AppendLine($"[{l.Box.X:0},{l.Box.Y:0} {l.Box.Width:0}x{l.Box.Height:0}] {l.Text}");
        sb.AppendLine().AppendLine("Every line PP-OCR found: how sure, by whom, the reading | the quick reader's (- = not shown)");
        foreach (var (c, text, score, by, quick, shown) in PaddleOcr.LastLines)
            sb.AppendLine(FormattableString.Invariant($" {(shown ? " " : "-")}{score:0.00} {by} [{c.Min(p => p.X):0},{c.Min(p => p.Y):0}-{c.Max(p => p.X):0},{c.Max(p => p.Y):0}]  {text}{(quick == text ? "" : "  |  " + quick)}"));
        File.WriteAllText(Path.Combine(outDir, "ocr.txt"), sb.ToString());
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawImage(bmp, new Rect(0, 0, px.Width, px.Height));
            double t = Math.Max(2, px.Width / 600.0);
            var pen = new Pen(Brushes.Lime, t);
            var fill = new SolidColorBrush(Color.FromArgb(0x40, 0, 255, 0));
            if (r != null)
                foreach (var l in r.Lines)
                    foreach (var w in l.Words) dc.DrawRectangle(fill, pen, w.Box);
            // the detector's lines: blue when read, red when dropped
            foreach (var (c, _, _, _, _, shown) in PaddleOcr.LastLines)
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(c[0], false, true);
                    ctx.PolyLineTo(c.Skip(1).ToList(), true, false);
                }
                dc.DrawGeometry(null, new Pen(shown ? Brushes.DeepSkyBlue : Brushes.Red, t * 0.6), g);
            }
        }
        Save(RenderVisual(dv, px.Width, px.Height), Path.Combine(outDir, "ocr-boxes.png"));
        return 0;
    }

    /// <summary>OCR of one picture prepared in several ways, to see what the engine likes (LinearFrame.exe --ocr-exp pic outDir).</summary>
    private static int OcrExp(string file, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var bmp = ImageIO.LoadFull(file) ?? throw new Exception("cannot load " + file);
        var px = PixelBuffer.FromBitmap(bmp);
        TextRecognizer.RunRaw(new PixelBuffer(64, 64), out _);
        var sb = new StringBuilder();
        PixelBuffer Scale(PixelBuffer p, double k) => ImageOps.Resize(p, (int)(p.Width * k), (int)(p.Height * k));
        PixelBuffer Gray(PixelBuffer p, bool stretch)
        {
            var g = new PixelBuffer(p.Width, p.Height);
            var d = p.Data; var o = g.Data;
            int n = p.Width * p.Height;
            var lum = new byte[n];
            for (int i = 0; i < n; i++) lum[i] = (byte)((d[i * 4 + 2] * 299 + d[i * 4 + 1] * 587 + d[i * 4] * 114) / 1000);
            byte lo = 0, hi = 255;
            if (stretch)
            {
                var h = new int[256]; foreach (var v in lum) h[v]++;
                int acc = 0; for (int i = 0; i < 256; i++) { acc += h[i]; if (acc > n / 100) { lo = (byte)i; break; } }
                acc = 0; for (int i = 255; i >= 0; i--) { acc += h[i]; if (acc > n / 100) { hi = (byte)i; break; } }
            }
            for (int i = 0; i < n; i++)
            {
                int v = hi > lo ? Math.Clamp((lum[i] - lo) * 255 / (hi - lo), 0, 255) : lum[i];
                o[i * 4] = o[i * 4 + 1] = o[i * 4 + 2] = (byte)v; o[i * 4 + 3] = 255;
            }
            return g;
        }
        void Try(string name, PixelBuffer p)
        {
            var sw = Stopwatch.StartNew();
            var lines = TextRecognizer.RunRaw(p, out double angle) ?? new List<OcrLine>();
            long ms = sw.ElapsedMilliseconds;
            int words = lines.Sum(l => l.Words.Count);
            sb.AppendLine($"== {name}: {p.Width}x{p.Height}, {ms} ms, angle {angle:0.0}, {lines.Count} lines, {words} words");
            foreach (var l in lines) sb.AppendLine("   " + l.Text);
        }
        Try("raw", px);
        Try("x0.75", Scale(px, 0.75));
        Try("x0.5", Scale(px, 0.5));
        Try("x1.5", Scale(px, 1.5));
        Try("gray+stretch", Gray(px, true));
        Try("rotate +8", TextRecognizer.RotateForTest(px, 8));
        Try("rotate -8", TextRecognizer.RotateForTest(px, -8));
        Try("rotate +15", TextRecognizer.RotateForTest(px, 15));
        Try("rotate -15", TextRecognizer.RotateForTest(px, -15));
        Try("rotate +90", TextRecognizer.RotateForTest(px, 90));
        File.WriteAllText(Path.Combine(outDir, "ocr-exp.txt"), sb.ToString());
        return 0;
    }

    private static void Save(BitmapSource bmp, string path) => File.WriteAllBytes(path, ImageIO.EncodePng(bmp));

    private static void RunAll(string dir)
    {
        Report.AppendLine($"LinearFrame self-test {DateTime.Now:O}");

        Check("app icon", () =>
        {
            Save(AppIconArt.Render(256), Path.Combine(dir, "icon-256.png"));
            var strip = new DrawingVisual();
            using (var dc = strip.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x34)), null, new Rect(0, 0, 420, 80));
                double x = 10;
                foreach (int s in new[] { 16, 20, 24, 32, 48, 64 })
                {
                    dc.DrawImage(AppIconArt.Render(s), new Rect(x, 8, s, s));
                    x += s + 14;
                }
            }
            Save(RenderVisual(strip, 420, 80), Path.Combine(dir, "icon-sizes.png"));
            var h = AppIconArt.CreateHIcon(16);
            bool ok = h != IntPtr.Zero;
            if (ok) Native.DestroyIcon(h);
            if (!ok) throw new Exception("CreateIconFromResourceEx failed");
            return "hicon ok";
        });

        Check("icon sheet", () =>
        {
            var names = Icons.Names.ToList();
            int cols = 10, cell = 64, rows = (names.Count + cols - 1) / cols;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, cols * cell, rows * cell));
                var face = new Typeface("Segoe UI");
                for (int i = 0; i < names.Count; i++)
                {
                    var iv = new IconView { Icon = names[i], Width = 28, Height = 28, Foreground = Brushes.Black };
                    iv.Measure(new Size(28, 28));
                    iv.Arrange(new Rect(0, 0, 28, 28));
                    var rtbIcon = new RenderTargetBitmap(28, 28, 96, 96, PixelFormats.Pbgra32);
                    rtbIcon.Render(iv);
                    double x = (i % cols) * cell, y = (i / cols) * cell;
                    dc.DrawImage(rtbIcon, new Rect(x + 18, y + 6, 28, 28));
                    var ft = new FormattedText(names[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 9, Brushes.Gray, 1.0);
                    dc.DrawText(ft, new Point(x + (cell - ft.Width) / 2, y + 42));
                }
            }
            Save(RenderVisual(dv, cols * cell, rows * cell), Path.Combine(dir, "icons.png"));
            return $"{names.Count} icons";
        });

        Check("monitors + screen capture", () =>
        {
            var mons = MonitorInfo.All();
            var virt = MonitorInfo.VirtualBounds(mons);
            ScreenCapturer.Capture(virt); // warm-up (first GDI call is slow)
            var sw = Stopwatch.StartNew();
            var pb = ScreenCapturer.Capture(virt);
            long ms = sw.ElapsedMilliseconds;
            // content sanity: not a single flat colour
            var c0 = pb.GetPixel(pb.Width / 3, pb.Height / 3);
            int distinct = 0;
            for (int i = 0; i < 64; i++) if (pb.GetPixel(i * pb.Width / 64, pb.Height / 2) != c0) distinct++;
            var wins = WindowFinder.VisibleWindows();
            return $"{mons.Count} monitors [{string.Join("; ", mons.Select(m => $"{m.Bounds.Width}x{m.Bounds.Height}@{m.Scale:0.##}"))}], virtual {virt.Width}x{virt.Height}, capture {ms} ms, {distinct}/64 varied samples, {wins.Count} windows";
        });

        var ui = MakeFakeUi(520, 300);
        Save(ui.ToBitmap(), Path.Combine(dir, "fake-ui.png"));

        Check("background detection", () =>
        {
            var c = ImageOps.DetectBackground(ui);
            if (Math.Abs(c.R - 0x2B) > 4 || Math.Abs(c.G - 0x2D) > 4 || Math.Abs(c.B - 0x31) > 4) throw new Exception($"got {c}");
            return c.ToString();
        });

        Check("lanczos upscale 4x", () =>
        {
            var big = ImageOps.Resize(ui, ui.Width * 4, ui.Height * 4);
            Save(big.ToBitmap(), Path.Combine(dir, "upscale-4x.png"));
            return $"{big.Width}x{big.Height}";
        });

        Check("lanczos 8K timing", () =>
        {
            var sw = Stopwatch.StartNew();
            var (w, h) = ExportSizes.TargetSize(ExportSize.UHD8K, ui.Width, ui.Height);
            var big = ImageOps.Resize(ui, w, h);
            long t1 = sw.ElapsedMilliseconds;
            var png = ImageIO.EncodePng(big.ToBitmap());
            return $"{w}x{h} resize {t1} ms, png {sw.ElapsedMilliseconds - t1} ms ({png.Length / 1024} KB)";
        });

        Check("export sizes", () =>
        {
            var a = ExportSizes.TargetSize(ExportSize.UHD4K, 800, 450);
            var b = ExportSizes.TargetSize(ExportSize.FullHD, 300, 800);
            if (a != (3840, 2160)) throw new Exception($"4K got {a}");
            if (b.H != 1920) throw new Exception($"portrait FHD got {b}");
            return $"{a} / {b}";
        });

        Check("markup render (all tools, extended frame, 2K)", () =>
        {
            var doc = new MarkupDocument(ui.ToBitmap());
            double u = doc.BaseUnit * 1.8;
            doc.Items.Add(new LineAnnotation { A = new Point(60, 250), B = new Point(200, 150), Arrow = true, Width = u, Color = Color.FromRgb(0xFF, 0x3B, 0x30) });
            doc.Items.Add(new LineAnnotation { A = new Point(40, 118), B = new Point(250, 118), Width = u * 0.7, Color = Color.FromRgb(0x00, 0x7A, 0xFF) });
            doc.Items.Add(new ShapeAnnotation { Rect = new Rect(300, 40, 180, 80), Kind = ShapeKind.Rect, Width = u * 0.8, Color = Color.FromRgb(0x34, 0xC7, 0x59) });
            doc.Items.Add(new ShapeAnnotation { Rect = new Rect(320, 150, 160, 90), Kind = ShapeKind.Ellipse, Width = u * 0.8, Color = Color.FromRgb(0xFF, 0x95, 0x00) });
            doc.Items.Add(new ShapeAnnotation { Rect = new Rect(40, 170, 140, 40), Kind = ShapeKind.Pixelate });
            doc.Items.Add(new StrokeAnnotation { Highlighter = true, Width = u, Color = Color.FromRgb(0xFF, 0xCC, 0x00), Points = { new Point(40, 80), new Point(120, 82), new Point(230, 80) } });
            doc.Items.Add(new StrokeAnnotation { Width = u * 0.6, Color = Color.FromRgb(0xAF, 0x52, 0xDE), Points = { new Point(250, 260), new Point(270, 240), new Point(300, 270), new Point(330, 235) } });
            doc.Items.Add(new CaptionAnnotation { Center = new Point(390, 262), Text = "Kliknij tutaj 👆", Size = 0.07, Color = Colors.White, CanvasWidth = doc.Width, CanvasHeight = doc.Height });
            doc.Items.Add(new CounterAnnotation { Center = new Point(500, 30), Number = 1, Width = u, Color = Color.FromRgb(0xFF, 0x3B, 0x30) });
            doc.Items.Add(new CounterAnnotation { Center = new Point(500, 80), Number = 2, Width = u, Color = Color.FromRgb(0xFF, 0x3B, 0x30) });
            doc.Frame = new Int32Rect(-80, -40, ui.Width + 160, ui.Height + 80);
            var bmp = Exporter.Render(doc, ExportSize.QHD);
            Save(bmp, Path.Combine(dir, "markup-2k.png"));
            var orig = Exporter.Render(doc, ExportSize.Original);
            Save(orig, Path.Combine(dir, "markup-1x.png"));
            return $"{bmp.PixelWidth}x{bmp.PixelHeight}";
        });

        Check("transparent extend", () =>
        {
            var doc = new MarkupDocument(ui.ToBitmap()) { Fill = FillMode.Transparent, Frame = new Int32Rect(-50, -50, ui.Width + 100, ui.Height + 100) };
            var bmp = Exporter.Render(doc, ExportSize.Original);
            var pb = PixelBuffer.FromBitmap(bmp);
            if (pb.GetPixel(2, 2).A != 0) throw new Exception("corner not transparent");
            return "corner alpha 0";
        });

        Check("editor scenario (draw, move, resize, undo/redo, crop+extend 16:9)", () => EditorScenario(dir));

        Check("shortcuts: single key, mouse buttons, settings round-trip", () =>
        {
            var end = new HotkeyGesture(System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.End);
            var m5 = new HotkeyGesture(System.Windows.Input.ModifierKeys.None, HotMouse.XButton2);
            var ctrlM4 = new HotkeyGesture(System.Windows.Input.ModifierKeys.Control, HotMouse.XButton1);
            if (end.ToString() != "End" || !end.IsLoneKey || end.VirtualKey != 0x23) throw new Exception($"End: {end} vk {end.VirtualKey}");
            if (m5.ToString() != L.T("Hotkey.Mouse5") || !m5.IsMouse || m5.IsLoneKey) throw new Exception($"M5: {m5}");
            if (!ctrlM4.ToString().StartsWith("Ctrl + ")) throw new Exception($"Ctrl+M4: {ctrlM4}");
            if (m5.SameAs(ctrlM4) || !m5.SameAs(m5.Clone()) || end.SameAs(m5)) throw new Exception("SameAs");
            foreach (var k in new[] { System.Windows.Input.Key.A, System.Windows.Input.Key.D4, System.Windows.Input.Key.Space, System.Windows.Input.Key.OemTilde, System.Windows.Input.Key.NumPad5 })
                if (!HotkeyBox.IsTypingKey(k)) throw new Exception($"{k} should need a modifier");
            foreach (var k in new[] { System.Windows.Input.Key.End, System.Windows.Input.Key.Home, System.Windows.Input.Key.F13, System.Windows.Input.Key.Snapshot, System.Windows.Input.Key.Pause, System.Windows.Input.Key.Insert })
                if (HotkeyBox.IsTypingKey(k)) throw new Exception($"{k} should work alone");

            var s = new AppSettings { RegionHotkey = end, RegionHotkey2 = m5 };
            var json = System.Text.Json.JsonSerializer.Serialize(s, AppSettings.Json);
            var back = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json, AppSettings.Json)!;
            if (!back.RegionHotkey.SameAs(end) || back.RegionHotkey2.Mouse != HotMouse.XButton2) throw new Exception("round-trip");
            // a 1.0.0 settings file (with the old full-screen shortcut) still loads
            var old = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
                "{\"RegionHotkey\":{\"Modifiers\":\"Control, Shift\",\"Key\":\"D4\"},\"FullscreenHotkey\":{\"Modifiers\":\"Control, Shift\",\"Key\":\"D3\"}}", AppSettings.Json)!;
            if (old.RegionHotkey.ToString() != "Ctrl + Shift + 4" || old.RegionHotkey2 == null || !old.RegionHotkey2.IsEmpty) throw new Exception("old settings");

            // the mouse hook installs and goes away cleanly (no bindings -> nothing is swallowed meanwhile)
            var sw = Stopwatch.StartNew();
            using (var hook = new MouseShortcutHook(IntPtr.Zero, 0))
                if (!hook.IsActive) throw new Exception("mouse hook not installed");
            return $"End / M5 / Ctrl+M4 ok, JSON ok, mouse hook on+off {sw.ElapsedMilliseconds} ms";
        });

        Check("settings: the file is written exactly as before and older files load (generated JSON code)", () =>
        {
            // the way it was done up to 1.2.0: worked out from the classes at run time
            var old = new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
                TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
            };
            var samples = new[]
            {
                new AppSettings(),
                new AppSettings
                {
                    Language = "pl", RegionHotkey = new HotkeyGesture(System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.End),
                    RegionHotkey2 = new HotkeyGesture(System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt, HotMouse.XButton2),
                    ClearClipboardHotkey = new HotkeyGesture(), SaveFolder = @"D:\Zrzuty ekranu\żółć", ImageFormat = ImageFormatKind.Jpg,
                    DefaultExportSize = ExportSize.UHD4K, HdEnabled = true, HdScale = 3, LastUpdateCheckUtc = new DateTime(2026, 11, 20, 18, 5, 9, DateTimeKind.Utc),
                    SkippedUpdate = "1.9.0", PlayerVolume = 62.5, PlayerMuted = true, BannerPath = @"C:\Banery\baner.mov",
                    RecentMedia = { @"C:\Filmy\a b.mp4", @"C:\Muzyka\ąę.mp3" }, RecentEmoji = { "🔥", "❤️", "👍🏽" },
                },
                // keys that have two names (Enter = Return, PageUp = Prior, PrintScreen = Snapshot)
                new AppSettings { RegionHotkey = new HotkeyGesture(System.Windows.Input.ModifierKeys.Shift, System.Windows.Input.Key.Enter),
                    RegionHotkey2 = new HotkeyGesture(System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.Snapshot),
                    ClearClipboardHotkey = new HotkeyGesture(System.Windows.Input.ModifierKeys.Windows | System.Windows.Input.ModifierKeys.Shift, System.Windows.Input.Key.PageUp) },
            };
            foreach (var s in samples)
            {
                string before = System.Text.Json.JsonSerializer.Serialize(s, old);
                string now = System.Text.Json.JsonSerializer.Serialize(s, SettingsJson.Default.AppSettings);
                if (before != now)
                {
                    var a = before.Split('\n'); var b = now.Split('\n');
                    int at = Enumerable.Range(0, Math.Min(a.Length, b.Length)).FirstOrDefault(i => a[i] != b[i], -1);
                    throw new Exception($"the file differs at line {at + 1}: was '{(at >= 0 ? a[at].Trim() : "")}', is '{(at >= 0 ? b[at].Trim() : "")}' ({a.Length} / {b.Length} lines)");
                }
                // a file written the old way reads back the same through the new code, and the other way round
                var back = System.Text.Json.JsonSerializer.Deserialize(before, SettingsJson.Default.AppSettings)!;
                var cross = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(now, old)!;
                if (System.Text.Json.JsonSerializer.Serialize(back, old) != before || System.Text.Json.JsonSerializer.Serialize(cross, old) != before)
                    throw new Exception("a settings file does not read back the same");
            }
            // sloppy hand-edited files: numbers for enums, missing and unknown entries, null lists
            var odd = System.Text.Json.JsonSerializer.Deserialize(
                "{\"ImageFormat\":1,\"DefaultExportSize\":\"QHD\",\"RegionHotkey\":{\"Modifiers\":6,\"Key\":\"F13\"},\"RecentMedia\":null,\"Nonsense\":{\"a\":[1,2]},\"HdScale\":2}",
                SettingsJson.Default.AppSettings)!;
            if (odd.ImageFormat != ImageFormatKind.Jpg || odd.DefaultExportSize != ExportSize.QHD || odd.HdScale != 2 || odd.RecentMedia != null
                || odd.RegionHotkey.Modifiers != (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift) || odd.RegionHotkey.Key != System.Windows.Input.Key.F13)
                throw new Exception("a hand-edited file reads differently");
            return $"{samples.Length} settings files identical to the old format ({System.Text.Json.JsonSerializer.Serialize(samples[1], SettingsJson.Default.AppSettings).Length} characters), old and odd files load";
        });

        Check("live shortcuts: injected Mouse 5 and End fire (and are swallowed)", () =>
        {
            const int MouseMsg = Native.WM_APP + 77;
            int mouseFired = 0, keyFired = 0;
            var sink = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("LinearFrame.TestSink")
            {
                Width = 0, Height = 0, WindowStyle = unchecked((int)Native.WS_POPUP), PositionX = -32000, PositionY = -32000,
            });
            sink.AddHook((IntPtr h, int m, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (m == MouseMsg) { mouseFired++; handled = true; }
                if (m == Native.WM_HOTKEY && w.ToInt32() == 0x7777) { keyFired++; handled = true; }
                return IntPtr.Zero;
            });
            try
            {
                using (var hook = new MouseShortcutHook(sink.Handle, MouseMsg))
                {
                    hook.SetBindings(new[] { (HotMouse.XButton2, 0u) });
                    Inject.MouseX(2);
                    Pump(TimeSpan.FromSeconds(1), () => mouseFired > 0);
                }
                string key;
                if (Native.RegisterHotKey(sink.Handle, 0x7777, 0x4000, 0x23)) // End alone (MOD_NOREPEAT)
                {
                    Inject.Key(0x23, extended: true);
                    Pump(TimeSpan.FromSeconds(1), () => keyFired > 0);
                    Native.UnregisterHotKey(sink.Handle, 0x7777);
                    key = $"End fired {keyFired}×";
                    if (keyFired != 1) throw new Exception(key);
                }
                else key = "End is taken by another app here (skipped)";
                if (mouseFired != 1) throw new Exception($"Mouse 5 fired {mouseFired}×");
                return $"Mouse 5 fired once, {key}";
            }
            finally { sink.Dispose(); }
        });

        Check("displays (read-only)", () =>
        {
            var sw = Stopwatch.StartNew();
            var list = Displays.Query();
            long ms = sw.ElapsedMilliseconds;
            if (!list.Any(d => d.Attached)) throw new Exception("no attached display");
            var v = VirtualScreen.Find();
            return $"{ms} ms: " + string.Join("; ", list.Where(d => d.Attached || d.IsVirtual).Select(d =>
                $"{d.Device.Replace(@"\\.\", "")} {d.Width}x{d.Height}@{d.Frequency} at {d.X},{d.Y} {d.ScalePercent}%{(d.Primary ? " primary" : "")}{(d.IsVirtual ? (d.Attached ? " VIRTUAL" : " VIRTUAL (off)") : "")}"))
                + $"; HD driver present: {HdSetup.DevicePresent()}, virtual screen: {v != null}";
        });

        Check("HD: which window owns a selection", () =>
        {
            Int32Rect R(int x, int y, int w, int h) => new(x, y, w, h);
            var front = new WindowEntry(new IntPtr(1), R(100, 100, 400, 300));
            var back = new WindowEntry(new IntPtr(2), R(0, 0, 1920, 1040));
            var list = new List<WindowEntry> { front, back };
            var inside = HdCapture.PickWindow(list, R(150, 150, 100, 50));
            var behind = HdCapture.PickWindow(list, R(700, 500, 200, 100));
            var crossing = HdCapture.PickWindow(list, R(450, 350, 200, 100));
            var desktop = HdCapture.PickWindow(new List<WindowEntry> { front }, R(900, 700, 50, 50));
            if (inside.Window != front || behind.Window != back) throw new Exception("wrong window");
            if (crossing.Failure != HdFailure.SeveralWindows || desktop.Failure != HdFailure.Desktop) throw new Exception($"{crossing.Failure} / {desktop.Failure}");
            return "front, back, crossing an edge, desktop ok";
        });

        Check("HD: a real 2×/3×/4× render is told apart from a stretched picture and from other content", () =>
        {
            var notes = new List<string>();
            var normal = MakeFakeUi(520, 300, 1, crisp: true); // what is on screen: hinted, pixel-snapped text
            var sel = new Int32Rect(24, 24, 440, 130);
            var frozen = normal.Crop(sel);
            var fg = ImageMatch.ToGray(frozen);
            var fb = ImageMatch.Blur(fg);
            foreach (int k in new[] { 2, 3, 4 })
            {
                int margin = 16 * k, w = sel.Width * k, h = sel.Height * k;
                Int32Rect Area(int shiftX, int shiftY) => new((sel.X - shiftX) * k - margin, (sel.Y - shiftY) * k - margin, w + 2 * margin, h + 2 * margin);

                // a) the app really drew itself k times bigger - and its content sits 3 px right / 2 px up of where expected
                var real = MakeFakeUi(520, 300, k);
                var v = HdCapture.Judge(real.Crop(Area(3, -2)), margin, margin, w, h, k, fg, fb);
                // (hinted on-screen text sits up to a pixel away from where smooth text is - one pixel of play is expected)
                if (!v.Match || Math.Abs(v.Dx - 3) > 1 || Math.Abs(v.Dy + 2) > 1) throw new Exception($"{k}×: real render not found (match {v.Match}, difference {v.Difference:0.0}, alike {v.Similarity:0.00}, shift {v.Dx},{v.Dy})");
                if (!(v.Gain >= HdCapture.GainGood(k))) throw new Exception($"{k}×: real render has gain {v.Gain:0.00}, needs {HdCapture.GainGood(k):0.00}");
                if (v.Crop!.Width != w || v.Crop.Height != h) throw new Exception("crop size");
                if (k == 4) Save(v.Crop.ToBitmap(), Path.Combine(dir, "hd-real-4x.png"));

                // b) Windows only stretched the old picture (an app that ignores the new scaling) - same content, no detail
                var stretched = Stretch(normal, k);
                var v2 = HdCapture.Judge(stretched.Crop(Area(0, 0)), margin, margin, w, h, k, fg, fb);
                if (!v2.Match) throw new Exception($"{k}×: stretched picture should still be recognised (difference {v2.Difference:0.0}, alike {v2.Similarity:0.00})");
                if (!(v2.Gain < HdCapture.GainMin(k))) throw new Exception($"{k}×: a stretched picture passed as real detail (gain {v2.Gain:0.00})");
                if (k == 4) Save(v2.Crop!.ToBitmap(), Path.Combine(dir, "hd-stretched-4x.png"));

                // c) the window shows something else now (same dark theme, other content)
                var other = MakeFakeUi(520, 300, k, variant: true);
                var v3 = HdCapture.Judge(other.Crop(Area(0, 0)), margin, margin, w, h, k, fg, fb);
                if (v3.Match) throw new Exception($"{k}×: other content passed as the selection (difference {v3.Difference:0.0}, alike {v3.Similarity:0.00})");

                notes.Add($"{k}×: real gain {v.Gain:0.00} (alike {v.Similarity:0.00}, difference {v.Difference:0.0}, shift {v.Dx},{v.Dy}), stretched {v2.Gain:0.00}, other content alike {v3.Similarity:0.00}");
            }
            // flat content: nothing to judge, nothing to object to
            var flat = new PixelBuffer(100, 60); flat.ForceOpaque();
            var flatHd = new PixelBuffer(100 * 4 + 128, 60 * 4 + 128); flatHd.ForceOpaque();
            var vf = HdCapture.Judge(flatHd, 64, 64, 400, 240, 4, ImageMatch.ToGray(flat), ImageMatch.Blur(ImageMatch.ToGray(flat)));
            if (!vf.Match || !double.IsNaN(vf.Gain) || vf.Dx != 0 || vf.Dy != 0) throw new Exception("flat content");
            return string.Join("; ", notes);
        });

        Check("HD: driver set-up plumbing (read-only)", () =>
        {
            var (cls, name) = HdSetup.InfClass(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", "display.inf"));
            if (name != "Display" || cls != new Guid("4d36e968-e325-11ce-bfc1-08002be10318")) throw new Exception($"display.inf → {name} {cls}");
            bool present = HdSetup.DevicePresent(), gone = HdSetup.DeviceGone();
            if (present && gone) throw new Exception("the virtual screen is there and gone at the same time");
            var own = System.Xml.Linq.XDocument.Parse(HdSetup.SettingsXml(null));
            var kept = System.Xml.Linq.XDocument.Parse(HdSetup.SettingsXml(
                "<?xml version='1.0' encoding='utf-8'?><vdd_settings><monitors><count>3</count></monitors><global><g_refresh_rate>60</g_refresh_rate><g_refresh_rate>144</g_refresh_rate></global>" +
                "<resolutions><resolution><width>800</width><height>600</height><refresh_rate>30</refresh_rate></resolution></resolutions><options><HardwareCursor>true</HardwareCursor></options></vdd_settings>"));
            foreach (var doc in new[] { own, kept })
            {
                var res = doc.Root!.Element("resolutions")!.Elements("resolution").ToList();
                if (res.Count != 4 || doc.Root.Element("monitors")!.Element("count")!.Value != "1" || doc.Root.Element("global")!.Elements("g_refresh_rate").Count() != 1)
                    throw new Exception("settings XML: " + doc);
                if (!res.Any(r => r.Element("width")!.Value == "7680" && r.Element("height")!.Value == "4320")) throw new Exception("8K mode missing");
            }
            if (kept.Root!.Element("options")?.Element("HardwareCursor")?.Value != "true") throw new Exception("the driver's own settings were not kept");
            return $"display.inf → {name}; driver present: {present}, known to Windows: {!gone}; settings XML ok";
        });

        Check("HD: live round-trip of a window via another monitor (mechanics only, same scaling)", () =>
        {
            var mons = MonitorInfo.All();
            var src = mons.FirstOrDefault(m => m.Primary) ?? mons[0];
            var dst = mons.FirstOrDefault(m => m != src);
            if (dst == null) return "skipped (needs a second monitor)";

            var face = new FontFamily("Segoe UI");
            var panel = new StackPanel { Margin = new Thickness(18), Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2D, 0x31)) };
            panel.Children.Add(new TextBlock { Text = "LinearFrame HD", FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, FontFamily = face });
            panel.Children.Add(new TextBlock { Text = "Okno testowe — przenosiny na drugi ekran i z powrotem.", FontSize = 13, Foreground = Brushes.Gainsboro, FontFamily = face, Margin = new Thickness(0, 8, 0, 12), TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new Border { Height = 44, Width = 200, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromRgb(0x58, 0x65, 0xF2)), HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock { Text = "Zapisz zmiany", Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontFamily = face } });
            double k = src.Scale;
            var win = new Window
            {
                Title = "LinearFrame HD test", Width = 440, Height = 300, Topmost = true, ShowActivated = false, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = (src.WorkArea.X + src.WorkArea.Width / 2 - 220 * k) / k, Top = (src.WorkArea.Y + src.WorkArea.Height / 2 - 150 * k) / k,
                Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2D, 0x31)), Content = panel,
            };
            win.Show();
            try
            {
                Pump(TimeSpan.FromMilliseconds(700), () => false); // let it appear (open animation) and paint
                var hwnd = new System.Windows.Interop.WindowInteropHelper(win).Handle;
                Native.GetWindowRect(hwnd, out var r0);
                var entries = WindowFinder.Snapshot();
                // the inner part of the window, in the monitor's own pixels
                var sel = new Int32Rect(r0.Left + (int)(40 * k) - src.Bounds.X, r0.Top + (int)(60 * k) - src.Bounds.Y, (int)(320 * k), (int)(170 * k));
                var frozen = ScreenCapturer.Capture(new Int32Rect(src.Bounds.X + sel.X, src.Bounds.Y + sel.Y, sel.Width, sel.Height), quiet: true);
                var target = new VirtualScreen.Armed("test", dst.Bounds, dst.WorkArea, (int)Math.Round(dst.Scale * 100), (uint)Math.Round(dst.Scale * 96));

                HdResult? res = null;
                var task = Task.Run(() => res = HdCapture.RenderOn(entries, src, sel, frozen, 1, (_, _, _) => target, sameScaleOk: true, Stopwatch.StartNew()));
                Pump(TimeSpan.FromSeconds(10), () => task.IsCompleted);
                if (!task.IsCompleted) throw new Exception("the round-trip did not finish");
                Pump(TimeSpan.FromMilliseconds(150), () => false);
                Native.GetWindowRect(hwnd, out var r1);
                if (res?.Image == null) throw new Exception($"no picture: {res?.Failure} ({res?.Detail})");
                if (r1.Left != r0.Left || r1.Top != r0.Top || r1.Width != r0.Width || r1.Height != r0.Height) throw new Exception($"window not put back: {r1} instead of {r0}");
                Save(res.Image.ToBitmap(), Path.Combine(dir, "hd-roundtrip.png"));
                return $"{res.Image.Width}x{res.Image.Height} at {res.Scale:0.##}× via {dst.Bounds.Width}x{dst.Bounds.Height}; window back at {r1}; {res.Detail}";
            }
            finally { win.Close(); }
        });

        // dev: the real HD capture (real virtual screen) on test windows in typical places - LF_HD_PROBE=1 only, it puts
        // windows and the virtual screen on the desktop for a while
        if (Environment.GetEnvironmentVariable("LF_HD_PROBE") == "1")
            Check("HD live probe: test windows in several places, real virtual screen", () =>
            {
                // the real monitors only (the virtual screen may still be on the desktop from a capture a moment ago)
                VirtualScreen.Park(force: true);
                Pump(TimeSpan.FromMilliseconds(1500), () => false);
                bool Real(MonitorInfo m)
                {
                    var info = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
                    return Native.GetMonitorInfo(m.Handle, ref info) && !VirtualScreen.IsVirtualDevice(info.szDevice);
                }
                var mons = MonitorInfo.All().Where(Real).OrderBy(m => !m.Primary).ThenBy(m => m.Bounds.X).ToList();
                var face = new FontFamily("Segoe UI");
                FrameworkElement Content()
                {
                    var panel = new StackPanel { Margin = new Thickness(18) };
                    for (int i = 0; i < 14; i++)
                        panel.Children.Add(new TextBlock
                        {
                            Text = $"{i + 1}. Linijka testowa okna HD - ZAŻÓŁĆ gęślą jaźń 0123456789 ({i * 37 % 100}%)",
                            FontSize = 13 + i % 3 * 2, Foreground = Brushes.White, FontFamily = face, Margin = new Thickness(0, 0, 0, 6),
                        });
                    return new Border { Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2D, 0x31)), Child = panel };
                }
                var report = new List<string>();
                // does putting the virtual screen on the desktop move windows by itself? (Windows 11 remembers where
                // windows were per set of monitors)
                if (mons.Count > 1)
                {
                    VirtualScreen.Park(force: true);
                    Pump(TimeSpan.FromMilliseconds(1500), () => false);
                    var probe = new Window { Title = "LinearFrame HD probe", Width = 900, Height = 700, Topmost = true, ShowActivated = false, ShowInTaskbar = false, Content = Content() };
                    probe.Show();
                    var ph = new System.Windows.Interop.WindowInteropHelper(probe).Handle;
                    string Rect() { Native.GetWindowRect(ph, out var r); return $"{r.Left},{r.Top} {r.Width}x{r.Height} dpi {Native.GetDpiForWindow(ph)}"; }
                    string created = Rect();
                    Native.SetWindowPos(ph, IntPtr.Zero, 2930, 206, 900, 700, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                    Pump(TimeSpan.FromMilliseconds(600), () => false);
                    string placed = Rect();
                    var armed = VirtualScreen.Arm(7680, 4320, 400);
                    Pump(TimeSpan.FromMilliseconds(1500), () => false);
                    string attached = Rect();
                    VirtualScreen.Park(force: true);
                    Pump(TimeSpan.FromMilliseconds(1500), () => false);
                    string detached = Rect();
                    probe.Close();
                    report.Add($"attach test: created {created}; placed {placed}; virtual screen {(armed == null ? "-" : $"{armed.Bounds.X},{armed.Bounds.Y}")} on: {attached}; off: {detached}");
                }
                foreach (var (name, mi, fx, fy, w, h, max, s) in new (string, int, double, double, double, double, bool, (double X, double Y, double W, double H))[]
                         {
                             ("middle", 0, 0.3, 0.25, 900, 600, false, (0.1, 0.15, 0.5, 0.4)),
                             ("middle, lower right part", 0, 0.3, 0.25, 900, 600, false, (0.5, 0.6, 0.45, 0.35)),
                             ("bottom right corner", 0, -1, -1, 900, 600, false, (0.5, 0.55, 0.45, 0.4)),
                             ("maximized", 0, 0.2, 0.2, 900, 600, true, (0.1, 0.1, 0.4, 0.3)),
                             ("maximized, bottom", 0, 0.2, 0.2, 900, 600, true, (0.5, 0.75, 0.45, 0.2)),
                             ("second screen, right", 1, -1, 0.2, 900, 700, false, (0.5, 0.3, 0.45, 0.4)),
                             ("second screen, maximized", 1, 0.2, 0.2, 900, 700, true, (0.3, 0.4, 0.45, 0.3)),
                             ("tall, bottom", 0, 0.1, 0.02, 600, 1000, false, (0.1, 0.8, 0.8, 0.15)),
                             ("frameless maximized", 0, 0.2, 0.2, 900, 700, true, (0.3, 0.4, 0.45, 0.3)),
                             ("frameless maximized, second screen", 1, 0.2, 0.2, 900, 700, true, (0.3, 0.6, 0.45, 0.3)),
                         })
                {
                    if (mi >= mons.Count) { report.Add($"{name}: skipped"); continue; }
                    VirtualScreen.Park(force: true); // each window starts like a real capture does: without the virtual screen around
                    Pump(TimeSpan.FromMilliseconds(500), () => false);
                    var mon = mons[mi];
                    double k = mon.Scale;
                    var wa = mon.WorkArea;
                    double left = fx < 0 ? wa.X + wa.Width - (w + 10) * k : wa.X + wa.Width * fx, top = fy < 0 ? wa.Y + wa.Height - (h + 10) * k : wa.Y + wa.Height * fy;
                    // placed in pixels right after it shows
                    var win = new Window
                    {
                        Title = "LinearFrame HD probe", Width = w, Height = h, Topmost = true, ShowActivated = false, ShowInTaskbar = false, Content = Content(),
                    };
                    if (name.StartsWith("frameless"))
                    {
                        // like LinearFrame's own windows (and many Electron apps): no Windows frame, maximized exactly to the work area
                        System.Windows.Shell.WindowChrome.SetWindowChrome(win, new System.Windows.Shell.WindowChrome
                        {
                            CaptionHeight = 0, ResizeBorderThickness = new Thickness(8), GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
                        });
                        WindowHelper.Attach(win);
                    }
                    win.Show();
                    Native.SetWindowPos(new System.Windows.Interop.WindowInteropHelper(win).Handle, IntPtr.Zero, (int)left, (int)top, (int)(w * k), (int)(h * k),
                        Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                    if (max) win.WindowState = WindowState.Maximized;
                    try
                    {
                        Pump(TimeSpan.FromMilliseconds(700), () => false);
                        var hwnd = new System.Windows.Interop.WindowInteropHelper(win).Handle;
                        Native.GetWindowRect(hwnd, out var r0);
                        var entries = WindowFinder.Snapshot();
                        var sel = new Int32Rect((int)(r0.Left + s.X * r0.Width) - mon.Bounds.X, (int)(r0.Top + s.Y * r0.Height) - mon.Bounds.Y, (int)(s.W * r0.Width), (int)(s.H * r0.Height));
                        var frozen = ScreenCapturer.Capture(new Int32Rect(mon.Bounds.X + sel.X, mon.Bounds.Y + sel.Y, sel.Width, sel.Height), quiet: true);
                        HdResult? res = null;
                        string slug = new string(name.Where(char.IsLetterOrDigit).ToArray());
                        HdCapture.DebugLastLook = px => Save(px.ToBitmap(), Path.Combine(dir, $"hd-look-{slug}.png"));
                        Save(frozen.ToBitmap(), Path.Combine(dir, $"hd-frozen-{slug}.png"));
                        var fg0 = Native.GetForegroundWindow();
                        var task = Task.Run(() => res = HdCapture.Render(entries, mon, sel, frozen, 4));
                        Pump(TimeSpan.FromSeconds(20), () => task.IsCompleted);
                        HdCapture.DebugLastLook = null;
                        bool fgChanged = Native.GetForegroundWindow() != fg0;
                        Pump(TimeSpan.FromMilliseconds(150), () => false);
                        Native.GetWindowRect(hwnd, out var r1);
                        bool back = r1.Left == r0.Left && r1.Top == r0.Top && r1.Width == r0.Width && r1.Height == r0.Height;
                        report.Add($"{name}: window {r0.Left},{r0.Top} {r0.Width}x{r0.Height}, selection {sel.X},{sel.Y} {sel.Width}x{sel.Height} -> " +
                                   (res?.Image != null ? $"{res.Image.Width}x{res.Image.Height} at {res.Scale:0.##}×" : $"FAILED {res?.Failure}") +
                                   $" [{res?.Detail}]{(back ? "" : $" NOT BACK: {r1}")}{(fgChanged ? " FOREGROUND CHANGED" : "")}");
                    }
                    finally { win.Close(); }
                }

                // a real browser window (Chromium - like Brave or the Claude app), in a throw-away profile
                string edge = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
                if (File.Exists(edge))
                {
                    string page = Path.Combine(dir, "hd-probe.html");
                    File.WriteAllText(page, "<html><head><title>HD probe page</title></head><body style='background:#2b2d31;color:#fff;font:15px Segoe UI;margin:24px'>" +
                        string.Concat(Enumerable.Range(1, 40).Select(i => $"<p style='margin:0 0 8px'>{i}. Linijka testowa w przeglądarce - ZAŻÓŁĆ gęślą jaźń 0123456789</p>")) + "</body></html>", Encoding.UTF8);
                    var psi = new ProcessStartInfo(edge) { UseShellExecute = false };
                    foreach (var a in new[] { "--user-data-dir=" + Path.Combine(dir, "edge-hd-profile"), "--no-first-run", "--no-default-browser-check", "--disable-sync",
                                              "--window-position=500,250", "--window-size=900,600", "--app=" + new Uri(page).AbsoluteUri })
                        psi.ArgumentList.Add(a);
                    using var browser = Process.Start(psi);
                    IntPtr bw = IntPtr.Zero;
                    IntPtr Find()
                    {
                        IntPtr found = IntPtr.Zero;
                        Native.EnumWindows((h, _) =>
                        {
                            var sb = new StringBuilder(256);
                            Native.GetWindowText(h, sb, sb.Capacity);
                            if (Native.IsWindowVisible(h) && sb.ToString().Contains("HD probe page")) { found = h; return false; }
                            return true;
                        }, IntPtr.Zero);
                        return found;
                    }
                    try
                    {
                        Pump(TimeSpan.FromSeconds(20), () => (bw = Find()) != IntPtr.Zero);
                        if (bw == IntPtr.Zero) report.Add("browser: no window came up");
                        else
                        {
                            Pump(TimeSpan.FromMilliseconds(2000), () => false);
                            var mon = mons[0];
                            foreach (var (name, max, s) in new (string, bool, (double X, double Y, double W, double H))[]
                                     {
                                         ("browser", false, (0.1, 0.2, 0.5, 0.4)), ("browser, lower right part", false, (0.5, 0.6, 0.45, 0.35)),
                                         ("browser maximized", true, (0.2, 0.3, 0.5, 0.4)), ("browser maximized, bottom", true, (0.5, 0.8, 0.45, 0.15)),
                                         ("browser maximized on the second screen", true, (0.3, 0.4, 0.45, 0.3)),
                                     })
                            {
                                if (name.Contains("second") && mons.Count > 1)
                                {
                                    // over to the right-hand screen and maximized there
                                    Native.ShowWindow(bw, Native.SW_RESTORE);
                                    Pump(TimeSpan.FromMilliseconds(600), () => false);
                                    Native.SetWindowPos(bw, IntPtr.Zero, mons[1].WorkArea.X + 300, mons[1].WorkArea.Y + 200, 900, 600, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                                    Pump(TimeSpan.FromMilliseconds(600), () => false);
                                    mon = mons[1];
                                }
                                if (max) { Native.ShowWindow(bw, 3); Pump(TimeSpan.FromMilliseconds(1200), () => false); }
                                Native.GetWindowRect(bw, out var r0);
                                var entries = WindowFinder.Snapshot();
                                var sel = new Int32Rect((int)(r0.Left + s.X * r0.Width) - mon.Bounds.X, (int)(r0.Top + s.Y * r0.Height) - mon.Bounds.Y, (int)(s.W * r0.Width), (int)(s.H * r0.Height));
                                sel = ImageOps.Intersect(sel, new Int32Rect(0, 0, mon.Bounds.Width, mon.Bounds.Height));
                                var frozen = ScreenCapturer.Capture(new Int32Rect(mon.Bounds.X + sel.X, mon.Bounds.Y + sel.Y, sel.Width, sel.Height), quiet: true);
                                HdResult? res = null;
                                var task = Task.Run(() => res = HdCapture.Render(entries, mon, sel, frozen, 4));
                                Pump(TimeSpan.FromSeconds(20), () => task.IsCompleted);
                                Pump(TimeSpan.FromMilliseconds(400), () => false);
                                Native.GetWindowRect(bw, out var r1);
                                bool back = r1.Left == r0.Left && r1.Top == r0.Top && r1.Width == r0.Width && r1.Height == r0.Height;
                                report.Add($"{name}: window {r0.Left},{r0.Top} {r0.Width}x{r0.Height}, selection {sel.X},{sel.Y} {sel.Width}x{sel.Height} -> " +
                                           (res?.Image != null ? $"{res.Image.Width}x{res.Image.Height} at {res.Scale:0.##}×" : $"FAILED {res?.Failure}") +
                                           $" [{res?.Detail}]{(back ? "" : $" NOT BACK: {r1}")}");
                            }
                        }
                    }
                    finally
                    {
                        if (bw != IntPtr.Zero) Native.PostMessage(bw, 0x0010, IntPtr.Zero, IntPtr.Zero);
                        try { if (browser != null && !browser.WaitForExit(5000)) browser.Kill(true); } catch { /* gone */ }
                    }
                }
                return Environment.NewLine + string.Join(Environment.NewLine, report);
            });

        Check("update: the smallest package that fits the installed copy is taken", () =>
        {
            string app = Path.Combine(dir, "upd-app");
            string net = Path.Combine(app, "runtime", "shared", "Microsoft.NETCore.App", "10.0.9");
            Directory.CreateDirectory(Path.Combine(app, "engine"));
            Directory.CreateDirectory(net);
            File.WriteAllBytes(Path.Combine(app, "engine", "a.bin"), new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(Path.Combine(app, "engine", "b.bin"), new byte[] { 9, 9 });
            File.WriteAllBytes(Path.Combine(net, "core.dll"), new byte[] { 5, 5, 5 });
            static string H(params byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b));
            string? Ask(string list, string[] left) => Task.Run(() => Updater.PackageHashAsync(list, app, left, default)).GetAwaiter().GetResult();
            string zip = H(7);
            string engine = $"{H(1, 2, 3, 4)}  engine/a.bin\r\n{H(9, 9)}  engine/b.bin\r\n";
            string update = $"{zip}  LinearFrame-9.9.9-update.zip\r\n{engine}";                 // the app and .NET
            string appOnly = $"{zip}  LinearFrame-9.9.9-app.zip\r\n{engine}{H(5, 5, 5)}  runtime/shared/Microsoft.NETCore.App/10.0.9/core.dll\r\n";
            if (Ask(update, Updater.EngineOnly) != zip) throw new Exception("matching engine not accepted");
            if (Ask(appOnly, Updater.EngineAndRuntime) != zip) throw new Exception("matching engine and .NET not accepted");
            if (Ask(appOnly, Updater.EngineOnly) != null) throw new Exception("a list naming .NET files must not pass as the package that brings .NET along");
            if (Ask(update, Updater.EngineAndRuntime) != null) throw new Exception("a list that says nothing about .NET must not be enough for the app-only package");
            if (Ask(update + $"{H(5)}  engine/missing.dll\n", Updater.EngineOnly) != null) throw new Exception("a missing engine file must mean: full package");
            if (Ask($"{zip}  x.zip\n{H(1)}  ../outside.bin\n", Updater.EngineOnly) != null) throw new Exception("paths outside the engine folder must be refused");
            if (Ask($"{zip}  x.zip\n{engine}{H(1)}  runtime/../engine/a.bin\n", Updater.EngineAndRuntime) != null) throw new Exception("paths climbing out of a folder must be refused");
            if (Ask("not a checksum list", Updater.EngineOnly) != null) throw new Exception("garbage accepted");
            if (Ask($"{zip}  only-the-zip.zip\n", Updater.EngineOnly) != null) throw new Exception("a list without any expected file accepted");
            // an update brought another .NET: the app-only package no longer fits, the one with .NET still does
            File.WriteAllBytes(Path.Combine(net, "core.dll"), new byte[] { 5, 5, 6 });
            if (Ask(appOnly, Updater.EngineAndRuntime) != null) throw new Exception("a changed .NET must mean: the package with .NET");
            if (Ask(update, Updater.EngineOnly) != zip) throw new Exception("a changed .NET must not rule out the package that brings .NET along");
            File.WriteAllBytes(Path.Combine(app, "engine", "b.bin"), new byte[] { 9, 8 });
            if (Ask(update, Updater.EngineOnly) != null) throw new Exception("a changed engine must mean: full package");
            return "app only / app and .NET / full: matching, changed .NET, changed engine, missing file, outside path, garbage: ok";
        });

        Check("update: .NET versions an update has replaced are removed, the one in use stays", () =>
        {
            string rt = Path.Combine(dir, "upd-rt", "runtime");
            string[] parents = { Path.Combine(rt, "host", "fxr"), Path.Combine(rt, "shared", "Microsoft.NETCore.App"), Path.Combine(rt, "shared", "Microsoft.WindowsDesktop.App") };
            foreach (var v in new[] { "10.0.7", "10.0.9", "10.0.12" })
                foreach (var parent in parents)
                {
                    Directory.CreateDirectory(Path.Combine(parent, v));
                    File.WriteAllText(Path.Combine(parent, v, "x.dll"), v);
                }
            File.WriteAllText(Path.Combine(rt, "dotnet-LICENSE.txt"), "kept");
            bool All(string v) => parents.All(parent => File.Exists(Path.Combine(parent, v, "x.dll")));
            bool None(string v) => parents.All(parent => !Directory.Exists(Path.Combine(parent, v)));
            // a build that does not run on this folder (a dev build on the installed .NET, the old one-file exe) removes nothing
            if (Updater.RemoveOldRuntimes(rt, @"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.9") != 0
                || Updater.RemoveOldRuntimes(rt, null) != 0 || Updater.RemoveOldRuntimes(rt, "") != 0 || !All("10.0.7"))
                throw new Exception("a copy that does not run on this runtime folder removed something from it");
            int n = Updater.RemoveOldRuntimes(rt, Path.Combine(rt, "shared", "Microsoft.NETCore.App", "10.0.9"));
            if (n != 3 || !None("10.0.7")) throw new Exception($"the replaced version 10.0.7 was not removed everywhere ({n} folders)");
            if (!All("10.0.9")) throw new Exception("the version in use was touched");
            if (!All("10.0.12")) throw new Exception("a newer version (10.0.12 is more than 10.0.9) was removed");
            if (!File.Exists(Path.Combine(rt, "dotnet-LICENSE.txt"))) throw new Exception("a file beside the versions was removed");
            if (Updater.RemoveOldRuntimes(rt, Path.Combine(rt, "shared", "Microsoft.NETCore.App", "10.0.9")) != 0) throw new Exception("second pass removed something");
            return "older removed (3 folders), in use and newer kept, foreign runtime folders untouched";
        });

        Check("update: what the old one-file exe unpacked is removed only where no running copy uses it", () =>
        {
            string unpack = Path.Combine(dir, "upd-unpacked");
            if (Directory.Exists(unpack)) Directory.Delete(unpack, true);
            string busy = Path.Combine(unpack, "buildA"), idle = Path.Combine(unpack, "buildB");
            Directory.CreateDirectory(busy);
            Directory.CreateDirectory(idle);
            // a real library, so Windows can load it the way a running copy has its unpacked libraries loaded
            string lib = Path.Combine(Environment.SystemDirectory, "version.dll");
            foreach (var d in new[] { busy, idle })
            {
                File.Copy(lib, Path.Combine(d, "loaded.dll"));
                File.Copy(lib, Path.Combine(d, "not-loaded-yet.dll"));
            }
            IntPtr h = LoadLibraryExW(Path.Combine(busy, "loaded.dll"), IntPtr.Zero, 0x20 /* as a program image, nothing is run */);
            if (h == IntPtr.Zero) throw new Exception("the test library could not be loaded");
            try
            {
                int n = Updater.RemoveUnpackedLibraries(unpack);
                if (n != 1 || Directory.Exists(idle)) throw new Exception($"the folder nobody uses was not removed ({n})");
                if (!File.Exists(Path.Combine(busy, "loaded.dll")) || !File.Exists(Path.Combine(busy, "not-loaded-yet.dll")))
                    throw new Exception("a file was taken away from a build whose library is loaded - that copy would fail later");
            }
            finally { FreeLibrary(h); }
            if (Updater.RemoveUnpackedLibraries(unpack) != 1 || Directory.Exists(unpack)) throw new Exception("after that copy has ended its folder must go too (and the empty parent with it)");
            if (Updater.RemoveUnpackedLibraries(unpack) != 0) throw new Exception("nothing left, yet something was removed");
            return "unused build removed, a build in use left whole (also its not-yet-loaded files), removed once it is free";
        });

        Check("update: a package goes in as a whole or not at all", () =>
        {
            string app = Path.Combine(dir, "upd-apply"), pkg = Path.Combine(dir, "upd-pkg");
            foreach (var d in new[] { app, pkg }) if (Directory.Exists(d)) Directory.Delete(d, true);
            void Put(string root, string file, string text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, file))!);
                File.WriteAllText(Path.Combine(root, file), text);
            }
            string Now() => string.Join(" ", Directory.EnumerateFiles(app, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
                .Select(f => Path.GetRelativePath(app, f).Replace('\\', '/') + "=" + File.ReadAllText(f)));
            Put(app, "LinearFrame.exe", "1"); Put(app, "LinearFrame.dll", "1"); Put(app, "engine/a.onnx", "1"); Put(app, "mine.txt", "m");
            Put(pkg, "LinearFrame.exe", "2"); Put(pkg, "LinearFrame.dll", "2"); Put(pkg, "engine/new.onnx", "2");
            string before = Now();
            using (new FileStream(Path.Combine(app, "LinearFrame.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
                if (Updater.Apply(pkg, app)) throw new Exception("an update went in although a file could not be replaced");
            if (Now() != before) throw new Exception($"a failed update left the folder changed: {Now()} (was {before})");
            if (!Updater.Apply(pkg, app)) throw new Exception("the update did not go in");
            const string after = "LinearFrame.dll=2 LinearFrame.dll.old=1 LinearFrame.exe=2 LinearFrame.exe.old=1 engine/a.onnx=1 engine/new.onnx=2 mine.txt=m";
            if (Now() != after) throw new Exception($"after the update: {Now()}");
            return "a locked file: everything as it was; otherwise all files new, the old ones aside";
        });

        Check("update: cleaning up afterwards takes LinearFrame's own leftovers and nobody else's", () =>
        {
            string app = Path.Combine(dir, "upd-clean");
            if (Directory.Exists(app)) Directory.Delete(app, true);
            string id = Guid.NewGuid().ToString("N");
            string[] ours =
            {
                "LinearFrame.exe.old", $"LinearFrame.exe.{id}.old", "LinearFrame.dll.new", "CZYTAJ - README.txt.old", "engine/libmpv-2.dll.old",
                "runtime/shared/x/10.0.9/core.dll.old", "engine/ch_PP-OCRv5_det_mobile.onnx", "engine/ppocrv5_latin_dict.txt",
            };
            // (somebody runs it right out of the Downloads folder)
            string[] theirs = { "report.docx.old", "Photos/2019.zip.old", "LinearFrame.exe", "engine/libmpv-2.dll", "backup.new", "LinearFrame.txt.old", $"notes.{id}.old", "old/LinearFrame.exe.old" };
            foreach (var f in ours.Concat(theirs))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(app, f))!);
                File.WriteAllText(Path.Combine(app, f), "x");
            }
            int n = Updater.RemoveLeftovers(app);
            var lost = theirs.Where(f => !File.Exists(Path.Combine(app, f))).ToList();
            var left = ours.Where(f => File.Exists(Path.Combine(app, f))).ToList();
            if (lost.Count > 0) throw new Exception("deleted, though not ours: " + string.Join(", ", lost));
            if (left.Count > 0) throw new Exception("still there: " + string.Join(", ", left));
            if (n != ours.Length || Updater.RemoveLeftovers(app) != 0) throw new Exception($"{n} removed, expected {ours.Length} and none the second time");
            string page = Updater.PageOf("https://github.com/striktooo/LinearFrame/releases/tag/v9.9.9");
            if (!page.EndsWith("/v9.9.9") || new[] { null, "", "file:///c:/windows/system32/calc.exe", "https://github.com/striktooo/LinearFrame.evil.example/x", "http://github.com/striktooo/LinearFrame/x" }
                    .Any(u => Updater.PageOf(u) != Updater.ReleasesPage)) throw new Exception("a release page elsewhere was accepted");
            return $"{n} of ours removed, {theirs.Length} other files untouched; release pages only on the project's own address";
        });

        Check("settings: written as a whole in the background, a damaged file is kept aside", () =>
        {
            string file = Path.Combine(dir, "store", "settings.json");
            if (Directory.Exists(Path.GetDirectoryName(file)!)) Directory.Delete(Path.GetDirectoryName(file)!, true);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var store = new SafeFile(file);
            var clock = Stopwatch.StartNew();
            Parallel.For(0, 200, i => store.Write("text " + i));
            store.Write("the last one, żółć");
            double asked = clock.Elapsed.TotalMilliseconds;
            store.Flush();
            if (File.ReadAllText(file) != "the last one, żółć" || File.Exists(file + ".tmp")) throw new Exception("the newest text is not in the file: " + File.ReadAllText(file));
            // somebody else holds the file: no error for the caller, and the next save gets it right
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) { store.Write("held"); store.Flush(); }
            store.Write("held");
            store.Flush();
            if (File.ReadAllText(file) != "held") throw new Exception("not written after the file was free again");
            // a file cut off in the middle: the defaults are used, and what was there is still there
            const string half = "{ \"Language\": \"pl\", \"SaveFolder\": \"D:\\\\Zrz";
            File.WriteAllText(file, half);
            var s = AppSettings.Load(file);
            if (s.SaveFolder != null || !File.Exists(file + ".bad") || File.ReadAllText(file + ".bad") != half) throw new Exception("the damaged file was not kept");
            return $"201 saves asked for in {asked:0.0} ms, the newest one is in the file; damaged file kept as settings.json.bad";
        });

        Check("player: a file that only points somewhere else is not followed", () => References(Path.Combine(dir, "refs")));

        Check("HD: only the pinned driver package, unpacked and untouched, goes to Windows", () =>
        {
            using var ms = new MemoryStream();
            using (var a = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
                foreach (var (n, t) in new[] { ("Driver/MttVDD.inf", "inf"), ("Driver/MttVDD.dll", "library"), ("vdd_settings.xml", "<x/>"), ("../outside.txt", "no") })
                    using (var w = new StreamWriter(a.CreateEntry(n).Open())) w.Write(t);
            byte[] zip = ms.ToArray();
            string d = Path.Combine(dir, "hd-pkg", "unpacked");
            if (Directory.Exists(d)) Directory.Delete(d, true);
            HdSetup.Unpack(zip, d);
            if (File.Exists(Path.Combine(dir, "hd-pkg", "outside.txt"))) throw new Exception("a file was unpacked outside the folder");
            if (!HdSetup.IsAsUnpacked(zip, d)) throw new Exception("the package just unpacked is taken for a changed one");
            File.WriteAllText(Path.Combine(d, "Driver", "MttVDD.dll"), "Library");
            if (HdSetup.IsAsUnpacked(zip, d)) throw new Exception("a changed file was not noticed");
            HdSetup.Unpack(zip, d);
            File.Delete(Path.Combine(d, "Driver", "MttVDD.inf"));
            if (HdSetup.IsAsUnpacked(zip, d)) throw new Exception("a missing file was not noticed");
            // the elevated step itself refuses what is not the pinned package (it says so before it touches anything)
            HdSetup.Unpack(zip, d);
            File.WriteAllBytes(Path.Combine(d, "package.zip"), zip);
            string log = Path.Combine(d, "hd-setup.log"), other = Path.Combine(d, "hosts");
            int code = HdSetup.RunElevated(new[] { "--hd-setup", "install", Path.Combine(d, "Driver", "MttVDD.inf"), log });
            if (code != 1392 || !File.ReadAllText(log).Contains("not the driver")) throw new Exception($"exit code {code}");
            HdSetup.RunElevated(new[] { "--hd-setup", "nothing", "-", other });
            if (File.Exists(other)) throw new Exception("the elevated copy wrote to a file that is not its log");
            return "changed, missing and foreign files refused; the log goes to the log only";
        });

        Check("rehearsal: a clip and a picture are opened out of sight - nothing shows, nothing takes the focus, nothing is kept", () =>
        {
            var (clip, picture) = App.RehearsalFiles();
            if (clip == null || !File.Exists(clip)) throw new Exception("the built-in clip is missing");
            if (picture == null || ImageIO.Probe(picture) is not { ShownWidth: 960, ShownHeight: 600 }) throw new Exception("the rehearsal picture was not made");
            var s = App.Instance!.Settings;
            bool muted = s.PlayerMuted;
            double volume = s.PlayerVolume;
            int recent = s.RecentMedia.Count;
            var seen = new HashSet<string>();
            int inFront = 0, looks = 0;
            var before = Native.GetForegroundWindow();
            var fronts = new HashSet<string>();
            // while a rehearsal runs: every window of ours that is "shown" must be out of sight (cloaked) and never in front
            void Look()
            {
                looks++;
                var front = Native.GetForegroundWindow();
                foreach (Window w in Application.Current.Windows)
                {
                    if (!w.IsVisible) continue;
                    var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                    if (h == IntPtr.Zero) continue;
                    Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int));
                    if (cloaked == 0) seen.Add(w.Title);
                    if (h == front && front != before) { inFront++; fronts.Add($"{w.GetType().Name} \"{w.Title}\""); }
                }
            }

            string? player = null, viewer = null;
            var pw = PlayerWindow.Rehearse(clip, how => player = how);
            Pump(TimeSpan.FromSeconds(10), () => { Look(); return player != null; });
            if (player == null) { pw.Close(); throw new Exception("the player's rehearsal never ended"); }
            var vw = ImageViewerWindow.Rehearse(picture, how => viewer = how);
            Pump(TimeSpan.FromSeconds(8), () => { Look(); return viewer != null; });
            if (viewer == null) { vw.Close(); throw new Exception("the viewer's rehearsal never ended"); }
            Pump(TimeSpan.FromMilliseconds(300), () => { Look(); return false; });

            if (seen.Count > 0) throw new Exception("could be seen: " + string.Join(", ", seen));
            if (inFront > 0) throw new Exception($"a rehearsal window was the window in front ({inFront} times: {string.Join(", ", fronts)}; before: {WindowHelper.Describe(before)})");
            if (pw.IsVisible || vw.IsVisible) throw new Exception("a rehearsal window stayed open");
            if (s.PlayerMuted != muted || s.PlayerVolume != volume) throw new Exception("the rehearsal changed the player's sound settings");
            if (s.RecentMedia.Count != recent) throw new Exception("the rehearsal clip was added to the recent files");
            if (!player.Contains("complete")) throw new Exception("the clip did not get to its first picture: " + player);
            if (viewer.Contains("could not")) throw new Exception("the picture was not read: " + viewer);
            return $"clip in {player}; picture in {viewer}; looked {looks} times: nothing visible, nothing in front";
        });

        Check("windows: messages, previews and questions sit where they belong on every screen and leave the keyboard alone", () => SmallWindows());

        Check("overlay: cost of drawing one frame without the GPU (1920×1080)", () =>
        {
            // The software rasteriser is what an overlay window uses when it is not GPU-accelerated; drawing into a bitmap
            // goes through the same code, so this is the time one full redraw (a moving selection) would take.
            var (session, overlay) = CaptureSession.CreateForTest(App.Instance!.Settings, MakeFakeUi(1920, 1080));
            var rootEl = (FrameworkElement)overlay.Content;
            rootEl.Measure(new Size(1920, 1080));
            rootEl.Arrange(new Rect(0, 0, 1920, 1080));
            rootEl.UpdateLayout();
            var rtb = new RenderTargetBitmap(1920, 1080, 96, 96, PixelFormats.Pbgra32);
            overlay.SelectForTest(new Int32Rect(100, 100, 300, 200));
            rtb.Render(rootEl); // warm-up
            var sw = Stopwatch.StartNew();
            const int Frames = 30;
            for (int i = 0; i < Frames; i++)
            {
                overlay.SelectForTest(new Int32Rect(100 + i * 12, 100 + i * 6, 300 + i * 30, 200 + i * 20));
                rtb.Clear();
                rtb.Render(rootEl);
            }
            double ms = sw.Elapsed.TotalMilliseconds / Frames;
            session.Cancel();
            return $"{ms:0.0} ms per full frame (≈ {1000 / ms:0} fps)";
        });

        Check("memory: what a capture leaves behind is given back (also with a window open)", () =>
        {
            static long PrivateMb() { using var p = Process.GetCurrentProcess(); return p.PrivateMemorySize64 / 1048576; }
            long peak = 0;
            void Round()
            {
                // three "monitors" worth of frozen screens, like a capture on a 3-monitor desk
                var sessions = Enumerable.Range(0, 3).Select(_ => CaptureSession.CreateForTest(App.Instance!.Settings, MakeFakeUi(1920, 1080))).ToList();
                foreach (var (_, overlay) in sessions)
                {
                    var rootEl = (FrameworkElement)overlay.Content;
                    rootEl.Measure(new Size(1920, 1080));
                    rootEl.Arrange(new Rect(0, 0, 1920, 1080));
                    overlay.SelectForTest(new Int32Rect(300, 200, 600, 400));
                }
                peak = Math.Max(peak, PrivateMb());
                foreach (var (session, _) in sessions) session.Cancel();
            }
            // the very first capture also loads what every later one reuses (styles, fonts, WPF's own caches): that is
            // not something a capture "leaves behind", so one goes first and the counting starts after it
            Round();
            Pump(TimeSpan.FromMilliseconds(300), () => false);
            Memory.TrimNow(releasePages: false);
            Pump(TimeSpan.FromMilliseconds(200), () => false);
            long before = PrivateMb();
            for (int i = 0; i < 4; i++) Round();
            // like the real app: the message loop turns (closed windows let go of their pictures), then the clean-up runs
            Pump(TimeSpan.FromMilliseconds(300), () => false);
            Memory.TrimNow(releasePages: false);
            Pump(TimeSpan.FromMilliseconds(200), () => false);
            long after = PrivateMb();
            var gc = GC.GetGCMemoryInfo();
            string detail = $"private memory {before} MB → peak {peak} MB → {after} MB after clean-up (managed heap {GC.GetTotalMemory(false) / 1048576} MB, committed {gc.TotalCommittedBytes / 1048576} MB, windows alive {Application.Current.Windows.Count})";
            if (after - before > 40) throw new Exception("too much stayed behind: " + detail);
            return detail;
        });

        Check("Start menu shortcut (.lnk in the test folder)", () =>
        {
            var link = Path.Combine(dir, "LinearFrame-test.lnk");
            StartMenuShortcut.Create(link);
            var target = StartMenuShortcut.ReadTarget(link);
            if (!string.Equals(target, AppPaths.ExePath, StringComparison.OrdinalIgnoreCase)) throw new Exception($"target {target}");
            return $"{new FileInfo(link).Length} bytes → {Path.GetFileName(target)}";
        });

        Check("autostart: a sign-in task registers without admin rights, reads back and goes away (test name)", () =>
        {
            string name = $"LinearFrame self-test ({Environment.UserName})";
            Autostart.Delete(name);
            try
            {
                if (!Autostart.Register(name, AppPaths.ExePath)) throw new Exception("could not register");
                var here = Autostart.Query(name, AppPaths.ExePath);
                var moved = Autostart.Query(name, @"C:\Somewhere else\LinearFrame.exe");
                if (here != Autostart.TaskState.Current) throw new Exception($"read back as {here}");
                if (moved != Autostart.TaskState.Outdated) throw new Exception($"a moved app reads as {moved}");
                var xml = System.Xml.Linq.XDocument.Parse(Autostart.BuildXml(AppPaths.ExePath));
                System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
                var set = xml.Root!.Element(ns + "Settings")!;
                if (set.Element(ns + "Priority")!.Value != "5" || set.Element(ns + "ExecutionTimeLimit")!.Value != "PT0S" || set.Element(ns + "DisallowStartIfOnBatteries")!.Value != "false")
                    throw new Exception("task settings");
            }
            finally { Autostart.Delete(name); }
            if (Autostart.Query(name, AppPaths.ExePath) != Autostart.TaskState.Missing) throw new Exception("not removed");
            return $"registered, read back (current; moved folder = outdated), removed; real task name would be '{Autostart.TaskName}'";
        });

        Check("pictures: camera rotation (EXIF 1–8), screen-sized decoding, moving pictures", () => PictureChecks(dir));

        Check("pictures: zooming keeps the point under the cursor (or the middle) in place", () =>
        {
            var view = new ZoomImageView();
            var bmp = RenderVisual(new DrawingVisual(), 400, 300);
            view.SetPicture(bmp, 4000, 3000, false);
            view.Measure(new Size(1000, 700));
            view.Arrange(new Rect(0, 0, 1000, 700));
            view.UpdateLayout();
            var setZoom = typeof(ZoomImageView).GetMethod("SetZoom", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var report = new List<string>();
            foreach (var at in new[] { new Point(500, 350), new Point(700, 250), new Point(300, 500) })
            {
                view.ShowWhole();
                var before = view.ToPicture(at);
                for (int step = 0; step < 6; step++)
                {
                    setZoom.Invoke(view, new object[] { view.Zoom * 1.24, at });
                    var now = view.ToView(before); // where that picture point is on screen now (whole-pixel rounding allowed)
                    if ((now - at).Length > 3) throw new Exception($"zoom {view.Zoom:0.00} at {at}: the point went to {now}"); // rounding to whole pixels at a small zoom grows a little
                }
                view.ZoomBy(1.5);
                report.Add($"{at.X:0},{at.Y:0} → {view.Zoom:0.00}x");
            }
            // the zoom buttons work on the middle
            view.ShowWhole();
            var mid = view.ToPicture(new Point(500, 350));
            view.ZoomBy(2);
            var mid2 = view.ToView(mid);
            if ((mid2 - new Point(500, 350)).Length > 1.5) throw new Exception($"zoom button moved the middle to {mid2}");
            // and out, smaller than the whole-picture view (a small picture: smaller than 100 %)
            view.ShowWhole();
            double fit = view.Zoom;
            view.ZoomBy(0.5);
            if (view.Zoom > fit * 0.55) throw new Exception($"can't zoom out below the whole picture ({fit:0.000} → {view.Zoom:0.000})");
            var small = new ZoomImageView();
            small.SetPicture(bmp, 300, 200, false);
            small.Measure(new Size(1000, 700));
            small.Arrange(new Rect(0, 0, 1000, 700));
            small.ZoomBy(0.5);
            if (small.Zoom > 0.55) throw new Exception($"a small picture can't go below 100 % ({small.Zoom:0.00})");
            report.Add($"out to {view.Zoom / fit:0.00}× the whole view, a small one to {small.Zoom:0%}");
            return string.Join(", ", report);
        });

        Check("pictures: the wheel glides - the spot under the cursor stays put, further notches only move the goal", () =>
        {
            var view = new ZoomImageView();
            var bmp = RenderVisual(new DrawingVisual(), 2000, 1500); // (the screen-sized copy of a 12 MP photo)
            view.SetPicture(bmp, 4000, 3000, false);
            view.Measure(new Size(1000, 700));
            view.Arrange(new Rect(0, 0, 1000, 700));
            view.UpdateLayout();
            view.ZoomBy(0.5 / view.Zoom); // bigger than the window both ways: nothing but the cursor decides where it goes
            if (view.Scaling != BitmapScalingMode.HighQuality) throw new Exception("at rest the picture should be scaled carefully");
            var report = new List<string>();
            foreach (double hz in new[] { 400.0, 144, 60 })
            {
                view.ZoomBy(0.5 / view.Zoom);
                var at = new Point(700, 250);
                var spot = view.ToPicture(at);
                double start = view.Zoom, goal = start * 1.24 * 1.24 * 1.24; // three notches of the wheel
                double frame = 1000 / hz, ms = 0, last = start, worst = 0, jump = 1;
                int frames = 0;
                view.GlideForTest(start * 1.24, at);
                if (view.Scaling != BitmapScalingMode.Linear) throw new Exception("while it moves the picture should be scaled the quick way");
                bool there = false;
                while (!there && frames < 4000)
                {
                    // two more notches while it is on its way (40 and 90 ms in): the goal moves on, the movement doesn't start over
                    if (ms < 40 && ms + frame >= 40 || ms < 90 && ms + frame >= 90) view.GlideForTest(view.GlideGoal * 1.24, at);
                    there = view.GlideStepForTest(frame);
                    frames++;
                    ms += frame;
                    if (view.Zoom < last * (1 - 1e-12)) throw new Exception($"{hz} Hz: the zoom went backwards");
                    jump = Math.Max(jump, view.Zoom / last);
                    last = view.Zoom;
                    worst = Math.Max(worst, (view.ToView(spot) - at).Length); // (drawn on whole pixels: up to 0.7 px is rounding)
                }
                if (!there) throw new Exception($"{hz} Hz: it never arrived");
                if (Math.Abs(view.Zoom - goal) > goal * 1e-9) throw new Exception($"{hz} Hz: ended at {view.Zoom:0.0000}, the wheel asked for {goal:0.0000}");
                if (worst > 1.0) throw new Exception($"{hz} Hz: the spot under the cursor wandered {worst:0.0} px");
                if (ms < 150 || ms > 650) throw new Exception($"{hz} Hz: the glide took {ms:0} ms");
                // no frame may do most of the way at once (that would be the old jump)
                if (jump > Math.Pow(1.24, 3 * frame / 55)) throw new Exception($"{hz} Hz: one frame zoomed by ×{jump:0.000}");
                if (view.Scaling != BitmapScalingMode.HighQuality) throw new Exception($"{hz} Hz: at rest the picture must be scaled carefully again");
                report.Add($"{hz:0} Hz: {frames} frames, {ms:0} ms, biggest step ×{jump:0.000}, spot within {worst:0.00} px");
            }
            // and out again, past the whole-picture view: it stops at the smallest zoom
            view.GlideForTest(0.0001, new Point(500, 350));
            for (int i = 0; i < 4000 && !view.GlideStepForTest(2.5); i++) { }
            view.ShowWhole();
            double fit = view.Zoom;
            view.GlideForTest(0.0001, new Point(500, 350));
            for (int i = 0; i < 4000 && !view.GlideStepForTest(2.5); i++) { }
            if (Math.Abs(view.Zoom - fit * 0.2) > fit * 0.2 * 1e-6) throw new Exception($"zooming out ended at {view.Zoom / fit:0.000}× the whole view");
            return string.Join("; ", report);
        });

        Check("photo editor: the Text tool makes a caption like the video editor's (type, corner resize keeps the lines, saved)", () =>
        {
            var pics = Path.Combine(dir, "pictures");
            Directory.CreateDirectory(pics);
            var steps = Stopwatch.StartNew();
            var times = new List<string>();
            void Step(string what) { times.Add($"{what} {steps.ElapsedMilliseconds}"); steps.Restart(); }
            var doc = MarkupDocument.FromFile(MakeJpeg(Path.Combine(pics, "caption.jpg"), 1600, 1000, 1));
            Step("load");
            var ed = new EditorWindow(doc);
            var root = (FrameworkElement)ed.Content;
            ed.Content = null;
            root.Measure(new Size(1180, 760));
            root.Arrange(new Rect(0, 0, 1180, 760));
            root.UpdateLayout();
            ed.View.SetZoom(0.5);
            root.UpdateLayout();
            ed.View.Tool = ToolKind.Text;
            Step("window");
            ed.View.PointerDown(ed.View.ToView(new Point(800, 500)), 1);
            Step("new caption");
            var cap = doc.Items.OfType<CaptionAnnotation>().SingleOrDefault() ?? throw new Exception("no caption made");
            if (ed.CaptionBar.Visibility != Visibility.Visible) throw new Exception("the caption tool didn't show up");
            ed.Caption.TestType("Siema wszystkim, to jest dłuższy napis do sprawdzenia");
            Step("typed");
            if (cap.Text != "Siema wszystkim, to jest dłuższy napis do sprawdzenia" || cap.WrapEm <= 0) throw new Exception($"text '{cap.Text}', wrap {cap.WrapEm}");
            int lines = cap.Layout().Lines.Count;
            double size = cap.Size, width = cap.Bounds.Width;
            // drag the bottom-right corner outwards: bigger, same lines
            var corner = ed.View.ToView(cap.Bounds.BottomRight);
            ed.View.PointerDown(corner, 1);
            ed.View.PointerMove(corner + new Vector(60, 40), false);
            ed.View.PointerMove(corner + new Vector(120, 80), false);
            ed.View.PointerUp();
            Step("resized");
            if (cap.Size <= size * 1.1) throw new Exception($"the corner drag didn't enlarge it ({size:0.000} → {cap.Size:0.000})");
            if (cap.Layout().Lines.Count != lines) throw new Exception($"{lines} lines became {cap.Layout().Lines.Count}");
            // in the saved picture
            var before = Exporter.Render(new MarkupDocument(doc.Image), ExportSize.Original);
            var after = Exporter.Render(doc, ExportSize.Original);
            Step("exported");
            var a = PixelBuffer.FromBitmap(before);
            var b = PixelBuffer.FromBitmap(after);
            int changed = 0;
            var box = cap.Bounds;
            for (int y = (int)box.Top; y < (int)box.Bottom; y += 2)
                for (int x = (int)box.Left; x < (int)box.Right; x += 2)
                {
                    if (x < 0 || y < 0 || x >= a.Width || y >= a.Height) continue;
                    int i = (y * a.Width + x) * 4;
                    if (Math.Abs(a.Data[i] - b.Data[i]) + Math.Abs(a.Data[i + 1] - b.Data[i + 1]) + Math.Abs(a.Data[i + 2] - b.Data[i + 2]) > 60) changed++;
                }
            if (changed < 200) throw new Exception($"the caption isn't in the saved picture ({changed} pixels changed)");
            Step("compared");
            doc.Dirty = false; // closing must not ask "discard?" - that would put a real window on the screen
            ed.Close();
            Step("closed");
            return $"{lines} lines kept, size {size:0.000} → {cap.Size:0.000}, {changed} pixels drawn ({string.Join(", ", times)} ms)";
        });

        Check("photo editor: zooming keeps the spot under the cursor (or the middle) in place", () =>
        {
            var pics = Path.Combine(dir, "pictures");
            Directory.CreateDirectory(pics);
            var ed = new EditorWindow(MarkupDocument.FromFile(MakeJpeg(Path.Combine(pics, "zoom.jpg"), 3000, 2000, 1)));
            var root = (FrameworkElement)ed.Content;
            ed.Content = null;
            root.Measure(new Size(1180, 760));
            root.Arrange(new Rect(0, 0, 1180, 760));
            root.UpdateLayout();
            var setZoom = typeof(EditorWindow).GetMethod("SetZoom", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var report = new List<string>();
            foreach (var (z, at) in new (double, Point?)[] { (1.0, new Point(300, 200)), (1.6, new Point(300, 200)), (2.4, new Point(700, 400)), (1.2, null) })
            {
                var anchor = at ?? new Point(ed.Scroller.ViewportWidth / 2, ed.Scroller.ViewportHeight / 2);
                var spot = ed.Scroller.TranslatePoint(anchor, ed.View);
                double fx = spot.X / ed.View.ActualWidth, fy = spot.Y / ed.View.ActualHeight;
                setZoom.Invoke(ed, new object?[] { z, at });
                root.UpdateLayout();
                var now = ed.View.TranslatePoint(new Point(fx * ed.View.ActualWidth, fy * ed.View.ActualHeight), ed.Scroller);
                if ((now - anchor).Length > 1.5) throw new Exception($"zoom {z} at {anchor}: the spot went to {now}");
                report.Add($"{z:0.0}x ok");
            }
            ed.Close();
            return string.Join(", ", report);
        });

        Check("text recognition: Polish text read back from a rendered picture, lines kept", () =>
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 640, 110));
                var ft = new FormattedText("Zażółć gęślą jaźń 2026\nKontakt: biuro@example.com", CultureInfo.GetCultureInfo("pl-PL"), FlowDirection.LeftToRight, new Typeface("Segoe UI"), 24, Brushes.Black, 1.0);
                dc.DrawText(ft, new Point(14, 12));
            }
            var bmp = RenderVisual(dv, 640, 110);
            var r = TextRecognizer.Recognize(PixelBuffer.FromBitmap(bmp)) ?? throw new Exception("no OCR engine");
            string t = r.Text.Replace("\r", "");
            if (!t.Contains("Zażółć gęślą jaźń") || !t.Contains("biuro@example.com") || r.Lines.Count != 2) throw new Exception(t);
            var w = r.Lines[0].Words[0].Box;
            if (w.X < 8 || w.X > 30 || w.Y < 5 || w.Y > 40) throw new Exception($"first word at {w}");
            return t.Replace("\n", " / ");
        });

        Check("text recognition: nine other languages come back in their own letters (Russian, Arabic, Japanese...)", () =>
        {
            if (!PaddleOcr.Available) throw new Exception("PP-OCR missing in the engine folder");
            var texts = new (string Name, string Text)[]
            {
                ("Russian", "Заказ отправлен и будет доставлен в пятницу\nНастройки сохранены, перезапустите приложение"),
                ("Ukrainian", "Щоб продовжити, введіть свій пароль\nЗберегти зміни у цьому файлі?"),
                ("Greek", "Η παραγγελία σας έχει αποσταλεί\nΑποθήκευση των αλλαγών πριν την έξοδο"),
                ("Arabic", "تم إرسال طلبك وسيصل يوم الجمعة\nيرجى إدخال كلمة المرور الصحيحة"),
                ("Hindi", "आपका ऑर्डर भेज दिया गया है\nकृपया अपना पासवर्ड दर्ज करें"),
                ("Thai", "กรุณากรอกรหัสผ่านของคุณ\nบันทึกการเปลี่ยนแปลงแล้ว"),
                ("Korean", "주문하신 상품이 발송되었습니다\n올바른 비밀번호를 입력하세요"),
                ("Japanese", "設定を保存しました\nアプリを再起動してください"),
                ("Chinese", "您的订单已经发货了\n请输入有效的密码"),
            };
            var report = new List<string>();
            var bad = new List<string>();
            foreach (var (name, text) in texts)
            {
                var ft = new FormattedText(text, CultureInfo.InvariantCulture, name == "Arabic" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, new Typeface("Segoe UI"), 24, Brushes.Black, 1.0);
                int w = (int)ft.Width + 60, h = (int)ft.Height + 40;
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
                    dc.DrawText(ft, new Point(name == "Arabic" ? w - 30 : 30, 20));
                }
                var r = TextRecognizer.Recognize(PixelBuffer.FromBitmap(RenderVisual(dv, w, h))) ?? throw new Exception("no OCR");
                string got = new(r.Text.Where(c => !char.IsWhiteSpace(c)).ToArray()), want = new(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
                double wrong = Distance(got, want) / (double)want.Length;
                report.Add($"{name} {wrong * 100:0} %");
                if (wrong > 0.1 || r.Lines.Count != 2) bad.Add($"{name}: {r.Text.Replace(Environment.NewLine, " / ")}");
            }
            if (bad.Count > 0) throw new Exception(string.Join(" | ", bad));
            return "letters wrong: " + string.Join(", ", report);
        });

        Check("text recognition: a single word in another script is read too (a small selection)", () =>
        {
            if (!PaddleOcr.Available) throw new Exception("PP-OCR missing in the engine folder");
            var bad = new List<string>();
            var words = new[] { "Привет", "Введите пароль", "Сохранить", "Αποθήκευση", "비밀번호", "บันทึก", "كلمة المرور", "حفظ", "पासवर्ड", "設定", "保存", "Zapisz", "Anuluj", "OK", "Settings", "Zażółć" };
            foreach (var word in words)
            {
                bool rtl = word[0] is >= '\u0600' and <= '\u06ff';
                var ft = new FormattedText(word, CultureInfo.InvariantCulture, rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, new Typeface("Segoe UI"), 22, Brushes.Black, 1.0);
                int w = (int)ft.Width + 40, h = (int)ft.Height + 24;
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
                    dc.DrawText(ft, new Point(rtl ? w - 20 : 20, 12));
                }
                var pic = RenderVisual(dv, w, h);
                Save(pic, Path.Combine(dir, $"ocr-word-{Array.IndexOf(words, word):00}.png"));
                var r = TextRecognizer.Recognize(PixelBuffer.FromBitmap(pic)) ?? throw new Exception("no OCR");
                if (Distance(r.Text, word) > word.Length / 6) bad.Add($"{word} → {(r.IsEmpty ? "nothing" : r.Text.Replace(Environment.NewLine, " / "))}");
            }
            if (bad.Count > 2) throw new Exception(string.Join(", ", bad)); // (a word or two of eight letters may go wrong; most must not)
            return $"{words.Length - bad.Count} of {words.Length}{(bad.Count > 0 ? "; not: " + string.Join(", ", bad) : "")}";
        });

        Check("text recognition: the pictures on buttons aren't taken for letters", () =>
        {
            // Windows' own icons (menu, close, settings, search, bin, copy, save, share, heart, bell...), as in a toolbar
            const string icons = "\uE700\uE711\uE713\uE721\uE74D\uE8C8\uE74E\uE72D\uEB51\uEA8F\uE80F\uE77B\uE715\uE787\uE8B7\uE896\uE72C\uE73E";
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 900, 220));
                for (int i = 0; i < icons.Length; i++)
                    dc.DrawText(new FormattedText(icons[i].ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe MDL2 Assets"), 20, Brushes.Black, 1.0), new Point(24 + i * 47, 20));
                double y = 70;
                foreach (var t in new[] { "Ustawienia aplikacji", "Zapisz zmiany w pliku", "Udostępnij znajomym" })
                {
                    dc.DrawText(new FormattedText("\uE713", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe MDL2 Assets"), 18, Brushes.DimGray, 1.0), new Point(24, y + 3));
                    dc.DrawText(new FormattedText(t, CultureInfo.GetCultureInfo("pl-PL"), FlowDirection.LeftToRight, new Typeface("Segoe UI"), 17, Brushes.Black, 1.0), new Point(62, y));
                    y += 46;
                }
            }
            var pic = RenderVisual(dv, 900, 220);
            Save(pic, Path.Combine(dir, "ocr-icons.png"));
            var r = TextRecognizer.Recognize(PixelBuffer.FromBitmap(pic)) ?? throw new Exception("no OCR");
            string all = r.Text.Replace(Environment.NewLine, " / ");
            foreach (var t in new[] { "Ustawienia aplikacji", "Zapisz zmiany w pliku", "Udostępnij znajomym" }) if (!all.Contains(t)) throw new Exception($"\"{t}\" missing: {all}");
            int stray = r.Lines.Sum(l => l.Words.Sum(w => w.Text.Length)) - "UstawieniaaplikacjiZapiszzmianywplikuUdostępnijznajomym".Length;
            if (stray > 4) throw new Exception($"{stray} letters too many: {all}");
            return $"{stray} stray of {icons.Length + 3} icons: {all}";
        });

        Check("text recognition: a photographed label (turned, noisy) - PP-OCR finds the lines, Polish letters right", () =>
        {
            if (!PaddleOcr.Available) throw new Exception("PP-OCR missing in the engine folder");
            var lines = new[] { "Odbiorca: Jan Kowalski", "ul. Źródlana 12/4", "37-204 Tryńcza", "Zawartość: książki i płyty" };
            const string number = "68750089663720432097";
            var px = PixelBuffer.FromBitmap(MakePhotoLabel(lines, number));
            if (!TextRecognizer.LooksLikePhoto(px, out var why)) throw new Exception("not taken for a photo: " + why);
            var r = TextRecognizer.Recognize(px) ?? throw new Exception("no OCR");
            var got = r.Lines.Select(l => l.Text).ToList();
            var want = lines.SelectMany(l => l.Split(' ')).ToList();
            var have = got.SelectMany(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToHashSet();
            int hit = want.Count(w => have.Contains(w));
            bool upright = got.Any(l => l.Replace(" ", "").Contains(number));
            if (hit < want.Count - 1 || r.Lines.Count != lines.Length + 1 || !upright)
                throw new Exception($"{hit}/{want.Count} words, {r.Lines.Count} lines, upright number {(upright ? "read" : "missing")}: {string.Join(" / ", got)}");
            return $"{hit}/{want.Count} words + the upright number{(hit < want.Count ? " (not: " + string.Join(", ", want.Where(w => !have.Contains(w))) + ")" : "")} ({why}) · {PaddleOcr.LastTimings}";
        });

        Check("QR: the speckle filter (3×3 median) gives exactly the middle value, at every picture width", () =>
        {
            var rnd = new Random(7);
            var widths = new[] { 3, 4, 5, 17, 31, 32, 33, 34, 35, 63, 64, 65, 66, 67, 131, 640 };
            Span<byte> v = stackalloc byte[9];
            foreach (int w in widths)
            {
                const int h = 9;
                var g = new byte[w * h];
                rnd.NextBytes(g);
                var got = QrReader.Median3(g, w, h);
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        byte want = g[y * w + x]; // the outermost pixels stay
                        if (y > 0 && y < h - 1 && x > 0 && x < w - 1)
                        {
                            int k = 0;
                            for (int j = -1; j <= 1; j++)
                                for (int i = -1; i <= 1; i++) v[k++] = g[(y + j) * w + x + i];
                            v.Sort();
                            want = v[4];
                        }
                        if (got[y * w + x] != want) throw new Exception($"width {w}: pixel {x},{y} is {got[y * w + x]}, should be {want}");
                    }
            }
            var big = new byte[1920 * 1080];
            rnd.NextBytes(big);
            QrReader.Median3(big, 1920, 1080);
            var sw = Stopwatch.StartNew();
            QrReader.Median3(big, 1920, 1080);
            double ms = sw.Elapsed.TotalMilliseconds;
            // a screenshot without any code: the whole look must stay a matter of milliseconds
            var none = MakeFakeUi(1920, 1080);
            QrReader.Read(none);
            sw.Restart();
            int found = QrReader.Read(none).Count;
            return $"{widths.Length} widths exact; 1920×1080 filtered in {ms:0.0} ms; a 1920×1080 screen without a code looked through in {sw.ElapsedMilliseconds} ms ({found} codes)";
        });

        Check("capture preview: drawn from a small copy that looks the same as the capture", () =>
        {
            var big = MakeFakeUi(3840, 2160).ToBitmap(); // the size of an HD capture
            var sw = Stopwatch.StartNew();
            var small = CaptureToast.Preview(big);
            long ms = sw.ElapsedMilliseconds;
            if (!small.IsFrozen) throw new Exception("the copy can't be handed to the UI thread");
            if (small.PixelWidth > 1000 || small.PixelWidth < 700 || small.PixelHeight < 400)
                throw new Exception($"the copy is {small.PixelWidth}×{small.PixelHeight}");
            if (Math.Abs(small.PixelWidth / (double)small.PixelHeight - 3840 / 2160.0) > 0.01) throw new Exception("the copy has another shape");
            var tiny = MakeFakeUi(640, 360).ToBitmap();
            if (!ReferenceEquals(CaptureToast.Preview(tiny), tiny)) throw new Exception("a small capture needs no copy");
            // both drawn the way the preview draws them
            BitmapSource Shown(BitmapSource src)
            {
                var dv = new DrawingVisual();
                RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
                using (var dc = dv.RenderOpen()) dc.DrawImage(src, new Rect(0, 0, 236, 133));
                return RenderVisual(dv, 236, 133);
            }
            double diff = FrameDiff(Shown(big), Shown(small));
            if (diff > 4) throw new Exception($"the preview looks different from the capture (mean difference {diff:0.0} of 255)");
            return $"3840×2160 → {small.PixelWidth}×{small.PixelHeight} in {ms} ms, looks the same (mean difference {diff:0.00} of 255)";
        });

        Check("emoji search: Polish and English words (serce, ogień, śmiech, fire)", () =>
        {
            var cat = Wait(AppleEmoji.CatalogAsync(), 60) ?? throw new Exception("no emoji catalog (offline?)");
            string Top(string q) => string.Concat(AppleEmoji.Search(q).Take(5).Select(e => e.Text));
            var heart = Top("serce");
            var fire = Top("ogien");
            var laugh = Top("śmiech");
            var en = Top("fire");
            if (!heart.Contains("❤") || !fire.Contains("🔥") || !laugh.Contains("😂") || !en.Contains("🔥")) throw new Exception($"serce {heart}, ogien {fire}, śmiech {laugh}, fire {en}");
            return $"serce {heart} · ogien {fire} · śmiech {laugh} · fire {en} ({cat.Count} emoji)";
        });

        Check("file icons: one per format, 16-256 px", () =>
        {
            var icons = Path.Combine(dir, "file-icons");
            Directory.CreateDirectory(icons);
            var info = new List<string>();
            foreach (var ext in new[] { ".mp4", ".mp3", ".jpg", ".gif" })
            {
                var path = Path.Combine(icons, ext.TrimStart('.') + ".ico");
                FileTypeIcons.WriteIco(path, ext);
                var b = File.ReadAllBytes(path);
                int n = BitConverter.ToUInt16(b, 4);
                if (n != 10 || b[6] != 16 || b[6 + 16 * 9] != 0) throw new Exception($"{ext}: {n} sizes");
                info.Add($"{ext} {FileTypeIcons.KindOf(ext)} {b.Length / 1024} KB");
            }
            return string.Join(", ", info);
        });

        Check("clipboard: Ctrl+C+C keeps up to 10 screenshots, a normal copy starts over", () =>
        {
            var before = Clipboard.GetDataObject();
            try
            {
                var shots = Path.Combine(dir, "stack");
                Directory.CreateDirectory(shots);
                var img = RenderVisual(new DrawingVisual(), 8, 8);
                var png = ImageIO.EncodePng(img);
                string Shot(int i) { var p = Path.Combine(shots, $"shot{i}.png"); File.WriteAllBytes(p, png); return p; }
                // a normal copy, then two stacked ones
                ClipboardStack.Delivered(ClipboardStack.BeginForTest(), img, png, Shot(0));
                for (int i = 1; i <= 2; i++)
                {
                    var t = ClipboardStack.BeginForTest();
                    ClipboardStack.SecondForTest(t);
                    ClipboardStack.Delivered(t, img, png, Shot(i));
                }
                var files = Clipboard.GetFileDropList();
                if (files.Count != 3) throw new Exception($"{files.Count} files after a copy and two Ctrl+C+C");
                // twelve more: only the newest ten stay
                for (int i = 3; i <= 14; i++)
                {
                    var t = ClipboardStack.BeginForTest();
                    ClipboardStack.Delivered(t, img, png, Shot(i));
                    ClipboardStack.SecondForTest(t); // the second C may also come after the delivery
                }
                files = Clipboard.GetFileDropList();
                if (files.Count != 10 || !files[9]!.EndsWith("shot14.png")) throw new Exception($"{files.Count} files, last {files[^1]}");
                // something copied elsewhere: the next stack starts from scratch
                ImageIO.CopyText("hello");
                var t2 = ClipboardStack.BeginForTest();
                ClipboardStack.SecondForTest(t2);
                ClipboardStack.Delivered(t2, img, png, Shot(20));
                if (Clipboard.ContainsFileDropList() || !Clipboard.ContainsImage()) throw new Exception("after another copy a new set should start with the one picture");
                // the clear shortcut empties it, and the next Ctrl+C+C starts a new set
                ClipboardStack.Clear();
                if (Clipboard.ContainsImage() || Clipboard.ContainsFileDropList() || Clipboard.ContainsText()) throw new Exception("the clipboard isn't empty after the clear shortcut");
                var t3 = ClipboardStack.BeginForTest();
                ClipboardStack.SecondForTest(t3);
                ClipboardStack.Delivered(t3, img, png, Shot(21));
                if (Clipboard.ContainsFileDropList()) throw new Exception("after clearing, Ctrl+C+C continued the old set");
                return "1 + 2 stacked = 3 files; 15 → newest 10; another copy in between starts over; clear empties it";
            }
            finally
            {
                if (before != null) { try { Clipboard.SetDataObject(before, true); } catch { /* best effort */ } }
            }
        });

        Check("photo editor: an edited photo never spoils the original", () => SavedPhotos(Path.Combine(dir, "edited")));

        Check("photo editor: what is blurred can't be worked out from the squares", () => MosaicKeepsSecrets(dir));

        Check("photo editor: a phone photo opens centred and whole, on every screen", () =>
        {
            var pics = Path.Combine(dir, "pictures");
            Directory.CreateDirectory(pics);
            var path = MakeJpeg(Path.Combine(pics, "phone.jpg"), 4032, 3024, 6);
            var ed = new EditorWindow(MarkupDocument.FromFile(path));
            try
            {
                ed.Show();
                Pump(TimeSpan.FromSeconds(2), () => false);
                var sc = ed.Scroller;
                var hwnd = new System.Windows.Interop.WindowInteropHelper(ed).Handle;
                // on the screen it opened on, and then moved to each of the others (they may scale things differently)
                foreach (var m in MonitorInfo.All())
                {
                    Native.SetWindowPos(hwnd, IntPtr.Zero, m.Bounds.X + m.Bounds.Width / 8, m.Bounds.Y + m.Bounds.Height / 8, m.Bounds.Width * 3 / 4, m.Bounds.Height * 3 / 4, 0x0014);
                    Pump(TimeSpan.FromMilliseconds(500), () => false);
                    var at = ed.View.TranslatePoint(new Point(0, 0), sc);
                    double right = sc.ViewportWidth - at.X - ed.View.ActualWidth, below = sc.ViewportHeight - at.Y - ed.View.ActualHeight;
                    if (sc.ComputedVerticalScrollBarVisibility == Visibility.Visible || Math.Abs(at.X - right) > 2 || Math.Abs(at.Y - below) > 2 || Math.Min(at.X, at.Y) > 49)
                        throw new Exception($"moved to {m.Bounds}: picture {ed.View.ActualWidth:0}x{ed.View.ActualHeight:0} in {sc.ViewportWidth:0}x{sc.ViewportHeight:0} at margins L{at.X:0} T{at.Y:0} R{right:0} B{below:0}");
                }
                var tl = ed.View.TranslatePoint(new Point(0, 0), sc);
                double l = tl.X, t = tl.Y, r = sc.ViewportWidth - tl.X - ed.View.ActualWidth, b = sc.ViewportHeight - tl.Y - ed.View.ActualHeight;
                bool bars = sc.ComputedHorizontalScrollBarVisibility == Visibility.Visible || sc.ComputedVerticalScrollBarVisibility == Visibility.Visible;
                Native.GetWindowRect(hwnd, out var wr);
                // (a copy that must not be seen has nothing on the screen to take a picture of)
                if (!AppPaths.Ghost) Save(ScreenCapturer.CaptureBitmap(new Int32Rect(wr.Left, wr.Top, wr.Width, wr.Height)), Path.Combine(dir, "photo-editor.png"));
                string info = $"window {wr.Width}x{wr.Height}, viewport {sc.ViewportWidth:0}x{sc.ViewportHeight:0}, picture {ed.View.ActualWidth:0}x{ed.View.ActualHeight:0} at margins L{l:0} T{t:0} R{r:0} B{b:0}, scrollbars {bars}, zoom {ed.View.Zoom:0.###}";
                if (bars || Math.Abs(l - r) > 2 || Math.Abs(t - b) > 2) throw new Exception(info);
                return info;
            }
            finally { ed.Close(); }
        });

        Check("viewer: a big photo opens fitted, double-click size = actual pixels loads every pixel only then, ← → in name order", () => ViewerScenario(dir));

        TestMedia(dir);
    }

    /// <summary>A test JPEG (stored w×h) whose top-left quarter is red, with the given EXIF orientation.</summary>
    private static string MakeJpeg(string path, int w, int h, int orientation)
    {
        var pb = new PixelBuffer(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                bool red = x < w / 2 && y < h / 2;
                pb.Data[i] = (byte)(red ? 0x20 : 0xC0); pb.Data[i + 1] = (byte)(red ? 0x20 : 0x60); pb.Data[i + 2] = (byte)(red ? 0xF0 : 0x20); pb.Data[i + 3] = 255;
            }
        var md = new BitmapMetadata("jpg");
        if (orientation > 1) md.SetQuery("/app1/ifd/{ushort=274}", (ushort)orientation);
        var enc = new JpegBitmapEncoder { QualityLevel = 95 };
        enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(pb.ToBitmap(), PixelFormats.Bgr32, null, 0), null, md, null));
        using var fs = File.Create(path);
        enc.Save(fs);
        return path;
    }

    /// <summary>
    /// The screens of one PC may enlarge things differently. A window begins with the main screen's scaling: what it says
    /// about its size and place is wrong on the others, and WPF activates a window when it gets to one of those.
    /// </summary>
    private static string SmallWindows()
    {
        static Native.RECT RectOf(Window w) { Native.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(w).Handle, out var r); return r; }
        static T Last<T>(Func<T, bool> which) where T : Window => Application.Current.Windows.OfType<T>().Last(which);
        var front = Native.GetForegroundWindow();
        int taken = 0;
        void Look() { var now = Native.GetForegroundWindow(); if (now != front && Application.Current.Windows.Cast<Window>().Any(w => new System.Windows.Interop.WindowInteropHelper(w).Handle == now)) taken++; }
        void Wait(int ms) => Pump(TimeSpan.FromMilliseconds(ms), () => { Look(); return false; });
        var picture = MakeFakeUi(640, 400).ToBitmap();
        var report = new List<string>();
        foreach (var m in MonitorInfo.All())
        {
            string where = $"{m.Bounds.Width}x{m.Bounds.Height} at {m.Scale * 100:0} %";
            var wa = m.WorkArea;
            var host = new Window { Title = "LinearFrame test host", ShowInTaskbar = false, WindowStyle = WindowStyle.None };
            WindowHelper.MakeUnseen(host);
            WindowHelper.Attach(host);
            int hw = wa.Width / 2, hh = wa.Height / 2, hx = wa.X + wa.Width / 5, hy = wa.Y + wa.Height / 5;
            WindowHelper.PlaceAt(host, new Native.RECT(hx, hy, hx + hw, hy + hh), m.Scale);
            try
            {
                host.Show();
                Wait(250);
                var at = RectOf(host);
                if (Math.Abs(at.Left - hx) > 1 || Math.Abs(at.Top - hy) > 1 || Math.Abs(at.Width - hw) > 1 || Math.Abs(at.Height - hh) > 1) throw new Exception($"{where}: a window put at {hx},{hy} {hw}x{hh} is at {at.Left},{at.Top} {at.Width}x{at.Height}");

                // a message over a window: in its middle
                Hud.Show("Test", "check", host);
                var hud = Last<Window>(w => w.Title == "LinearFrame.Hud");
                Wait(250);
                var r = RectOf(hud);
                if (Math.Abs(r.Left + r.Width / 2 - (hx + hw / 2)) > 2 || Math.Abs(r.Top + r.Height / 2 - (hy + hh / 2)) > 2 || Math.Abs(r.Width - hud.ActualWidth * m.Scale) > 2)
                    throw new Exception($"{where}: the message is at {r.Left},{r.Top} {r.Width}x{r.Height}, its window at {hx},{hy} {hw}x{hh}");
                hud.Close();

                // the preview of a capture: in the lower right corner of the screen it was taken on
                CaptureToast.Show(picture, null, m);
                var toast = Last<CaptureToast>(_ => true);
                Wait(300);
                r = RectOf(toast);
                int gap = (int)(4 * m.Scale);
                if (Math.Abs(r.Right - (wa.X + wa.Width - gap)) > 2 || Math.Abs(r.Bottom - (wa.Y + wa.Height - gap)) > 2 || Math.Abs(r.Width - toast.ActualWidth * m.Scale) > 2)
                    throw new Exception($"{where}: the preview is at {r.Left},{r.Top} {r.Width}x{r.Height}, the corner at {wa.X + wa.Width},{wa.Y + wa.Height}");
                toast.Close();

                // a question: exactly over its window (it is asked by a dialog, so it is looked at from a timer)
                string? wrong = "the question never came";
                var look = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                look.Tick += (_, _) =>
                {
                    look.Stop();
                    var alert = Application.Current.Windows.OfType<AlertWindow>().LastOrDefault();
                    if (alert == null) return;
                    var a = RectOf(alert);
                    double edge = 10 * m.Scale; // (a window's invisible border, for the mouse)
                    wrong = Math.Abs(a.Left - at.Left) > edge || Math.Abs(a.Top - at.Top) > edge || Math.Abs(a.Right - at.Right) > edge || Math.Abs(a.Bottom - at.Bottom) > edge
                        ? $"{where}: the question is at {a.Left},{a.Top} {a.Width}x{a.Height}, its window at {hx},{hy} {hw}x{hh}" : null;
                    alert.Close();
                };
                look.Start();
                AlertWindow.Ask(host, "Test", "Test", "OK");
                look.Stop();
                if (wrong != null) throw new Exception(wrong);
                report.Add(where);
            }
            finally { host.Close(); }
        }
        if (taken > 0) throw new Exception($"one of them was the window in front ({taken} times)");
        return string.Join(", ", report) + ": message, preview and question in place, the keyboard stayed where it was";
    }

    /// <summary>
    /// A four-digit PIN is blurred and then guessed the way the tools for it do: every possible PIN is drawn and blurred
    /// too, and the one whose squares come closest wins. With plain averages the right one is always first; now it has
    /// to be lost among the ten thousand - even for somebody who knows exactly how the squares are made.
    /// </summary>
    private static string MosaicKeepsSecrets(string dir)
    {
        const int W = 200, H = 60, Block = 6;
        var area = new Int32Rect(64, 18, 52, 24);
        var face = new Typeface("Segoe UI");
        double step = new FormattedText("0", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 16, Brushes.Black, 1).WidthIncludingTrailingWhitespace;
        PixelBuffer Draw(string? digits, int only = -1)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, W, H));
                for (int i = 0; digits != null && i < digits.Length; i++)
                    if (only < 0 || only == i)
                        dc.DrawText(new FormattedText(digits[i].ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 16, Brushes.Black, 1), new Point(71 + i * step, 19));
            }
            var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            return PixelBuffer.FromBitmap(rtb);
        }
        static double[] Light(PixelBuffer b) => Enumerable.Range(0, b.Width * b.Height).Select(i => 0.114 * b.Data[i * 4] + 0.587 * b.Data[i * 4 + 1] + 0.299 * b.Data[i * 4 + 2]).ToArray();
        // plain averages, as they used to be
        static double[] Plain(PixelBuffer b, Int32Rect a, int block)
        {
            int cols = (a.Width + block - 1) / block, rows = (a.Height + block - 1) / block;
            var r = new double[cols * rows];
            var l = Light(b);
            for (int by = 0; by < rows; by++)
                for (int bx = 0; bx < cols; bx++)
                {
                    double sum = 0;
                    int n = 0;
                    for (int y = by * block; y < Math.Min(a.Height, (by + 1) * block); y++)
                        for (int x = bx * block; x < Math.Min(a.Width, (bx + 1) * block); x++, n++) sum += l[(a.Y + y) * b.Width + a.X + x];
                    r[by * cols + bx] = sum / n;
                }
            return r;
        }
        // what the new squares are on average, once chance is taken out - all that somebody trying to undo them can know
        double[] Expected(PixelBuffer b)
        {
            double[]? sum = null;
            const int Seeds = 300;
            for (int s = 0; s < Seeds; s++)
            {
                var l = Light(ImageOps.Pixelate(b, area, Block, 1_000_000 + s)!);
                sum ??= new double[l.Length];
                for (int i = 0; i < l.Length; i++) sum[i] += l[i] / Seeds;
            }
            return sum!;
        }
        // one digit at one place at a time: the squares of a whole PIN are the sum of its digits'
        double[] white1 = Plain(Draw(null), area, Block), white2 = Expected(Draw(null));
        var ink1 = new double[4, 10][];
        var ink2 = new double[4, 10][];
        for (int p = 0; p < 4; p++)
            for (int d = 0; d < 10; d++)
            {
                var one = Draw(new string((char)('0' + d), 4), p);
                ink1[p, d] = Plain(one, area, Block).Zip(white1, (a, b) => a - b).ToArray();
                ink2[p, d] = Expected(one).Zip(white2, (a, b) => a - b).ToArray();
            }
        int Rank(double[] seen, double[] white, double[,][] ink, int truth)
        {
            var dist = new double[10000];
            Parallel.For(0, 10000, c =>
            {
                int a = c / 1000, b = c / 100 % 10, e = c / 10 % 10, f = c % 10;
                double sum = 0;
                for (int i = 0; i < seen.Length; i++)
                {
                    double v = white[i] + ink[0, a][i] + ink[1, b][i] + ink[2, e][i] + ink[3, f][i] - seen[i];
                    sum += v * v;
                }
                dist[c] = sum;
            });
            return dist.Count(x => x < dist[truth] - 1e-6) + 1;
        }
        var rng = new Random(5);
        var before = new List<int>();
        var after = new List<int>();
        for (int k = 0; k < 60; k++)
        {
            int pin = rng.Next(10000);
            var pic = Draw(pin.ToString("0000", CultureInfo.InvariantCulture));
            before.Add(Rank(Plain(pic, area, Block), white1, ink1, pin));
            after.Add(Rank(Light(ImageOps.Pixelate(pic, area, Block, rng.Next())!), white2, ink2, pin));
        }
        before.Sort();
        after.Sort();
        // how it looks: small writing, a photo-like picture, a big area; the same area drawn twice is the same picture
        var sample = new PixelBuffer(760, 300);
        for (int y = 0; y < 300; y++)
            for (int x = 0; x < 760; x++)
            {
                double g = Math.Sin(x / 40.0) * Math.Cos(y / 33.0);
                int i = (y * 760 + x) * 4;
                (sample.Data[i], sample.Data[i + 1], sample.Data[i + 2], sample.Data[i + 3]) = y < 90 ? ((byte)250, (byte)250, (byte)250, (byte)255)
                    : ((byte)(110 + 60 * g), (byte)(120 + 90 * Math.Sin(x / 70.0)), (byte)(170 + 70 * g), (byte)255);
            }
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(sample.ToBitmap(), new Rect(0, 0, 760, 300));
            foreach (int y in new[] { 14, 52 })
                dc.DrawText(new FormattedText("Login:  somebody@example.com    PIN 4921    ABC-123-456", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 18, Brushes.Black, 1), new Point(16, y));
        }
        var target = new RenderTargetBitmap(760, 300, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        var doc = new MarkupDocument(target);
        doc.Items.Add(new ShapeAnnotation { Kind = ShapeKind.Pixelate, Rect = new Rect(72, 50, 190, 28) });
        doc.Items.Add(new ShapeAnnotation { Kind = ShapeKind.Pixelate, Rect = new Rect(275, 50, 90, 28) });
        doc.Items.Add(new ShapeAnnotation { Kind = ShapeKind.Pixelate, Rect = new Rect(400, 110, 330, 170) });
        var first = Exporter.Render(doc, ExportSize.Original);
        Save(first, Path.Combine(dir, "mosaic.png"));
        doc.Checkpoint();
        foreach (var s in doc.Items.OfType<ShapeAnnotation>()) s.Mosaic = null;
        if (!PixelBuffer.FromBitmap(Exporter.Render(doc, ExportSize.Original)).Data.AsSpan().SequenceEqual(PixelBuffer.FromBitmap(first).Data)) throw new Exception("the squares change when the same area is drawn again");
        var big = new PixelBuffer(3840, 2160);
        var sw = Stopwatch.StartNew();
        ImageOps.Pixelate(big, new Int32Rect(0, 0, 3840, 2160), 24, 7);
        double full = sw.Elapsed.TotalMilliseconds;
        if (before[50] != 1) throw new Exception($"the test itself is no good: plain squares were not worked out ({string.Join(' ', before)})");
        if (after[30] < 1500 || after[5] < 100) throw new Exception($"the right PIN comes {string.Join(' ', after)} of 10000");
        return $"60 PINs, place of the right one among 10000 guesses: before 1st, now {after[5]}-{after[54]} (middle {after[30]}); a whole 4K picture takes {full:0} ms";
    }

    /// <summary>A colour profile like an iPhone's (Display P3 primaries), smallest form.</summary>
    private static byte[] WideProfile()
    {
        var tags = new List<(string Sig, byte[] Data)>();
        static byte[] Be(params int[] v) => v.SelectMany(x => new[] { (byte)(x >> 24), (byte)(x >> 16), (byte)(x >> 8), (byte)x }).ToArray();
        static byte[] A(string s) => Encoding.ASCII.GetBytes(s);
        static int Fx(double v) => (int)Math.Round(v * 65536);
        byte[] Xyz(double x, double y, double z) => A("XYZ ").Concat(Be(0, Fx(x), Fx(y), Fx(z))).ToArray();
        tags.Add(("desc", A("desc").Concat(Be(0, 5)).Concat(A("Wide\0")).Concat(new byte[4 + 4 + 2 + 1 + 67]).ToArray()));
        tags.Add(("cprt", A("text").Concat(Be(0)).Concat(A("none\0")).ToArray()));
        tags.Add(("wtpt", Xyz(0.9642, 1, 0.8249)));
        tags.Add(("rXYZ", Xyz(0.5151, 0.2412, -0.0011)));
        tags.Add(("gXYZ", Xyz(0.2920, 0.6922, 0.0419)));
        tags.Add(("bXYZ", Xyz(0.1571, 0.0666, 0.7841)));
        foreach (var c in "rgb") tags.Add((c + "TRC", A("curv").Concat(Be(0, 1)).Concat(new byte[] { 0x02, 0x33 }).ToArray()));
        var body = new List<byte>();
        var table = new List<byte>(Be(tags.Count));
        int at = 128 + 4 + 12 * tags.Count;
        foreach (var (sig, data) in tags)
        {
            table.AddRange(A(sig));
            table.AddRange(Be(at + body.Count, data.Length));
            body.AddRange(data);
            while (body.Count % 4 != 0) body.Add(0);
        }
        var head = new byte[128];
        Be(at + body.Count).CopyTo(head, 0);
        Be(0x02100000).CopyTo(head, 8);
        A("mntrRGB XYZ ").CopyTo(head, 12);
        new byte[] { 0x07, 0xEA, 0, 12, 0, 22 }.CopyTo(head, 24); // a date
        A("acspMSFT").CopyTo(head, 36);
        Be(Fx(0.9642), Fx(1), Fx(0.8249)).CopyTo(head, 68);
        return head.Concat(table).Concat(body).ToArray();
    }

    private static string SavedPhotos(string dir)
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        string own = Path.Combine(dir, "LinearFrame"), album = Path.Combine(dir, "album");
        Directory.CreateDirectory(own);
        Directory.CreateDirectory(album);
        static BitmapSource Plain(byte r, byte g, byte b, int w = 64, int h = 48)
        {
            var pb = new PixelBuffer(w, h);
            for (int i = 0; i < pb.Data.Length; i += 4) (pb.Data[i], pb.Data[i + 1], pb.Data[i + 2], pb.Data[i + 3]) = (b, g, r, 255);
            return pb.ToBitmap();
        }
        static (int R, int G, int B) Pixel(BitmapSource b)
        {
            var px = PixelBuffer.FromBitmap(b).Data;
            int i = (b.PixelHeight / 2 * b.PixelWidth + b.PixelWidth / 2) * 4;
            return (px[i + 2], px[i + 1], px[i]);
        }
        var edited = Plain(200, 30, 30);

        // a phone's photo: when, with what and WHERE it was taken, a small preview of itself inside, held upright, wide colours
        string photo = Path.Combine(album, "IMG_0001.jpg");
        var md = new BitmapMetadata("jpg");
        md.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
        md.SetQuery("/app1/ifd/{ushort=271}", "Phone maker");
        md.SetQuery("/app1/ifd/exif/{ushort=36867}", "2026:05:03 12:34:56");
        md.SetQuery("/app1/ifd/gps/{ushort=1}", "N");
        md.SetQuery("/app1/ifd/gps/{ushort=29}", "2026:05:03");
        string icc = Path.Combine(dir, "wide.icc");
        File.WriteAllBytes(icc, WideProfile());
        var enc = new JpegBitmapEncoder { QualityLevel = 100 };
        enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(Plain(60, 200, 60), PixelFormats.Bgr24, null, 0), Plain(1, 2, 3, 16, 12), md,
            new System.Collections.ObjectModel.ReadOnlyCollection<ColorContext>(new[] { new ColorContext(new Uri(icc)) })));
        using (var fs = File.Create(photo)) enc.Save(fs);
        var taken = new DateTime(2026, 5, 3, 12, 34, 56);
        File.SetCreationTime(photo, taken);
        var info = ImageIO.Probe(photo)!;
        var opened = Pixel(ImageIO.LoadFull(photo)!);
        var shown = Pixel(ImageIO.Decode(photo, info, 0));
        if (opened != shown) throw new Exception($"the editor opens the photo in other colours ({opened}) than the viewer shows it in ({shown})");
        if (shown is { R: > 40, G: < 204 }) throw new Exception($"the wide colours were not worked out: {shown} for (60, 200, 60)");
        if (ImageIO.LoadFull(photo) is not { PixelWidth: 48, PixelHeight: 64 }) throw new Exception("the photo was not stood upright");

        string saved = ImageIO.SaveEdited(edited, photo, own);
        if (saved != photo || Directory.GetFiles(album).Length != 1) throw new Exception("the photo was not replaced: " + string.Join(", ", Directory.GetFiles(album)));
        var after = ImageIO.Probe(photo)!;
        if (after.Orientation != 1 || after.Width != 64) throw new Exception($"the edited photo would be turned again (orientation {after.Orientation})");
        using (var fs = File.OpenRead(photo))
        {
            var f = BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            var m = (BitmapMetadata)f.Metadata;
            if (m.GetQuery("/app1/ifd/exif/{ushort=36867}") as string != "2026:05:03 12:34:56" || m.GetQuery("/app1/ifd/{ushort=271}") as string != "Phone maker") throw new Exception("the date of the photo is gone");
            if (m.GetQuery("/app1/ifd/gps") != null) throw new Exception("the place it was taken is still in the edited photo");
            if (m.GetQuery("/app1/thumb") != null || f.Thumbnail != null) throw new Exception("the preview inside still shows the picture before the edit");
        }
        if (Math.Abs((File.GetCreationTime(photo) - taken).TotalMinutes) > 1) throw new Exception("the file lost its date");
        int inBin = EmptyFromBin(dir);

        // formats that can't be written: the original stays byte for byte, the edited one goes beside it
        string heic = Path.Combine(album, "IMG_0002.heic"), bmp = Path.Combine(album, "drawing.bmp");
        File.Copy(photo, heic); // (Windows goes by what is inside)
        var be = new BmpBitmapEncoder();
        be.Frames.Add(BitmapFrame.Create(Plain(9, 9, 9)));
        using (var fs = File.Create(bmp)) be.Save(fs);
        byte[] h0 = File.ReadAllBytes(heic), b0 = File.ReadAllBytes(bmp);
        string h1 = ImageIO.SaveEdited(edited, heic, own), h2 = ImageIO.SaveEdited(edited, heic, own), b1 = ImageIO.SaveEdited(edited, bmp, own);
        if (Path.GetFileName(h1) != "IMG_0002.jpg" || Path.GetFileName(h2) != "IMG_0002 (2).jpg" || Path.GetFileName(b1) != "drawing.png") throw new Exception($"saved as {h1}, {h2}, {b1}");
        if (!File.ReadAllBytes(heic).SequenceEqual(h0) || !File.ReadAllBytes(bmp).SequenceEqual(b0)) throw new Exception("the original was changed");

        // a screenshot of ours is simply replaced, pixel for pixel
        string shot = Path.Combine(own, "shot.png");
        File.WriteAllBytes(shot, ImageIO.EncodePng(Plain(5, 6, 7)));
        if (ImageIO.LoadFull(shot) is not { } s0 || Pixel(s0) != (5, 6, 7)) throw new Exception("a screenshot does not open with its own colours");
        if (ImageIO.SaveEdited(edited, shot, own + "\\") != shot || Pixel(ImageIO.LoadFull(shot)!) != (200, 30, 30)) throw new Exception("the screenshot was not replaced");
        if (EmptyFromBin(dir) != 0) throw new Exception("a screenshot went to the Recycle Bin");
        if (Directory.GetFiles(dir, "*.tmp", SearchOption.AllDirectories).Length > 0) throw new Exception("a temporary file was left behind");
        return $"JPEG replaced (original in the Recycle Bin: {inBin}), date kept, place and old preview gone, wide colours {opened} as in the viewer; HEIC and BMP untouched, edited beside them";
    }

    /// <summary>Takes this test's own files out of the Recycle Bin again. How many there were.</summary>
    private static int EmptyFromBin(string dir)
    {
        int n = 0;
        try
        {
            string bin = Path.Combine(Path.GetPathRoot(Path.GetFullPath(dir))!, "$Recycle.Bin", System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value);
            foreach (var note in Directory.EnumerateFiles(bin, "$I*"))
            {
                // ("$I123.jpg" says where "$R123.jpg" came from)
                if (!Encoding.Unicode.GetString(File.ReadAllBytes(note)).Contains(Path.GetFullPath(dir) + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                File.Delete(Path.Combine(bin, "$R" + Path.GetFileName(note)[2..]));
                File.Delete(note);
                n++;
            }
        }
        catch (Exception ex) { Log.Warn("Recycle Bin: " + ex.Message); }
        return n;
    }

    private static string PictureChecks(string dir)
    {
        var pics = Path.Combine(dir, "pictures");
        Directory.CreateDirectory(pics);
        // where the red corner has to end up once the camera's rotation is applied: TL, TR, BR, BL
        var expect = new Dictionary<int, string> { [1] = "TL", [2] = "TR", [3] = "BR", [4] = "BL", [5] = "TL", [6] = "TR", [7] = "BR", [8] = "BL" };
        foreach (var (o, corner) in expect)
        {
            var path = MakeJpeg(Path.Combine(pics, $"orientation-{o}.jpg"), 64, 32, o);
            var info = ImageIO.Probe(path) ?? throw new Exception($"{o}: probe failed");
            if (info.Orientation != o) throw new Exception($"{o}: read orientation {info.Orientation}");
            var bmp = ImageIO.Decode(path, info, 0);
            bool turned = o >= 5;
            if (bmp.PixelWidth != (turned ? 32 : 64) || bmp.PixelHeight != (turned ? 64 : 32) || info.ShownWidth != bmp.PixelWidth)
                throw new Exception($"{o}: {bmp.PixelWidth}x{bmp.PixelHeight}, shown {info.ShownWidth}x{info.ShownHeight}");
            var px = PixelBuffer.FromBitmap(bmp);
            int qw = px.Width / 4, qh = px.Height / 4;
            string found = new[] { ("TL", qw, qh), ("TR", px.Width - qw, qh), ("BR", px.Width - qw, px.Height - qh), ("BL", qw, px.Height - qh) }
                .First(c => px.GetPixel(c.Item2, c.Item3).R > 0xB0).Item1;
            if (found != corner) throw new Exception($"orientation {o}: red corner at {found}, expected {corner}");
            // the editor gets the same, right way up
            var full = ImageIO.LoadFull(path)!;
            if (full.PixelWidth != bmp.PixelWidth) throw new Exception($"{o}: editor got {full.PixelWidth}x{full.PixelHeight}");
        }

        // a 12-megapixel photo: the screen-sized copy is quick, the full one only when needed
        var big = MakeJpeg(Path.Combine(pics, "big.jpg"), 4000, 3000, 6);
        var bi = ImageIO.Probe(big)!;
        var sw = Stopwatch.StartNew();
        var preview = ImageIO.Decode(big, bi, 1920);
        long tPreview = sw.ElapsedMilliseconds;
        sw.Restart();
        var fullBig = ImageIO.Decode(big, bi, 0);
        long tFull = sw.ElapsedMilliseconds;
        if (preview.PixelHeight != 1920 || preview.PixelWidth != 1440) throw new Exception($"preview {preview.PixelWidth}x{preview.PixelHeight}");
        if (fullBig.PixelWidth != 3000 || fullBig.PixelHeight != 4000) throw new Exception($"full {fullBig.PixelWidth}x{fullBig.PixelHeight}");

        // moving pictures go to the player, still ones to the viewer
        string Gif(string name, int frames)
        {
            var enc = new GifBitmapEncoder();
            for (int i = 0; i < frames; i++)
            {
                var f = new PixelBuffer(8, 8);
                f.ForceOpaque();
                f.Data[i * 4] = 255;
                enc.Frames.Add(BitmapFrame.Create(f.ToBitmap()));
            }
            var p = Path.Combine(pics, name);
            using var fs = File.Create(p);
            enc.Save(fs);
            return p;
        }
        var still = Gif("still.gif", 1);
        var moving = Gif("moving.gif", 3);
        if (ImageIO.IsAnimated(still, ImageIO.Probe(still)) || !ImageIO.IsAnimated(moving, ImageIO.Probe(moving))) throw new Exception("GIF animation detection");
        byte[] Webp(byte flags) => "RIFF"u8.ToArray().Concat(new byte[] { 30, 0, 0, 0 }).Concat("WEBPVP8X"u8.ToArray()).Concat(new byte[] { 10, 0, 0, 0, flags, 0, 0, 0 }).Concat(new byte[16]).ToArray();
        File.WriteAllBytes(Path.Combine(pics, "anim.webp"), Webp(0x02));
        File.WriteAllBytes(Path.Combine(pics, "still.webp"), Webp(0x00));
        if (!ImageIO.IsAnimated(Path.Combine(pics, "anim.webp"), null) || ImageIO.IsAnimated(Path.Combine(pics, "still.webp"), null)) throw new Exception("WebP animation detection");
        if (!MediaFormats.IsImage("x.JPG") || !MediaFormats.IsImage("x.heic") || MediaFormats.IsImage("x.mp4")) throw new Exception("format lists");
        return $"8 orientations right way up (viewer and editor); 12 MP photo: screen copy {tPreview} ms, every pixel {tFull} ms; GIF/WebP animation detected";
    }

    private static string ViewerScenario(string dir)
    {
        var folder = Path.Combine(dir, "viewer");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        var photo = MakeJpeg(Path.Combine(folder, "photo 2.jpg"), 4000, 2600, 1);
        MakeJpeg(Path.Combine(folder, "photo 10.jpg"), 300, 200, 1);
        MakeJpeg(Path.Combine(folder, "photo 1.jpg"), 300, 200, 8);
        var v = new ImageViewerWindow();
        try
        {
            var sw = Stopwatch.StartNew();
            v.Open(photo);
            Pump(TimeSpan.FromSeconds(6), () => v.View.HasPicture && v.View.ActualWidth > 0);
            long shown = sw.ElapsedMilliseconds;
            if (!v.View.HasPicture) throw new Exception("nothing shown");
            Pump(TimeSpan.FromSeconds(1), () => false);
            double fit = v.View.FitZoom;
            if (!v.View.IsFit || fit >= 1 || Math.Abs(v.View.Zoom - fit) > 1e-6) throw new Exception($"not fitted: zoom {v.View.Zoom:0.###}, fit {fit:0.###}");
            int previewW = v.View.BitmapWidth;
            if (previewW >= 4000) throw new Exception("the full picture was decoded although it isn't needed yet");

            // an upright photo in the same window: first just the pixels that are seen (never fewer), then the copy as big as
            // the screen - and nothing else in between
            var tall = MakeJpeg(Path.Combine(dir, "tall.jpg"), 3000, 4000, 1);
            v.Open(tall);
            Pump(TimeSpan.FromSeconds(6), () => v.View.PictureWidth == 3000);
            int seenW = v.View.BitmapWidth;
            double tallFit = v.View.FitZoom;
            if (seenW < 3000 * tallFit * 0.99 || seenW > 3000 * tallFit * 1.6) throw new Exception($"first copy {seenW} px wide, {3000 * tallFit:0} are seen");
            Pump(TimeSpan.FromSeconds(6), () => v.View.BitmapWidth != seenW);
            int thenW = v.View.BitmapWidth;
            if (thenW < seenW * 1.2 || thenW > 3000) throw new Exception($"after the first copy ({seenW} px) came one of {thenW} px");
            v.Open(photo);
            Pump(TimeSpan.FromSeconds(6), () => v.View.PictureWidth == 4000);
            Pump(TimeSpan.FromSeconds(1), () => false);

            v.View.ToggleZoom(); // → actual pixels
            Pump(TimeSpan.FromSeconds(6), () => v.View.BitmapWidth == 4000 && Math.Abs(v.View.Zoom - 1) < 1e-6);
            if (Math.Abs(v.View.Zoom - 1) > 1e-6) throw new Exception($"double-click size: zoom {v.View.Zoom:0.###}");
            if (v.View.BitmapWidth != 4000) throw new Exception($"every pixel never arrived ({v.View.BitmapWidth} px wide)");
            v.View.ToggleZoom(); // → back to the whole picture
            Pump(TimeSpan.FromMilliseconds(500), () => false);
            if (!v.View.IsFit) throw new Exception("did not return to the whole picture");

            // the folder in Explorer's order: "photo 1", "photo 2", "photo 10"; both neighbours are ready by now
            Pump(TimeSpan.FromSeconds(4), () => v.TestAhead == 2);
            if (v.TestAhead != 2) throw new Exception($"{v.TestAhead} of the 2 neighbours ready");
            v.Step(1);
            if (v.View.PictureWidth != 300) throw new Exception("the next picture was ready and still did not show at once");
            string next = Path.GetFileName(v.CurrentPath!);
            // back twice; the first of them has been saved again meanwhile (another picture): the old copy must not show
            Pump(TimeSpan.FromSeconds(4), () => v.TestAhead == 1);
            File.Delete(photo);
            MakeJpeg(photo, 3600, 2600, 1);
            v.Step(-1);
            Pump(TimeSpan.FromSeconds(4), () => v.View.PictureWidth == 3600);
            if (v.View.PictureWidth != 3600) throw new Exception($"a picture changed on disk shows as it was before ({v.View.PictureWidth} px)");
            v.Step(-1);
            Pump(TimeSpan.FromSeconds(3), () => v.View.PictureHeight == 300);
            string first = Path.GetFileName(v.CurrentPath!);
            if (next != "photo 10.jpg" || first != "photo 1.jpg") throw new Exception($"order: next {next}, first {first}");
            if (v.View.PictureWidth != 200 || v.View.PictureHeight != 300) throw new Exception($"rotated photo shown {v.View.PictureWidth}x{v.View.PictureHeight}");
            return $"shown after {shown} ms from a {previewW}-px copy (fit {fit * 100:0}%), 100% loaded all 4000 px; an upright photo first as {seenW}, then {thenW} px; → photo 10 at once, ← ← photo 1 (turned upright)";
        }
        finally { v.Close(); }
    }

    /// <summary>Lets window messages (hooks, hotkeys) arrive while a test waits for them.</summary>
    private static void Pump(TimeSpan max, Func<bool> done)
    {
        var sw = Stopwatch.StartNew();
        while (!done() && sw.Elapsed < max)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background, new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }
    }

    /// <summary>Synthetic input for the live shortcut test.</summary>
    private static class Inject
    {
        [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Explicit)] private struct UNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public UNION u; }
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint n, INPUT[] inputs, int size);

        public static void MouseX(int button)
        {
            var down = new INPUT { type = 0, u = new UNION { mi = new MOUSEINPUT { mouseData = (uint)button, dwFlags = 0x0080 } } };
            var up = new INPUT { type = 0, u = new UNION { mi = new MOUSEINPUT { mouseData = (uint)button, dwFlags = 0x0100 } } };
            if (SendInput(2, new[] { down, up }, Marshal.SizeOf<INPUT>()) != 2) throw new Exception($"SendInput failed ({Marshal.GetLastWin32Error()})");
        }

        public static void Key(ushort vk, bool extended)
        {
            uint ext = extended ? 1u : 0u;
            var down = new INPUT { type = 1, u = new UNION { ki = new KEYBDINPUT { vk = vk, flags = ext } } };
            var up = new INPUT { type = 1, u = new UNION { ki = new KEYBDINPUT { vk = vk, flags = ext | 2 } } };
            if (SendInput(2, new[] { down, up }, Marshal.SizeOf<INPUT>()) != 2) throw new Exception($"SendInput failed ({Marshal.GetLastWin32Error()})");
        }
    }

    private static string EditorScenario(string dir)
    {
        var ui = MakeFakeUi(400, 240);
        var doc = new MarkupDocument(ui.ToBitmap());
        var v = new MarkupView();
        v.Load(doc);
        v.SetZoom(1.0); // 96 DPI in tests -> 1 view unit == 1 image pixel
        v.Measure(new Size(2000, 2000));
        v.Arrange(new Rect(v.DesiredSize));
        Point P(double x, double y) => new(x, y);
        void Drag(Point a, Point b, bool shift = false)
        {
            v.PointerDown(a, 1);
            for (int i = 1; i <= 8; i++) v.PointerMove(new Point(a.X + (b.X - a.X) * i / 8, a.Y + (b.Y - a.Y) * i / 8), shift);
            v.PointerUp();
        }

        v.Tool = ToolKind.Arrow; Drag(P(40, 200), P(180, 90));
        v.Tool = ToolKind.Rect; Drag(P(220, 40), P(360, 110));
        v.Tool = ToolKind.Pen; Drag(P(60, 60), P(150, 40));
        v.Tool = ToolKind.Counter; v.PointerDown(P(370, 30), 1); v.PointerUp(); v.PointerDown(P(370, 70), 1); v.PointerUp();
        if (doc.Items.Count != 5) throw new Exception($"expected 5 items, got {doc.Items.Count}");
        if (doc.Items.OfType<CounterAnnotation>().Select(c => c.Number).Max() != 2) throw new Exception("counter numbering");

        // select the rectangle and move it 20 px down
        v.Tool = ToolKind.Select;
        v.PointerDown(P(220, 75), 1);
        if (v.Selected is not ShapeAnnotation sh) throw new Exception("rect not selected");
        for (int i = 1; i <= 4; i++) v.PointerMove(P(220, 75 + i * 5), false);
        v.PointerUp();
        if (Math.Abs(sh.Rect.Y - 60) > 0.6) throw new Exception($"move failed, y={sh.Rect.Y}");
        // resize via bottom-right handle
        Drag(P(360, 130), P(380, 150));
        if (Math.Abs(sh.Rect.Right - 380) > 0.6) throw new Exception($"resize failed, right={sh.Rect.Right}");
        // undo twice -> back to original position, redo once
        doc.Undo(); doc.Undo(); v.Refresh();
        var r0 = doc.Items.OfType<ShapeAnnotation>().First().Rect;
        if (Math.Abs(r0.Y - 40) > 0.6) throw new Exception($"undo failed, y={r0.Y}");
        doc.Redo(); v.Refresh();
        if (Math.Abs(doc.Items.OfType<ShapeAnnotation>().First().Rect.Y - 60) > 0.6) throw new Exception("redo failed");

        // crop & extend: 16:9 with a 20% margin, auto background
        v.EnterCrop();
        v.ApplyRatioAndMargin(16.0 / 9, 0.2);
        v.ApplyCrop();
        var f = doc.Frame;
        double ratio = f.Width / (double)f.Height;
        if (Math.Abs(ratio - 16.0 / 9) > 0.02) throw new Exception($"ratio {ratio:0.000}");
        if (f.X >= 0 || f.Y >= 0) throw new Exception("frame was not extended");
        var outImg = Exporter.Render(doc, ExportSize.FullHD);
        if (outImg.PixelWidth != 1920 || outImg.PixelHeight != 1080) throw new Exception($"FHD export {outImg.PixelWidth}x{outImg.PixelHeight}");
        Save(outImg, Path.Combine(dir, "scenario-fhd.png"));
        // the corner of the extended area must carry the detected background colour
        var px = PixelBuffer.FromBitmap(outImg).GetPixel(3, 3);
        var bg = doc.DetectedBackground;
        if (Math.Abs(px.R - bg.R) > 3 || Math.Abs(px.G - bg.G) > 3 || Math.Abs(px.B - bg.B) > 3) throw new Exception($"fill {px} != {bg}");
        return $"frame {f.Width}x{f.Height} at {f.X},{f.Y}; FHD export ok; fill {bg}";
    }

    /// <param name="scale">draw everything this many times bigger (a real render at that scale, not a stretched one)</param>
    /// <param name="crisp">text as it is on a normal screen: hinted and snapped to whole pixels</param>
    /// <param name="variant">another window in the same theme (different texts and layout)</param>
    private static PixelBuffer MakeFakeUi(int w, int h, int scale = 1, bool crisp = false, bool variant = false)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(scale, scale));
            var mode = crisp ? TextFormattingMode.Display : TextFormattingMode.Ideal;
            FormattedText Text(string t, Typeface f, double size, Brush b) =>
                new(t, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, f, size, b, null, mode, 1.0);
            var semibold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var regular = new Typeface("Segoe UI");
            var grey = new SolidColorBrush(Color.FromRgb(0xB0, 0xB3, 0xB8));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x2B, 0x2D, 0x31)), null, new Rect(0, 0, w, h));
            if (!variant)
            {
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x38, 0x3A, 0x40)), null, new Rect(24, 24, 240, 120), 10, 10);
                dc.DrawText(Text("Ustawienia konta", semibold, 18, Brushes.White), new Point(40, 40));
                dc.DrawText(Text("Powiadomienia e-mail", regular, 13, grey), new Point(40, 96));
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x58, 0x65, 0xF2)), null, new Rect(300, 50, 160, 40), 8, 8);
                dc.DrawText(Text("Zapisz zmiany", semibold, 14, Brushes.White), new Point(332, 60));
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x3B, 0xA5, 0x5D)), null, new Point(80, 210), 26, 26);
            }
            else
            {
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x38, 0x3A, 0x40)), null, new Rect(150, 40, 300, 96), 10, 10);
                dc.DrawText(Text("Historia płatności", semibold, 18, Brushes.White), new Point(170, 52));
                dc.DrawText(Text("Ostatnie 30 dni — 12 pozycji", regular, 13, grey), new Point(170, 100));
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0xED, 0x42, 0x45)), null, new Rect(30, 60, 96, 40), 8, 8);
                dc.DrawText(Text("Usuń", semibold, 14, Brushes.White), new Point(58, 70));
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x3B, 0xA5, 0x5D)), null, new Point(380, 220), 26, 26);
            }
            dc.Pop();
        }
        var rtb = RenderVisual(dv, w * scale, h * scale);
        return PixelBuffer.FromBitmap(rtb);
    }

    /// <summary>A picture blown up k times with plain bilinear filtering - what Windows shows for an app that ignores scaling.</summary>
    private static PixelBuffer Stretch(PixelBuffer src, int k)
    {
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.Linear);
        using (var dc = dv.RenderOpen()) dc.DrawImage(src.ToBitmap(), new Rect(0, 0, src.Width * k, src.Height * k));
        return PixelBuffer.FromBitmap(RenderVisual(dv, src.Width * k, src.Height * k));
    }

    private static BitmapSource RenderVisual(Visual v, int w, int h)
    {
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(v);
        rtb.Freeze();
        return rtb;
    }

    // ------------------------------------------------------------------ media

    private static void TestMedia(string dir)
    {
        if (!Ffmpeg.Available) { Report.AppendLine("SKIP  media tests (ffmpeg not found)"); return; }
        string mp4 = Path.Combine(dir, "test.mp4"), mkv = Path.Combine(dir, "test.mkv"), mp3 = Path.Combine(dir, "test.mp3");

        Check("ffmpeg: generate test media", () =>
        {
            RunFfmpeg($"-y -f lavfi -i testsrc2=size=1280x720:rate=30 -f lavfi -i sine=frequency=440:sample_rate=48000 -t 10 -c:v libx264 -g 30 -pix_fmt yuv420p -c:a aac -shortest \"{mp4}\"");
            RunFfmpeg($"-y -i \"{mp4}\" -c copy \"{mkv}\"");
            RunFfmpeg($"-y -f lavfi -i sine=frequency=330:sample_rate=44100 -t 12 -c:a libmp3lame -b:a 192k \"{mp3}\"");
            return "mp4/mkv/mp3 ready";
        });

        foreach (var (input, a, b) in new[] { (mp4, 2.5, 7.5), (mkv, 1.0, 6.0), (mp3, 3.0, 9.0) })
        {
            Check($"lossless trim {Path.GetExtension(input)} {a}-{b}s", () =>
            {
                var output = Path.Combine(dir, "trim-" + Path.GetFileName(input));
                if (File.Exists(output)) File.Delete(output);
                var (ok, err) = Task.Run(() => Ffmpeg.Trim(input, output, a, b, null, CancellationToken.None)).GetAwaiter().GetResult();
                if (!ok) throw new Exception(err);
                double d = ProbeDuration(output);
                double want = b - a;
                // MP4/MOV and audio are cut exactly; MKV starts at the previous keyframe (lossless = no re-encode), GOP here is 1 s
                double tolerance = MediaFormats.IsMp4Family(input) || MediaFormats.IsAudio(input) ? 0.25 : 1.35;
                if (d < want - 0.25 || d > want + tolerance) throw new Exception($"duration {d:0.00}s, expected ~{want:0.00}s");
                return $"duration {d:0.00}s (wanted {want:0.00}s), {new FileInfo(output).Length / 1024} KB";
            });
        }

        Check("keyframe scan", () =>
        {
            var kf = Task.Run(() => Ffmpeg.Keyframes(mp4, CancellationToken.None)).GetAwaiter().GetResult();
            if (kf == null || kf.Length < 5) throw new Exception($"got {kf?.Length ?? 0} keyframes");
            return $"{kf.Length} keyframes: {string.Join(", ", kf.Take(5).Select(x => x.ToString("0.##", CultureInfo.InvariantCulture)))}…";
        });

        foreach (var (input, total, a, b) in new[] { (mp4, 10.0, 3.0, 6.0), (mkv, 10.0, 2.0, 5.0), (mp3, 12.0, 4.0, 8.0) })
        {
            Check($"cut out {Path.GetExtension(input)} {a}-{b}s", () =>
            {
                var kf = MediaFormats.IsAudio(input) ? null : Task.Run(() => Ffmpeg.Keyframes(input, CancellationToken.None)).GetAwaiter().GetResult();
                double end = b;
                if (kf != null) { int i = Array.BinarySearch(kf, b - 0.001); if (i < 0) i = ~i; if (i < kf.Length) end = kf[i]; }
                var output = Path.Combine(dir, "cut-" + Path.GetFileName(input));
                if (File.Exists(output)) File.Delete(output);
                var (ok, err) = Task.Run(() => Ffmpeg.CutOut(input, output, a, end, total, null, CancellationToken.None, kf)).GetAwaiter().GetResult();
                if (!ok) throw new Exception(err);
                double d = ProbeDuration(output);
                double want = total - (end - a);
                if (Math.Abs(d - want) > 0.35) throw new Exception($"duration {d:0.00}s, expected ~{want:0.00}s (removed {a}-{end:0.###})");
                var decodeErrors = DecodeErrors(output);
                if (decodeErrors.Length > 0) throw new Exception("join is not clean: " + decodeErrors.Split('\n')[0]);
                return $"removed {a}-{end:0.###}s -> {d:0.00}s (wanted {want:0.00}s), clean decode";
            });
        }

        Check("filmstrip frame", () =>
        {
            var bmp = Task.Run(() => Ffmpeg.Frame(mp4, 4.0, 90, CancellationToken.None)).GetAwaiter().GetResult();
            if (bmp == null) throw new Exception("no frame");
            Save(bmp, Path.Combine(dir, "frame.png"));
            return $"{bmp.PixelWidth}x{bmp.PixelHeight}";
        });

        Check("waveform", () =>
        {
            var w = Task.Run(() => Ffmpeg.Waveform(mp3, 100, 12, CancellationToken.None)).GetAwaiter().GetResult();
            if (w == null || w.Length != 100) throw new Exception("no waveform");
            var folded = WaveformView.Fold(w, 7);
            if (folded.Length != 7 || Math.Abs(folded.Max() - w.Max()) > 1e-6) throw new Exception("fold");
            return $"max {w.Max():0.00}";
        });

        Check("ffmpeg: one is kept waiting, so the others start at once - and it goes when it is told to", () =>
        {
            static double StartMs(Func<Process?> start)
            {
                var sw = Stopwatch.StartNew();
                using var p = start() ?? throw new Exception("ffmpeg did not start");
                double ms = sw.Elapsed.TotalMilliseconds;
                p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0) throw new Exception($"ffmpeg ended with {p.ExitCode}");
                return ms;
            }
            static ProcessStartInfo Say() => new(Ffmpeg.Exe!, "-hide_banner -version") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            Ffmpeg.EndStandby();
            var alone = Enumerable.Range(0, 5).Select(_ => StartMs(() => Process.Start(Say()))).Order().ToList();
            if (!Ffmpeg.Standby() || Ffmpeg.StandbyId == 0) throw new Exception("none is waiting");
            int id = Ffmpeg.StandbyId;
            var helped = Enumerable.Range(0, 11).Select(_ => StartMs(() => Ffmpeg.Launch(Say()))).Order().ToList();
            if (Ffmpeg.StandbyId != id) throw new Exception("the waiting one was replaced");
            Pump(TimeSpan.FromSeconds(4), () => false); // (its pages are handed back after 3 s)
            using var waiting = Process.GetProcessById(id);
            double mb = waiting.WorkingSet64 / 1048576.0, cpu = waiting.TotalProcessorTime.TotalMilliseconds;
            Pump(TimeSpan.FromSeconds(1), () => false);
            waiting.Refresh();
            if (waiting.HasExited || waiting.TotalProcessorTime.TotalMilliseconds > cpu + 1) throw new Exception("the waiting one is busy or gone");
            var sw = Stopwatch.StartNew();
            Ffmpeg.EndStandby();
            if (Ffmpeg.StandbyId != 0 || !waiting.WaitForExit(2000)) throw new Exception("the waiting one did not go");
            if (helped[5] > alone[2] * 1.5 + 30) throw new Exception($"no help: {alone[2]:0} ms alone, {helped[5]:0} ms with one waiting");
            return $"started in {alone[0]:0} ms (middle {alone[2]:0}) alone, {helped[0]:0} ms (middle {helped[5]:0}) with one waiting; it takes {mb:0.0} MB and was gone {sw.ElapsedMilliseconds} ms after it was told";
        });
        Check("temporary files: only LinearFrame's own old ones go", () =>
        {
            string root = Path.Combine(dir, "temp"), clips = Path.Combine(root, "clipboard");
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Directory.CreateDirectory(clips);
            void Put(string name, double days)
            {
                var path = Path.Combine(root, name);
                if (name.EndsWith('/'))
                {
                    Directory.CreateDirectory(path);
                    File.WriteAllText(Path.Combine(path, "graph.txt"), "x");
                    Directory.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-days));
                }
                else
                {
                    File.WriteAllText(path, "x");
                    File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-days));
                }
            }
            foreach (var (name, days) in new[] { ("banner-1.wav", 20.0), ("banner-2.wav", 3), ("frame-1.png", 2), ("frame-2.png", 0.1), ("export-old/", 5), ("export-new/", 0.1), ("clipboard/a.png", 3), ("clipboard/b.png", 1), ("mine.txt", 900), ("mine/", 900) }) Put(name, days);
            int gone = TempFiles.Tidy(root);
            var left = Directory.EnumerateFileSystemEntries(root).Concat(Directory.EnumerateFiles(clips)).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
            string want = "b.png banner-2.wav clipboard export-new frame-2.png mine mine.txt";
            if (gone != 4 || string.Join(' ', left) != want) throw new Exception($"{gone} removed, left: {string.Join(' ', left)}");
            return $"4 old ones removed, left: {want}";
        });
        Check("song covers: read from the file itself, the one FFmpeg shows; damaged tags do no harm", () => SongCovers(dir, mp3));
        Check("film strip: keyframes at once, exact pictures where a keyframe is too far away", () => FilmStrip(dir));

        Check("waveform: a voice without bass, its channels out of phase, a full-scale song - none flat (nor one click everything)", () =>
        {
            // talk-like: 1 kHz in soft 2-second bursts with 2 seconds of silence between them, nothing below it, the
            // right channel the left one upside down - a mono mix of it is silence, and the long files' old 200 Hz
            // reading kept only what is below 100 Hz: both showed a flat line for a recording you can hear fine
            string talk = Path.Combine(dir, "talk.wav");
            const int rate = 44100, secs = 20;
            using (var bw = new BinaryWriter(File.Create(talk)))
            {
                int n = rate * secs;
                bw.Write("RIFF"u8); bw.Write(36 + n * 4); bw.Write("WAVE"u8);
                bw.Write("fmt "u8); bw.Write(16); bw.Write((short)1); bw.Write((short)2); bw.Write(rate); bw.Write(rate * 4); bw.Write((short)4); bw.Write((short)16);
                bw.Write("data"u8); bw.Write(n * 4);
                for (int i = 0; i < n; i++)
                {
                    double t = i / (double)rate, env = Math.Max(0, Math.Sin(2 * Math.PI * t / 4));
                    short v = (short)(0.5 * env * env * Math.Sin(2 * Math.PI * 1000 * t) * 32767);
                    bw.Write(v);
                    bw.Write((short)-v);
                }
            }
            var w = Task.Run(() => Ffmpeg.Waveform(talk, 40, secs, CancellationToken.None)).GetAwaiter().GetResult() ?? throw new Exception("no waveform");
            int loud = w.Count(v => v > 0.6f), quiet = w.Count(v => v < 0.15f);
            if (loud < 18 || quiet < 18)
                throw new Exception($"{loud} loud and {quiet} quiet of 40: {string.Join(" ", w.Select(v => v.ToString("0.0", CultureInfo.InvariantCulture)))}");
            // a loud song touches the very bottom of 16 bits (-32768): reading it used to throw an OverflowException
            // (Math.Abs of a short) - no waveform at all, flat in the player and empty in the editor
            string loudWav = Path.Combine(dir, "loud.wav");
            using (var bw = new BinaryWriter(File.Create(loudWav)))
            {
                int n = rate * 3;
                bw.Write("RIFF"u8); bw.Write(36 + n * 4); bw.Write("WAVE"u8);
                bw.Write("fmt "u8); bw.Write(16); bw.Write((short)1); bw.Write((short)2); bw.Write(rate); bw.Write(rate * 4); bw.Write((short)4); bw.Write((short)16);
                bw.Write("data"u8); bw.Write(n * 4);
                for (int i = 0; i < n; i++) { short v = i / 220 % 2 == 0 ? short.MaxValue : short.MinValue; bw.Write(v); bw.Write(v); }
            }
            var lw = Task.Run(() => Ffmpeg.Waveform(loudWav, 30, 3, CancellationToken.None)).GetAwaiter().GetResult();
            if (lw == null || lw.Min() < 0.9f) throw new Exception("a full-scale song: " + (lw == null ? "no waveform" : string.Join(" ", lw.Select(v => v.ToString("0.0", CultureInfo.InvariantCulture)))));
            // one click at full scale in a quiet talk: the talk keeps its height
            var fine = Enumerable.Range(0, 4000).Select(i => i % 100 < 50 ? 0.2f : 0.01f).ToList();
            fine[1234] = 1f;
            var env2 = Ffmpeg.Envelope(fine, 400);
            int tall = env2.Count(v => v > 0.85f);
            if (tall < 190) throw new Exception($"with a click, only {tall} of the 200 talking bins stay tall");
            return $"{loud} loud / {quiet} quiet bins of 40; with a click {tall} of 200 talking bins stay tall";
        });

        Check("player: an MP3 shows its whole waveform at once (no Edit), and the layout grows with the window", () =>
        {
            var s = App.Instance!.Settings;
            bool wasMuted = s.PlayerMuted;
            double volume = s.PlayerVolume;
            s.PlayerMuted = true; // nothing audible during the test
            var pw = new PlayerWindow();
            try
            {
                var sw = Stopwatch.StartNew();
                pw.OpenFile(mp3);
                Pump(TimeSpan.FromSeconds(10), () => pw.Wave.Peaks != null && pw.Wave.ActualWidth > 0);
                long ms = sw.ElapsedMilliseconds;
                if (pw.Wave.Peaks == null) throw new Exception("no waveform without pressing Edit");
                Pump(TimeSpan.FromMilliseconds(600), () => false);
                double w0 = pw.Wave.ActualWidth, h0 = pw.Wave.ActualHeight, art0 = pw.ArtBorder.ActualWidth;
                pw.Width = 1200;
                pw.Height = 820;
                Pump(TimeSpan.FromMilliseconds(600), () => false);
                double w1 = pw.Wave.ActualWidth, h1 = pw.Wave.ActualHeight, art1 = pw.ArtBorder.ActualWidth;
                if (w1 <= w0 + 50 || h1 <= h0 || art1 <= art0) throw new Exception($"layout did not grow: waveform {w0:0}x{h0:0} → {w1:0}x{h1:0}, cover {art0:0} → {art1:0}");
                pw.Width = 440;
                pw.Height = 280;
                Pump(TimeSpan.FromMilliseconds(600), () => false);
                if (pw.Wave.ActualHeight < 20 || pw.Wave.ActualWidth < 200) throw new Exception($"small window: waveform {pw.Wave.ActualWidth:0}x{pw.Wave.ActualHeight:0}");
                return $"waveform after {ms} ms; {w0:0}x{h0:0} (cover {art0:0}) → {w1:0}x{h1:0} (cover {art1:0}) at 1200×820 → {pw.Wave.ActualWidth:0}x{pw.Wave.ActualHeight:0} at 440×280";
            }
            finally
            {
                pw.Close();
                s.PlayerMuted = wasMuted;
                s.PlayerVolume = volume;
                s.Save();
            }
        });

        Check("libmpv headless playback", () => MpvHeadless(mp4));

        Check("libmpv: every seek reports back when its picture is there (what the hand on the timeline waits for)", () => MpvSeekLanding(mp4));

        EditChecks(dir, mp4);
    }

    /// <summary>Waits for work that comes back to the UI thread (WPF drawing) while letting the dispatcher run.</summary>
    private static T Wait<T>(Task<T> task, int seconds)
    {
        Pump(TimeSpan.FromSeconds(seconds), () => task.IsCompleted);
        if (!task.IsCompleted) throw new TimeoutException($"still running after {seconds} s");
        return task.GetAwaiter().GetResult();
    }

    // ------------------------------------------------------------------ video editor

    private static void Near(double got, double want, string what, double tol = 0.011)
    {
        if (Math.Abs(got - want) > tol) throw new Exception($"{what}: {got:0.###}, expected {want:0.###}");
    }

    /// <summary>Mean difference of two pictures (0..255) - how much two frames of a video differ.</summary>
    private static double FrameDiff(BitmapSource a, BitmapSource b)
    {
        var pa = PixelBuffer.FromBitmap(a);
        var pb = PixelBuffer.FromBitmap(b);
        if (pa.Width != pb.Width || pa.Height != pb.Height) return 255;
        long sum = 0;
        for (int i = 0; i < pa.Data.Length; i += 4)
            sum += Math.Abs(pa.Data[i] - pb.Data[i]) + Math.Abs(pa.Data[i + 1] - pb.Data[i + 1]) + Math.Abs(pa.Data[i + 2] - pb.Data[i + 2]);
        return sum / (pa.Data.Length / 4 * 3.0);
    }

    private static BitmapSource FrameAt(string file, double t, int height = 320) =>
        Task.Run(() => Ffmpeg.Frame(file, t, height, CancellationToken.None)).GetAwaiter().GetResult() ?? throw new Exception($"no frame at {t:0.00}s");

    private static string ProbeStreams(string file)
    {
        var probe = Path.Combine(Path.GetDirectoryName(Ffmpeg.Exe!)!, "ffprobe.exe");
        if (!File.Exists(probe)) probe = "ffprobe";
        var psi = new ProcessStartInfo(probe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "-v", "error", "-show_entries", "stream=codec_type,codec_name,width,height,duration", "-of", "compact=p=0:nk=1", file }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var s = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        return s.Replace("\r", "").Replace("\n", " | ");
    }

    private static void EditChecks(string dir, string mp4)
    {
        string portrait = Path.Combine(dir, "edit-portrait.mp4"), rotated = Path.Combine(dir, "edit-rotated.mp4"), banner = Path.Combine(dir, "edit-banner.mov");
        BannerInfo? info = null;

        Check("edit: test media (portrait clip, phone rotation, banner with transparency and sound)", () =>
        {
            RunFfmpeg($"-y -f lavfi -i testsrc2=size=720x1280:rate=30 -f lavfi -i sine=frequency=660:sample_rate=48000 -t 4 -c:v libx264 -g 30 -pix_fmt yuv420p -c:a aac -shortest \"{portrait}\"");
            RunFfmpeg($"-y -display_rotation 90 -i \"{mp4}\" -c copy \"{rotated}\"");
            // 4 s: a transparent 640×360 canvas, the banner itself a box in the middle, with its own sound
            RunFfmpeg($"-y -f lavfi -i \"color=c=red:s=640x360:r=30:d=4,format=rgba,geq=r=255:g=0:b=0:a='255*between(X,120,519)*between(Y,100,259)'\" " +
                      $"-f lavfi -i sine=frequency=880:sample_rate=48000:duration=4 -c:v qtrle -pix_fmt argb -c:a pcm_s16le -shortest \"{banner}\"");
            return ProbeStreams(banner);
        });

        Check("edit: clip probe (picture as shown, phone rotation, frame rate)", () =>
        {
            var a = ClipProbe.ProbeAsync(mp4).GetAwaiter().GetResult() ?? throw new Exception("no probe");
            if (a.Width != 1280 || a.Height != 720 || Math.Abs(a.Duration - 10) > 0.1 || Math.Abs(a.Fps - 30) > 0.01 || !a.HasAudio || !a.HasVideo)
                throw new Exception(ClipProbe.Describe(a));
            var r = ClipProbe.ProbeAsync(rotated).GetAwaiter().GetResult() ?? throw new Exception("no probe (rotated)");
            if (r.Width != 720 || r.Height != 1280) throw new Exception("rotation not applied: " + ClipProbe.Describe(r));
            return ClipProbe.Describe(a) + " · rotated: " + ClipProbe.Describe(r);
        });

        Check("edit: banner analysis (where the banner really is on its transparent canvas)", () =>
        {
            info = Task.Run(() => Banners.AnalyzeAsync(banner)).GetAwaiter().GetResult() ?? throw new Exception("not analysed");
            var b = info.Box;
            if (Math.Abs(info.Duration - 4) > 0.1 || b.X > 120 || b.X < 108 || b.Width < 400 || b.Width > 424 || b.Y > 100 || b.Y < 88 || b.Height < 160 || b.Height > 184 || !info.HasAudio)
                throw new Exception($"{info.Width}x{info.Height} {info.Duration:0.00}s box {b.X},{b.Y} {b.Width}x{b.Height} audio {info.HasAudio}");
            var again = Task.Run(() => Banners.AnalyzeAsync(banner)).GetAwaiter().GetResult();
            if (again?.Box != b) throw new Exception("cached analysis differs");
            // the live preview decodes on the fly: a frame in the middle, then playing on from there
            using var stream = new BannerStream(info, 300);
            var sw = Stopwatch.StartNew();
            byte[]? px = null;
            Pump(TimeSpan.FromSeconds(5), () => (px = stream.Frame(2.0, playing: false)) != null);
            long first = sw.ElapsedMilliseconds;
            if (px == null) throw new Exception("no preview frame");
            int alpha = px[(stream.Height / 2 * stream.Width + stream.Width / 2) * 4 + 3];
            int corner = px[3];
            if (stream.Width != 300 || alpha < 250) throw new Exception($"preview {stream.Width}x{stream.Height}, alpha {alpha}");
            int got = 0;
            for (int i = 1; i <= 30; i++)
            {
                byte[]? q = null;
                double t = 2.0 + i / BannerStream.Fps;
                Pump(TimeSpan.FromMilliseconds(500), () => (q = stream.Frame(t, playing: true)) != null && !ReferenceEquals(q, px));
                if (q != null && !ReferenceEquals(q, px)) { got++; px = q; }
            }
            if (got < 28) throw new Exception($"only {got} of 30 frames while playing on");
            return $"{info.Width}x{info.Height}, {info.Duration:0.00}s, box {b.X},{b.Y} {b.Width}x{b.Height}, sound; preview {stream.Width}x{stream.Height}: first frame in {first} ms, then {got}/30 in a row (corner alpha {corner})";
        });

        Check("edit: cutting a piece out keeps the time line's scale (the rest isn't stretched out)", () =>
        {
            var p = new EditProject(new EditClip { Path = "sample.mp4", Duration = 20, Width = 1280, Height = 720, Fps = 30 });
            var tl = new EditTimeline();
            tl.Measure(new Size(900, 200));
            tl.Arrange(new Rect(0, 0, 900, 200));
            tl.SetProject(p);
            var pps = typeof(EditTimeline).GetField("_pps", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            double before = (double)pps.GetValue(tl)!;
            // the end trimmed off: the same scale, and the cut-off end still drawn (dimmed) after the edit
            p.Trim(0, false, 16);
            p.Changed();
            tl.Rebuild();
            var tail = typeof(EditTimeline).GetField("_ghostTail", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            if (tail.GetValue(tl) is not Piece ghost || Math.Abs(ghost.F1 - ghost.F0 - 4) > 0.01) throw new Exception("the trimmed-off end isn't shown");
            if (Math.Abs((double)pps.GetValue(tl)! - before) > 1e-9) throw new Exception("the scale changed after trimming the end");
            p.Trim(0, false, 20);
            p.Changed();
            tl.Rebuild();
            if (!p.Split(5) || !p.Split(12) || !p.Delete(1)) throw new Exception("split/delete");
            p.Changed();
            tl.Rebuild();
            double after = (double)pps.GetValue(tl)!;
            if (Math.Abs(after - before) > 1e-9) throw new Exception($"the scale changed after a cut: {before:0.00} → {after:0.00} px/s");
            p.AddClip(new EditClip { Path = "more.mp4", Duration = 30, Width = 1280, Height = 720, Fps = 30, Offset = 0 });
            p.Changed();
            tl.Rebuild();
            double longer = (double)pps.GetValue(tl)!;
            if (longer >= after) throw new Exception("a longer edit should fit the time line again");
            return $"{before:0.0} px/s kept after cutting 7 s of 20; a joined clip refits to {longer:0.0} px/s";
        });

        Check("edit: a caption running to the end is still there on the last frame", () =>
        {
            var p = new EditProject(new EditClip { Path = "sample.mp4", Duration = 10, Width = 1280, Height = 720, Fps = 30 });
            var toEnd = new TextOverlay { Text = "koniec", Start = 2, End = 10 };
            var earlier = new TextOverlay { Text = "wcześniej", Start = 1, End = 6 };
            p.Overlays.AddRange(new EditOverlay[] { toEnd, earlier });
            double end = p.FinalLength;
            if (!p.VisibleAt(toEnd, end)) throw new Exception("gone on the last frame");
            if (!p.VisibleAt(toEnd, end - 1.0 / 30)) throw new Exception("gone a frame before the end");
            if (p.VisibleAt(earlier, end) || p.VisibleAt(earlier, 6)) throw new Exception("an earlier caption shows past its end");
            if (p.VisibleAt(toEnd, 1.9)) throw new Exception("shows before its start");
            return $"end {end:0.00}s: kept to the last frame, earlier one gone at 6 s";
        });

        Check("edit: time lines (cuts, join, banner freeze starts 0.7 s in and ends 0.4 s before the banner)", () =>
        {
            var p = new EditProject(new EditClip { Path = mp4, Duration = 10, Width = 1280, Height = 720, Fps = 30 });
            if (!p.Split(3) || !p.Split(6) || !p.Delete(1)) throw new Exception("split/delete");
            Near(p.EditedLength, 7, "edited length");
            Near(p.SToE(4.5), 3, "a moment that was cut out lands where the video goes on");
            Near(p.SToE(8), 5, "S→E");
            var (seg, s) = p.EToS(3.5);
            if (seg != 1) throw new Exception($"E→S segment {seg}");
            Near(s, 6.5, "E→S");
            var bi = info ?? new BannerInfo(banner, 1, DateTime.Now, 4, 640, 360, 30, new Int32Rect(116, 96, 408, 168), true);
            var b = new BannerOverlay { Asset = bi, At = 8, Size = 0.6 };
            p.Overlays.Add(b);
            p.Changed();
            var h = p.Holds.Single();
            Near(h.E, 5, "freeze at");
            Near(h.Length, bi.Duration - 1.1, "freeze length = banner − 0.7 − 0.4", 0.04);
            var (f0, f1) = p.BannerSpan(b);
            Near(p.EToF(h.E) - f0, 0.7, "banner comes 0.7 s before the freeze");
            Near(f1 - (p.EToF(h.E) + h.Length), 0.4, "banner stays 0.4 s after the freeze");
            Near(f1 - f0, bi.Duration, "banner on screen for its whole length", 0.04);
            var (e, hold, into) = p.FToE(p.EToF(h.E) + 0.5);
            if (hold != 0) throw new Exception("inside the freeze");
            Near(e, 5, "frozen moment");
            Near(into, 0.5, "into the freeze");
            Near(p.FToE(p.EToF(h.E) + h.Length + 0.5).E, 5.5, "after the freeze");
            string sig = string.Join(" ", p.Pieces().Select(x => x.IsHold ? "[freeze]" : $"{x.SrcIn:0.#}-{x.SrcOut:0.#}"));
            if (sig != "0-3 6-8 [freeze] 8-10") throw new Exception(sig);
            b.At = 0.2; // near the start there is less moving video before the freeze
            p.Changed();
            Near(p.Holds[0].Lead, 0.2, "lead at the very start");
            Near(p.Holds[0].Length, bi.Duration - 0.6, "longer freeze instead", 0.04);
            p.AddClip(new EditClip { Path = portrait, Duration = 4, Width = 720, Height = 1280, Fps = 30 });
            Near(p.EditedLength, 11, "joined");
            var (k, t) = p.EToClip(9);
            if (k != 1) throw new Exception("second clip");
            Near(t, 2, "second clip's own second");
            p.Canvas.Format = CanvasFormat.Vertical;
            var (cw, ch) = p.CanvasSize();
            if (cw != 720 || ch != 1280) throw new Exception($"9:16 canvas of a 720p video {cw}x{ch}"); // not blown up beyond the source
            p.Canvas.ShortSide = 1080;
            var (cw2, ch2) = p.CanvasSize();
            if (cw2 != 1080 || ch2 != 1920) throw new Exception($"9:16 canvas at 1080p {cw2}x{ch2}");
            p.Canvas.ShortSide = 0;
            return $"{sig}; 9:16 = {cw}x{ch}";
        });

        Check("edit: two pieces out - copied bit for bit without B-frames, rendered frame-exactly with them", () =>
        {
            string plain = Path.Combine(dir, "edit-noB.mp4");
            RunFfmpeg($"-y -f lavfi -i testsrc2=size=1280x720:rate=30 -f lavfi -i sine=frequency=440:sample_rate=48000 -t 10 -c:v libx264 -bf 0 -g 30 -pix_fmt yuv420p -c:a aac -shortest \"{plain}\"");
            var info = new List<string>();
            foreach (var (src, copyExpected) in new[] { (plain, true), (mp4, false) })
            {
                var clip = ClipProbe.ProbeAsync(src).GetAwaiter().GetResult()!;
                var p = new EditProject(clip);
                foreach (var at in new[] { 2.0, 4.0, 6.0, 8.0 }) p.Split(at);
                p.Delete(3);
                p.Delete(1); // keeps 0-2, 4-6, 8-10
                var (kf, reordered) = Task.Run(() => Ffmpeg.KeyframeScan(src, CancellationToken.None)).GetAwaiter().GetResult();
                bool copy = EditExport.CanCopy(p, kf, reordered);
                if (copy != copyExpected) throw new Exception($"{Path.GetFileName(src)}: copy {copy}, B-frames {reordered}");
                var output = Path.Combine(dir, $"edit-cuts-{(copy ? "copy" : "render")}.mp4");
                if (File.Exists(output)) File.Delete(output);
                var (ok, err) = Wait(EditExport.SaveAsync(p, output, kf, reordered, null, CancellationToken.None), 90);
                if (!ok) throw new Exception(err);
                double d = ProbeDuration(output);
                if (Math.Abs(d - 6) > (copy ? 0.08 : 0.05)) throw new Exception($"{Path.GetFileName(output)}: duration {d:0.000}s, expected 6");
                var errors = DecodeErrors(output);
                if (errors.Length > 0) throw new Exception("not clean: " + errors.Split('\n')[0]);
                // after each cut the picture is the one right after the removed part, to the frame
                foreach (var (o, s) in new[] { (2.5, 4.5), (4.5, 8.5) })
                {
                    double diff = FrameDiff(FrameAt(output, o), FrameAt(src, s));
                    if (diff > (copy ? 0.5 : 4)) throw new Exception($"{Path.GetFileName(output)}: {o} s of the result is not {s} s of the source (diff {diff:0.0})");
                }
                info.Add($"{(copy ? "copy" : "render")} {d:0.000}s");
            }
            return string.Join(", ", info) + ", clean decode, frames match";
        });

        Check("edit: everything rendered (join, caption with emoji, emoji, banner freeze, 9:16 blurred frame)", () =>
        {
            if (info == null) throw new Exception("no banner");
            var a = ClipProbe.ProbeAsync(mp4).GetAwaiter().GetResult()!;
            var b2 = ClipProbe.ProbeAsync(portrait).GetAwaiter().GetResult()!;
            var p = new EditProject(a);
            p.AddClip(b2);
            p.Split(6);
            p.Split(7);
            p.Delete(1); // 6-7 of the first clip goes: 9 s + 4 s
            p.Canvas.Format = CanvasFormat.Vertical;
            p.Canvas.Background = CanvasBackground.Blur;
            p.Overlays.Add(new TextOverlay { Text = "Siema 😂\nLinearFrame", Start = 0, End = 14, X = 0.5, Y = 0.28, Size = 0.04 });
            p.Overlays.Add(new TextOverlay { Text = "Tło", Style = CaptionStyle.Fill, Color = Color.FromRgb(0xFF, 0x93, 0x3D), Start = 0, End = 14, X = 0.5, Y = 0.9, Size = 0.035 });
            p.Overlays.Add(new EmojiOverlay { Unified = "1f525", Start = 1, End = 5, X = 0.82, Y = 0.12, Size = 0.1 });
            var bo = new BannerOverlay { Asset = info, At = 3, X = 0.5, Y = 0.66, Size = 0.9 };
            p.Overlays.Add(bo);
            p.Changed();
            var output = Path.Combine(dir, "edit-all.mp4");
            if (File.Exists(output)) File.Delete(output);
            var sw = Stopwatch.StartNew();
            var (ok, err) = Wait(EditExport.SaveAsync(p, output, null, true, null, CancellationToken.None), 180);
            long ms = sw.ElapsedMilliseconds;
            if (!ok) throw new Exception(err);
            double d = ProbeDuration(output), want = p.FinalLength;
            if (Math.Abs(d - want) > 0.15) throw new Exception($"duration {d:0.00}s, expected {want:0.00}s");
            string streams = ProbeStreams(output);
            if (!streams.Contains("720|1280") || !streams.Contains("audio")) throw new Exception(streams);
            var h = p.Holds.Single();
            double hf = p.EToF(h.E);
            var s1 = FrameAt(output, hf + 0.3);
            var s2 = FrameAt(output, hf + h.Length - 0.3);
            var m1 = FrameAt(output, hf - 0.6);
            var m2 = FrameAt(output, hf - 0.25);
            double still = FrameDiff(s1, s2), moving = FrameDiff(m1, m2);
            if (still > 1.5) throw new Exception($"the video moves during the freeze (diff {still:0.0})");
            if (moving < 1.5) throw new Exception($"the video stands still before the freeze (diff {moving:0.0})");
            // the banner: red where it is placed while it is on screen, gone after it
            var (f0, f1) = p.BannerSpan(bo);
            var on = PixelBuffer.FromBitmap(FrameAt(output, hf + 1));
            var off = PixelBuffer.FromBitmap(FrameAt(output, f1 + 0.4));
            var c1 = on.GetPixel(on.Width / 2, (int)(on.Height * 0.66));
            var c2 = off.GetPixel(off.Width / 2, (int)(off.Height * 0.66));
            if (c1.R < 180 || c1.G > 80) throw new Exception($"no banner during the freeze ({c1})");
            if (c2.R > 150 && c2.G < 60 && c2.B < 60) throw new Exception($"banner still there after its end ({c2})");
            Save(s1, Path.Combine(dir, "edit-all-freeze.png"));
            Save(FrameAt(output, 0.5, 640), Path.Combine(dir, "edit-all-start.png"));
            Save(FrameAt(output, want - 1, 640), Path.Combine(dir, "edit-all-joined.png"));
            return $"{d:0.00}s (wanted {want:0.00}) in {ms} ms with {EditExport.EncoderAsync().GetAwaiter().GetResult()}; freeze diff {still:0.0}, moving diff {moving:0.0}; {streams}";
        });

        LayerChecks(dir, mp4, banner, () => info);

        var realBanner = Environment.GetEnvironmentVariable("LF_SELFTEST_BANNER");
        if (!string.IsNullOrEmpty(realBanner) && File.Exists(realBanner))
            Check("edit: a real banner (analysis, smooth preview decode, 9:16 render with the freeze)", () =>
            {
                var sw = Stopwatch.StartNew();
                var rb = Task.Run(() => Banners.AnalyzeAsync(realBanner)).GetAwaiter().GetResult() ?? throw new Exception("not analysed");
                long analysed = sw.ElapsedMilliseconds;
                using var stream = new BannerStream(rb, 640);
                sw.Restart();
                byte[]? px = null;
                Pump(TimeSpan.FromSeconds(8), () => (px = stream.Frame(1.0, playing: false)) != null);
                long first = sw.ElapsedMilliseconds;
                if (px == null) throw new Exception("no preview frame");
                sw.Restart();
                int got = 0;
                for (int i = 1; i <= 60; i++)
                {
                    byte[]? q = null;
                    double t = 1.0 + i / BannerStream.Fps;
                    Pump(TimeSpan.FromMilliseconds(400), () => (q = stream.Frame(t, playing: true)) != null && !ReferenceEquals(q, px));
                    if (q != null && !ReferenceEquals(q, px)) { got++; px = q; }
                }
                double fps = got / sw.Elapsed.TotalSeconds;
                var clip = ClipProbe.ProbeAsync(portrait).GetAwaiter().GetResult()!;
                var p = new EditProject(clip);
                p.Canvas.Format = CanvasFormat.Vertical;
                var bo = new BannerOverlay { Asset = rb, At = 1.5, X = 0.5, Y = 0.5, Size = 0.96 };
                p.Overlays.Add(bo);
                p.Changed();
                var output = Path.Combine(dir, "edit-real-banner.mp4");
                if (File.Exists(output)) File.Delete(output);
                sw.Restart();
                var (ok, err) = Wait(EditExport.SaveAsync(p, output, null, true, null, CancellationToken.None), 240);
                long rendered = sw.ElapsedMilliseconds;
                if (!ok) throw new Exception(err);
                double d = ProbeDuration(output), want = p.FinalLength;
                if (Math.Abs(d - want) > 0.15) throw new Exception($"duration {d:0.00}s, expected {want:0.00}s");
                var (f0, f1) = p.BannerSpan(bo);
                Save(FrameAt(output, f0 + 0.35, 640), Path.Combine(dir, "edit-real-banner-in.png"));
                Save(FrameAt(output, (f0 + f1) / 2, 640), Path.Combine(dir, "edit-real-banner-mid.png"));
                return $"box {rb.Box.X},{rb.Box.Y} {rb.Box.Width}x{rb.Box.Height} of {rb.Width}x{rb.Height} ({analysed} ms); preview 640 px: first frame {first} ms, {got}/60 frames at {fps:0} fps; render {d:0.00}s in {rendered} ms";
            });

        Check("captions: making a caption bigger scales it - its lines stay as typed", () =>
        {
            const double cw = 1920, ch = 1080;
            var t = new TextOverlay { Text = "Siema wszystkim, to jest dłuższy napis do sprawdzenia zawijania linii", Size = Captions.DefaultSize(cw, ch) };
            t.WrapEm = Captions.WrapEmFor(t.Size, cw, ch); // typed at the default size
            var at1 = Captions.Arrange(t, cw, ch);
            if (at1.Lines.Count < 2) throw new Exception($"a long caption should wrap at the frame width, got {at1.Lines.Count} line");
            var report = new List<string> { $"1x: {at1.Lines.Count} lines" };
            foreach (double k in new[] { 0.6, 1.5, 2.2, 3.0 })
            {
                t.Size = Captions.DefaultSize(cw, ch) * k;
                var l = Captions.Arrange(t, cw, ch);
                if (l.Lines.Count != at1.Lines.Count) throw new Exception($"at {k}x the caption has {l.Lines.Count} lines instead of {at1.Lines.Count}");
                double ratio = l.Bounds.Width / at1.Bounds.Width;
                if (Math.Abs(ratio - k) > 0.08 * k) throw new Exception($"at {k}x the caption is {ratio:0.00}x as wide");
                report.Add($"{k}x: {l.Lines.Count} lines, {ratio:0.00}x wide");
            }
            return string.Join(", ", report);
        });

        Check("captions: the text box shows its whole line", () =>
        {
            // its padding was taken twice and the 40 px row left 14 px for the 18 px line - the letters' bottoms cut off
            var cp = new CaptionPanel { Width = 740 };
            cp.TextEdit.Text = "Kliknij tutaj 👆 jgq Zażółć ąę";
            cp.Measure(new Size(740, double.PositiveInfinity));
            cp.Arrange(new Rect(cp.DesiredSize));
            cp.UpdateLayout();
            ScrollViewer? Host(DependencyObject d)
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
                    if (VisualTreeHelper.GetChild(d, i) is var c && (c as ScrollViewer ?? Host(c)) is { } sv) return sv;
                return null;
            }
            var host = Host(cp.TextEdit) ?? throw new Exception("no scroll viewer in the text box");
            if (host.ExtentHeight < 10) throw new Exception($"the line is only {host.ExtentHeight:0.#} px tall");
            if (host.ViewportHeight + 0.5 < host.ExtentHeight)
                throw new Exception($"the line is {host.ExtentHeight:0.#} px tall, the box shows {host.ViewportHeight:0.#} px of it");
            return $"line {host.ExtentHeight:0.#} px, shown {host.ViewportHeight:0.#} px, box {cp.TextEdit.ActualHeight:0.#} px";
        });

        Check("player: a click on the timeline jumps once, a drag follows the hand one picture at a time", () =>
        {
            var log = new List<string>();
            double now = 0; // the helper's clock, in ms
            ScrubSeeker New() => new((t, exact) => log.Add((exact ? "=" : "~") + t.ToString("0.##", CultureInfo.InvariantCulture)), () => now) { Span = 100 };
            string Asked() { var x = string.Join(" ", log); log.Clear(); return x; }
            void Expect(string want, string what) { var got = Asked(); if (got != want) throw new Exception($"{what}: asked for '{got}', should be '{want}'"); }

            var s = New();
            s.Move(10);
            s.Release(10);
            Expect("=10", "a click (one jump - it used to be two, playing the start twice)");
            now += 20; s.Landed();

            // a file that seeks quickly: nothing more is asked for while a picture is on its way (a mouse reports far
            // more spots than the player can show); when it is there, the newest spot comes next - its exact frame
            s.Move(20); s.Move(21); s.Move(22); s.Move(23);
            Expect("=20", "a drag, the first picture still on its way");
            now += 20; s.Landed();
            Expect("=23", "the picture landed: the newest spot, the ones passed meanwhile skipped");
            s.Move(24);
            Expect("", "a picture is on its way again");
            now += 20; s.Landed();
            Expect("=24", "the next spot");
            now += 20; s.Landed();
            Expect("", "the hand rests on an exact frame");
            s.Release(24);
            Expect("", "letting go where the exact frame already is");

            // a file where an exact frame takes long (key frames far apart): a hand that travels gets key frames at once,
            // a hand that slows down or rests the exact frame
            var slow = New();
            slow.Move(10);
            now += 300; slow.Landed();
            Expect("=10", "the press");
            slow.Move(30);
            Expect("~30", "a slow file, the hand travelling (a fifth of the timeline)");
            slow.Move(50);
            now += 15; slow.Landed();
            Expect("~50", "still travelling");
            now += 15; slow.Landed();
            Expect("=50", "the hand rests: the exact frame of where it is");
            slow.Move(50.5);
            now += 300; slow.Landed();
            Expect("=50.5", "the hand moves slowly: exact frames");
            now += 300; slow.Landed();
            slow.Move(80);
            slow.Release(80);
            Expect("~80 =80", "let go on a key frame's picture: the exact frame follows");

            // keys moved it meanwhile: letting go on the old spot still jumps
            var k = New();
            k.Jumped(-1);
            k.Move(5);
            k.Jumped(-1);
            k.Release(5);
            Expect("=5 =5", "after keys");

            // a picture that is never reported doesn't hold the next seek back for ever
            var lost = New();
            lost.Move(1);
            lost.Move(2);
            Expect("=1", "the press");
            Pump(TimeSpan.FromSeconds(3), () => log.Count > 0);
            Expect("=2", "a picture never reported");
            lost.Release(2);
            return "click =10; quick file =20 [=21 =22 skipped] =23 =24; slow file ~30 ~50 =50 =50.5; lost picture recovered";
        });

        Check("player: the control pill fits a phone video's narrow window", () =>
        {
            var report = new List<string>();
            foreach (int w in new[] { 420, 470, 640, 1280 })
            {
                var ov = new PlayerOverlay(null!);
                var root = (FrameworkElement)ov.Content;
                ov.Content = null;
                try
                {
                    ov.SetModes(audio: false, edit: false, fullscreen: false, maximized: false, canEdit: true);
                    ov.UpdatePlayback(51, 96, true, 70, false); // paused: no hide timer
                    root.Measure(new Size(w, 700));
                    root.Arrange(new Rect(0, 0, w, 700));
                    root.UpdateLayout();
                    var pill = ov.Controls.TransformToAncestor(root).TransformBounds(new Rect(ov.Controls.RenderSize));
                    if (pill.Left < 0 || pill.Right > w) throw new Exception($"{w} px: the pill runs {pill.Left:0}..{pill.Right:0}");
                    var shown = new List<(string, Rect)>();
                    foreach (var (name, el) in new (string, FrameworkElement)[]
                             {
                                 ("mute", ov.MuteBtn), ("volume", ov.VolumeSlider), ("back", ov.BackBtn), ("play", ov.PlayBtn), ("forward", ov.ForwardBtn),
                                 ("edit", ov.EditBtn), ("more", ov.MoreBtn), ("full", ov.FullBtn), ("scrubber", ov.Scrubber),
                             })
                    {
                        if (el.Visibility != Visibility.Visible) continue;
                        var r = el.TransformToAncestor(root).TransformBounds(new Rect(el.RenderSize));
                        if (r.Left < pill.Left || r.Right > pill.Right) throw new Exception($"{w} px: {name} sticks out of the pill");
                        foreach (var (other, o) in shown)
                            if (Rect.Intersect(r, o) is { IsEmpty: false } x && x.Width > 0.5 && x.Height > 0.5) throw new Exception($"{w} px: {name} lies over {other}");
                        shown.Add((name, r));
                    }
                    var play = shown.First(x => x.Item1 == "play").Item2;
                    if (Math.Abs(play.Left + play.Width / 2 - (pill.Left + pill.Width / 2)) > 1) throw new Exception($"{w} px: play isn't in the middle");
                    report.Add($"{w}: {shown.Count - 1} buttons");
                }
                finally { ov.Close(); }
            }
            return string.Join(", ", report);
        });

        Check("player: a new video's window has the film's shape to the pixel - no bars, on any screen", () =>
        {
            var videos = new (int W, int H)[]
            {
                (1920, 1080), (1080, 1920), (1280, 720), (720, 1280), (3840, 2160), (2160, 3840), (2560, 1440), (1440, 1080), (640, 480),
                (1920, 800), (1080, 2340), (608, 1080), (886, 1920), (464, 848), (1280, 534), (853, 480), (1023, 767), (1920, 1088),
                (406, 720), (4096, 1716), (320, 240), (1080, 1350), (1080, 1080), (1920, 1200), (960, 1920), (3440, 1440),
            };
            // work areas (the screen without its taskbar) and their scaling
            var screens = new (int W, int H, double Scale)[]
            {
                (1920, 1032, 1), (1920, 1040, 1), (2560, 1392, 1), (2560, 1392, 1.25), (3840, 2112, 1.5), (3840, 2064, 2), (1366, 728, 1), (1536, 824, 1.25),
            };
            int n = 0, forced = 0;
            foreach (var s in screens)
                foreach (var v in videos)
                {
                    int minW = (int)Math.Ceiling(420 * s.Scale), minH = (int)Math.Ceiling(250 * s.Scale);
                    var (w, h) = PlayerLayout.WindowFor(v.W, v.H, s.W, s.H, s.Scale, minW, minH);
                    n++;
                    string what = $"{v.W}x{v.H} on {s.W}x{s.H} at {s.Scale:0.##}: window {w}x{h}";
                    if (w < minW || h < minH) throw new Exception(what + " - smaller than a player window may be");
                    if (w > s.W || h > s.H) throw new Exception(what + " - bigger than the screen");
                    // a picture so narrow (or so flat) that the smallest window can't have its shape on this screen
                    bool noWay = (double)minW / v.W * v.H > s.H * 0.94 + 1 || (double)minH / v.H * v.W > s.W * 0.96 + 1;
                    var fit = PlayerLayout.Fitted(v.W, v.H, w, h);
                    if (fit != (w, h))
                    {
                        if (!noWay) throw new Exception(what + $" - the player fills only {fit.Width}x{fit.Height} of it (bars)");
                        forced++;
                        continue;
                    }
                    // about two thirds of the screen, unless the smallest window asks for more
                    if ((w > s.W * 0.66 + 2 && h > minH) || (h > s.H * 0.78 + 2 && w > minW)) throw new Exception(what + " - bigger than two thirds of the screen");
                    if (Math.Abs((double)w / h - (double)v.W / v.H) > 0.02 * v.W / v.H) throw new Exception(what + " - not the film's shape");
                }
            // the cases the user ran into: a 9:16 clip and a 16:9 clip on a Full HD screen with a 48 px taskbar
            var p = PlayerLayout.WindowFor(1080, 1920, 1920, 1032, 1, 420, 250);
            var l = PlayerLayout.WindowFor(1920, 1080, 1920, 1032, 1, 420, 250);
            return $"{n} windows ({videos.Length} picture sizes on {screens.Length} screens), each filled by its picture; {forced} where the smallest window leaves no other way; " +
                   $"9:16 → {p.Width}x{p.Height}, 16:9 → {l.Width}x{l.Height} on Full HD";
        });

        Check("windows: the next file opens where the last window was put - same corner, same distance, whatever its size", () =>
        {
            var screens = new (Native.RECT Area, double Scale)[]
            {
                (new(0, 0, 1920, 1032), 1), (new(1920, -540, 5760, 1572), 1.5), (new(-2560, 0, 0, 1392), 1.25),
            };
            int n = 0;
            foreach (var (area, scale) in screens)
            {
                WindowSpot At(int x, int y, int w, int h) => new()
                {
                    X = area.Left + x, Y = area.Top + y, Width = w, Height = h,
                    AreaX = area.Left, AreaY = area.Top, AreaWidth = area.Width, AreaHeight = area.Height, Scale = scale,
                };
                int W = area.Width, H = area.Height, w0 = (int)(640 * scale), h0 = (int)(360 * scale), gap = (int)(14 * scale);
                foreach (var (w, h) in new[] { (w0, h0), ((int)(680 * scale), (int)(500 * scale)), ((int)(420 * scale), (int)(560 * scale)), (W * 2 / 3, H * 3 / 4) })
                {
                    n++;
                    void Same(string what, int got, int want) { if (Math.Abs(got - want) > 1) throw new Exception($"{what}, {w}x{h} on {W}x{H}: {got} instead of {want}"); }
                    var lr = At(W - w0 - gap, H - h0 - gap, w0, h0).Place(w, h, area, scale);
                    Same("bottom right corner, from the right", area.Right - lr.Right, gap);
                    Same("bottom right corner, from the bottom", area.Bottom - lr.Bottom, gap);
                    var ul = At(0, gap, w0, h0).Place(w, h, area, scale);
                    Same("top left corner, from the left", ul.Left - area.Left, 0);
                    Same("top left corner, from the top", ul.Top - area.Top, gap);
                    var mid = At((W - w0) / 2, (H - h0) / 2, w0, h0).Place(w, h, area, scale);
                    Same("middle, across", mid.Left - area.Left, (W - w) / 2);
                    Same("middle, down", mid.Top - area.Top, (H - h) / 2);
                    // half out of the screen, or filling all of its height: the next window is whole and on the screen
                    var off = At(W - w0 / 2, -h0 / 3, w0, h0).Place(w, h, area, scale);
                    Same("half out on the right", off.Right, area.Right);
                    Same("half out at the top", off.Top, area.Top);
                    var tall = At(W / 2, 0, W - W / 2, H).Place(w, h, area, scale);
                    Same("snapped to the right half, across", tall.Right, area.Right);
                    if (h != H) Same("snapped to the right half, down", tall.Top - area.Top, (H - h) / 2);
                }
                // the same window comes back to the very same pixel, wherever it was
                foreach (var (x, y) in new[] { (3, 5), (W / 3, H / 5), (W - w0 - 1, H / 2 - 40), (W / 2, H - h0) })
                {
                    var r = At(x, y, w0, h0).Place(w0, h0, area, scale);
                    if (r.Left - area.Left != Math.Min(x, W - w0) || r.Top - area.Top != Math.Min(y, H - h0)) throw new Exception($"the same window at {x},{y} came back at {r.Left - area.Left},{r.Top - area.Top}");
                }
            }
            // the screen it was on has another resolution now: the same corner of it
            var old = new WindowSpot { X = 1920 - 640 - 20, Y = 1032 - 360 - 20, Width = 640, Height = 360, AreaWidth = 1920, AreaHeight = 1032, Scale = 1 };
            var big = old.Place(960, 540, new Native.RECT(0, 0, 3840, 2088), 1.5);
            if (3840 - big.Right != 30 || 2088 - big.Bottom != 30) throw new Exception($"on a bigger screen: {big}");
            // a film's window you made small: the next film's picture is as big, in its own shape, without bars
            foreach (var (vw, vh) in new[] { (1920, 1080), (1080, 1920), (640, 480), (3840, 1600) })
            {
                double side = Math.Sqrt(800 * 450);
                var (fw, fh) = PlayerLayout.WindowFor(vw, vh, 1920, 1032, 1, 420, 250, side);
                if (PlayerLayout.Fitted(vw, vh, fw, fh) != (fw, fh)) throw new Exception($"{vw}x{vh} in {fw}x{fh} has bars");
                if (fw > 420 && fh > 250 && Math.Abs(Math.Sqrt((double)fw * fh) / side - 1) > 0.02) throw new Exception($"{vw}x{vh} got {fw}x{fh}, not as big as 800x450");
            }
            return $"{n} windows on {screens.Length} screens";
        });

        Check("player: the top shade has the window's round corners, the window buttons sit on the title's line", () =>
        {
            var ov = new PlayerOverlay(null!);
            var root = (FrameworkElement)ov.Content;
            ov.Content = null;
            try
            {
                const int W = 960, H = 540;
                PixelBuffer Shown(bool maximized)
                {
                    ov.SetTitle("film.mp4");
                    ov.SetModes(audio: false, edit: false, fullscreen: false, maximized: maximized, canEdit: true);
                    ov.UpdatePlayback(51, 96, true, 70, false); // paused: no hide timer
                    root.Measure(new Size(W, H));
                    root.Arrange(new Rect(0, 0, W, H));
                    root.UpdateLayout();
                    return PixelBuffer.FromBitmap(RenderVisual(root, W, H)); // (nothing behind it: what the layer itself draws)
                }
                bool rounds = Environment.OSVersion.Version.Build >= 22000; // Windows 11 rounds its windows
                var normal = Shown(false);
                int corner = Math.Max(normal.GetPixel(0, 0).A, normal.GetPixel(W - 1, 0).A), inside = normal.GetPixel(W / 2, 1).A, near = normal.GetPixel(14, 1).A;
                if (inside < 120 || near < 120) throw new Exception($"the shade is missing (alpha {inside} in the middle, {near} next to the corner)");
                if (rounds && corner > 8) throw new Exception($"the shade reaches into the window's round corner (alpha {corner}) - it would stick out as a dark square");
                if (!rounds && corner < 120) throw new Exception("square windows (Windows 10) need the shade in the corner too");
                // the curve itself: 3 px in and 3 px down is still outside a 9 px round corner, 8/8 is inside
                if (rounds && (normal.GetPixel(2, 2).A > 40 || normal.GetPixel(8, 8).A < 100)) throw new Exception("the shade's corner isn't round the way the window's is");
                var max = Shown(true);
                if (max.GetPixel(0, 0).A < 120 || max.GetPixel(W - 1, 0).A < 120) throw new Exception("a maximised window has square corners: the shade must fill them");
                Shown(false);

                Rect Box(FrameworkElement e) => e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize));
                var close = Box(ov.CloseBtn);
                if (close.Top > 0.5 || close.Right < W - 0.5) throw new Exception($"the close button must still reach the corner (it ends at {close.Right:0},{close.Top:0})");
                var icon = Box((FrameworkElement)ov.CloseBtn.Content);
                double iconY = icon.Top + icon.Height / 2, title = Box(ov.TitleText).Top + ov.TitleText.ActualHeight / 2;
                if (iconY < 20 || iconY > 26) throw new Exception($"the window buttons' pictures are at {iconY:0.#} px from the top");
                if (Math.Abs(iconY - title) > 2.5) throw new Exception($"window buttons at {iconY:0.#} px, the title at {title:0.#} px - not on one line");
                if (W - icon.Right < 14 || W - icon.Right > 24) throw new Exception($"the close picture is {W - icon.Right:0.#} px from the right edge");
                return $"corner alpha {corner}, shade {inside}; buttons {iconY:0.#} px down (title {title:0.#}), close picture {W - icon.Right:0.#} px from the edge, button reaches the corner";
            }
            finally { ov.Close(); }
        });

        Check("windows: the window buttons sit on the line of the toolbar they are in (viewer, photo editor)", () =>
        {
            static T? Find<T>(DependencyObject d) where T : DependencyObject
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
                {
                    var c = VisualTreeHelper.GetChild(d, i);
                    if (c is T t) return t;
                    if (Find<T>(c) is { } deeper) return deeper;
                }
                return null;
            }
            var report = new List<string>();
            void Look(string name, Window win, FrameworkElement beside, double w, double h)
            {
                var root = (FrameworkElement)win.Content;
                win.Content = null;
                try
                {
                    root.Measure(new Size(w, h));
                    root.Arrange(new Rect(0, 0, w, h));
                    root.UpdateLayout();
                    var buttons = Find<CaptionButtons>(root) ?? throw new Exception($"{name}: no window buttons");
                    Rect Box(FrameworkElement e) => e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize));
                    var close = (Button)buttons.Children[^1];
                    var all = Box(close);
                    if (all.Top > 0.5 || all.Right < w - 0.5) throw new Exception($"{name}: the close button must still reach the corner (it ends at {all.Right:0},{all.Top:0})");
                    var icon = Box((FrameworkElement)close.Content);
                    var other = Box(beside);
                    double y = icon.Top + icon.Height / 2, line = other.Top + other.Height / 2;
                    if (Math.Abs(y - line) > 1.5) throw new Exception($"{name}: window buttons at {y:0.#} px, the toolbar's buttons at {line:0.#} px");
                    if (w - icon.Right < 14 || w - icon.Right > 24) throw new Exception($"{name}: the close picture is {w - icon.Right:0.#} px from the right edge");
                    report.Add($"{name}: {y:0.#} px (toolbar {line:0.#} px)");
                }
                finally { win.Close(); }
            }
            var viewer = new ImageViewerWindow();
            Look("viewer", viewer, viewer.CopyBtn, 1100, 760);
            var doc = new MarkupDocument(MakeFakeUi(400, 240).ToBitmap());
            var editor = new EditorWindow(doc);
            Look("photo editor", editor, editor.DoneBtn, 1180, 760);
            return string.Join(", ", report);
        });

        Check("edit: captions drawn like TikTok (outline, background, plain)", () =>
        {
            var dv = new DrawingVisual();
            double W = 1080, H = 640;
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x3A, 0x6E, 0xA5), Color.FromRgb(0xC0, 0x6C, 0x84), 20), null, new Rect(0, 0, W, H));
                var items = new[]
                {
                    new TextOverlay { Text = "Biały napis z czarnym obrysem 😂", Style = CaptionStyle.Stroke, Size = 0.07 },
                    new TextOverlay { Text = "Tło za tekstem\nw dwóch liniach", Style = CaptionStyle.Fill, Color = Colors.White, Size = 0.07 },
                    new TextOverlay { Text = "Kolorowe tło", Style = CaptionStyle.Fill, Color = Color.FromRgb(0xFF, 0x93, 0x3D), Size = 0.07 },
                    new TextOverlay { Text = "Bez niczego 🔥", Style = CaptionStyle.None, Size = 0.07 },
                };
                double y = 90;
                foreach (var t in items)
                {
                    var l = Captions.Arrange(t, W, H);
                    if (l.Bounds.Width < 50 || l.Bounds.Height < 20) throw new Exception($"empty layout for '{t.Text}'");
                    Captions.Draw(dc, l, new Point(W / 2, y + l.Bounds.Height / 2));
                    y += l.Bounds.Height + 30;
                }
            }
            Save(RenderVisual(dv, (int)W, (int)H), Path.Combine(dir, "edit-captions.png"));
            var face = Captions.Face.FontFamily.Source;
            if (!face.Contains("TikTok")) throw new Exception("caption font is not TikTok Sans: " + face);
            return face;
        });

        Check("editor live: under the video, cut + caption + banner + 9:16, the freeze plays on time", () => EditorLive(dir, mp4, banner));
        Check("layers live: in the editor a layer shares the picture and the player shows it - zoomed, mirrored, with a picture, while playing", () => LayersLive(dir, banner));
        Check("editor live: the next film in the same window starts from nothing, a plain click changes nothing", () => EditorAgain(mp4, portrait));
        Check("editor live: quitting asks about unsaved work, saving can be stopped and leaves no file behind", () => EditorLeaving(dir, mp4));
        // developer measurement: how long a change of a layer takes to reach the screen on a given file (LF_LAYER_TIMING=file)
        if (Environment.GetEnvironmentVariable("LF_LAYER_TIMING") is { Length: > 0 } timed && File.Exists(timed))
            Check("layers timing: a dragged layer on a real file", () => LayersTiming(timed));
    }

    private static string LayersTiming(string file)
    {
        var s = App.Instance!.Settings;
        bool wasMuted = s.PlayerMuted;
        s.PlayerMuted = true;
        var pw = new PlayerWindow();
        try
        {
            pw.OpenFile(file, edit: true);
            Pump(TimeSpan.FromSeconds(15), () => pw.Editor.IsActive && pw.Editor.ActualHeight > 50);
            if (!pw.Editor.IsActive) throw new Exception("the editor did not open");
            var ed = pw.Editor;
            Pump(TimeSpan.FromMilliseconds(800), () => false);
            ed.TestFormat(CanvasFormat.Vertical);
            ed.TestDone();
            var layer = ed.TestAddLayer() ?? throw new Exception("no layer");
            Pump(TimeSpan.FromSeconds(3), () => !ed.TestCompositeBusy);
            var report = new List<string>();
            foreach (double at in new[] { 0.1, 1.0, 1.95 })
            {
                ed.TestSeek(at);
                Pump(TimeSpan.FromMilliseconds(900), () => false);
                var times = new List<double>();
                for (int i = 0; i < 12; i++)
                {
                    var sw = Stopwatch.StartNew();
                    ed.TestPan(layer, 0.5 + 0.02 * (i % 5), 0.5);
                    Pump(TimeSpan.FromSeconds(3), () => !ed.TestCompositeBusy);
                    times.Add(sw.Elapsed.TotalMilliseconds);
                }
                times.Sort();
                report.Add($"at {at:0.00} s: median {times[times.Count / 2]:0} ms, slowest {times[^1]:0} ms");
            }
            // while playing
            ed.TestSeek(0.2);
            double from = ed.Position;
            ed.TogglePlay();
            var clock = Stopwatch.StartNew();
            Pump(TimeSpan.FromMilliseconds(2000), () => false);
            double played = ed.Position - from, wall = clock.Elapsed.TotalSeconds;
            ed.TogglePlay();
            ed.TestDiscard();
            Pump(TimeSpan.FromSeconds(2), () => !pw.Editor.IsActive);
            return string.Join("; ", report) + $"; plays {played:0.00} s in {wall:0.00} s";
        }
        finally
        {
            if (pw.Editor.IsActive) pw.Editor.TestDiscard();
            pw.Close();
            s.PlayerMuted = wasMuted;
            s.Save();
        }
    }

    /// <summary>
    /// The real player and editor with the layer test clip. What the player shows is read from the player itself (its
    /// filtered picture written to a file) - never from the screen, so this also runs out of sight.
    /// </summary>
    private static string LayersLive(string dir, string banner)
    {
        var s = App.Instance!.Settings;
        bool wasMuted = s.PlayerMuted;
        string? oldBanner = s.BannerPath;
        s.PlayerMuted = true;
        var (_, _, src) = StreamEdit(dir);
        string shotFile = Path.Combine(dir, "layers-live.png");
        var pw = new PlayerWindow();
        string Seen()
        {
            try
            {
                if (File.Exists(shotFile)) File.Delete(shotFile);
                if (!pw.TestFrame(shotFile) || !File.Exists(shotFile)) return "no picture";
                var f = ImageIO.LoadFull(shotFile);
                return f == null ? "unreadable" : $"{HueAt(f, 0.25, 0.25)} {HueAt(f, 0.75, 0.25)} / {HueAt(f, 0.25, 0.75)} {HueAt(f, 0.75, 0.75)} ({f.PixelWidth}x{f.PixelHeight})";
            }
            catch (Exception ex) { return ex.Message; }
        }
        string Until(string want, string what, int seconds = 6)
        {
            string seen = "";
            var sw = Stopwatch.StartNew();
            Pump(TimeSpan.FromSeconds(seconds), () =>
            {
                Pump(TimeSpan.FromMilliseconds(120), () => false);
                seen = Seen();
                return seen.StartsWith(want, StringComparison.Ordinal);
            });
            if (!seen.StartsWith(want, StringComparison.Ordinal)) throw new Exception($"{what}: the player shows {seen}, expected {want}");
            return $"{sw.ElapsedMilliseconds} ms";
        }
        try
        {
            pw.OpenFile(src, edit: true);
            Pump(TimeSpan.FromSeconds(12), () => pw.Editor.IsActive && pw.Editor.ActualHeight > 50);
            if (!pw.Editor.IsActive) throw new Exception("the editor did not open");
            var ed = pw.Editor;
            Pump(TimeSpan.FromMilliseconds(600), () => false);
            ed.TestSeek(1);
            ed.TestFormat(CanvasFormat.Vertical);
            ed.TestDone();
            if (ed.TestComposite != null) throw new Exception("a plain video already goes through the layer filter");
            var layer = ed.TestAddLayer() ?? throw new Exception("no layer was added");
            if (ed.TestComposite == null) throw new Exception("a layer was added and the player was not asked for the layered picture");
            var p = ed.Project;
            var (cw, ch) = p.CanvasSize();
            // two halves, each filled with the video's middle: blue | magenta twice
            string halves = Until("blue magenta / blue magenta", "two halves");
            // the camera box into the upper half: the same numbers as StreamEdit, through the editor's own zoom and pan
            double half = ch / 2.0, k = half / 180, fit = Math.Min(cw / 1280.0, half / 720.0);
            ed.TestZoom(layer, k / fit);
            ed.TestPan(layer, 0.5 + (640 - 200) * k / cw, 0.5 + (360 - 130) * k / half);
            string zoomed = Until("green yellow / blue magenta", "the camera in the upper half");
            // a drag: the editor draws the layers itself, at once, from the frame under the playhead - the same picture -
            // and hands back to the player when the hand lets go
            Pump(TimeSpan.FromSeconds(4), () => ed.TestStillReady);
            if (!ed.TestStillReady) throw new Exception("the frame for drawing a dragged layer was never fetched");
            Pump(TimeSpan.FromSeconds(3), () => !ed.TestStillShown); // (the player may still be catching up with the last pan)
            if (ed.TestStillShown) throw new Exception("the editor draws the layers itself while nothing is dragged");
            double restX = layer.CX, restY = layer.CY;
            ed.TestDrag(layer, restX + 0.4, restY, final: false);
            if (!ed.TestStillShown) throw new Exception("a dragged layer is not drawn at once");
            ed.TestDrag(layer, restX, restY, final: false);
            var own = ed.TestLayerPicture() ?? throw new Exception("nothing drawn by the editor");
            string ownSeen = $"{HueAt(own, 0.25, 0.25)} {HueAt(own, 0.75, 0.25)} / {HueAt(own, 0.25, 0.75)} {HueAt(own, 0.75, 0.75)}";
            Save(own, Path.Combine(dir, "layers-live-drag.png"));
            if (ownSeen != "green yellow / blue magenta") throw new Exception("the layers as the editor draws them during a drag: " + ownSeen);
            ed.TestDrag(layer, restX, restY, final: true);
            Pump(TimeSpan.FromSeconds(3), () => !ed.TestStillShown);
            if (ed.TestStillShown) throw new Exception("the editor's own drawing stays on top after the drag");
            // a drag that ends where it began asks the player for nothing new - the editor's drawing must go all the same
            Pump(TimeSpan.FromMilliseconds(600), () => false);
            ed.TestDrag(layer, restX, restY, final: false);
            ed.TestDrag(layer, restX, restY, final: true);
            Pump(TimeSpan.FromSeconds(2), () => !ed.TestStillShown);
            if (ed.TestStillShown) throw new Exception("after a drag that changed nothing the editor's own drawing stays on top");
            Until("green yellow / blue magenta", "after the drag");

            // the mouse itself, on the layer over the picture: the frame's handles, its move knob, dragging inside, the wheel
            var hand = ed.TestCanvas ?? throw new Exception("no layer over the picture");
            ed.TestSelect(layer);
            var fr = hand.TestFrameOf(layer);
            var area = hand.Canvas;
            if (Math.Abs(fr.Height - area.Height / 2) > 1 || Math.Abs(fr.Width - area.Width) > 1) throw new Exception($"the layer's frame on screen is {fr}, the picture {area}");
            var videoBefore = EditProject.VideoRect(p.Clips[0], layer, cw, ch);
            var lowerEdge = new Point(fr.X + fr.Width / 2, fr.Bottom);
            if (!hand.PressAt(lowerEdge)) throw new Exception("the handle on the frame's lower edge does not take the mouse");
            hand.MoveTo(new Point(lowerEdge.X, lowerEdge.Y - fr.Height * 0.4));
            Near(layer.FH, 0.3, "the frame's lower edge follows the mouse", 0.004);
            var videoDuring = EditProject.VideoRect(p.Clips[0], layer, cw, ch);
            Near(videoDuring.X, videoBefore.X, "the video stays put while its frame changes (x)", 0.05);
            Near(videoDuring.Y, videoBefore.Y, "the video stays put while its frame changes (y)", 0.05);
            hand.MoveTo(new Point(lowerEdge.X, lowerEdge.Y - 4));
            Near(layer.FH, 0.5, "the edge catches on the picture's middle", 1e-9);
            hand.Release();
            var knob = EditCanvasLayer.TestMoveKnob(fr);
            if (!hand.PressAt(knob)) throw new Exception("the move knob does not take the mouse");
            hand.MoveTo(new Point(knob.X, knob.Y + area.Height * 0.25));
            Near(layer.FY, 0.25, "the whole layer follows the move knob", 0.004);
            Near(layer.FH, 0.5, "moving a layer leaves its size alone", 1e-9);
            hand.MoveTo(new Point(knob.X, knob.Y + 3));
            Near(layer.FY, 0, "a moved layer catches on the picture's edge", 1e-9);
            hand.Release();
            double panFrom = layer.CX;
            var inside = new Point(fr.X + fr.Width * 0.3, fr.Y + fr.Height * 0.7);
            if (!hand.PressAt(inside)) throw new Exception("a press inside the layer is not taken");
            hand.MoveTo(new Point(inside.X + 40, inside.Y));
            Near(layer.CX, panFrom + 40 / fr.Width, "dragging inside moves the video in its frame", 0.002);
            hand.MoveTo(inside);
            hand.Release();
            Near(layer.CX, panFrom, "dragged back", 0.002);
            // the wheel: zooms in at the cursor - what is under it stays under it
            var wheelAt = new Point(fr.X + fr.Width * 0.25, fr.Y + fr.Height * 0.5);
            double wx = (wheelAt.X - area.X) / area.Width * cw, wy = (wheelAt.Y - area.Y) / area.Height * ch;
            Point Under()
            {
                var v = EditProject.VideoRect(p.Clips[0], layer, cw, ch);
                return new Point((wx - v.X) / v.Width, (wy - v.Y) / v.Height);
            }
            var under0 = Under();
            double zoom0 = layer.Scale;
            if (!hand.WheelAt(wheelAt, 360)) throw new Exception("the wheel over a layer does nothing");
            if (layer.Scale <= zoom0 * 1.2) throw new Exception($"three notches of the wheel zoomed from {zoom0:0.00} to {layer.Scale:0.00}");
            var under1 = Under();
            Near(under1.X, under0.X, "the wheel zooms at the cursor (x)", 0.002);
            Near(under1.Y, under0.Y, "the wheel zooms at the cursor (y)", 0.002);
            hand.WheelAt(wheelAt, -360);
            Near(layer.Scale, zoom0, "wheeled back", 0.01);
            // a click on the video itself, under the layer: it is picked up (Format tool) like any layer
            var below = new Point(area.X + area.Width / 2, area.Y + area.Height * 0.75);
            if (!hand.PressAt(below)) throw new Exception("a press on the video under the layer is not taken");
            hand.Release();
            if (!ed.TestFormatOpen) throw new Exception("a click on the video itself did not pick it up");
            ed.TestDone();
            Until("green yellow / blue magenta", "after the mouse");
            // the wheel at the cursor: the point of the video under it stays put
            var cut0 = EditProject.Cut(p.Clips[0], layer, cw, ch)!.Value;
            ed.TestZoom(layer, layer.Scale * 1.5, new Point(0.5, 0.25));
            var cut1 = EditProject.Cut(p.Clips[0], layer, cw, ch)!.Value;
            Near(cut1.Source.X + cut1.Source.Width / 2, cut0.Source.X + cut0.Source.Width / 2, "zooming at the frame's middle keeps its middle", 0.8);
            ed.TestZoom(layer, k / fit, new Point(0.5, 0.25));
            ed.TestSelect(layer);
            ed.TestFlip();
            string mirrored = Until("yellow green / blue magenta", "the layer mirrored");
            ed.TestFlip();
            Until("green yellow / blue magenta", "mirrored back");
            // dragging the frame's lower edge up: the video stays where it is, the freed strip shows the canvas behind
            ed.TestFrame(layer, new Rect(0, 0, 1, 0.3), moved: false);
            Pump(TimeSpan.FromMilliseconds(700), () => false);
            Until("green yellow", "the frame made lower");
            var lower = ImageIO.LoadFull(shotFile)!;
            string strip = $"{HueAt(lower, 0.25, 0.4)} {HueAt(lower, 0.75, 0.4)}";
            if (strip.Contains("green") || strip.Contains("yellow")) throw new Exception($"under the smaller frame the layer still shows: {strip}");
            ed.TestFrame(layer, new Rect(0, 0, 1, 0.5), moved: false);
            // playing with the filter on: time moves and the picture stays right
            ed.TestSeek(0.2);
            double from = ed.Position;
            ed.TogglePlay();
            Pump(TimeSpan.FromMilliseconds(1200), () => false);
            double moved = ed.Position - from;
            string playing = Seen();
            ed.TogglePlay();
            if (moved < 0.5) throw new Exception($"the preview stands still while playing with layers ({moved:0.00} s in 1.2 s)");
            if (!playing.StartsWith("green yellow / blue magenta", StringComparison.Ordinal)) throw new Exception("while playing: " + playing);
            // a picture, a second one of it, mirrored
            var px = new PixelBuffer(64, 64);
            for (int i = 0; i < px.Data.Length; i += 4) { px.Data[i + 2] = 255; px.Data[i + 3] = 255; }
            string png = Path.Combine(dir, "layers-live-sticker.png");
            File.WriteAllBytes(png, ImageIO.EncodePng(px.ToBitmap()));
            var im = ed.TestAddImage(png) ?? throw new Exception("the picture was not added");
            var twin = ed.TestDuplicate() as ImageOverlay ?? throw new Exception("the picture was not duplicated");
            if (twin.Id == im.Id || p.Overlays.OfType<ImageOverlay>().Count() != 2 || twin.X <= im.X) throw new Exception("the duplicate is not a second picture beside the first");
            ed.TestFlip();
            if (!twin.Flip || im.Flip) throw new Exception("mirror did not go to the picked-up picture alone");
            // a word of a caption in its own colour, through the caption tool
            ed.TestAddText("czerwony napis");
            var text = p.Overlays.OfType<TextOverlay>().Single();
            ed.TestSelect(text);
            ed.TestColor(Color.FromRgb(255, 0, 0), 0, 8);
            if (text.Spans.Count != 1 || text.Spans[0].Start != 0 || text.Spans[0].Length != 8) throw new Exception("the selected word did not take the colour");
            if (text.Color != Colors.White) throw new Exception("the whole caption changed colour");
            ed.TestDone();
            // the banner: its picture is a window of its own, and it is the top layer - right above the window that
            // draws the captions and pictures
            string bannerNote = "no test banner";
            if (File.Exists(banner))
            {
                s.BannerPath = banner;
                ed.TestSeek(0.3);
                var adding = ed.TestAddBanner();
                Pump(TimeSpan.FromSeconds(12), () => adding.IsCompleted);
                var bo = ed.Project.Overlays.OfType<BannerOverlay>().SingleOrDefault() ?? throw new Exception("the banner was not added");
                var (b0, _) = ed.Project.BannerSpan(bo);
                ed.TestSeek(b0 + 1.2);
                Pump(TimeSpan.FromSeconds(6), () => ed.TestBannerShown);
                if (!ed.TestBannerShown) throw new Exception("the banner's picture never came up");
                var (bannerWindow, layerWindow) = ed.TestWindows;
                bool above = false;
                var w = bannerWindow;
                for (int i = 0; i < 400 && w != IntPtr.Zero && !above; i++)
                {
                    w = GetWindow(w, 2);
                    above = w == layerWindow;
                }
                if (!above) throw new Exception("the banner's picture is not above the captions and pictures");
                bannerNote = "banner above captions";
                ed.TestSeek(0.3);
            }
            // the layer gone: the plain video again, the frame its own
            ed.TestSelect(layer);
            ed.TestDelete();
            if (ed.Project.Overlays.OfType<VideoLayer>().Any() || !ed.Project.Canvas.WholeFrame) throw new Exception("the layer is gone but the video did not get the frame back");
            if (ed.TestComposite != null) throw new Exception("no layer left and the player still filters the picture");
            ed.TestDiscard();
            Pump(TimeSpan.FromSeconds(2), () => !pw.Editor.IsActive);
            return $"halves after {halves}, camera zoomed in after {zoomed}, mirrored after {mirrored}; plays {moved:0.00} s in 1.2 s; picture ×2, a red word; {bannerNote}";
        }
        finally
        {
            // a failed run leaves an edit with changes: closing it would ask "discard?" and wait for an answer
            if (pw.Editor.IsActive) pw.Editor.TestDiscard();
            pw.Close();
            s.PlayerMuted = wasMuted;
            s.BannerPath = oldBanner;
            s.Save();
        }
    }

    // ------------------------------------------------------------------ video layers, pictures, coloured words, own fonts

    /// <summary>What colour a pixel of the layer test clip is (its areas are green, yellow, blue and magenta; black is the canvas).</summary>
    private static string Hue(Color c) =>
        c.R < 56 && c.G < 56 && c.B < 56 ? "black" :
        c.G > 140 && c.R < 110 && c.B < 110 ? "green" :
        c.R > 150 && c.G > 150 && c.B < 120 ? "yellow" :
        c.B > 130 && c.R < 100 && c.G < 125 ? "blue" :
        c.R > 130 && c.B > 130 && c.G < 110 ? "magenta" : $"?({c.R},{c.G},{c.B})";

    private static string HueAt(BitmapSource frame, double fx, double fy)
    {
        var pb = PixelBuffer.FromBitmap(frame);
        return Hue(pb.GetPixel(Math.Clamp((int)(pb.Width * fx), 0, pb.Width - 1), Math.Clamp((int)(pb.Height * fy), 0, pb.Height - 1)));
    }

    /// <summary>
    /// A 1280×720 "stream": the game is blue on the left and magenta on the right, the camera is a 320×180 box at 40,40
    /// (green left half, yellow right half) - and the edit that makes a 9:16 clip of it: the camera filling the upper
    /// half, the game the lower one.
    /// </summary>
    private static (EditProject P, VideoLayer Layer, string Source) StreamEdit(string dir)
    {
        string src = Path.Combine(dir, "layers-src.mp4");
        if (!File.Exists(src))
            RunFfmpeg("-y -f lavfi -i \"color=c=0x2040C0:s=1280x720:r=30:d=2,drawbox=x=640:y=0:w=640:h=720:color=0xC020C0:t=fill," +
                      "drawbox=x=40:y=40:w=160:h=180:color=0x20C020:t=fill,drawbox=x=200:y=40:w=160:h=180:color=0xE0E020:t=fill\" " +
                      $"-c:v libx264 -g 15 -pix_fmt yuv420p \"{src}\"");
        var clip = ClipProbe.ProbeAsync(src).GetAwaiter().GetResult() ?? throw new Exception("the test clip can't be read");
        var p = new EditProject(clip);
        p.Canvas.Format = CanvasFormat.Vertical;
        p.Canvas.Background = CanvasBackground.Black;
        var (cw, ch) = p.CanvasSize();
        var layer = p.AddLayer();
        // the camera box fills the upper half's height; its middle (200,130 in the clip) is the half's middle
        double half = ch / 2.0, k = half / 180, fit = Math.Min(cw / 1280.0, half / 720.0);
        layer.Scale = k / fit;
        layer.CX = 0.5 + (640 - 200) * k / cw;
        layer.CY = 0.5 + (360 - 130) * k / half;
        p.Changed();
        return (p, layer, src);
    }

    private static void LayerChecks(string dir, string mp4, string banner, Func<BannerInfo?> analysed)
    {
        // the test banner (a red box on a transparent canvas), analysed once
        BannerInfo Banner() => analysed() ?? Task.Run(() => Banners.AnalyzeAsync(banner)).GetAwaiter().GetResult() ?? throw new Exception("the test banner can't be read");

        Check("layers: the time line's lanes are the stack on the video - the banner on top, a bar dragged up or down changes the order", () =>
        {
            var clip = new EditClip { Path = "sample.mp4", Duration = 20, Width = 1920, Height = 1080, Fps = 30 };
            var p = new EditProject(clip);
            p.Canvas.Format = CanvasFormat.Vertical;
            // added in this order: a caption, a layer of the video, the banner, a picture, another caption, another layer
            var a = new TextOverlay { Text = "A", Start = 0, End = 20, Size = 0.05 };
            p.Overlays.Add(a);
            var v1 = p.AddLayer();
            var b = new BannerOverlay { Asset = Banner(), At = 10, Size = 0.9 };
            p.Overlays.Add(b);
            var pic = new ImageOverlay { Path = Path.Combine(dir, "no-such-picture.png"), Width = 200, Height = 100, Start = 2, End = 16, Size = 0.2 };
            p.Overlays.Add(pic);
            var c = new TextOverlay { Text = "C", Start = 6, End = 14, Size = 0.05 };
            p.Overlays.Add(c);
            var v2 = p.AddLayer();
            p.Changed();
            var vid = new VideoEditor();
            vid.TestStatic(p, null, false, 1);
            vid.Measure(new Size(960, double.PositiveInfinity));
            vid.Arrange(new Rect(0, 0, 960, vid.DesiredSize.Height));
            vid.UpdateLayout();
            var tl = vid.Timeline;
            var names = new (string Name, EditOverlay O)[] { ("banner", b), ("C", c), ("picture", pic), ("A", a), ("layer2", v2), ("layer1", v1) };
            string Lanes() => string.Join(" ", names.OrderBy(x => tl.LaneOf(x.O)).Select(x => $"{x.Name}:{tl.LaneOf(x.O)}"));
            string start = Lanes();
            if (tl.LaneOf(b) != 0) throw new Exception("the banner is not in the top lane: " + start);
            if (!(tl.LaneOf(c) < tl.LaneOf(pic) && tl.LaneOf(pic) < tl.LaneOf(a))) throw new Exception("captions and pictures are not stacked newest in front: " + start);
            if (!(tl.LaneOf(a) < tl.LaneOf(v2) && tl.LaneOf(v2) < tl.LaneOf(v1))) throw new Exception("the layers of the video are not under everything else: " + start);
            if (start != "banner:0 C:1 picture:2 A:3 layer2:4 layer1:5") throw new Exception("lanes: " + start);
            void Pull(EditOverlay item, EditOverlay onto)
            {
                var from = tl.BarOf(item);
                var to = tl.BarOf(onto);
                var grab = new Point(from.X + from.Width / 2, from.Y + from.Height / 2);
                var drop = new Point(grab.X, to.Y + to.Height / 2);
                tl.PressAt(grab);
                tl.MoveTo(new Point(grab.X, (grab.Y + drop.Y) / 2));
                tl.MoveTo(drop);
                tl.ReleaseAt(drop);
            }
            // the picture's bar pulled straight up onto the caption above it: the picture is in front now, its time as it was
            Pull(pic, c);
            if (!(tl.LaneOf(pic) < tl.LaneOf(c)) || p.Overlays.IndexOf(pic) < p.Overlays.IndexOf(c)) throw new Exception("the picture pulled up is not in front of the caption: " + Lanes());
            if (pic.Start != 2 || pic.End != 16) throw new Exception($"pulling a bar up changed its time: {pic.Start}-{pic.End}");
            if (tl.LaneOf(b) != 0) throw new Exception("the banner is no longer on top: " + Lanes());
            // the lower layer of the video pulled up onto the upper one: it is the one in front now - in the file too
            Pull(v1, v2);
            if (!(tl.LaneOf(v1) < tl.LaneOf(v2))) throw new Exception("the video layer pulled up is not in front: " + Lanes());
            var parts = EditGraph.PartsFor(p, 0, 1, 30);
            if (parts.Count != 3 || !ReferenceEquals(parts[1].Layer, v2) || !ReferenceEquals(parts[2].Layer, v1)) throw new Exception("the file still has the layers in the old order");
            // a caption pulled all the way down: behind the other captions and pictures, but never under a layer of the video
            Pull(c, v2);
            if (!(tl.LaneOf(c) > tl.LaneOf(a) && tl.LaneOf(c) < tl.LaneOf(v1) && tl.LaneOf(c) < tl.LaneOf(v2))) throw new Exception("the caption pulled down: " + Lanes());
            // the banner stays on top whatever is done to its bar
            Pull(b, a);
            if (tl.LaneOf(b) != 0) throw new Exception("the banner was pulled off the top: " + Lanes());
            string end = Lanes();
            // each pull is one step back
            vid.TestUndo();
            var back = vid.Project;
            int Index(EditOverlay o) => back.Overlays.FindIndex(x => x.Id == o.Id);
            if (!(Index(c) > Index(a))) throw new Exception("undo did not put the caption back in front");
            if (!(Index(v1) > Index(v2))) throw new Exception("undo took back more than the last pull");
            return $"{start}  →  {end}";
        });

        Check("edit: the banner lies on top of a picture put in its place", () =>
        {
            var white = new PixelBuffer(64, 64);
            Array.Fill(white.Data, (byte)255);
            string png = Path.Combine(dir, "white.png");
            File.WriteAllBytes(png, ImageIO.EncodePng(white.ToBitmap()));
            var clip = ClipProbe.ProbeAsync(mp4).GetAwaiter().GetResult()!;
            var p = new EditProject(clip);
            p.Split(6);
            p.Delete(1);
            var bo = new BannerOverlay { Asset = Banner(), At = 2, X = 0.5, Y = 0.66, Size = 0.6 };
            // the picture is added after the banner, right where the banner is - and still lies under it
            var pic = new ImageOverlay { Path = png, Width = 64, Height = 64, Start = 0, End = 6, X = 0.5, Y = 0.66, Size = 0.3 };
            p.Overlays.Add(bo);
            p.Overlays.Add(pic);
            p.Changed();
            var output = Path.Combine(dir, "banner-on-top.mp4");
            if (File.Exists(output)) File.Delete(output);
            var (ok, err) = Wait(EditExport.SaveAsync(p, output, null, true, null, CancellationToken.None), 120);
            if (!ok) throw new Exception(err);
            var hold = p.Holds.Single();
            double hf = p.EToF(hold.E);
            Color At(double t)
            {
                var pb = PixelBuffer.FromBitmap(FrameAt(output, t, 360));
                return pb.GetPixel(pb.Width / 2, (int)(pb.Height * 0.66));
            }
            var before = At(0.4);
            var during = At(hf + 1);
            if (before.R < 215 || before.G < 215 || before.B < 215) throw new Exception($"before the banner the picture should show ({before})");
            if (during.R < 180 || during.G > 90 || during.B > 90) throw new Exception($"with the banner on, its red should cover the picture ({during})");
            return $"picture alone {before}, under the banner {during}";
        });

        // developer probe: one filter graph through the windowless player (LF_PROBE_GRAPH, LF_PROBE_SIZE=WxH)
        if (Environment.GetEnvironmentVariable("LF_PROBE_GRAPH") is { Length: > 0 } probe)
            Check("probe: a filter graph in the player", () =>
            {
                var size = (Environment.GetEnvironmentVariable("LF_PROBE_SIZE") ?? "1280x720").Split('x');
                return MpvComposite(StreamEdit(dir).Source, probe, int.Parse(size[0]), int.Parse(size[1]));
            });

        Check("layers: a second layer of the video shares the frame - halves, each filled, zoomed far enough for a small camera picture", () =>
        {
            var clip = new EditClip { Path = "stream.mp4", Duration = 10, Width = 1920, Height = 1080, Fps = 60 };
            var p = new EditProject(clip);
            p.Canvas.Format = CanvasFormat.Vertical;
            var (cw, ch) = p.CanvasSize();
            if (cw != 1080 || ch != 1920) throw new Exception($"canvas {cw}x{ch}");
            if (p.IsComposite) throw new Exception("a plain video already counts as layered");
            var layer = p.AddLayer();
            if (!p.IsComposite) throw new Exception("a layer was added and the picture is still the plain video");
            if (layer.FY != 0 || layer.FH != 0.5 || layer.FW != 1 || p.Canvas.FY != 0.5 || p.Canvas.FH != 0.5) throw new Exception("not two halves, one above the other");
            var top = EditProject.Cut(clip, layer, cw, ch) ?? throw new Exception("the layer shows nothing");
            var bottom = EditProject.Cut(clip, p.Canvas, cw, ch) ?? throw new Exception("the video shows nothing");
            if (top.Target != new Rect(0, 0, 1080, 960) || bottom.Target != new Rect(0, 960, 1080, 960)) throw new Exception($"halves not filled: {top.Target} / {bottom.Target}");
            // a camera of 384x216 px at 60,60 of the stream, to fill the upper half's height
            double k = 960.0 / 216, fit = Math.Min(1080.0 / 1920, 960.0 / 1080);
            layer.Scale = k / fit;
            if (layer.Scale > EditProject.MaxZoom) throw new Exception($"zoom {layer.Scale:0.0} is more than the editor allows ({EditProject.MaxZoom})");
            layer.CX = 0.5 + (960 - 252) * k / 1080;
            layer.CY = 0.5 + (540 - 168) * k / 960;
            double cx = layer.CX, cy = layer.CY;
            EditProject.KeepInFrame(clip, layer, cw, ch);
            if (Math.Abs(layer.CX - cx) > 1e-9 || Math.Abs(layer.CY - cy) > 1e-9) throw new Exception("the video can't be pushed far enough to show its corner");
            var cut = EditProject.Cut(clip, layer, cw, ch)!.Value;
            Near(cut.Source.Y, 60, "top of what is shown", 0.6);
            Near(cut.Source.Height, 216, "height of what is shown", 0.6);
            Near(cut.Source.X + cut.Source.Width / 2, 252, "middle of what is shown", 0.6);
            var placed = EditGraph.Place(clip, layer, cw, ch) ?? throw new Exception("no pixels for the layer");
            if (placed.W != 1080 || placed.H != 960 || placed.CropW > 300 || placed.CropH > 230) throw new Exception($"cut {placed.CropW}x{placed.CropH} -> {placed.W}x{placed.H}");
            // mirrored: the same part of the picture, turned over where it is
            layer.Flip = true;
            layer.CX = 1 - layer.CX;
            var mirrored = EditProject.Cut(clip, layer, cw, ch)!.Value;
            Near(mirrored.Source.X, cut.Source.X, "mirrored: left edge of what is shown", 0.6);
            if (!mirrored.Flip) throw new Exception("not mirrored");
            // an edge of the frame dragged: the video stays where it is on the canvas
            var before = EditProject.VideoRect(clip, layer, cw, ch);
            EditProject.SetFrame(clip, layer, new Rect(0, 0, 1, 0.4), cw, ch);
            var after = EditProject.VideoRect(clip, layer, cw, ch);
            Near(after.X, before.X, "video x after the frame changed", 0.01);
            Near(after.Y, before.Y, "video y after the frame changed", 0.01);
            Near(after.Width, before.Width, "video width after the frame changed", 0.01);
            // the last layer goes: the video has the canvas to itself again, as it was
            p.Remove(layer);
            if (!p.Canvas.WholeFrame || Math.Abs(p.Canvas.Scale - 1) > 1e-9 || p.IsComposite) throw new Exception("the video did not get the canvas back");
            // a layer added on the wide original (halves side by side), then 9:16 chosen: the halves go one above the other
            var wide = new EditProject(clip);
            var side = wide.AddLayer();
            if (side.FW != 0.5 || side.FH != 1 || wide.Canvas.FX != 0.5) throw new Exception("on a wide canvas the halves are not side by side");
            wide.Canvas.Format = CanvasFormat.Vertical;
            wide.Reframe();
            if (side.FW != 1 || side.FH != 0.5 || wide.Canvas.FY != 0.5 || wide.Canvas.FX != 0) throw new Exception("the halves did not follow the canvas to 9:16");
            var (ww, wh) = wide.CanvasSize();
            if (EditProject.Cut(clip, side, ww, wh)!.Value.Target != new Rect(0, 0, ww, wh / 2.0)) throw new Exception("after the new shape the upper half is not filled");
            // a frame set by hand keeps its part of the canvas
            side.FH = 0.3;
            wide.Canvas.Format = CanvasFormat.Square;
            wide.Reframe();
            if (side.FH != 0.3 || side.FW != 1) throw new Exception("a frame set by hand was rearranged");
            return $"camera 384x216 at zoom {k / fit:0.0} (limit {EditProject.MaxZoom}): {placed.CropW}x{placed.CropH} px cut out, scaled to {placed.ScaleW}x{placed.ScaleH}";
        });

        Check("layers: the finished video has each layer's part of the picture where it was put, only while it is there, mirrored when asked", () =>
        {
            var (p, layer, src) = StreamEdit(dir);
            layer.Start = 0.5;
            layer.End = 1.5;
            p.Changed();
            var output = Path.Combine(dir, "layers-out.mp4");
            if (File.Exists(output)) File.Delete(output);
            var sw = Stopwatch.StartNew();
            var (ok, err) = Wait(EditExport.SaveAsync(p, output, null, true, null, CancellationToken.None), 120);
            long ms = sw.ElapsedMilliseconds;
            if (!ok) throw new Exception(err);
            if (!ProbeStreams(output).Contains("720|1280")) throw new Exception(ProbeStreams(output));
            Near(ProbeDuration(output), 2, "length", 0.08);
            var mid = FrameAt(output, 1.0, 640);
            string seen = $"{HueAt(mid, 0.25, 0.25)} {HueAt(mid, 0.75, 0.25)} / {HueAt(mid, 0.25, 0.75)} {HueAt(mid, 0.75, 0.75)}";
            if (seen != "green yellow / blue magenta") throw new Exception("with the layer on: " + seen);
            foreach (double t in new[] { 0.2, 1.8 })
            {
                var f = FrameAt(output, t, 640);
                string s = $"{HueAt(f, 0.25, 0.25)} {HueAt(f, 0.75, 0.25)} / {HueAt(f, 0.25, 0.75)} {HueAt(f, 0.75, 0.75)}";
                if (s != "black black / blue magenta") throw new Exception($"at {t} s (the layer is not there): {s}");
            }
            Save(mid, Path.Combine(dir, "layers-out.png"));
            // both mirrored
            layer.Start = 0;
            layer.End = 2;
            layer.Flip = true;
            layer.CX = 1 - layer.CX;
            p.Canvas.Flip = true;
            p.Canvas.CX = 1 - p.Canvas.CX;
            p.Changed();
            var flipped = Path.Combine(dir, "layers-out-mirrored.mp4");
            if (File.Exists(flipped)) File.Delete(flipped);
            (ok, err) = Wait(EditExport.SaveAsync(p, flipped, null, true, null, CancellationToken.None), 120);
            if (!ok) throw new Exception(err);
            var m = FrameAt(flipped, 1.0, 640);
            string mirroredSeen = $"{HueAt(m, 0.25, 0.25)} {HueAt(m, 0.75, 0.25)} / {HueAt(m, 0.25, 0.75)} {HueAt(m, 0.75, 0.75)}";
            if (mirroredSeen != "yellow green / magenta blue") throw new Exception("mirrored: " + mirroredSeen);
            return $"{seen}; without the layer black above; mirrored {mirroredSeen}; rendered in {ms} ms";
        });

        Check("layers: the player's preview filter draws the same picture as the file - and the player takes it", () =>
        {
            var (p, layer, src) = StreamEdit(dir);
            var clip = p.Clips[0];
            string graph = EditGraph.Preview(p, clip, 360, 640, 0);
            string png = Path.Combine(dir, "layers-preview.png");
            if (File.Exists(png)) File.Delete(png);
            RunFfmpeg($"-y -ss 1 -i \"{src}\" -vf \"{graph.Replace("\n", "")}\" -frames:v 1 \"{png}\"");
            var shot = ImageIO.LoadFull(png) ?? throw new Exception("no picture from the preview filter");
            if (shot.PixelWidth != 360 || shot.PixelHeight != 640) throw new Exception($"preview picture {shot.PixelWidth}x{shot.PixelHeight}");
            string seen = $"{HueAt(shot, 0.25, 0.25)} {HueAt(shot, 0.75, 0.25)} / {HueAt(shot, 0.25, 0.75)} {HueAt(shot, 0.75, 0.75)}";
            if (seen != "green yellow / blue magenta") throw new Exception("preview: " + seen);
            // a layer that is only there for a while switches itself on and off by the player's clock
            layer.Start = 0.5;
            layer.End = 1.5;
            string timed = EditGraph.Preview(p, clip, 360, 640, 0);
            if (!timed.Contains("enable='between(t,0.5,1.499)'")) throw new Exception("no on/off times in: " + timed.Replace("\n", " "));
            // a phone video stored on its side is stood up by the filter itself
            if (!EditGraph.Preview(p, clip, 360, 640, 90).StartsWith("format=yuv420p,transpose=clock[up]")) throw new Exception("a turned video is not stood up");
            string player = MpvComposite(src, graph, 360, 640);
            // the blurred background (a layer that does not cover its part of the canvas) goes through the player as well
            layer.Start = 0;
            layer.End = 2;
            p.Canvas.Background = CanvasBackground.Blur;
            layer.FH = 0.3;
            p.Changed();
            string blurred = EditGraph.Preview(p, clip, 360, 640, 0);
            // (the player's own Gaussian blur crashes on the small copy the background is blurred from - a box blur there)
            if (!blurred.Contains("boxblur=4:3") || blurred.Contains("gblur")) throw new Exception("the preview's blurred background: " + blurred.Replace("\n", " "));
            MpvComposite(src, blurred, 360, 640);
            return $"{seen} at 360x640; {player}; blurred background too";
        });

        Check("edit: a picture put on the video is in the file - where it was put, at its size, for its time, mirrored when asked", () =>
        {
            // 200x100: the left half red, the right half white
            var px = new PixelBuffer(200, 100);
            for (int y = 0; y < 100; y++)
                for (int x = 0; x < 200; x++)
                {
                    int i = (y * 200 + x) * 4;
                    px.Data[i] = px.Data[i + 1] = (byte)(x < 100 ? 0 : 255);
                    px.Data[i + 2] = 255;
                    px.Data[i + 3] = 255;
                }
            string png = Path.Combine(dir, "sticker.png");
            File.WriteAllBytes(png, ImageIO.EncodePng(px.ToBitmap()));
            if (EditImages.Size(png) is not (200, 100)) throw new Exception("the picture's size was not read");
            if (EditImages.Size(mp4) != null) throw new Exception("a video passed for a picture");
            var clip = ClipProbe.ProbeAsync(mp4).GetAwaiter().GetResult()!;
            var p = new EditProject(clip);
            p.Split(3);
            p.Delete(1); // 3 s are enough
            // a quarter of the frame's height: 180x360 px at 720p, its middle at a quarter of the width
            var im = new ImageOverlay { Path = png, Width = 200, Height = 100, Start = 1, End = 2.5, X = 0.25, Y = 0.5, Size = 0.25 };
            p.Overlays.Add(im);
            p.Changed();
            if (EditExport.CanCopy(p, null, false)) throw new Exception("an edit with a picture would be copied without it");
            string Run(string name)
            {
                var output = Path.Combine(dir, name);
                if (File.Exists(output)) File.Delete(output);
                var (ok, err) = Wait(EditExport.SaveAsync(p, output, null, true, null, CancellationToken.None), 120);
                if (!ok) throw new Exception(err);
                return output;
            }
            // "video" = the pixel is the source video's own; else what the picture put there
            var plainVideo = PixelBuffer.FromBitmap(FrameAt(mp4, 1.8, 360));
            string Tone(BitmapSource f, double fx, double fy)
            {
                var pb = PixelBuffer.FromBitmap(f);
                int x = (int)(pb.Width * fx), y = (int)(pb.Height * fy);
                var c = pb.GetPixel(x, y);
                var v = plainVideo.GetPixel(Math.Min(x, plainVideo.Width - 1), Math.Min(y, plainVideo.Height - 1));
                if (Math.Abs(c.R - v.R) < 36 && Math.Abs(c.G - v.G) < 36 && Math.Abs(c.B - v.B) < 36) return "video";
                return c.R > 200 && c.G < 70 && c.B < 70 ? "red" : c.R > 215 && c.G > 215 && c.B > 215 ? "white" : $"?({c.R},{c.G},{c.B})";
            }
            var file = Run("picture-out.mp4");
            var on = FrameAt(file, 1.8, 360);
            // the picture spans 0.25 ± 0.14 of the width and 0.5 ± 0.125 of the height
            string seen = $"{Tone(on, 0.18, 0.5)} {Tone(on, 0.32, 0.5)}";
            if (seen != "red white") throw new Exception("the picture on the video: " + seen);
            if (Tone(on, 0.25, 0.3) != "video" || Tone(on, 0.45, 0.5) != "video") throw new Exception($"the picture is bigger than it was made ({Tone(on, 0.25, 0.3)} above it, {Tone(on, 0.45, 0.5)} beside it)");
            double before = FrameDiff(FrameAt(file, 0.5, 360), FrameAt(mp4, 0.5, 360)), after = FrameDiff(FrameAt(file, 2.8, 360), FrameAt(mp4, 2.8, 360));
            if (before > 4 || after > 4) throw new Exception($"the picture is there outside its time (differences {before:0.0} / {after:0.0})");
            im.Flip = true;
            var mirrored = FrameAt(Run("picture-out-mirrored.mp4"), 1.8, 360);
            string seenMirrored = $"{Tone(mirrored, 0.18, 0.5)} {Tone(mirrored, 0.32, 0.5)}";
            if (seenMirrored != "white red") throw new Exception("mirrored: " + seenMirrored);
            Save(on, Path.Combine(dir, "picture-out.png"));
            return $"{seen} at 1.8 s, plain video at 0.5 and 2.8 s, mirrored {seenMirrored}";
        });

        Check("captions: a selected part of the text takes its own colour and keeps it while the text around it changes", () =>
        {
            var red = Color.FromRgb(255, 0, 0);
            var t = new TextOverlay { Text = "to jest test", Size = 0.05 };
            string Coloured() => string.Concat(t.Spans.Select(s => $"[{t.Text.Substring(s.Start, s.Length)}]"));
            void Type(string text, string want)
            {
                t.Spans = ColorSpans.Rebase(t.Spans, t.Text, text);
                t.Text = text;
                if (Coloured() != want) throw new Exception($"after \"{text}\": {Coloured()}, expected {want}");
            }
            t.Spans = ColorSpans.Paint(t.Spans, 3, 4, red);
            if (Coloured() != "[jest]") throw new Exception(Coloured());
            Type("no to jest test", "[jest]");      // typed before it
            Type("no to jeest test", "[jeest]");    // typed into it
            Type("no to jeest! test", "[jeest]");   // typed right after it: plain
            Type("no to xjeest! test", "[jeest]");  // typed right before it: plain
            Type("no to xjeest! test 😂", "[jeest]"); // an emoji put at the end
            Type("no to x! test 😂", "");            // the word deleted
            t.Text = "aaa bbb ccc";
            t.Spans = ColorSpans.Paint(ColorSpans.Paint(Array.Empty<ColorSpan>(), 0, 7, red), 4, 3, Colors.Blue);
            if (Coloured() != "[aaa ][bbb]") throw new Exception("painted over: " + Coloured());
            // drawn: both colours are in the picture, and colouring a word moves no letter
            var cap = new TextOverlay { Text = "RED WHITE", Size = 0.08, Style = CaptionStyle.None, Color = Colors.White };
            var plain = Captions.Arrange(cap, 1280, 720).Bounds;
            cap.Spans = ColorSpans.Paint(cap.Spans, 0, 3, red);
            var tinted = Captions.Arrange(cap, 1280, 720).Bounds;
            if (Math.Abs(plain.Width - tinted.Width) > plain.Width * 0.02) throw new Exception($"colouring a word changed the caption's width: {plain.Width:0.0} -> {tinted.Width:0.0}");
            var pb = PixelBuffer.FromBitmap(Captions.Render(cap, 1280, 720, out _));
            int reds = 0, whites = 0, redsRight = 0;
            for (int y = 0; y < pb.Height; y++)
                for (int x = 0; x < pb.Width; x++)
                {
                    var c = pb.GetPixel(x, y);
                    if (c.A < 230) continue;
                    if (c.R > 230 && c.G < 40 && c.B < 40) { reds++; if (x > pb.Width / 2) redsRight++; }
                    else if (c.R > 230 && c.G > 230 && c.B > 230) whites++;
                }
            if (reds < 200 || whites < 200 || redsRight > 0) throw new Exception($"{reds} red and {whites} white pixels, {redsRight} red ones in the white word");
            // the caption tool: a part selected - that part; nothing or everything selected - the whole caption
            var cp = new CaptionPanel { Width = 760 };
            cp.Measure(new Size(760, 200));
            cp.Arrange(new Rect(0, 0, 760, cp.DesiredSize.Height));
            cp.Show(cap);
            (int Start, int Length) got = (-1, -1);
            cp.ColorChosen += (_, s, l, _) => got = (s, l);
            cp.TestColor(red, 4, 5);
            if (got != (4, 5)) throw new Exception($"a selected word reported as {got}");
            cp.TestColor(red, 2, 0);
            if (got != (0, 0)) throw new Exception($"no selection reported as {got}");
            cp.TestColor(red, 0, cap.Text.Length);
            if (got != (0, 0)) throw new Exception($"everything selected reported as {got}");
            return $"{reds} red + {whites} white pixels; typing before/after leaves it, typing inside grows it";
        });

        Check("captions: white, black and a wheel with every colour - the caption follows the mouse over the palette, one step to undo, colours used lately are kept", () =>
        {
            // the field: hue across, white at the top, the full colour in the middle, black at the bottom, greys in the strip
            static string Rgb(Color c) => $"{c.R},{c.G},{c.B}";
            if (Rgb(ColorField.SpectrumAt(0, 0.5)) != "255,0,0") throw new Exception("left middle of the spectrum is not red: " + Rgb(ColorField.SpectrumAt(0, 0.5)));
            if (Rgb(ColorField.SpectrumAt(1 / 3.0, 0.5)) != "0,255,0") throw new Exception("a third across is not green: " + Rgb(ColorField.SpectrumAt(1 / 3.0, 0.5)));
            if (Rgb(ColorField.SpectrumAt(2 / 3.0, 0.5)) != "0,0,255") throw new Exception("two thirds across is not blue: " + Rgb(ColorField.SpectrumAt(2 / 3.0, 0.5)));
            if (Rgb(ColorField.SpectrumAt(0.4, 0)) != "255,255,255" || Rgb(ColorField.SpectrumAt(0.4, 1)) != "0,0,0") throw new Exception("the top is not white or the bottom not black");
            if (Rgb(ColorField.GreyAt(0)) != "255,255,255" || Rgb(ColorField.GreyAt(1)) != "0,0,0" || ColorField.GreyAt(0.5).R is < 126 or > 129) throw new Exception("the strip of greys");
            foreach (var (x, y) in new[] { (0.1, 0.2), (0.55, 0.5), (0.8, 0.85) })
            {
                var c = ColorField.SpectrumAt(x, y);
                var at = ColorField.Find(c) ?? throw new Exception($"a colour of the field is not found in it ({Rgb(c)})");
                if (Math.Abs(at.X - x) > 0.01 || Math.Abs(at.Y - y) > 0.01) throw new Exception($"{Rgb(c)} is at {x},{y} and was found at {at.X:0.000},{at.Y:0.000}");
            }
            // the palette as it is laid out: press, drag, let go - the colour under the mouse all the time, the last one chosen
            // (the colours used lately go into a list of the test's own - not into anybody's settings)
            var kept = new List<string>();
            ColorPickerPanel.StoreOverride = kept;
            try
            {
            var panel = new ColorPickerPanel();
            panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            panel.Arrange(new Rect(panel.DesiredSize));
            panel.UpdateLayout();
            var field = panel.Field;
            if (field.ActualWidth < 200 || field.ActualHeight < 100) throw new Exception($"the colour field is {field.ActualWidth:0}x{field.ActualHeight:0}");
            var seen = new List<(Color C, bool Final)>();
            panel.Picked += (c, final) => seen.Add((c, final));
            var red = field.PointOf(Color.FromRgb(255, 0, 0)) ?? throw new Exception("no place for red");
            var blue = field.PointOf(Color.FromRgb(0, 0, 255)) ?? throw new Exception("no place for blue");
            field.PressAt(red);
            field.MoveTo(new Point((red.X + blue.X) / 2, red.Y));
            field.MoveTo(blue);
            field.ReleaseAt(blue);
            if (seen.Count != 4 || seen.Take(3).Any(x => x.Final) || !seen[3].Final) throw new Exception($"{seen.Count} reports, final ones: {seen.Count(x => x.Final)}");
            static bool Near(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) < 24;
            if (!Near(seen[0].C, Color.FromRgb(255, 0, 0)) || !Near(seen[3].C, Color.FromRgb(0, 0, 255))) throw new Exception($"pressed on red and let go on blue: {Rgb(seen[0].C)} … {Rgb(seen[3].C)}");
            // colours used lately: the one the palette was left on when it went away - not the ones passed or tried on
            // the way, and not white or black, which have their own dots; newest first, each once, eight at most
            var green = field.PointOf(Color.FromRgb(0, 255, 0)) ?? throw new Exception("no place for green");
            field.PressAt(green);
            field.ReleaseAt(green);
            if (ColorPickerPanel.Recent().Count != 0) throw new Exception("a colour is kept as used while the palette is still open");
            panel.Close();
            var recent = ColorPickerPanel.Recent();
            if (recent.Count != 1 || recent[0] != seen[^1].C || !Near(recent[0], Color.FromRgb(0, 255, 0))) throw new Exception($"after trying blue and leaving on green the recent colours are: {string.Join(" ", recent.Select(Rgb))}");
            panel.Close();
            panel.Open(recent[0]);
            field.PressAt(new Point(4, 0));
            field.ReleaseAt(new Point(4, 0));
            panel.Close();
            if (seen[^1].C != Colors.White || ColorPickerPanel.Recent().Count != 1) throw new Exception($"white from the strip of greys: {Rgb(seen[^1].C)}, kept {ColorPickerPanel.Recent().Count}");
            kept.Clear();
            for (int i = 0; i < 10; i++) ColorPickerPanel.Remember(Color.FromRgb((byte)(i * 20), 10, 10));
            ColorPickerPanel.Remember(Color.FromRgb(100, 10, 10));
            recent = ColorPickerPanel.Recent();
            if (recent.Count != ColorPickerPanel.MaxRecent || Rgb(recent[0]) != "100,10,10" || recent.Count(c => Rgb(c) == "100,10,10") != 1) throw new Exception("recent colours: " + string.Join(" ", recent.Select(Rgb)));
            if (kept.Count != ColorPickerPanel.MaxRecent || kept[0] != "#640A0A") throw new Exception("the recent colours as they are stored: " + string.Join(" ", kept));

            // the caption tool: three dots (white, black, the wheel); a colour of your own shows in the wheel
            var cap = new TextOverlay { Text = "RED WHITE", Size = 0.08, Style = CaptionStyle.None, Color = Colors.White, Start = 0, End = 5 };
            var cp = new CaptionPanel { Width = 760 };
            cp.Measure(new Size(760, 200));
            cp.Arrange(new Rect(0, 0, 760, cp.DesiredSize.Height));
            cp.Show(cap);
            if (cp.TestDots != 3) throw new Exception($"{cp.TestDots} colour dots");
            if (cp.TestOwnColorShown) throw new Exception("a white caption shows a colour of its own in the wheel");
            var got = new List<(Color C, int Start, int Length, bool Final)>();
            cp.ColorChosen += (c, s, l, f) => got.Add((c, s, l, f));
            cp.TestPaletteFor(0, 3);
            cp.TestPalettePick(Color.FromRgb(200, 30, 30), false);
            cp.TestPalettePick(Color.FromRgb(255, 0, 0), true);
            if (got.Count != 2 || got[0] != (Color.FromRgb(200, 30, 30), 0, 3, false) || got[1] != (Color.FromRgb(255, 0, 0), 0, 3, true)) throw new Exception("a palette pick for a selected word: " + string.Join(" / ", got));
            if (cp.TestOwnColorShown) throw new Exception("colouring a word marked the whole caption's colour");
            cp.TestPaletteFor(0, 0);
            cp.TestPalettePick(Color.FromRgb(0, 200, 90), true);
            if (got[^1] != (Color.FromRgb(0, 200, 90), 0, 0, true) || !cp.TestOwnColorShown) throw new Exception("a palette pick for the whole caption");
            // where the palette opens: first under the dots (over the time line - the picture with the caption stays in
            // sight), 6 px from them, and only without room there above them; centred on the dots (its 14 px margin is
            // the room of its shadow)
            double px = VisualTreeHelper.GetDpi(cp).DpiScaleY;
            var places = cp.TestPalettePlaces(new Size(326, 260), new Size(84, 26));
            if (places.Length != 2 || places.Any(at => Math.Abs(at.X + 121) > 0.01) || Math.Abs(places[0].Y - (26 - 8 * px)) > 0.01 || Math.Abs(places[1].Y - (-260 + 8 * px)) > 0.01)
                throw new Exception("the palette's places: " + string.Join(" / ", places.Select(at => $"{at.X:0.#},{at.Y:0.#}")));

            // in the editor: the caption follows every colour on the way, and the whole pick is one step back
            var clip = new EditClip { Path = "sample.mp4", Duration = 5, Width = 1280, Height = 720, Fps = 30 };
            var p = new EditProject(clip);
            p.Overlays.Add(cap);
            var vid = new VideoEditor();
            vid.TestStatic(p, cap, false, 1);
            vid.TestPalette(0, 3, Color.FromRgb(10, 200, 10), false);
            if (cap.Spans.Count != 1 || cap.Spans[0].Color != Color.FromRgb(10, 200, 10)) throw new Exception("the caption does not follow the mouse over the palette");
            vid.TestPalette(0, 3, Color.FromRgb(255, 0, 0), false);
            vid.TestPalette(0, 3, Color.FromRgb(255, 0, 0), true);
            if (cap.Spans.Count != 1 || cap.Spans[0].Color != Color.FromRgb(255, 0, 0) || cap.Spans[0].Length != 3 || cap.Color != Colors.White) throw new Exception("the chosen colour is not on the selected word alone");
            // the palette opens on the colour of what is selected: the red word's red, the rest's white
            cp.Show(cap);
            cp.TestPaletteFor(0, 3);
            if (cp.TestPaletteShows != Color.FromRgb(255, 0, 0)) throw new Exception($"the palette opened for the red word shows {cp.TestPaletteShows}");
            cp.TestPaletteFor(4, 5);
            if (cp.TestPaletteShows != Colors.White) throw new Exception($"the palette opened for the white word shows {cp.TestPaletteShows}");
            // the colour it already has, once more: nothing to undo for it - one step back still takes the red away
            vid.TestPalette(0, 3, Color.FromRgb(255, 0, 0), true);
            vid.TestUndo();
            var undone = vid.Project.Overlays.OfType<TextOverlay>().Single();
            if (undone.Spans.Count != 0) throw new Exception("one step back did not take the whole pick away");
            return $"red → blue in 4 reports, the last one chosen; only the colour the palette is left on is kept, {ColorPickerPanel.MaxRecent} at most; a pick is one undo step";
            }
            finally { ColorPickerPanel.StoreOverride = null; }
        });

        Check("captions: a font file of your own is taken in and draws the caption", () =>
        {
            string fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            string? file = new[] { "impact.ttf", "georgiab.ttf", "timesbd.ttf", "arialbd.ttf", "cour.ttf" }.Select(n => Path.Combine(fonts, n)).FirstOrDefault(File.Exists);
            if (file == null) throw new Exception("no font file on this PC to try with");
            string folder = Path.Combine(dir, "fonts");
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            FontBook.FolderOverride = folder;
            FontBook.Reset();
            try
            {
                if (FontBook.Imported.Count != 0) throw new Exception("fonts in an empty folder");
                var e = FontBook.Import(file) ?? throw new Exception("the font was not taken in");
                if (!File.Exists(Path.Combine(folder, e.Id))) throw new Exception("no copy of the font in the app's folder");
                if (FontBook.Import(file)?.Id != e.Id || FontBook.Imported.Count != 1) throw new Exception("the same file a second time made a second font");
                string junk = Path.Combine(dir, "not-a-font.ttf");
                File.WriteAllText(junk, "this is not a font");
                if (FontBook.Import(junk) != null || FontBook.Imported.Count != 1) throw new Exception("a file that is not a font was taken in");
                var plain = new TextOverlay { Text = "Hamburgefonstiv 123", Size = 0.06, Style = CaptionStyle.None };
                var own = new TextOverlay { Text = plain.Text, Size = plain.Size, Style = plain.Style, Font = e.Id };
                double a = Captions.Arrange(plain, 1280, 720).Bounds.Width, b = Captions.Arrange(own, 1280, 720).Bounds.Width;
                if (Math.Abs(a - b) < 2) throw new Exception($"the caption is as wide with {e.Name} as with TikTok Sans ({a:0.0} px) - the font is not used");
                if (Captions.LookKey(plain) == Captions.LookKey(own)) throw new Exception("a caption's look does not tell its font");
                var pic = Captions.Render(own, 1280, 720, out _);
                if (pic.PixelWidth < 100) throw new Exception("nothing drawn");
                Save(pic, Path.Combine(dir, "caption-own-font.png"));
                // a caption whose font file is gone falls back to TikTok Sans instead of failing
                var lost = new TextOverlay { Text = plain.Text, Size = plain.Size, Style = plain.Style, Font = "gone.ttf" };
                Near(Captions.Arrange(lost, 1280, 720).Bounds.Width, a, "a caption with a missing font", 0.5);
                var cp = new CaptionPanel { Width = 760 };
                string? picked = "-";
                cp.FontChosen += f => picked = f;
                cp.TestFont(e.Id);
                if (picked != e.Id) throw new Exception($"the caption tool reported {picked}");
                cp.TestFont(null);
                if (picked != null) throw new Exception("back to TikTok Sans was not reported");
                return $"{e.Name} ({e.Id}): the caption is {b:0} px wide instead of {a:0}";
            }
            finally
            {
                FontBook.FolderOverride = null;
                FontBook.Reset();
            }
        });
    }

    /// <summary>
    /// The player itself with the layer filter: it must take the filter while a file is open and hand on pictures of
    /// the filter's size. No window and no sound.
    /// </summary>
    private static unsafe string MpvComposite(string file, string graph, int w, int h)
    {
        if (!MpvNative.TryLoad(out var err)) throw new Exception(err);
        var ctx = MpvNative.mpv_create();
        void Opt(string n, string v)
        {
            var nb = Encoding.UTF8.GetBytes(n + "\0");
            var vb = Encoding.UTF8.GetBytes(v + "\0");
            fixed (byte* a = nb) fixed (byte* b = vb) MpvNative.mpv_set_option_string(ctx, a, b);
        }
        Opt("vo", "null");
        Opt("ao", "null");
        Opt("idle", "yes");
        Opt("keep-open", "yes");
        Opt("pause", "yes");
        Opt("hwdec", "auto-safe");
        if (MpvNative.mpv_initialize(ctx) < 0) throw new Exception("init failed");
        try
        {
            int Set(string n, string v)
            {
                var nb = Encoding.UTF8.GetBytes(n + "\0");
                var vb = Encoding.UTF8.GetBytes(v + "\0");
                fixed (byte* a = nb) fixed (byte* b = vb) return MpvNative.mpv_set_property_string(ctx, a, b);
            }
            long Num(string n)
            {
                long v = -1;
                var nb = Encoding.UTF8.GetBytes(n + "\0");
                fixed (byte* a = nb) MpvNative.mpv_get_property(ctx, a, MpvFormat.Int64, &v);
                return v;
            }
            bool WaitFor(MpvEventId id, int ms)
            {
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < ms)
                {
                    var ev = MpvNative.mpv_wait_event(ctx, 0.25);
                    if (ev->EventId == id) return true;
                    if (ev->EventId == MpvEventId.EndFile) throw new Exception("the file ended");
                }
                return false;
            }
            var args = new[] { "loadfile", file };
            var ptrs = args.Select(Marshal.StringToCoTaskMemUTF8).Append(IntPtr.Zero).ToArray();
            fixed (IntPtr* p = ptrs) MpvNative.mpv_command(ctx, p);
            foreach (var q in ptrs) if (q != IntPtr.Zero) Marshal.FreeCoTaskMem(q);
            if (!WaitFor(MpvEventId.FileLoaded, 8000)) throw new Exception("the file did not load");
            if (!WaitFor(MpvEventId.PlaybackRestart, 8000)) throw new Exception("no first picture");
            long w0 = Num("video-out-params/w"), h0 = Num("video-out-params/h");
            // exactly what MpvPlayer.SetComposite does
            if (Set("hwdec", "auto-copy-safe") < 0 && Set("hwdec", "auto-copy") < 0) throw new Exception("the player can't hand frames over in memory");
            Set("video-rotate", "no");
            var clock = Stopwatch.StartNew();
            int r = Set("vf", $"lavfi=graph=%{Encoding.UTF8.GetByteCount(graph)}%{graph}");
            if (r < 0) throw new Exception($"the player refused the filter ({r})");
            // paused: the picture with the filter comes after the player has refreshed its frame, and it says so
            bool told = WaitFor(MpvEventId.PlaybackRestart, 4000);
            long ms = clock.ElapsedMilliseconds;
            var sw2 = Stopwatch.StartNew();
            while (sw2.ElapsedMilliseconds < 3000 && (Num("video-out-params/w") != w || Num("video-out-params/h") != h)) MpvNative.mpv_wait_event(ctx, 0.05);
            long w1 = Num("video-out-params/w"), h1 = Num("video-out-params/h");
            if (w1 != w || h1 != h) throw new Exception($"the player's picture is {w1}x{h1}, the filter makes {w}x{h} (before: {w0}x{h0})");
            if (!told) throw new Exception("the paused player did not say when the filtered picture was there");
            // and without it the plain video again
            if (Set("vf", "") < 0) throw new Exception("the filter can't be taken away");
            sw2.Restart();
            while (sw2.ElapsedMilliseconds < 3000 && Num("video-out-params/w") != w0) MpvNative.mpv_wait_event(ctx, 0.05);
            if (Num("video-out-params/w") != w0) throw new Exception("the plain video did not come back");
            return $"the paused player shows {w1}x{h1} (was {w0}x{h0}) {ms} ms after the filter is set, and says so";
        }
        finally { MpvNative.mpv_terminate_destroy(ctx); }
    }

    private static string EditorLeaving(string dir, string film)
    {
        var s = App.Instance!.Settings;
        bool wasMuted = s.PlayerMuted;
        s.PlayerMuted = true;
        string own = Path.Combine(dir, "leaving");
        if (Directory.Exists(own)) Directory.Delete(own, true);
        Directory.CreateDirectory(own);
        string source = Path.Combine(own, "film.mp4");
        // long enough for a save that can be stopped half-way
        RunFfmpeg($"-y -stream_loop 11 -i \"{film}\" -c copy \"{source}\"");
        var asked = new List<string>();
        bool answer = false;
        AlertWindow.TestAnswer = title => { asked.Add(title); return answer; };
        var pw = new PlayerWindow();
        try
        {
            var ed = pw.Editor;
            pw.OpenFile(source, edit: true);
            Pump(TimeSpan.FromSeconds(15), () => ed.IsActive && ed.ActualHeight > 50);
            if (!ed.IsActive) throw new Exception("the editor did not open");
            Pump(TimeSpan.FromMilliseconds(500), () => false);
            ed.TestAddText("Test");
            ed.TestDone();
            ed.TestFormat(CanvasFormat.Vertical);
            ed.TestDone();

            // quitting LinearFrame (or an update being installed): "no, keep it" keeps it
            if (App.Instance.CloseWork()) throw new Exception("unsaved work was closed although the answer was no");
            if (!pw.IsVisible || !ed.IsActive || ed.TestUndoSteps == 0) throw new Exception("the edit is gone");
            if (asked.Count != 1 || asked[0] != L.T("Edit.Discard")) throw new Exception("asked: " + string.Join(" / ", asked));

            // closing the window while the film is being written: "no" lets it go on, "yes" stops it - the edit stays open
            var saving = ed.TestSave();
            Pump(TimeSpan.FromSeconds(10), () => Directory.GetFiles(own).Length > 1 || saving.IsCompleted);
            if (saving.IsCompleted) throw new Exception("the film was saved too quickly for this check");
            asked.Clear();
            pw.Close();
            if (!pw.IsVisible || !ed.TestSaving || asked.Count != 1 || asked[0] != L.T("Edit.StopSave")) throw new Exception($"closing while saving: asked {string.Join(" / ", asked)}, still saving {ed.TestSaving}");
            Pump(TimeSpan.FromMilliseconds(200), () => false);
            if (!ed.TestSaving) throw new Exception("the save ended although the answer was no");
            answer = true;
            var clock = Stopwatch.StartNew();
            pw.Close();
            Pump(TimeSpan.FromSeconds(8), () => saving.IsCompleted && Directory.GetFiles(own).Length == 1);
            long stopped = clock.ElapsedMilliseconds;
            if (!saving.IsCompleted || ed.TestSaving) throw new Exception("the save was not stopped");
            if (Directory.GetFiles(own).Length != 1) throw new Exception("left behind: " + string.Join(", ", Directory.GetFiles(own).Select(Path.GetFileName)));
            if (!pw.IsVisible || !ed.IsActive || ed.TestUndoSteps == 0) throw new Exception("stopping the save closed the edit");

            // and once more to the end, to be sure that a stopped save leaves everything working
            string? finished = null;
            ed.Finished += (file, _) => finished = file;
            asked.Clear();
            var again = ed.TestSave();
            Pump(TimeSpan.FromSeconds(100), () => again.IsCompleted);
            if (!again.IsCompleted || finished == null || !File.Exists(finished)) throw new Exception("the second save did not finish");
            double length = ProbeDuration(finished);
            if (Math.Abs(length - 120) > 1) throw new Exception($"the saved film is {length:0.0} s long");
            Pump(TimeSpan.FromMilliseconds(500), () => false);
            if (!App.Instance.CloseWork()) throw new Exception("nothing unsaved and still not closed");
            return $"asked before throwing an edit away; a save stopped after {stopped} ms without a trace, the next one went through ({length:0} s of film)";
        }
        finally
        {
            AlertWindow.TestAnswer = _ => true;
            if (pw.IsVisible) { if (pw.Editor.IsActive) pw.Editor.TestDiscard(); pw.Close(); }
            AlertWindow.TestAnswer = null;
            s.PlayerMuted = wasMuted;
            s.Save();
        }
    }

    private static string EditorAgain(string first, string second)
    {
        var s = App.Instance!.Settings;
        bool wasMuted = s.PlayerMuted;
        s.PlayerMuted = true;
        var pw = new PlayerWindow();
        try
        {
            var ed = pw.Editor;
            var clock = Stopwatch.StartNew();
            pw.OpenFile(first, edit: true);
            Pump(TimeSpan.FromSeconds(15), () => ed.IsActive && ed.ActualHeight > 50 && ed.Timeline.HasThumbnails(ed.Project.Clips[0]) && ed.TestKeyframes != null);
            if (!ed.IsActive) throw new Exception("the editor did not open");
            var old = ed.Project.Clips[0];
            var keys = ed.TestKeyframes ?? throw new Exception("no keyframes read");
            if (!ed.Timeline.HasThumbnails(old)) throw new Exception("no film strip");
            long strip = clock.ElapsedMilliseconds;

            // a caption: pressed and let go with a hand that trembles, then really moved
            ed.TestAddText("Test");
            ed.TestDone();
            Pump(TimeSpan.FromMilliseconds(400), () => false);
            var canvas = ed.TestCanvas ?? throw new Exception("no layer over the picture");
            var text = ed.Project.Overlays.OfType<TextOverlay>().Single();
            var area = canvas.Canvas;
            var at = new Point(area.X + text.X * area.Width, area.Y + text.Y * area.Height);
            int steps = ed.TestUndoSteps;
            double x0 = text.X, y0 = text.Y;
            if (!canvas.PressAt(at)) throw new Exception("the caption does not take the mouse");
            canvas.MoveTo(new Point(at.X + 1, at.Y + 1));
            canvas.Release();
            if (ed.TestUndoSteps != steps || text.X != x0 || text.Y != y0) throw new Exception("a click on a caption counts as a change");
            if (!canvas.PressAt(at)) throw new Exception("the caption does not take the mouse again");
            canvas.MoveTo(new Point(at.X, at.Y + 30));
            canvas.MoveTo(new Point(at.X, at.Y + 45));
            canvas.Release();
            canvas.Release(); // (the mouse is lost a moment after the button came up)
            if (ed.TestUndoSteps != steps + 1 || !(text.Y > y0)) throw new Exception($"one drag, {ed.TestUndoSteps - steps} steps to undo, moved by {text.Y - y0:0.000}");
            while (ed.TestUndoSteps > 0) ed.TestUndo();

            // another film in the same window
            ed.TestDiscard();
            Pump(TimeSpan.FromSeconds(3), () => !ed.IsActive);
            bool clean = false, seen = false;
            pw.OpenFile(second, edit: true);
            Pump(TimeSpan.FromSeconds(15), () =>
            {
                if (!seen && ed.IsActive && ed.Project.Clips[0].Path == second)
                {
                    seen = true;
                    clean = !ed.Timeline.HasThumbnails(old) && !ReferenceEquals(ed.TestKeyframes, keys);
                }
                return seen && ed.Timeline.HasThumbnails(ed.Project.Clips[0]) && ed.TestKeyframes != null;
            });
            if (!seen) throw new Exception("the second film did not open in the editor");
            if (!clean) throw new Exception("the first film's pictures or keyframes were still there");
            if (ed.Timeline.HasThumbnails(old) || ReferenceEquals(ed.TestKeyframes, keys)) throw new Exception("the first film's pictures came back");
            ed.TestDiscard();
            Pump(TimeSpan.FromSeconds(3), () => !ed.IsActive);
            return $"editor, film strip and keyframes there after {strip} ms; a click is no change, a drag one step; the second film begins with nothing of the first";
        }
        finally
        {
            if (pw.Editor.IsActive) pw.Editor.TestDiscard();
            pw.Close();
            s.PlayerMuted = wasMuted;
            s.Save();
        }
    }

    private static string EditorLive(string dir, string mp4, string banner)
    {
        var s = App.Instance!.Settings;
        bool wasMuted = s.PlayerMuted;
        string? oldBanner = s.BannerPath;
        s.PlayerMuted = true;
        s.BannerPath = banner;
        var pw = new PlayerWindow();
        void Shot(string name)
        {
            Pump(TimeSpan.FromMilliseconds(450), () => false);
            Native.GetWindowRect(pw.Handle, out var wr);
            Save(ScreenCapturer.CaptureBitmap(new Int32Rect(wr.Left, wr.Top, wr.Width, wr.Height)), Path.Combine(dir, name));
        }
        try
        {
            pw.OpenFile(mp4, edit: true);
            Pump(TimeSpan.FromSeconds(12), () => pw.Editor.IsActive && pw.Editor.ActualHeight > 50);
            if (!pw.Editor.IsActive) throw new Exception("the editor did not open");
            var ed = pw.Editor;
            Pump(TimeSpan.FromMilliseconds(800), () => false);
            Shot("editor-live-1-open.png");
            ed.TestSeek(2);
            ed.TestSplit();
            ed.TestSeek(4);
            ed.TestSplit();
            ed.TestDeleteSegment(1);
            if (ed.Project.Segments.Count != 2) throw new Exception($"{ed.Project.Segments.Count} pieces after a cut");
            Near(ed.Project.EditedLength, 8, "after cutting 2-4 out");
            ed.TestSeek(1);
            var adding = ed.TestAddBanner();
            Pump(TimeSpan.FromSeconds(10), () => adding.IsCompleted);
            var bo = ed.Project.Overlays.OfType<BannerOverlay>().SingleOrDefault() ?? throw new Exception("no banner added");
            Shot("editor-live-2-banner.png");
            ed.TestAddText("Test 😂 LinearFrame");
            ed.TestSelect(ed.Project.Overlays.OfType<TextOverlay>().First());
            Shot("editor-live-3-caption.png");
            ed.TestDone();
            ed.TestOpenEmoji();
            Pump(TimeSpan.FromSeconds(30), () => ed.TestEmojiReady);
            Shot("editor-live-4-emoji.png");
            ed.TestPickEmoji("1f525");
            Pump(TimeSpan.FromSeconds(5), () => AppleEmoji.Image("1f525") != null);
            Shot("editor-live-5-emoji-added.png");
            ed.TestDone();
            ed.TestFormat(CanvasFormat.Vertical);
            Pump(TimeSpan.FromMilliseconds(600), () => false);
            Shot("editor-live-6-format.png");
            ed.TestDone();
            var p = ed.Project;
            var hold = p.Holds.Single();
            double hf = p.EToF(hold.E);
            var (b0, b1) = p.BannerSpan(bo);
            Near(b0, 1, "the banner starts at the playhead", 0.05);

            ed.TestSeek(0.5);
            ed.TogglePlay();
            var clock = Stopwatch.StartNew();
            double freezeSeen = -1, freezeLeft = -1;
            bool pausedInFreeze = false, shot = false;
            while (clock.Elapsed < TimeSpan.FromSeconds(14) && ed.IsPlaying)
            {
                Pump(TimeSpan.FromMilliseconds(20), () => false);
                if (ed.InFreeze && freezeSeen < 0) freezeSeen = clock.Elapsed.TotalSeconds;
                if (ed.InFreeze && pw.IsPaused) pausedInFreeze = true;
                if (ed.InFreeze && !shot && clock.Elapsed.TotalSeconds - freezeSeen > 1.0)
                {
                    shot = true;
                    Native.GetWindowRect(pw.Handle, out var wr);
                    Save(ScreenCapturer.CaptureBitmap(new Int32Rect(wr.Left, wr.Top, wr.Width, wr.Height)), Path.Combine(dir, "editor-live-7-freeze.png"));
                }
                if (freezeSeen >= 0 && freezeLeft < 0 && !ed.InFreeze) freezeLeft = clock.Elapsed.TotalSeconds;
                if (freezeLeft > 0 && clock.Elapsed.TotalSeconds - freezeLeft > 1) break;
            }
            if (ed.IsPlaying) ed.TogglePlay();
            if (freezeSeen < 0) throw new Exception("the preview never froze");
            if (!pausedInFreeze) throw new Exception("the video kept playing during the freeze");
            if (freezeLeft < 0) throw new Exception("the freeze never ended");
            double len = freezeLeft - freezeSeen;
            if (Math.Abs(len - hold.Length) > 0.3) throw new Exception($"freeze lasted {len:0.00}s, expected {hold.Length:0.00}s");
            double reachedAt = freezeSeen, expectedAt = hf - 0.5;
            Near(reachedAt, expectedAt, "freeze came at", 0.35);
            ed.TestDiscard();
            Pump(TimeSpan.FromSeconds(2), () => !pw.Editor.IsActive);
            if (pw.Editor.IsActive) throw new Exception("the editor did not close");
            return $"froze after {freezeSeen:0.00}s (expected {expectedAt:0.00}) for {len:0.00}s (expected {hold.Length:0.00}); panel {ed.ActualHeight:0} px";
        }
        finally
        {
            pw.Close();
            s.PlayerMuted = wasMuted;
            s.BannerPath = oldBanner;
            s.Save();
        }
    }

    private static string SongCovers(string dir, string mp3)
    {
        string front = Path.Combine(dir, "front.jpg"), back = Path.Combine(dir, "back.png");
        RunFfmpeg($"-y -f lavfi -i \"color=c=0x2060C0:s=900x900,format=yuvj444p\" -frames:v 1 -q:v 2 \"{front}\"");
        RunFfmpeg($"-y -f lavfi -i \"color=c=0xD04020:s=500x500\" -frames:v 1 \"{back}\"");
        const string art = "-map 0:a -map 1:v -c copy -metadata:s:v title=\"Ok\u0142adka\" -metadata:s:v comment=\"Cover (front)\"";
        var made = new List<(string File, string Args)>
        {
            ("cover-23.mp3", $"-y -i \"{mp3}\" -i \"{front}\" {art} -id3v2_version 3 -metadata title=\"Za\u017c\u00f3\u0142\u0107\""),
            ("cover-24.mp3", $"-y -i \"{mp3}\" -i \"{front}\" {art} -id3v2_version 4"),
            // the back cover first in the file, the front one after it
            ("cover-two.mp3", $"-y -i \"{mp3}\" -i \"{back}\" -i \"{front}\" -map 0:a -map 1:v -map 2:v -c copy -metadata:s:v:0 comment=\"Cover (back)\" -metadata:s:v:1 comment=\"Cover (front)\" -id3v2_version 3"),
            ("cover.m4a", $"-y -i \"{mp3}\" -i \"{front}\" -map 0:a -map 1:v -c:a aac -c:v copy -disposition:v attached_pic"),
            ("cover.flac", $"-y -i \"{mp3}\" -i \"{front}\" -map 0:a -map 1:v -c:a flac -c:v copy -disposition:v attached_pic"),
        };
        string bareMp3 = Path.Combine(dir, "bare.mp3"), bareM4a = Path.Combine(dir, "bare.m4a"), bareFlac = Path.Combine(dir, "bare.flac");
        foreach (var (file, args) in made) RunFfmpeg($"{args} \"{Path.Combine(dir, file)}\"");
        RunFfmpeg($"-y -i \"{mp3}\" -vn -metadata title=x \"{bareM4a}\"");
        RunFfmpeg($"-y -i \"{mp3}\" -vn -metadata title=x \"{bareFlac}\"");
        RunFfmpeg($"-y -i \"{mp3}\" -vn -c copy -metadata title=x \"{bareMp3}\"");
        var times = new List<double>();
        foreach (var (file, _) in made)
        {
            var sw = Stopwatch.StartNew();
            var (cover, sure) = SongCover.Read(Path.Combine(dir, file), 600);
            times.Add(sw.Elapsed.TotalMilliseconds);
            if (cover == null || !sure) throw new Exception($"{file}: no cover (sure: {sure})");
            if (cover.PixelWidth != 600 || cover.PixelHeight != 600 || !cover.IsFrozen) throw new Exception($"{file}: {cover.PixelWidth}x{cover.PixelHeight}");
            var c = PixelBuffer.FromBitmap(cover).GetPixel(300, 300);
            if (Math.Abs(c.R - 0x20) > 8 || Math.Abs(c.G - 0x60) > 8 || Math.Abs(c.B - 0xC0) > 8) throw new Exception($"{file}: colour {c}, not the front cover's");
        }
        foreach (var bare in new[] { bareMp3, bareM4a, bareFlac })
        {
            var (cover, sure) = SongCover.Read(bare, 600);
            if (cover != null || !sure) throw new Exception($"{Path.GetFileName(bare)} has no cover: got {(cover == null ? "none" : "one")}, sure {sure}");
        }
        // unusual or damaged: FFmpeg's turn, or nothing - never an error, never a wait
        var rnd = new Random(11);
        var clock = Stopwatch.StartNew();
        int still = 0, rounds = 0;
        string hurt = Path.Combine(dir, "hurt");
        foreach (var (file, _) in made)
        {
            var whole = File.ReadAllBytes(Path.Combine(dir, file));
            string copy = hurt + Path.GetExtension(file);
            int reach = Math.Min(whole.Length, 4096), tail = Math.Max(0, whole.Length - 30000);
            for (int i = 0; i < 60; i++, rounds++)
            {
                var b = (byte[])whole.Clone();
                for (int k = rnd.Next(1, 12); k > 0; k--) b[file.EndsWith(".m4a") && k % 2 == 0 ? rnd.Next(tail, b.Length) : rnd.Next(reach)] = (byte)rnd.Next(256);
                if (i % 5 == 0) Array.Resize(ref b, rnd.Next(1, b.Length));
                File.WriteAllBytes(copy, b);
                if (SongCover.Read(copy, 600).Cover != null) still++;
            }
        }
        if (clock.Elapsed.TotalSeconds > 60) throw new Exception($"damaged files took {clock.Elapsed.TotalSeconds:0} s");
        return $"5 covers in {times.Min():0.0}-{times.Max():0.0} ms, none in 3 songs without; {rounds} damaged files, {still} covers still found in them, no error";
    }

    private static string FilmStrip(string dir)
    {
        // the picture gets brighter by the second, so each says when it is from; 24 s with a keyframe every second, every 8 s
        string often = Path.Combine(dir, "strip-often.mp4"), rarely = Path.Combine(dir, "strip-rarely.mp4"), turned = Path.Combine(dir, "strip-turned.mp4");
        const string film = "-y -f lavfi -i \"nullsrc=s=640x360:r=30:d=24,format=gray,geq=lum='16+9*T',format=yuv420p\" -c:v libx264 -preset veryfast -bf 2 -sc_threshold 0";
        RunFfmpeg($"{film} -g 30 \"{often}\"");
        RunFfmpeg($"{film} -g 240 \"{rarely}\"");
        RunFfmpeg($"-y -display_rotation 90 -i \"{often}\" -c copy \"{turned}\"");
        var times = Enumerable.Range(0, 16).Select(i => 24 * (i + 0.5) / 16).ToArray();
        (double[] At, List<int> Exact, double Ms, string Size) Read(string file)
        {
            var at = Enumerable.Repeat(-1.0, times.Length).ToArray();
            string size = "";
            var sw = Stopwatch.StartNew();
            var exact = Ffmpeg.Strip(file, times, 50, 640, (i, bmp) =>
            {
                var px = PixelBuffer.FromBitmap(bmp).GetPixel(bmp.PixelWidth / 2, bmp.PixelHeight / 2);
                lock (at) { at[i] = (px.G - 16) / 9.0; size = $"{bmp.PixelWidth}x{bmp.PixelHeight}"; }
            }, CancellationToken.None).GetAwaiter().GetResult();
            return (at, exact, sw.Elapsed.TotalMilliseconds, size);
        }
        var a = Read(often);
        for (int i = 0; i < times.Length; i++)
            if (a.At[i] > times[i] + 0.4 || a.At[i] < times[i] - 1.4) throw new Exception($"a keyframe every second: picture {i} for {times[i]:0.00} s is from {a.At[i]:0.00} s");
        if (a.Exact.Count > 0) throw new Exception($"a keyframe every second: {a.Exact.Count} pictures to be made again");
        var b = Read(rarely);
        // keyframes at 0, 8 and 16 s: three pictures of their own, the other 13 look like the one before
        if (b.Exact.Count != 13 || b.Exact.Contains(0)) throw new Exception($"a keyframe every 8 s: to be made again: {string.Join(' ', b.Exact)}");
        // those thirteen out of one pass per stretch between two keyframes
        var late = Enumerable.Repeat(-1.0, times.Length).ToArray();
        foreach (var (first, count) in new[] { (1, 4), (6, 5), (12, 4) })
            Ffmpeg.Row(rarely, times[first], 1.5, count, 50, (i, bmp) =>
            {
                double at = (PixelBuffer.FromBitmap(bmp).GetPixel(bmp.PixelWidth / 2, bmp.PixelHeight / 2).G - 16) / 9.0;
                lock (late) late[first + i] = at;
            }, CancellationToken.None).GetAwaiter().GetResult();
        foreach (int i in new[] { 1, 2, 3, 4, 6, 7, 8, 9, 10, 12, 13, 14, 15 })
            if (Math.Abs(late[i] - times[i]) > 0.6) throw new Exception($"exact picture {i} for {times[i]:0.00} s is from {late[i]:0.00} s ({string.Join(' ', late.Select(x => x.ToString("0.0", CultureInfo.InvariantCulture)))})");
        var turnedPic = Read(turned);
        var single = Ffmpeg.Frame(turned, 5, 50, CancellationToken.None).GetAwaiter().GetResult() ?? throw new Exception("no frame");
        if (turnedPic.Size != $"{single.PixelWidth}x{single.PixelHeight}") throw new Exception($"a phone's upright film: {turnedPic.Size}, one frame alone {single.PixelWidth}x{single.PixelHeight}");
        // a file with no picture at all: everything is left to the exact way, nothing is thrown
        string sound = Path.Combine(dir, "test.mp3");
        if (Ffmpeg.Strip(sound, times, 50, 640, (_, _) => throw new Exception("a picture from a song"), CancellationToken.None).GetAwaiter().GetResult().Count != 16) throw new Exception("a song's film strip");
        return $"16 pictures in {a.Ms:0} ms ({a.Size}, upright {turnedPic.Size}); keyframes 8 s apart: 3 stay, 13 are made exact";
    }

    private static void RunFfmpeg(string args)
    {
        var psi = new ProcessStartInfo(Ffmpeg.Exe!, "-hide_banner -loglevel error " + args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new Exception(err);
    }

    private static string DecodeErrors(string file)
    {
        var psi = new ProcessStartInfo(Ffmpeg.Exe!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "-hide_banner", "-v", "error", "-i", file, "-f", "null", "-" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEnd().Trim();
        p.WaitForExit();
        return err;
    }

    private static double ProbeDuration(string file)
    {
        var probe = Path.Combine(Path.GetDirectoryName(Ffmpeg.Exe!)!, "ffprobe.exe");
        if (!File.Exists(probe)) probe = "ffprobe";
        var psi = new ProcessStartInfo(probe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "-v", "error", "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", file }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var s = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        return double.Parse(s, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The timeline asks for one seek at a time and waits for the player to say the picture is there
    /// (<see cref="ScrubSeeker"/>). That report must come for every seek, exact or to a key frame, also while paused.
    /// No window and no sound: mpv decodes into nothing.
    /// </summary>
    private static unsafe string MpvSeekLanding(string file)
    {
        if (!MpvNative.TryLoad(out var err)) throw new Exception(err);
        var ctx = MpvNative.mpv_create();
        void Opt(string n, string v)
        {
            var nb = Encoding.UTF8.GetBytes(n + "\0");
            var vb = Encoding.UTF8.GetBytes(v + "\0");
            fixed (byte* a = nb) fixed (byte* b = vb) MpvNative.mpv_set_option_string(ctx, a, b);
        }
        Opt("vo", "null");
        Opt("ao", "null");
        Opt("idle", "yes");
        Opt("keep-open", "yes");
        Opt("pause", "yes");
        Opt("hr-seek-framedrop", "yes");
        if (MpvNative.mpv_initialize(ctx) < 0) throw new Exception("init failed");
        try
        {
            void Cmd(bool wait, params string[] args)
            {
                var ptrs = args.Select(Marshal.StringToCoTaskMemUTF8).Append(IntPtr.Zero).ToArray();
                fixed (IntPtr* p = ptrs)
                {
                    if (wait) MpvNative.mpv_command(ctx, p);
                    else MpvNative.mpv_command_async(ctx, 0, p);
                }
                foreach (var q in ptrs) if (q != IntPtr.Zero) Marshal.FreeCoTaskMem(q);
            }
            bool WaitFor(MpvEventId id, int ms)
            {
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < ms)
                {
                    var ev = MpvNative.mpv_wait_event(ctx, 0.25);
                    if (ev->EventId == id) return true;
                    if (ev->EventId == MpvEventId.EndFile) throw new Exception("the file ended");
                }
                return false;
            }
            double Pos()
            {
                double v = -1;
                var n = Encoding.UTF8.GetBytes("time-pos\0");
                fixed (byte* p = n) MpvNative.mpv_get_property(ctx, p, MpvFormat.Double, &v);
                return v;
            }
            Cmd(true, "loadfile", file);
            if (!WaitFor(MpvEventId.FileLoaded, 8000)) throw new Exception("the file did not load");
            if (!WaitFor(MpvEventId.PlaybackRestart, 8000)) throw new Exception("the first picture was never reported");
            var exact = new List<double>();
            var key = new List<double>();
            var rnd = new Random(3);
            for (int i = 0; i < 24; i++)
            {
                double t = Math.Round(0.2 + rnd.NextDouble() * 9.3, 3);
                bool ex = i % 2 == 0;
                var sw = Stopwatch.StartNew();
                Cmd(false, "seek", t.ToString("0.###", CultureInfo.InvariantCulture), ex ? "absolute+exact" : "absolute+keyframes");
                if (!WaitFor(MpvEventId.PlaybackRestart, 4000)) throw new Exception($"seek {i + 1} ({(ex ? "exact" : "key frame")}) to {t:0.000} s was never reported");
                (ex ? exact : key).Add(sw.Elapsed.TotalMilliseconds);
                double at = Pos();
                // exact: the frame of that moment (30 a second); a key frame: one of the neighbours (one a second here)
                if (Math.Abs(at - t) > (ex ? 0.04 : 1.1)) throw new Exception($"seek {i + 1} ({(ex ? "exact" : "key frame")}) to {t:0.000} s ended at {at:0.000} s");
            }
            return $"12 exact seeks: {exact.Average():0} ms each (slowest {exact.Max():0}), 12 key-frame seeks: {key.Average():0} ms each (slowest {key.Max():0}) - every one reported";
        }
        finally { MpvNative.mpv_terminate_destroy(ctx); }
    }

    /// <summary>
    /// "Songs" and "films" that are really lists of addresses. Behind the addresses listens a small server of our own (on
    /// this computer only): with the options LinearFrame opens files with, nobody may call it - and mpv's own defaults
    /// have to call it, or the test would prove nothing.
    /// </summary>
    private static string References(string dir)
    {
        Directory.CreateDirectory(dir);
        using var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        server.Start();
        string at = $"http://127.0.0.1:{((System.Net.IPEndPoint)server.LocalEndpoint).Port}";
        int calls = 0;
        _ = Task.Run(async () =>
        {
            try { while (true) { using var c = await server.AcceptTcpClientAsync(); Interlocked.Increment(ref calls); } }
            catch { /* stopped */ }
        });
        var files = new (string Name, string Text)[]
        {
            ("list.mp3", $"#EXTM3U\n#EXTINF:10,Song\n{at}/a.mp3\n"),
            ("pls.mp3", $"[playlist]\nNumberOfEntries=1\nFile1={at}/b.mp3\n"),
            ("ref.mp4", $"[Reference]\nRef1={at}/c.mp4\n"),
            ("shortcut.mp4", $"[InternetShortcut]\nURL={at}/d.mp4\n"),
            ("edl.mp4", $"# mpv EDL v0\n{at}/e.mp4,0,5\n"),
            ("hls.mp4", $"#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:10\n#EXT-X-MEDIA-SEQUENCE:0\n#EXTINF:10,\n{at}/f.ts\n#EXT-X-ENDLIST\n"),
            ("dash.mp4", "<?xml version=\"1.0\"?>\n<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" profiles=\"urn:mpeg:dash:profile:isoff-on-demand:2011\" type=\"static\" mediaPresentationDuration=\"PT10S\">" +
                         $"<Period><AdaptationSet mimeType=\"video/mp4\"><Representation id=\"1\" bandwidth=\"1000\" width=\"64\" height=\"64\"><BaseURL>{at}/g.mp4</BaseURL><SegmentBase indexRange=\"0-99\"/></Representation></AdaptationSet></Period></MPD>\n"),
            ("concat.mp3", $"ffconcat version 1.0\noption safe 0\nfile '{at}/h.mp3'\n"),
            ("sheet.mp3", $"FILE \"{at}/i.mp3\" MP3\n  TRACK 01 AUDIO\n    INDEX 01 00:00:00\n"),
        };
        var followed = new List<string>();
        try
        {
            foreach (var (name, text) in files)
            {
                string file = Path.Combine(dir, name);
                File.WriteAllText(file, text);
                int before = calls;
                if (OpensHeadless(file, MpvPlayer.OpenOptions(file))) throw new Exception($"{name} was opened as if it were media");
                if (ClipProbe.ProbeAsync(file) is var probe && Wait(probe, 15) != null) throw new Exception($"{name}: the editor took it for a clip");
                Thread.Sleep(60);
                if (calls != before) throw new Exception($"{name}: the address inside was called");
                OpensHeadless(file, "access-references=yes");
                Thread.Sleep(60);
                if (calls != before) followed.Add(name);
            }
            // a list that says so by its name still plays as one
            string list = Path.Combine(dir, "radio.m3u");
            File.WriteAllText(list, files[0].Text);
            int asked = calls;
            OpensHeadless(list, MpvPlayer.OpenOptions(list));
            Thread.Sleep(60);
            if (calls == asked) throw new Exception("a real playlist (.m3u) is no longer followed");
        }
        finally { server.Stop(); }
        if (followed.Count < 4) throw new Exception($"mpv's defaults called only {followed.Count} of them ({string.Join(", ", followed)}) - this test proves too little");
        return $"{files.Length} files, none followed and none taken for media (mpv by itself calls the address in {followed.Count}: {string.Join(", ", followed)}); a .m3u still is";
    }

    /// <summary>Opens a file in an mpv without picture and sound. True when it loads as media.</summary>
    private static unsafe bool OpensHeadless(string file, string options)
    {
        if (!MpvNative.TryLoad(out var err)) throw new Exception(err);
        var ctx = MpvNative.mpv_create();
        try
        {
            foreach (var (n, v) in new[] { ("vo", "null"), ("ao", "null"), ("idle", "yes"), ("pause", "yes"), ("load-scripts", "no"), ("ytdl", "no"), ("network-timeout", "3") })
                fixed (byte* a = Encoding.UTF8.GetBytes(n + "\0")) fixed (byte* b = Encoding.UTF8.GetBytes(v + "\0")) MpvNative.mpv_set_option_string(ctx, a, b);
            if (MpvNative.mpv_initialize(ctx) < 0) throw new Exception("init failed");
            var ptrs = new[] { "loadfile", file, "replace", "-1", options }.Select(Marshal.StringToCoTaskMemUTF8).Append(IntPtr.Zero).ToArray();
            int r;
            fixed (IntPtr* p = ptrs) r = MpvNative.mpv_command(ctx, p);
            foreach (var q in ptrs) if (q != IntPtr.Zero) Marshal.FreeCoTaskMem(q);
            if (r < 0) throw new Exception($"mpv did not take the command ({r}): {options}");
            var sw = Stopwatch.StartNew();
            int ended = 0;
            while (sw.ElapsedMilliseconds < 8000)
            {
                var ev = MpvNative.mpv_wait_event(ctx, 0.25);
                if (ev->EventId == MpvEventId.FileLoaded) return true;
                // (a list first "ends" itself and goes on with its first entry)
                if (ev->EventId == MpvEventId.EndFile) { ended++; sw.Restart(); }
                if (ended > 0 && sw.ElapsedMilliseconds > (ended > 1 ? 50 : 700)) return false;
            }
            return false;
        }
        finally { MpvNative.mpv_terminate_destroy(ctx); }
    }

    private static unsafe string MpvHeadless(string file)
    {
        if (!MpvNative.TryLoad(out var err)) throw new Exception(err);
        ulong ver = MpvNative.mpv_client_api_version();
        var ctx = MpvNative.mpv_create();
        void Opt(string n, string v)
        {
            var nb = Encoding.UTF8.GetBytes(n + "\0");
            var vb = Encoding.UTF8.GetBytes(v + "\0");
            fixed (byte* a = nb) fixed (byte* b = vb) MpvNative.mpv_set_option_string(ctx, a, b);
        }
        Opt("vo", "null");
        Opt("ao", "null");
        Opt("idle", "yes");
        Opt("keep-open", "yes");
        Opt("pause", "yes");
        if (MpvNative.mpv_initialize(ctx) < 0) throw new Exception("init failed");
        try
        {
            var args = new[] { "loadfile", file };
            var ptrs = args.Select(Marshal.StringToCoTaskMemUTF8).Append(IntPtr.Zero).ToArray();
            fixed (IntPtr* p = ptrs) MpvNative.mpv_command(ctx, p);
            foreach (var q in ptrs) if (q != IntPtr.Zero) Marshal.FreeCoTaskMem(q);
            var sw = Stopwatch.StartNew();
            bool loaded = false;
            while (sw.ElapsedMilliseconds < 8000)
            {
                var ev = MpvNative.mpv_wait_event(ctx, 0.5);
                if (ev->EventId == MpvEventId.FileLoaded) { loaded = true; break; }
                if (ev->EventId == MpvEventId.EndFile) throw new Exception("end-file before load");
            }
            if (!loaded) throw new Exception("timeout");
            double dur;
            var name = Encoding.UTF8.GetBytes("duration\0");
            fixed (byte* n = name) MpvNative.mpv_get_property(ctx, n, MpvFormat.Double, &dur);
            IntPtr s;
            var tl = Encoding.UTF8.GetBytes("track-list\0");
            fixed (byte* n = tl) s = MpvNative.mpv_get_property_string(ctx, n);
            string tracks = Marshal.PtrToStringUTF8(s) ?? "";
            MpvNative.mpv_free(s);
            int vids = tracks.Split("\"type\":\"video\"").Length - 1, auds = tracks.Split("\"type\":\"audio\"").Length - 1;
            return $"api {ver >> 16}.{ver & 0xFFFF}, duration {dur:0.00}s, {vids} video / {auds} audio tracks";
        }
        finally { MpvNative.mpv_terminate_destroy(ctx); }
    }

    // ------------------------------------------------------------------ UI snapshots

    private static void RenderUi(string dir)
    {
        Directory.CreateDirectory(dir);
        void Snap(FrameworkElement el, int w, int h, string file, Brush bg)
        {
            el.Measure(new Size(w, h));
            el.Arrange(new Rect(0, 0, w, h));
            el.UpdateLayout();
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Render(el);
            rtb.Freeze();
            Save(rtb, Path.Combine(dir, file));
        }

        // the question box: over the (dimmed) video editor, over a light and a dark app window, and a one-button message
        foreach (var (title, text, action, cancel, icon, danger, dark, bg, file) in new (string, string, string, string?, string, bool, bool, Color, string)[]
                 {
                     (L.T("Edit.Discard"), L.T("Edit.DiscardText"), L.T("Common.Discard"), L.T("Common.Cancel"), "trash", true, true, Color.FromRgb(0x0C, 0x0C, 0x0D), "alert-video.png"),
                     (L.T("Edit.StopSave"), L.T("Edit.StopSaveText"), L.T("Edit.StopSaveYes"), L.T("Edit.StopSaveNo"), "film", true, true, Color.FromRgb(0x0C, 0x0C, 0x0D), "alert-stop.png"),
                     (L.T("Editor.Unsaved"), L.T("Editor.UnsavedText"), L.T("Common.Discard"), L.T("Common.Cancel"), "trash", true, false, Color.FromRgb(0xAC, 0xAC, 0xAF), "alert-light.png"),
                     (L.T("Editor.Unsaved"), L.T("Editor.UnsavedText"), L.T("Common.Discard"), L.T("Common.Cancel"), "trash", true, true, Color.FromRgb(0x10, 0x10, 0x11), "alert-dark.png"),
                     (L.T("Edit.SaveFailed"), "ffmpeg: Conversion failed (exit code 1)", L.T("Common.Ok"), null, "warning", false, true, Color.FromRgb(0x0C, 0x0C, 0x0D), "alert-message.png"),
                 })
        {
            var card = AlertWindow.Preview(title, text, action, cancel, icon, danger, dark);
            card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Snap(card, (int)Math.Ceiling(card.DesiredSize.Width), (int)Math.Ceiling(card.DesiredSize.Height), file, new SolidColorBrush(bg));
        }
        if (Environment.GetEnvironmentVariable("LF_RENDER_ONLY") == "alert") return;

        // main window pages
        var main = new MainWindow();
        var mainRoot = (FrameworkElement)main.Content;
        main.Content = null;
        Snap(mainRoot, 1000, 660, "main-screens.png", (Brush)Application.Current.FindResource("Brush.ContentBg"));
        main.Navigate("settings");
        Snap(mainRoot, 1000, 900, "main-settings.png", (Brush)Application.Current.FindResource("Brush.ContentBg"));
        main.Navigate("player");
        Snap(mainRoot, 1000, 660, "main-player.png", (Brush)Application.Current.FindResource("Brush.ContentBg"));
        main.Close();

        // editor with sample markup
        var ui = MakeFakeUi(720, 420);
        var doc = new MarkupDocument(ui.ToBitmap());
        double u = doc.BaseUnit * 1.8;
        doc.Items.Add(new LineAnnotation { A = new Point(120, 360), B = new Point(300, 200), Arrow = true, Width = u, Color = Color.FromRgb(0xFF, 0x3B, 0x30) });
        doc.Items.Add(new ShapeAnnotation { Rect = new Rect(290, 40, 190, 70), Kind = ShapeKind.Rect, Width = u * 0.7, Color = Color.FromRgb(0x34, 0xC7, 0x59) });
        doc.Items.Add(new CounterAnnotation { Center = new Point(500, 40), Number = 1, Width = u, Color = Color.FromRgb(0xFF, 0x3B, 0x30) });
        var ed = new EditorWindow(doc);
        ed.View.SetZoom(1.0);
        var edRoot = (FrameworkElement)ed.Content;
        ed.Content = null;
        Snap(edRoot, 1180, 640, "editor.png", (Brush)Application.Current.FindResource("Brush.CanvasBg"));
        ed.Close();

        // the picture editor with a caption chosen: the caption tool (the video editor's) floating over the picture
        {
            var capDoc = new MarkupDocument(ui.ToBitmap());
            var cap = new CaptionAnnotation { Center = new Point(360, 300), Text = "Kliknij tutaj 👆", Style = CaptionStyle.Fill, Color = Color.FromRgb(0xF2, 0xCD, 0x46), Size = 0.075, CanvasWidth = capDoc.Width, CanvasHeight = capDoc.Height };
            cap.WrapEm = Captions.WrapEmFor(cap.Size, capDoc.Width, capDoc.Height);
            capDoc.Items.Add(cap);
            var capEd = new EditorWindow(capDoc);
            capEd.View.SetZoom(1.0);
            capEd.View.Select(cap);
            var capRoot = (FrameworkElement)capEd.Content;
            capEd.Content = null;
            Snap(capRoot, 1180, 640, "editor-caption.png", (Brush)Application.Current.FindResource("Brush.CanvasBg"));
            capEd.Close();
        }
        if (Environment.GetEnvironmentVariable("LF_RENDER_ONLY") == "editor") return;

        // player overlay controls on a gradient "video"
        var ov = new PlayerOverlay(null!);
        var ovRoot = (FrameworkElement)ov.Content;
        ov.Content = null;
        var gradient = new LinearGradientBrush(Color.FromRgb(0x20, 0x50, 0x80), Color.FromRgb(0x80, 0x30, 0x50), 30);
        Snap(ovRoot, 960, 540, "player-overlay.png", gradient);
        // a phone video (9:16) opens 420 wide: the pill fits it
        foreach (var (w, h, file) in new[] { (420, 746, "player-overlay-phone.png"), (480, 760, "player-overlay-480.png") })
        {
            var ovN = new PlayerOverlay(null!);
            var ovNRoot = (FrameworkElement)ovN.Content;
            ovN.Content = null;
            ovN.SetModes(audio: false, edit: false, fullscreen: false, maximized: false, canEdit: true);
            ovN.SetTitle("Don't mind the ones that don't matter.mp4");
            ovN.UpdatePlayback(51, 96, true, 70, false);
            Snap(ovNRoot, w, h, file, gradient);
            ovN.Close();
        }

        // video editor panel in its four states (an edit drawn in - no player behind it)
        {
            var still = new RenderTargetBitmap(160, 90, 96, 96, PixelFormats.Pbgra32);
            var sv = new DrawingVisual();
            using (var dc = sv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x2E, 0x5E, 0x9E), Color.FromRgb(0xD0, 0x7A, 0x4C), 25), null, new Rect(0, 0, 160, 90));
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xE0, 0x80)), null, new Point(110, 40), 22, 22);
            }
            still.Render(sv);
            still.Freeze();
            var proj = new EditProject(new EditClip { Path = "sample.mp4", Duration = 24, Width = 1920, Height = 1080, Fps = 30 });
            proj.Split(8);
            proj.Split(11);
            proj.Delete(1);
            var caption = new TextOverlay { Text = "Siema 😂", Start = 1, End = 12, Size = 0.05 };
            var fire = new EmojiOverlay { Unified = "1f525", Start = 3, End = 9, Size = 0.12 };
            var bannerItem = new BannerOverlay { Asset = new BannerInfo(@"C:\banner\Brand banner.mov", 1, DateTime.Now, 4, 1920, 1080, 60, new Int32Rect(40, 176, 1844, 724), true), At = 15 };
            proj.Overlays.AddRange(new EditOverlay[] { caption, fire, bannerItem });
            var song = FakeSong();
            foreach (var (sel, format, file) in new (EditOverlay?, bool, string)[]
                     { (null, false, "editor-video-tools.png"), (caption, false, "editor-video-caption.png"), (bannerItem, false, "editor-video-banner.png"), (null, true, "editor-video-format.png") })
            {
                var vid = new VideoEditor();
                vid.TestStatic(proj, sel, format, 6.4);
                for (int k = 0; k < 16; k++) vid.Timeline.AddThumbnail(vid.Project.Clips[0], k * 1.5 + 0.75, still);
                vid.Timeline.SetWaveform(vid.Project.Clips[0], song);
                vid.Measure(new Size(960, double.PositiveInfinity));
                Snap(vid, 960, (int)Math.Ceiling(vid.DesiredSize.Height), file, Brushes.Black);
            }

            // while the film is being written: how far it is, and a button that stops it
            {
                var vid = new VideoEditor();
                vid.TestStatic(proj, null, false, 6.4);
                for (int k = 0; k < 16; k++) vid.Timeline.AddThumbnail(vid.Project.Clips[0], k * 1.5 + 0.75, still);
                vid.Timeline.SetWaveform(vid.Project.Clips[0], song);
                vid.TestShowSaving(0.4);
                vid.Measure(new Size(960, double.PositiveInfinity));
                Snap(vid, 960, (int)Math.Ceiling(vid.DesiredSize.Height), "editor-video-saving.png", Brushes.Black);
            }

            // layers: the same video once more (its own bar), and a picture laid on the video
            {
                var layered = proj.Clone();
                layered.Canvas.Format = CanvasFormat.Vertical;
                var videoLayer = layered.AddLayer();
                string logo = Path.Combine(dir, "render-picture.png");
                File.WriteAllBytes(logo, ImageIO.EncodePng(still));
                var pic = new ImageOverlay { Path = logo, Width = 160, Height = 90, Start = 2, End = 14, Size = 0.2 };
                layered.Overlays.Add(pic);
                layered.Changed();
                foreach (var (sel, file) in new (EditOverlay, string)[] { (videoLayer, "editor-video-layer.png"), (pic, "editor-video-picture.png") })
                {
                    var vid = new VideoEditor();
                    vid.TestStatic(layered, sel, false, 6.4);
                    for (int k = 0; k < 16; k++) vid.Timeline.AddThumbnail(vid.Project.Clips[0], k * 1.5 + 0.75, still);
                    vid.Timeline.SetWaveform(vid.Project.Clips[0], song);
                    vid.Measure(new Size(960, double.PositiveInfinity));
                    Snap(vid, 960, (int)Math.Ceiling(vid.DesiredSize.Height), file, Brushes.Black);
                }
            }

            // the start and the end trimmed off: still on the strip, dimmed
            {
                var trimmed = proj.Clone();
                trimmed.Trim(0, true, 1.5);
                trimmed.Trim(trimmed.Segments.Count - 1, false, 20.5);
                trimmed.Changed();
                var vid = new VideoEditor();
                vid.TestStatic(trimmed, null, false, 4);
                for (int k = 0; k < 16; k++) vid.Timeline.AddThumbnail(vid.Project.Clips[0], k * 1.5 + 0.75, still);
                vid.Timeline.SetWaveform(vid.Project.Clips[0], song);
                vid.Measure(new Size(960, double.PositiveInfinity));
                Snap(vid, 960, (int)Math.Ceiling(vid.DesiredSize.Height), "editor-video-trimmed.png", Brushes.Black);
            }

            // the emoji gallery inside the caption tool: categories, and a search
            var picker = new EmojiPicker();
            Wait(picker.LoadAsync().ContinueWith(_ => 0), 60);
            Snap(picker, 404, 396, "editor-video-emoji.png", Brushes.Black);
            picker.TestSearch("serce");
            Snap(picker, 404, 396, "editor-video-emoji-search.png", Brushes.Black);

            // the caption tool's palette: every colour, and a few used lately (a list of the picture's own)
            ColorPickerPanel.StoreOverride = new List<string> { "#FF3B30", "#FFD60A", "#30D158", "#0A84FF", "#BF5AF2" };
            try
            {
                var palette = new ColorPickerPanel { Margin = new Thickness(14) };
                palette.Open(Color.FromRgb(0xFF, 0xD6, 0x0A));
                palette.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Snap(palette, (int)Math.Ceiling(palette.DesiredSize.Width), (int)Math.Ceiling(palette.DesiredSize.Height), "editor-video-palette.png", Brushes.Black);
            }
            finally { ColorPickerPanel.StoreOverride = null; }
        }
        ov.Close();

        // audio: cover, title and the waveform with the control pill on top - at the default size and a big one
        float[] FakeSong()
        {
            var r = new Random(7);
            return Enumerable.Range(0, 1200).Select(i =>
            {
                double env = 0.35 + 0.65 * Math.Pow(Math.Sin(i / 1200.0 * Math.PI), 0.6) * (0.75 + 0.25 * Math.Sin(i / 37.0));
                return (float)Math.Clamp(env * (0.55 + 0.45 * r.NextDouble()), 0, 1);
            }).ToArray();
        }
        foreach (var (w, h, file) in new[] { (680, 500, "player-audio.png"), (1280, 800, "player-audio-big.png"), (440, 270, "player-audio-small.png") })
        {
            var pw = new PlayerWindow();
            var pwRoot = (Grid)pw.Content;
            pw.Content = null;
            pw.AudioView.Visibility = Visibility.Visible;
            pw.AudioTitle.Text = "Kołysanka dla Księżyca";
            pw.AudioArtist.Text = "Nocne Niebo";
            pw.Wave.SetPeaks(FakeSong());
            pw.Wave.BeginAnimation(WaveformView.RevealProperty, null);
            pw.Wave.Reveal = 1;
            pw.Wave.Duration = 214;
            pw.Wave.Position = 78;
            pw.Wave.Hover = 0.62;
            var ovA = new PlayerOverlay(null!);
            var ovARoot = (FrameworkElement)ovA.Content;
            ovA.Content = null;
            ovA.SetModes(audio: true, edit: false, fullscreen: false, maximized: false, canEdit: true);
            ovA.UpdatePlayback(78, 214, false, 70, false);
            var stack = new Grid();
            stack.Children.Add(pwRoot);
            stack.Children.Add(ovARoot);
            stack.Measure(new Size(w, h));
            stack.Arrange(new Rect(0, 0, w, h));
            pw.UpdateAudioLayout(force: true);
            Snap(stack, w, h, file, Brushes.Black);
            ovA.Close();
            pw.Close();
        }

        // picture viewer with a "photo"
        var viewer = new ImageViewerWindow();
        var vRoot = (FrameworkElement)viewer.Content;
        viewer.Content = null;
        var photoPx = MakeFakeUi(1600, 1000);
        viewer.TitleText.Text = "IMG_2041.jpg";
        viewer.InfoText.Text = "4032 × 3024";
        viewer.NavButtons.Visibility = Visibility.Visible;
        viewer.ZoomText.Text = "38%";
        viewer.View.SetPicture(photoPx.ToBitmap(), 1600, 1000, false);
        Snap(vRoot, 1100, 760, "viewer.png", (Brush)Application.Current.FindResource("Brush.CanvasBg"));
        viewer.Close();

        // trim panel
        var trim = new TrimBar { Height = 58, Width = 900 };
        trim.Reset(120);
        trim.SetRange(18, 74);
        trim.SetPosition(40);
        trim.SetThumbnailCount(10);
        var frame = MakeFakeUi(160, 90).ToBitmap();
        for (int i = 0; i < 10; i++) trim.SetThumbnail(i, frame);
        var panel = new Border { Background = new SolidColorBrush(Color.FromRgb(0x16, 0x16, 0x18)), Padding = new Thickness(20), Child = trim };
        Snap(panel, 940, 100, "trimbar.png", Brushes.Black);

        // floating thumbnail after a capture
        var toastMon = new MonitorInfo(IntPtr.Zero, new Int32Rect(0, 0, 1920, 1080), new Int32Rect(0, 0, 1920, 1040), 1.0, true);
        var toastWin = (Window)Activator.CreateInstance(typeof(CaptureToast), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null,
            new object?[] { MakeFakeUi(640, 360).ToBitmap(), null, toastMon, "HD 4×", true }, null)!;
        var toastRoot = (FrameworkElement)toastWin.Content;
        toastWin.Content = null;
        Snap(toastRoot, 300, 220, "toast.png", new SolidColorBrush(Color.FromRgb(0x5A, 0x6E, 0x8C)));
        toastWin.Close();
        // ...and one that could not be rendered in HD (says why), from a small selection
        var plainWin = (Window)Activator.CreateInstance(typeof(CaptureToast), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null,
            new object?[] { MakeFakeUi(200, 240).ToBitmap(), null, toastMon, HdCapture.Explain(HdFailure.Desktop), false }, null)!;
        var plainRoot = (FrameworkElement)plainWin.Content;
        plainWin.Content = null;
        Snap(plainRoot, 300, 220, "toast-1x.png", new SolidColorBrush(Color.FromRgb(0x5A, 0x6E, 0x8C)));
        plainWin.Close();

        // capture overlay (synthetic screen, simulated selection)
        var screen = MakeFakeUi(1280, 720);
        var (session, overlay) = CaptureSession.CreateForTest(App.Instance!.Settings, screen, hd: true);
        var ovlRoot = (FrameworkElement)overlay.Content;
        ovlRoot.Measure(new Size(1280, 720));
        ovlRoot.Arrange(new Rect(0, 0, 1280, 720));
        ovlRoot.UpdateLayout();
        overlay.SelectForTest(new Int32Rect(16, 16, 470, 150));
        ovlRoot.UpdateLayout();
        Snap(ovlRoot, 1280, 720, "capture-overlay.png", Brushes.Black);
        overlay.Close();
        File.WriteAllText(Path.Combine(dir, "done.txt"), "ok");
    }
}
