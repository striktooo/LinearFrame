using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using LinearFrame.Core;

namespace LinearFrame.Imaging;

/// <summary>Reading a line that has been cut out: PP-OCR's recognisers and what comes out of them.</summary>
internal static partial class PaddleOcr
{
    // recognition (CTC): a line is 48 px tall, one step of the answer covers 8 px of its length
    private const int ReadHeight = 48, ReadMinWidth = 160, ReadStep = 8;

    /// <summary>
    /// A letter that was read: how sure the model is of it, its second choice, and where it sits along the line
    /// (<see cref="U"/>: its middle, in crop units).
    /// </summary>
    internal readonly record struct Glyph(string Text, float P, string Second, float P2, double U)
    {
        public bool IsSpace => Text == " ";
    }

    /// <summary>One reading of a line.</summary>
    private sealed class Reading
    {
        public readonly Reader By;
        public readonly List<Glyph> Glyphs;
        /// <summary>Letters (without spaces), how sure the model is of them on average, and of the weakest one.</summary>
        public readonly int Count;
        public readonly float Mean, Lowest;

        public Reading(Reader by, List<Glyph> glyphs)
        {
            By = by;
            Glyphs = glyphs;
            float sum = 0, low = 1;
            foreach (var g in glyphs)
            {
                if (g.IsSpace) continue;
                Count++;
                sum += g.P;
                if (g.P < low) low = g.P;
            }
            Mean = Count == 0 ? 0 : sum / Count;
            Lowest = Count == 0 ? 0 : low;
        }

        public string Text => string.Concat(Glyphs.Select(g => g.Text)).Trim();

        /// <summary>The share of its letters that belong to the script this reader was made for (1 for the general ones).</summary>
        public double OwnShare()
        {
            if (By.Script == null) return 1;
            int own = 0, all = 0;
            foreach (var g in Glyphs)
            {
                if (g.Text.Length == 0 || !char.IsLetter(g.Text, 0) && !By.Script.Has(g.Text[0])) continue;
                all++;
                if (By.Script.Has(g.Text[0])) own++;
            }
            return all == 0 ? 0 : (double)own / all;
        }
    }

    /// <summary>A writing system with a recogniser of its own.</summary>
    internal sealed record Script(string Name, bool RightToLeft, params (char From, char To)[] Ranges)
    {
        public bool Has(char c)
        {
            foreach (var (from, to) in Ranges) if (c >= from && c <= to) return true;
            return false;
        }
    }

    /// <summary>
    /// One of PP-OCR's recognisers: the model and the letters it knows, both in the engine folder (name.onnx, name.txt).
    /// Loaded when first needed; several lines can be read at once, each on its caller's thread.
    /// </summary>
    private sealed class Reader
    {
        private readonly string _file;
        public readonly Script? Script;
        private Onnx.Session? _session;
        private string[] _letters = Array.Empty<string>();
        private bool _broken;

        public Reader(string file, Script? script = null)
        {
            _file = file;
            Script = script;
        }

        public string Name => Script?.Name ?? _file;
        public bool Loaded => _session != null;
        public bool Installed => !_broken && AppPaths.FindEngineFile(_file + ".onnx") != null && AppPaths.FindEngineFile(_file + ".txt") != null;

        /// <summary>False when the model is missing or doesn't load (the log says why; it isn't tried again).</summary>
        public bool Load()
        {
            lock (this)
            {
                if (_session != null) return true;
                if (_broken) return false;
                try
                {
                    var sw = Stopwatch.StartNew();
                    if (_letters.Length == 0)
                    {
                        // the classes: CTC's "nothing here", the dictionary, and a space at the end
                        var dict = File.ReadAllText(AppPaths.FindEngineFile(_file + ".txt") ?? throw new FileNotFoundException(_file + ".txt"), Encoding.UTF8);
                        _letters = dict.TrimEnd('\n').Split('\n').Select(l => l.TrimEnd('\r')).Prepend("").Append(" ").ToArray();
                    }
                    _session = new Onnx.Session(AppPaths.FindEngineFile(_file + ".onnx") ?? throw new FileNotFoundException(_file + ".onnx"), threads: 1);
                    lock (Loads) Loads.Add($"{Name} {sw.ElapsedMilliseconds} ms");
                    return true;
                }
                catch (Exception ex)
                {
                    _broken = true;
                    Log.Warn($"PP-OCR: {_file} is unavailable: {ex.Message}");
                    return false;
                }
            }
        }

        public void Unload()
        {
            lock (this)
            {
                _session?.Dispose();
                _session = null;
                _letters = Array.Empty<string>();
            }
        }

        /// <summary>Reads a line. <paramref name="tidy"/>: nothing follows for now, the model's working memory goes back.</summary>
        public Reading Read(PixelBuffer px, Crop crop, bool tidy = false)
        {
            if (!Load()) return new Reading(this, new List<Glyph>());
            if (Script != null) crop = crop.Tight(); // (these were taught on closely cut lines: Arabic loses its dots otherwise)
            int used = Math.Max(1, (int)Math.Ceiling(ReadHeight * crop.Ratio));
            int width = (Math.Max(ReadMinWidth, used) + ReadStep - 1) / ReadStep * ReadStep, plane = ReadHeight * width;
            var input = ArrayPool<float>.Shared.Rent(3 * plane);
            try
            {
                Array.Clear(input, 0, 3 * plane); // 0 = the grey PaddleOCR pads with
                double fu = crop.W / used, fv = crop.H / ReadHeight;
                for (int y = 0; y < ReadHeight; y++)
                    for (int x = 0; x < used; x++)
                    {
                        var p = crop.Map((x + 0.5) * fu, (y + 0.5) * fv);
                        Sample(px, p.X, p.Y, fu, fv, out float b, out float g, out float r);
                        int o = y * width + x;
                        input[o] = b / 127.5f - 1;
                        input[plane + o] = g / 127.5f - 1;
                        input[2 * plane + o] = r / 127.5f - 1;
                    }
                List<Glyph>? glyphs = null;
                _session!.Run(input, new long[] { 1, 3, ReadHeight, width }, (data, shape) => glyphs = Decode(data, (int)shape[1], (int)shape[2], (double)width / shape[1] * fu, crop.W), tidy);
                return new Reading(this, glyphs!);
            }
            finally { ArrayPool<float>.Shared.Return(input); }
        }

        /// <summary>CTC greedy decoding: the best class per step, repeats merged, "nothing here" dropped.</summary>
        private List<Glyph> Decode(ReadOnlySpan<float> prob, int steps, int classes, double step, double length)
        {
            var glyphs = new List<Glyph>();
            int prev = 0, first = 0, last = 0, peak = 0;
            float p = 0;
            void Add(ReadOnlySpan<float> all)
            {
                if (prev == 0) return;
                // the second choice at the step where the letter is clearest
                var row = all.Slice(peak * classes, classes);
                int a = IndexOfMax(row[1..prev], out float pa) + 1, b = IndexOfMax(row[(prev + 1)..], out float pb) + prev + 1;
                var (second, p2) = pa >= pb ? (a, pa) : (b, pb);
                glyphs.Add(new Glyph(Letter(prev), p, p2 > 0 ? Letter(second) : "", Math.Max(0, p2), Math.Min((first + last + 1) / 2.0 * step, length)));
            }
            for (int t = 0; t < steps; t++)
            {
                var row = prob.Slice(t * classes, classes);
                float q = row[0];
                int best = q > 0.5f ? 0 : IndexOfMax(row, out q); // (they add up to 1: more than a half is the most)
                if (best == prev)
                {
                    last = t;
                    if (q > p) { p = q; peak = t; }
                    continue;
                }
                Add(prob);
                prev = best;
                first = last = peak = t;
                p = q;
            }
            Add(prob);
            // no space at the ends
            while (glyphs.Count > 0 && glyphs[0].IsSpace) glyphs.RemoveAt(0);
            while (glyphs.Count > 0 && glyphs[^1].IsSpace) glyphs.RemoveAt(glyphs.Count - 1);
            return glyphs;
        }

        private string Letter(int c) => c < _letters.Length ? _letters[c] : "";
    }

    /// <summary>The place and value of the largest number (18 000 classes per step: worth doing eight at a time).</summary>
    private static int IndexOfMax(ReadOnlySpan<float> v, out float max)
    {
        max = float.MinValue;
        if (v.Length == 0) return 0;
        var blocks = MemoryMarshal.Cast<float, Vector<float>>(v);
        if (blocks.Length > 0)
        {
            var m = blocks[0];
            for (int i = 1; i < blocks.Length; i++) m = Vector.Max(m, blocks[i]);
            for (int i = 0; i < Vector<float>.Count; i++) if (m[i] > max) max = m[i];
        }
        for (int i = blocks.Length * Vector<float>.Count; i < v.Length; i++) if (v[i] > max) max = v[i];
        int at = MemoryMarshal.Cast<float, int>(v).IndexOf(BitConverter.SingleToInt32Bits(max));
        return Math.Max(0, at);
    }
}
