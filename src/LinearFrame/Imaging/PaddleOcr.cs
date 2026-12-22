using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Windows;
using LinearFrame.Core;

namespace LinearFrame.Imaging;

/// <summary>
/// Reading the text in a picture with PaddleOCR's models (Baidu, Apache 2.0) run by ONNX Runtime - offline, everything on
/// this computer's processor, screens and photos alike:
/// 1. a detector finds every line of text - any size, slanted, on a crumpled label, on a busy background - and each line is
///    cut out straight (PaddleOcr.Find.cs);
/// 2. a small, quick recogniser (PP-OCRv6 tiny) reads all of them and says how sure it is of every letter;
/// 3. words with a letter it isn't sure of go to a bigger one (PP-OCRv6 small: five times slower, gets ł, ą, ź right);
/// 4. lines it doesn't know what to make of are mostly another writing system: which one shows in the letters it took them for
///    (PaddleOcr.Script.cs), and that script's own recogniser reads them - Cyrillic, Greek, Arabic, Korean, Thai, Hindi,
///    Tamil, Telugu (Japanese and Chinese are in the bigger recogniser). A small selection has too few letters for that:
///    all of them are asked, and the one that is surest is believed;
/// 5. small slips are put right (OcrFix.cs) and the pieces are put together to lines in reading order.
/// Word positions come back in the picture's own pixels, so text can be selected right on it.
/// </summary>
internal static partial class PaddleOcr
{
    private const string FindFile = "PP-OCRv6_tiny_det.onnx";
    private static readonly Reader Quick = new("PP-OCRv6_tiny_rec"), Careful = new("PP-OCRv6_small_rec");

    private static readonly Reader
        Cyrillic = new("cyrillic_PP-OCRv5_mobile_rec", new Script("Cyrillic", false, ('\u0400', '\u052f'), ('\u1c80', '\u1c8f'))),
        Greek = new("el_PP-OCRv5_mobile_rec", new Script("Greek", false, ('\u0370', '\u03ff'), ('\u1f00', '\u1fff'))),
        Arabic = new("arabic_PP-OCRv5_mobile_rec", new Script("Arabic", true, ('\u0600', '\u06ff'), ('\u0750', '\u077f'), ('\u08a0', '\u08ff'), ('\ufb50', '\ufdff'), ('\ufe70', '\ufefe'))),
        Korean = new("korean_PP-OCRv5_mobile_rec", new Script("Korean", false, ('\uac00', '\ud7a3'), ('\u1100', '\u11ff'), ('\u3130', '\u318f'))),
        Thai = new("th_PP-OCRv5_mobile_rec", new Script("Thai", false, ('\u0e00', '\u0e7f'))),
        Hindi = new("devanagari_PP-OCRv5_mobile_rec", new Script("Devanagari", false, ('\u0900', '\u097f'))),
        Tamil = new("ta_PP-OCRv5_mobile_rec", new Script("Tamil", false, ('\u0b80', '\u0bff'))),
        Telugu = new("te_PP-OCRv5_mobile_rec", new Script("Telugu", false, ('\u0c00', '\u0c7f')));

    private static readonly Reader[] Everyone = { Quick, Careful, Cyrillic, Greek, Arabic, Korean, Thai, Hindi, Tamil, Telugu };

    // The quick reader's word is taken when it is this sure of every letter (nearly always right then); a line it reads
    // with less than this on average isn't in a script it knows (nine of ten Cyrillic, Greek, Arabic... lines, against
    // three of a hundred in Latin letters).
    private const float SureLetter = 0.97f, KnownLine = 0.9f;
    // a reading that settles a line, and the least one that is shown at all
    private const double Settled = 0.8;
    private const float MinScore = 0.6f;
    // a picture with no more lines than this is a small selection
    private const int FewLines = 6;

    // models stay loaded for a while after use (captures come in bursts), then the memory goes back
    private static readonly TimeSpan KeepLoaded = TimeSpan.FromSeconds(90);

    /// <summary>How many lines are read at once. Never every core: the window and a playing video go on smoothly.</summary>
    private static readonly int Cores = Math.Clamp(Environment.ProcessorCount * 5 / 8, 1, 10);

    private static readonly object Gate = new();
    private static Onnx.Session? _find;
    private static Timer? _release;
    private static bool _broken;

    /// <summary>The models that had to be loaded for this reading, with the time it took (for the log).</summary>
    private static readonly List<string> Loads = new();

    /// <summary>What the last reading took (for the log and the dev tools).</summary>
    public static string LastTimings { get; private set; } = "";

    /// <summary>For the dev tools: every line the detector found last time, its readings, and whose was taken.</summary>
    internal static List<(Point[] Corners, string Text, float Score, string By, string Quick, bool Shown)> LastLines { get; } = new();
    /// <summary>...with every reading that was asked for on the way.</summary>
    internal static bool Trace { get; set; }

    /// <summary>The runtime and the models are in the engine folder (and didn't fail to load).</summary>
    public static bool Available => !_broken && AppPaths.FindEngineFile("onnxruntime.dll") != null && AppPaths.FindEngineFile(FindFile) != null
                                    && Quick.Installed && Careful.Installed;

    /// <summary>A line on its way through the readers.</summary>
    private sealed class Line
    {
        /// <summary>The line as it stands; one running up or down the page both ways round.</summary>
        public Crop[] Ways;
        /// <summary>The way round that reads best so far, its best reading and how much that is worth (0..1).</summary>
        public Crop Crop;
        public Reading? Quick, Best;
        public double Score;
        /// <summary>For the dev tools (<see cref="Trace"/>): the readings that were asked for.</summary>
        public string Tried = "";

        public Line(Crop[] ways)
        {
            Ways = ways;
            Crop = ways[0];
        }

        public void ReadQuickly(PixelBuffer px, bool tidy)
        {
            foreach (var way in Ways)
            {
                var r = PaddleOcr.Quick.Read(px, way, tidy);
                if (Quick != null && r.Mean <= Quick.Mean) continue;
                Quick = Best = r;
                Crop = way;
            }
            // (others are preferred over it when they are about as sure)
            Score = Quick!.Mean * 0.9;
            if (Quick.Mean >= KnownLine) Ways = new[] { Crop };
        }

        /// <summary>The readers to ask, one after the other until one of them settles it.</summary>
        public readonly List<Reader> Plan = new();
        /// <summary>There is enough of the planned script on the page to take its reader's word when it isn't too sure.</summary>
        public bool Proven;
        public void ReadAsPlanned(PixelBuffer px, bool tidy)
        {
            foreach (var reader in Plan)
            {
                Ask(reader, px, tidy, out var said);
                Lost = reader == Careful && (Worth(said, Quick!.Count) < Settled || said.Count < 0.7 * Quick.Count);
                // (nobody but a script's own reader can make anything of its letters: when it found them, that's it)
                if (Best!.By == reader && Score >= (reader.Script != null && Proven && Best.OwnShare() >= 0.5 ? MinScore : Settled)) return;
            }
        }

        /// <summary>Not even the bigger general reader makes sense of it: a script it doesn't know - or no text at all.</summary>
        public bool Lost;

        /// <summary>
        /// A script's reader is asked about a <see cref="Lost"/> line: how much its answer is worth - nothing, when it isn't
        /// at least two letters of its own script (they all know Latin letters and digits as well).
        /// </summary>
        public (double Worth, Reading Reading, Crop Way) Try(Reader reader, PixelBuffer px)
        {
            double worth = Ask(reader, px, tidy: false, out var said, keep: false);
            int own = said.Glyphs.Count(g => g.Text.Length > 0 && reader.Script!.Has(g.Text[0]));
            return (own >= 2 && own >= 0.4 * said.Count ? worth : 0, said, _way);
        }

        public void Take((double Worth, Reading Reading, Crop Way) answer)
        {
            (Score, Best, Crop) = answer;
            Lost = false;
        }

        private Crop _way = null!;

        /// <summary>Reads it (both ways round) and keeps the reading if it is worth more than the best one so far.</summary>
        /// <param name="said">what this reader made of it</param>
        private double Ask(Reader reader, PixelBuffer px, bool tidy, out Reading said, bool keep = true)
        {
            said = null!;
            double most = -1;
            foreach (var way in Ways)
            {
                var r = reader.Read(px, way, tidy);
                double worth = Worth(r, Quick!.Count);
                if (Trace) Tried += FormattableString.Invariant($"  || {reader.Name} {worth:0.00} (at {Score:0.00}) {r.Text}");
                if (worth > most) (most, said, _way) = (worth, r, way);
            }
            if (keep && most > Score) (Score, Best, Crop) = (most, said, _way);
            return most;
        }

        /// <summary>
        /// The doubtful words of a line that is fine otherwise go to the bigger reader, cut out at the gaps around them -
        /// or all of it, when that is hardly more.
        /// </summary>
        public void ReadDoubtful(PixelBuffer px, bool tidy)
        {
            var quick = Quick!.Glyphs;
            var parts = Doubtful(px, quick);
            double least = Crop.H * ReadMinWidth / ReadHeight;
            if (parts == null || parts.Sum(p => Math.Max(least, p.U1 - p.U0)) > 0.7 * Math.Max(least, Crop.W))
            {
                Plan.Add(Careful);
                ReadAsPlanned(px, tidy);
                return;
            }
            var line = new List<Glyph>(quick.Count + 4);
            int at = 0;
            foreach (var (from, to, u0, u1) in parts)
            {
                line.AddRange(quick.GetRange(at, from - at));
                at = to;
                var before = new Reading(PaddleOcr.Quick, quick.GetRange(from, to - from));
                var r = Careful.Read(px, Crop.Part(u0, u1), tidy);
                if (Trace) Tried += FormattableString.Invariant($"  || part {r.Mean:0.00} (at {before.Mean:0.00}) {r.Text}");
                line.AddRange(Worth(r, before.Count) >= before.Mean * 0.9 ? r.Glyphs.Select(g => g with { U = g.U + u0 }) : before.Glyphs);
            }
            line.AddRange(quick.GetRange(at, quick.Count - at));
            Best = new Reading(Careful, line);
            Score = Best.Mean;
        }

        /// <summary>
        /// Where the words with a doubtful letter are: glyphs from..to, and the stretch of the line with half a gap on either
        /// side. Neighbours go together; null when the gaps can't be told in the picture.
        /// </summary>
        private List<(int From, int To, double U0, double U1)>? Doubtful(PixelBuffer px, List<Glyph> line)
        {
            var words = new List<(int From, int To, bool Doubt)>();
            for (int i = 0; i < line.Count; i++)
            {
                if (line[i].IsSpace) continue;
                int from = i;
                bool doubt = false;
                for (; i < line.Count && !line[i].IsSpace; i++) doubt |= line[i].P < SureLetter;
                words.Add((from, i, doubt));
            }
            var parts = new List<(int From, int To, double U0, double U1)>();
            for (int w = 0; w < words.Count; w++)
            {
                if (!words[w].Doubt) continue;
                int first = w, last = w;
                // (a short word between two doubtful ones isn't worth two cuts)
                while (last + 1 < words.Count && (words[last + 1].Doubt || last + 2 < words.Count && words[last + 2].Doubt && words[last + 1].To - words[last + 1].From <= 4)) last++;
                double u0 = 0, u1 = Crop.W;
                for (; first > 0; first--)
                    if (Crop.Gap(px, line[words[first - 1].To - 1].U, line[words[first].From].U) is { } gap) { u0 = gap; break; }
                for (; last + 1 < words.Count; last++)
                    if (Crop.Gap(px, line[words[last].To - 1].U, line[words[last + 1].From].U) is { } gap) { u1 = gap; break; }
                if (first == 0 && last == words.Count - 1) return null;
                if (parts.Count > 0 && words[first].From < parts[^1].To) { first = words.FindIndex(x => x.From == parts[^1].From); u0 = parts[^1].U0; parts.RemoveAt(parts.Count - 1); }
                parts.Add((words[first].From, words[last].To, u0, u1));
                w = last;
            }
            return parts;
        }
    }

    /// <summary>
    /// A small selection - a word, a line or two - says too little about its script for <see cref="PlanStrange"/> to tell.
    /// When nobody has made sense of it, every script's reader gets a look, the likeliest first, until one is quite sure:
    /// the right one nearly always is (0.9 and more), the wrong ones and icons hardly ever get to 0.8.
    /// (A photo has more in it that only looks like a line: there it is just the likeliest three.)
    /// </summary>
    private static void AskAround(List<Line> lines, PixelBuffer px, bool screen, CancellationToken ct)
    {
        const double Sure = 0.9, Fair = 0.85;
        int most = screen ? Hints.Scripts : 3;
        Reader? known = null;
        foreach (var l in lines.Where(l => l.Lost && l.Crop.Ratio >= 1.1).OrderByDescending(l => l.Crop.Ratio))
        {
            var fit = Hints.Fit(l.Quick!, numbers: false);
            var ask = Enumerable.Range(0, Hints.Scripts).OrderByDescending(k => fit[k]).Select(k => Hints.Columns[k]!).Where(r => r.Installed)
                .OrderByDescending(r => r == known).Take(most).ToList();
            (double Worth, Reading Reading, Crop Way) best = default;
            foreach (var reader in ask)
            {
                ct.ThrowIfCancellationRequested();
                var answer = l.Try(reader, px);
                if (answer.Worth > best.Worth) best = answer;
                if (best.Worth >= Sure) break;
            }
            if (best.Worth >= (best.Reading?.Count >= 3 ? Fair : Sure))
            {
                l.Take(best);
                known = best.Reading!.By;
            }
            else most = Math.Min(most, 2); // (an icon or a picture: no point in asking everybody about the next one)
        }
    }

    /// <summary>
    /// How far a reading can be believed: how sure the reader is, less when it left out most of what is there (the general
    /// readers pass over letters of a script they don't know - and are quite sure of the few they do give), and less for
    /// a script's own reader when there is nothing of its script in the line (Latin text is the general readers' job).
    /// <paramref name="quickly"/>: how many letters the quick reader saw.
    /// </summary>
    private static double Worth(Reading r, double quickly)
    {
        if (r.Count == 0) return 0;
        double all = Math.Min(1, r.Count / Math.Max(1, quickly * 0.6));
        return r.Mean * all * (r.OwnShare() >= 0.3 ? 1 : 0.8);
    }

    /// <summary>The text in <paramref name="px"/>, or null when the models aren't there. <paramref name="screen"/>: a screenshot rather than a photo.</summary>
    public static OcrText? Recognize(PixelBuffer px, bool screen, CancellationToken ct)
    {
        lock (Gate)
        {
            if (!Load()) return null;
            _release?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            try
            {
                var sw = Stopwatch.StartNew();
                Loads.Clear();
                // (the bigger one is hardly ever not needed: it loads while the lines are being found)
                _ = Task.Run(Quick.Load);
                _ = Task.Run(Careful.Load);
                var src = Opaque(px);
                var lines = Find(src, screen, ct, out string findInfo)
                    .Select(f => new Line(f.Flipped is { } other ? new[] { new Crop(f.Main, src), new Crop(other, src) } : new[] { new Crop(f.Main, src) }))
                    .OrderByDescending(l => l.Crop.Ratio * l.Ways.Length).ToList(); // (the long ones first: the cores finish together)
                long findMs = sw.ElapsedMilliseconds;

                Each(lines, ct, (l, last) => l.ReadQuickly(src, last));
                long quickMs = sw.ElapsedMilliseconds - findMs;

                // lines the quick reader doesn't know what to make of, and those with a doubtful letter
                PlanStrange(lines);
                var again = lines.Where(l => l.Plan.Count > 0 || l.Quick!.Mean >= KnownLine && l.Quick.Lowest < SureLetter).ToList();
                int strange = again.Count(l => l.Plan.Count > 0);
                Each(again, ct, (l, last) =>
                {
                    if (l.Plan.Count > 0) l.ReadAsPlanned(src, last);
                    else l.ReadDoubtful(src, last);
                });
                if (lines.Count <= FewLines) AskAround(lines, src, screen, ct);
                long againMs = sw.ElapsedMilliseconds - findMs - quickMs;

                var text = Assemble(lines);
                var by = lines.Where(l => l.Best is { Count: > 0 }).GroupBy(l => l.Best!.By.Name).Select(g => $"{g.Key} {g.Count()}");
                string loads;
                lock (Loads) loads = Loads.Count == 0 ? "" : "; loaded " + string.Join(", ", Loads);
                LastTimings = $"{px.Width}×{px.Height}: find {findMs} ms ({findInfo}; {lines.Count} lines), quick {quickMs} ms, " +
                              $"again {againMs} ms ({strange} strange, {again.Count - strange} doubtful), " +
                              $"finish {sw.ElapsedMilliseconds - findMs - quickMs - againMs} ms; read by {string.Join(", ", by)}{loads}";
                return text;
            }
            finally { ScheduleRelease(); }
        }
    }

    // ------------------------------------------------------------------ putting it together

    /// <summary>The lines worth showing, slips put right, in reading order.</summary>
    private static OcrText Assemble(List<Line> lines)
    {
        LastLines.Clear();
        var kept = lines.Where(Believable).ToList();
        var mended = OcrFix.Mend(kept.Select(l => l.Best!.Glyphs).ToList());
        var pieces = new List<Piece>();
        for (int i = 0; i < kept.Count; i++)
        {
            var words = Words(mended[i], kept[i].Crop, out bool rightToLeft, out int letters);
            if (words.Count > 0) pieces.Add(new Piece(kept[i].Crop, words, rightToLeft, letters));
        }
        foreach (var l in lines)
        {
            var q = l.Crop.Q;
            string unsure = !Trace ? "" : string.Concat(l.Best!.Glyphs.Where(g => g.P < 0.95f && !g.IsSpace).Take(12)
                .Select(g => FormattableString.Invariant($" {g.Text}/{g.Second} {g.P:.00}/{g.P2:.00}")));
            LastLines.Add((new[] { q.TL, q.TR, q.BR, q.BL }, l.Best!.Text, l.Best.Mean, l.Best.By.Name, l.Quick!.Text + l.Tried + (unsure.Length > 0 ? "  || unsure:" + unsure : ""), kept.Contains(l)));
        }
        return new OcrText(Join(pieces));
    }

    /// <summary>One or two letters are only believed when the readers are very sure (an icon is not a "V").</summary>
    private static bool Believable(Line l)
    {
        var r = l.Best!;
        if (r.Count == 0 || r.Mean < MinScore) return false;
        if (r.Count > 2) return true;
        if (r.Count == 2) return r.Mean >= 0.85f;
        return (r.By == l.Quick!.By ? r.Mean : (r.Mean + l.Quick.Mean) / 2) >= 0.9f || r.By.Script != null && r.Mean >= 0.95f && r.OwnShare() == 1;
    }

    /// <summary>A line as found, read: its words in reading order.</summary>
    private sealed record Piece(Crop Crop, List<OcrWord> Words, bool RightToLeft, int Letters);

    /// <summary>
    /// The line's words with their boxes: a letter reaches halfway to its neighbours. Readers give the letters from left to
    /// right as they stand; a line in Arabic letters is turned into the order it is read (and typed) in.
    /// </summary>
    private static List<OcrWord> Words(List<Glyph> line, Crop crop, out bool rightToLeft, out int letters)
    {
        int n = line.Count;
        double pitch = n > 1 ? (line[n - 1].U - line[0].U) / (n - 1) : crop.W;
        var cells = new List<(string Text, double U0, double U1)>(n);
        for (int i = 0; i < n; i++)
            cells.Add((line[i].Text,
                n == 1 ? 0 : i > 0 ? (line[i - 1].U + line[i].U) / 2 : Math.Max(0, line[0].U - pitch / 2),
                n == 1 ? crop.W : i < n - 1 ? (line[i].U + line[i + 1].U) / 2 : Math.Min(crop.W, line[n - 1].U + pitch / 2)));

        int rtl = cells.Count(c => c.Text.Length > 0 && Arabic.Script!.Has(c.Text[0])), all = cells.Count(c => c.Text.Length > 0 && char.IsLetter(c.Text, 0));
        letters = all;
        rightToLeft = rtl > 0 && rtl * 2 >= all;
        if (rightToLeft) cells = OcrFix.ReadingOrder(cells, c => c.Text, (c, t) => (t, c.U0, c.U1));

        var words = new List<OcrWord>();
        int a = -1;
        for (int i = 0; i <= n; i++)
        {
            if (i < n && cells[i].Text != " ") { if (a < 0) a = i; continue; }
            if (a < 0) continue;
            var word = cells.GetRange(a, i - a);
            words.Add(new OcrWord(string.Concat(word.Select(c => c.Text)), crop.Box(word.Min(c => c.U0), word.Max(c => c.U1))));
            a = -1;
        }
        return words;
    }

    /// <summary>
    /// Pieces of one line put back together (the detector splits a line at wide gaps: "Faktura" | "VAT nr ..."), measured
    /// along the line's own slant - so tilted lines on a photo don't get mixed up with the ones above and below - and the
    /// lines put in reading order: down the page, then along it.
    /// </summary>
    private static List<OcrLine> Join(List<Piece> pieces)
    {
        int n = pieces.Count;
        if (n == 0) return new List<OcrLine>();
        var parent = Enumerable.Range(0, n).ToArray();
        int Root(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
            {
                Crop a = pieces[i].Crop, b = pieces[j].Crop;
                var u = a.Along;
                if (Math.Abs(Vector.CrossProduct(u, b.Along)) > 0.17) continue; // more than ~10° apart
                var v = new Vector(-u.Y, u.X);
                var d = b.Centre - a.Centre;
                if (Math.Abs(d * v) > 0.4 * Math.Min(a.H, b.H)) continue;     // not on the same line
                double gap = Math.Max(0, Math.Abs(d * u) - (a.W + b.W) / 2);
                if (gap < 1.8 * Math.Max(a.H, b.H)) parent[Root(i)] = Root(j);
            }

        // the page's direction: the long lines' average slant; and which side its lines begin on
        var dir = pieces.Aggregate(new Vector(0, 0), (s, p) => s + p.Crop.Along * p.Crop.W);
        dir = dir.Length < 1e-9 ? new Vector(1, 0) : dir / dir.Length;
        var down = new Vector(-dir.Y, dir.X);
        if (pieces.Where(p => p.RightToLeft).Sum(p => p.Letters) * 2 > pieces.Sum(p => p.Letters)) dir = -dir;
        return Enumerable.Range(0, n).GroupBy(Root)
            .Select(g =>
            {
                var parts = g.Select(i => pieces[i]).ToList();
                var along = parts.MaxBy(p => p.Crop.W)!.Crop.Along;
                bool rightToLeft = parts.Where(p => p.RightToLeft).Sum(p => p.Letters) * 2 > parts.Sum(p => p.Letters);
                var line = parts.OrderBy(p => (Vector)p.Crop.Centre * along * (rightToLeft ? -1 : 1)).SelectMany(p => p.Words).ToList();
                var centre = parts.Select(p => (Vector)p.Crop.Centre).Aggregate((s, c) => s + c) / parts.Count;
                return (Line: new OcrLine(line), Down: centre * down, Along: centre * dir, Height: parts.Max(p => p.Crop.H));
            })
            .OrderBy(l => l.Down).ThenBy(l => l.Along)
            .Aggregate(new List<(OcrLine Line, double Down, double Along, double Height)>(), (list, l) =>
            {
                // lines side by side (columns, "Label   value" far apart) keep their order within a row
                int at = list.Count;
                while (at > 0 && Math.Abs(list[at - 1].Down - l.Down) < 0.4 * Math.Min(list[at - 1].Height, l.Height) && list[at - 1].Along > l.Along) at--;
                list.Insert(at, l);
                return list;
            })
            .Select(l => l.Line).ToList();
    }

    // ------------------------------------------------------------------ housekeeping

    /// <summary>
    /// <paramref name="body"/> for every item, several at once; its second argument is true for the item that ends the list.
    /// Errors (and a cancelled reading) come out as they are.
    /// </summary>
    private static void Each<T>(IReadOnlyList<T> items, CancellationToken ct, Action<T, bool> body)
    {
        int next = -1, n = items.Count;
        void Work()
        {
            int i;
            while ((i = Interlocked.Increment(ref next)) < n)
            {
                ct.ThrowIfCancellationRequested();
                body(items[i], i == n - 1);
            }
        }
        int helpers = Math.Min(Cores, n) - 1;
        if (helpers <= 0) { Work(); return; }
        var tasks = new Task[helpers];
        for (int k = 0; k < helpers; k++) tasks[k] = Task.Run(Work);
        Exception? error = null;
        try { Work(); }
        catch (Exception ex) { error = ex; next = n; }
        foreach (var t in tasks)
        {
            try { t.GetAwaiter().GetResult(); }
            catch (Exception ex) { error ??= ex; Volatile.Write(ref next, n); }
        }
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static bool Load()
    {
        if (_broken) return false;
        try
        {
            _find ??= new Onnx.Session(AppPaths.FindEngineFile(FindFile)!, Math.Clamp(Environment.ProcessorCount / 2, 1, 8));
            if (!Quick.Load()) throw new InvalidOperationException("no quick reader");
            return true;
        }
        catch (Exception ex)
        {
            _broken = true;
            Log.Warn("PP-OCR unavailable, Windows OCR is used: " + ex.Message);
            Unload();
            return false;
        }
    }

    private static void ScheduleRelease()
    {
        _release ??= new Timer(_ =>
        {
            lock (Gate) Unload();
            // (the pictures, the letters of the scripts and what the runtime has freed go with them)
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => Memory.TrimSoon(500)));
        });
        _release.Change(KeepLoaded, Timeout.InfiniteTimeSpan);
    }

    private static void Unload()
    {
        _find?.Dispose();
        _find = null;
        foreach (var r in Everyone) r.Unload();
    }

    /// <summary>The models are in memory (they stay <see cref="KeepLoaded"/> after the last reading) - for the log.</summary>
    internal static bool Loaded => _find != null || Everyone.Any(r => r.Loaded);
}
