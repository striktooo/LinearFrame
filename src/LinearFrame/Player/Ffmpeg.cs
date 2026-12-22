using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows.Media.Imaging;
using LinearFrame.Core;

namespace LinearFrame.Player;

/// <summary>ffmpeg.exe helpers: lossless trimming (stream copy), filmstrip frames, waveforms and cover art.</summary>
internal static class Ffmpeg
{
    private static string? _path;

    public static string? Exe
    {
        get
        {
            if (_path != null && File.Exists(_path)) return _path;
            _path = AppPaths.FindEngineFile("ffmpeg.exe");
            return _path;
        }
    }

    public static bool Available => Exe != null;

    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    private static ProcessStartInfo Start(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(Exe!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    // What somebody waits for - a song's waveform and cover, a film strip's first pictures - runs like any other program.
    // Only what fills in afterwards steps back behind them (on a PC with all its cores busy, a render or a game, that means
    // seconds of standing still - which is what those first ones used to do).
    private static async Task<byte[]?> RunForBytes(List<string> args, CancellationToken ct, int timeoutMs = 15000, bool later = false)
    {
        if (!Available) return null;
        using var p = Launch(Start(args));
        if (p == null) return null;
        if (later) try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { /* exited already */ }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutMs);
        p.StandardError.ReadToEndAsync(timeout.Token).Forget(); // (read so the pipe never fills up)
        using var ms = new MemoryStream();
        try
        {
            await p.StandardOutput.BaseStream.CopyToAsync(ms, timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { /* gone */ }
            return null;
        }
        return p.ExitCode == 0 && ms.Length > 0 ? ms.ToArray() : null;
    }

    private static BitmapSource? Decode(byte[]? bytes)
    {
        if (bytes == null) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            // copy into a plain bitmap: decoder frames stay tied to the thread that created them
            return Imaging.PixelBuffer.FromBitmap(dec.Frames[0]).ToBitmap();
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ one in waiting

    // Windows reads a program without a signature through before every single start: 0.4 to 0.6 s for the 100 MB of
    // ffmpeg.exe - each song wanted two, a film strip up to 48. Unless the program is running already: then the next one
    // is there in 15 ms. So one of them waits, for input that never comes, while FFmpeg is wanted now and then. It takes
    // 0.2 MB of memory and no processor time, ends by itself when LinearFrame does (its input closes, also after a
    // crash), and is let go when nothing has asked for FFmpeg for a while.
    private static readonly object StandbyGate = new();
    private static readonly TimeSpan StandbyFor = TimeSpan.FromMinutes(20);
    private static Process? _standby;
    private static Timer? _standbyWatch;
    private static long _wantedAt;
    private static bool _standbyFailed;

    /// <summary>
    /// FFmpeg will be wanted soon: makes sure one is waiting. Takes as long as a start does when there is none, so not on
    /// the UI thread. False: FFmpeg isn't there or can't be started.
    /// </summary>
    public static bool Standby()
    {
        lock (StandbyGate)
        {
            _wantedAt = Environment.TickCount64;
            if (_standby is { HasExited: false }) return true;
            if (!Available) return false;
            if (_standbyFailed) return true; // it does not stay for some reason: every start takes its time then
            _standby?.Dispose();
            _standby = null;
            try
            {
                var psi = new ProcessStartInfo(Exe!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
                foreach (var a in new[] { "-hide_banner", "-loglevel", "quiet", "-f", "s16le", "-i", "pipe:0", "-f", "null", "-" }) psi.ArgumentList.Add(a);
                _standby = Process.Start(psi);
                if (_standby == null) return false;
                _standbyWatch ??= new Timer(_ => WatchStandby());
                _standbyWatch.Change(TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(1));
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("FFmpeg can't be started: " + ex.Message);
                return false;
            }
        }
    }

    private static void WatchStandby()
    {
        lock (StandbyGate)
        {
            if (_standby == null) return;
            if (_standby.HasExited)
            {
                _standbyFailed = Environment.TickCount64 - _wantedAt < 60_000; // it did not even wait a minute
                EndStandby();
            }
            else if (Environment.TickCount64 - _wantedAt > StandbyFor.TotalMilliseconds) EndStandby();
            else Native.SetProcessWorkingSetSizeEx(_standby.Handle, new IntPtr(-1), new IntPtr(-1), 0); // (its pages go back to Windows)
        }
    }

    /// <summary>Lets the waiting one go (also before an update, which may bring another ffmpeg.exe).</summary>
    public static void EndStandby()
    {
        lock (StandbyGate)
        {
            _standbyWatch?.Change(Timeout.Infinite, Timeout.Infinite);
            var p = _standby;
            _standby = null;
            if (p == null) return;
            try
            {
                p.StandardInput.Close();
                if (!p.WaitForExit(1000)) p.Kill();
            }
            catch { /* gone already */ }
            p.Dispose();
        }
    }

    internal static int StandbyId
    {
        get { lock (StandbyGate) return _standby is { HasExited: false } p ? p.Id : 0; }
    }

    /// <summary>Every FFmpeg is started here, never on the UI thread (the first one takes a moment, see above).</summary>
    public static Process? Launch(ProcessStartInfo psi)
    {
        Standby();
        return Process.Start(psi);
    }

    // An "async" method runs on its caller's thread up to its first wait. Called from a window, the start of ffmpeg.exe
    // froze the window (a song's player started two of them before it could show itself). So each of these begins on a
    // worker thread.

    /// <summary>
    /// One frame of a video as a picture. <paramref name="matrix"/> (bt709 / bt601 / bt2020): how the colours of a file
    /// that does not say are to be read - the player guesses by the picture's size, FFmpeg always takes the old
    /// standard; a frame shown next to the player's own picture has to be read the player's way.
    /// <paramref name="later"/>: nobody waits for it.
    /// </summary>
    public static Task<BitmapSource?> Frame(string file, double t, int height, CancellationToken ct, string? matrix = null, bool later = false) =>
        Task.Run(() => FrameCore(file, t, height, ct, matrix, later), ct);

    private static async Task<BitmapSource?> FrameCore(string file, double t, int height, CancellationToken ct, string? matrix, bool later)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-nostdin",
            "-ss", F(Math.Max(0, t)), "-i", file,
            "-frames:v", "1", "-an", "-sn", "-dn",
            "-vf", $"scale=-2:{height}:flags=bilinear{(matrix != null ? ":in_color_matrix=" + matrix : "")}",
            "-f", "image2pipe", "-c:v", "bmp", "pipe:1",
        };
        return Decode(await RunForBytes(args, ct, 10000, later));
    }

    /// <summary>
    /// A film strip's pictures, quickly: each is the keyframe before its time, so nothing but that one frame has to be
    /// decoded (the exact one takes everything since that keyframe - seconds of film), and one ffmpeg brings several.
    /// <paramref name="got"/> is called for each as it comes, on any thread. The result lists the ones that still want an
    /// exact picture: those that look just like the one before (the same keyframe), and any that did not come.
    /// </summary>
    public static Task<List<int>> Strip(string file, double[] times, int height, int width, Action<int, BitmapSource> got, CancellationToken ct) =>
        Task.Run(() => StripCore(file, times, height, width, got, ct), ct);

    private static async Task<List<int>> StripCore(string file, double[] times, int height, int width, Action<int, BitmapSource> got, CancellationToken ct)
    {
        // each of them opens the film for itself, 4K costs about 100 MB apiece: fewer at a time then
        int together = width > 2600 ? 3 : width > 1930 ? 5 : 8;
        var prints = new ulong[times.Length];
        // each group's pictures are spread over the whole film: the strip is full as soon as the first group is there (every
        // place shows the nearest picture), and the next ones only make it finer
        int groups = (times.Length + together - 1) / together;
        using var gate = new SemaphoreSlim(2);
        await Task.WhenAll(Enumerable.Range(0, groups).Select(async g =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var mine = Enumerable.Range(0, times.Length).Where(i => i % groups == g).ToArray();
                int n = mine.Length;
                var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin" };
                var graph = new StringBuilder();
                for (int i = 0; i < n; i++)
                {
                    args.AddRange(new[] { "-threads", "1", "-noaccurate_seek", "-ss", F(Math.Max(0, times[mine[i]])), "-i", file });
                    graph.Append(CultureInfo.InvariantCulture, $"[{i}:v:0]trim=end_frame=1,scale=-2:{height}:flags=bilinear,setsar=1,setpts={i}[v{i}];");
                }
                for (int i = 0; i < n; i++) graph.Append(CultureInfo.InvariantCulture, $"[v{i}]");
                graph.Append(CultureInfo.InvariantCulture, $"concat=n={n}:v=1:a=0[o]");
                args.AddRange(new[] { "-filter_complex", graph.ToString(), "-map", "[o]", "-fps_mode", "passthrough", "-f", "image2pipe", "-c:v", "bmp", "pipe:1" });
                // (nothing says which picture a missing one was: then none of this group counts)
                var bytes = await RunForBytes(args, ct, 20000);
                var pics = SplitBitmaps(bytes);
                if (pics.Count != n) return;
                for (int i = 0; i < n; i++)
                {
                    var bmp = Decode(pics[i]);
                    if (bmp == null || ct.IsCancellationRequested) continue;
                    prints[mine[i]] = BitConverter.ToUInt64(System.Security.Cryptography.SHA256.HashData(pics[i])) | 1;
                    got(mine[i], bmp);
                }
            }
            finally { gate.Release(); }
        }));
        return Enumerable.Range(0, times.Length).Where(i => prints[i] == 0 || i > 0 && prints[i] == prints[i - 1]).ToList();
    }

    /// <summary>
    /// Exact pictures at even distances (<paramref name="step"/> seconds), all out of one pass over that stretch of the
    /// film: decoding goes on from one to the next instead of beginning at a keyframe again for each. Frames that no other
    /// needs are left out, so a picture may be a few hundredths of a second late. Those that don't come are not missed -
    /// the keyframes' pictures are there already.
    /// </summary>
    public static Task Row(string file, double from, double step, int count, int height, Action<int, BitmapSource> got, CancellationToken ct) =>
        Task.Run(async () =>
        {
            var args = new List<string>
            {
                "-hide_banner", "-loglevel", "error", "-nostdin", "-threads", "4", "-skip_frame", "noref",
                "-ss", F(Math.Max(0, from)), "-t", F((count - 1) * step + 0.5), "-i", file, "-an", "-sn", "-dn",
                "-vf", string.Create(CultureInfo.InvariantCulture, $"select='gte(t,selected_n*{step:0.######})',scale=-2:{height}:flags=bilinear"),
                "-fps_mode", "passthrough", "-frames:v", count.ToString(CultureInfo.InvariantCulture), "-f", "image2pipe", "-c:v", "bmp", "pipe:1",
            };
            var pics = SplitBitmaps(await RunForBytes(args, ct, 60000, later: true));
            for (int i = 0; i < Math.Min(count, pics.Count) && !ct.IsCancellationRequested; i++)
                if (Decode(pics[i]) is { } bmp) got(i, bmp);
        }, ct);

    /// <summary>BMP files one after another (each says how long it is).</summary>
    private static List<byte[]> SplitBitmaps(byte[]? all)
    {
        var list = new List<byte[]>();
        for (int at = 0; all != null && at + 54 <= all.Length && all[at] == 'B' && all[at + 1] == 'M';)
        {
            int size = BitConverter.ToInt32(all, at + 2);
            if (size < 54 || size > all.Length - at) break;
            list.Add(all.AsSpan(at, size).ToArray());
            at += size;
        }
        return list;
    }

    public static Task<BitmapSource?> CoverArt(string file, CancellationToken ct) =>
        Task.Run(() => CoverArtCore(file, ct), ct);

    private static async Task<BitmapSource?> CoverArtCore(string file, CancellationToken ct)
    {
        var (cover, sure) = SongCover.Read(file, 600);
        if (sure || ct.IsCancellationRequested) return cover;
        if (!Available) return null;
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-i", file,
            "-map", "0:v:0?", "-frames:v", "1", "-an", "-vf", "scale='min(600,iw)':-2",
            "-f", "image2pipe", "-c:v", "png", "pipe:1",
        };
        return Decode(await RunForBytes(args, ct, 8000));
    }

    /// <summary>
    /// Peak envelope of the audio, <paramref name="bins"/> values in 0..1. Decoded at 8 kHz, the band voices and nearly
    /// all music live in (at the 200-2000 Hz used before, the resampler's low-pass kept little more than the bass and
    /// a long voice recording came out flat), each channel on its own (a mono mix cancels channels out of phase),
    /// and read as a stream: an hour-long file is ~4 s of decoding and no buffer at all.
    /// </summary>
    public static Task<float[]?> Waveform(string file, int bins, double duration, CancellationToken ct) =>
        Task.Run(() => WaveformCore(file, bins, duration, ct), ct);

    private static async Task<float[]?> WaveformCore(string file, int bins, double duration, CancellationToken ct)
    {
        if (!Available || bins <= 0) return null;
        string key = WaveKey(file);
        lock (WaveCache)
        {
            // the editor opened on the song that is playing, or a song played a while ago: its sound has been read already
            int hit = WaveCache.FindIndex(c => c.Key == key);
            if (hit >= 0 && WaveCache[hit].Fine.Count >= bins)
            {
                var known = WaveCache[hit];
                WaveCache.RemoveAt(hit);
                WaveCache.Insert(0, known);
                return Envelope(known.Fine, bins);
            }
        }
        const int Rate = 8000;
        // fine peaks while the sound comes (at least 100 a second, twice the bins), folded into the bins at the end
        // when the real length is known
        double perSec = Math.Max(100, duration > 0 ? 2.0 * bins / duration : 100);
        var acc = new PeakAccumulator(Math.Max(1, (int)(Rate / perSec)), duration > 0 ? (int)Math.Min(2_000_000, duration * perSec) + 16 : 4096);
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-i", file,
            "-vn", "-sn", "-dn", "-ac", "2", "-ar", Rate.ToString(CultureInfo.InvariantCulture),
            "-f", "s16le", "-c:a", "pcm_s16le", "pipe:1",
        };
        using var p = Launch(Start(args));
        if (p == null) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60 + Math.Max(0, duration) / 20));
        p.StandardError.ReadToEndAsync(timeout.Token).Forget(); // (read so the pipe never fills up)
        var buf = new byte[1 << 16];
        int carry = 0;
        try
        {
            var output = p.StandardOutput.BaseStream;
            int n;
            while ((n = await output.ReadAsync(buf.AsMemory(carry), timeout.Token)) > 0)
            {
                n += carry;
                int whole = n / 4 * 4; // L+R, 16 bits each
                acc.Add(buf, whole);
                carry = n - whole;
                if (carry > 0) Buffer.BlockCopy(buf, whole, buf, 0, carry);
            }
            await p.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { /* gone */ }
            return null;
        }
        // a damaged end still leaves the rest to show
        if (acc.Fine.Count == 0) return null;
        var fine = acc.Finish();
        lock (WaveCache)
        {
            WaveCache.RemoveAll(c => c.Key == key);
            WaveCache.Insert(0, (key, fine));
            while (WaveCache.Count > 2 && WaveCache.Sum(c => (long)c.Fine.Count) > WaveCacheFloats) WaveCache.RemoveAt(WaveCache.Count - 1);
        }
        return Envelope(fine, bins);
    }

    // the fine peaks of the last files read: some twenty songs, or the last two however long (an hour is 1.4 MB)
    private const long WaveCacheFloats = 400_000;
    private static readonly List<(string Key, List<float> Fine)> WaveCache = new();

    private static string WaveKey(string file)
    {
        try
        {
            var fi = new FileInfo(file);
            return $"{fi.FullName}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        }
        catch { return file; }
    }

    /// <summary>Loudest sample of every few, the louder channel of the two.</summary>
    private sealed class PeakAccumulator(int step, int capacity)
    {
        public readonly List<float> Fine = new(capacity);
        private int _inStep, _peak;

        public void Add(byte[] pcm, int length)
        {
            var s = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(pcm.AsSpan(0, length));
            for (int i = 0; i + 1 < s.Length; i += 2)
            {
                int a = Math.Abs((int)s[i]), b = Math.Abs((int)s[i + 1]);
                if (b > a) a = b;
                if (a > _peak) _peak = a;
                if (++_inStep == step) { Fine.Add(_peak / 32768f); _peak = 0; _inStep = 0; }
            }
        }

        public List<float> Finish()
        {
            if (_inStep > 0) { Fine.Add(_peak / 32768f); _inStep = 0; _peak = 0; }
            return Fine;
        }
    }

    /// <summary>
    /// Fine peaks folded into <paramref name="bins"/> (each the loudest of its slice), scaled to the loud parts of the
    /// file - the 99th percentile, not the single loudest click, which flattened everything else - with the quiet
    /// parts lifted (square root) the way a level meter reads.
    /// </summary>
    internal static float[] Envelope(IReadOnlyList<float> fine, int bins)
    {
        var peaks = new float[Math.Max(1, bins)];
        int n = fine.Count;
        if (n == 0) return peaks;
        for (int b = 0; b < peaks.Length; b++)
        {
            int s0 = (int)((long)n * b / peaks.Length), s1 = Math.Max(s0 + 1, (int)((long)n * (b + 1) / peaks.Length));
            float m = 0;
            for (int i = s0; i < s1 && i < n; i++) if (fine[i] > m) m = fine[i];
            peaks[b] = m;
        }
        var sorted = (float[])peaks.Clone();
        Array.Sort(sorted);
        float top = sorted[^1];
        if (top <= 0) return peaks; // silence
        // at least a quarter of the loudest: a file that is mostly silence doesn't blow its noise up to full bars
        float scale = Math.Max(sorted[(int)((sorted.Length - 1) * 0.99)], top * 0.25f);
        for (int i = 0; i < peaks.Length; i++) peaks[i] = MathF.Sqrt(Math.Min(1f, peaks[i] / scale));
        return peaks;
    }

    /// <summary>
    /// Lossless trim: no re-encoding, every stream is copied bit for bit. The cut starts at the keyframe before
    /// <paramref name="start"/>; MP4/MOV get an edit list so players still begin exactly at the chosen frame.
    /// </summary>
    public static async Task<(bool ok, string error)> Trim(string input, string output, double start, double end, IProgress<double>? progress, CancellationToken ct)
    {
        if (!Available) return (false, "ffmpeg.exe not found");
        double dur = Math.Max(0.05, end - start);
        var ext = Path.GetExtension(input).ToLowerInvariant();

        List<string> Build(bool withSubs)
        {
            var a = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
            if (start > 0.001) a.AddRange(new[] { "-ss", F(start) });
            a.AddRange(new[] { "-i", input, "-t", F(dur), "-map", "0:v?", "-map", "0:a?" });
            if (withSubs) a.AddRange(new[] { "-map", "0:s?" });
            if (withSubs && ext is ".mkv" or ".mka" or ".mk3d") a.AddRange(new[] { "-map", "0:t?" });
            a.AddRange(new[] { "-c", "copy", "-map_metadata", "0", "-map_chapters", "0" });
            if (!MediaFormats.IsMp4Family(input)) a.AddRange(new[] { "-avoid_negative_ts", "make_zero" });
            else a.AddRange(new[] { "-movflags", "+use_metadata_tags" });
            if (ext == ".mp3") a.AddRange(new[] { "-id3v2_version", "3", "-write_xing", "1" });
            a.AddRange(new[] { "-progress", "pipe:1", "-nostats", output });
            return a;
        }

        var (ok, err) = await RunTrim(Build(withSubs: true), dur, progress, ct);
        if (!ok && !ct.IsCancellationRequested)
        {
            Log.Warn($"Trim with subtitles failed ({err}), retrying without");
            (ok, err) = await RunTrim(Build(withSubs: false), dur, progress, ct);
        }
        if (!ok) { try { if (File.Exists(output)) File.Delete(output); } catch { /* ignore */ } }
        return (ok, err);
    }

    /// <summary>
    /// Keyframe timestamps (seconds) of the first video stream. Reads packets from the container without decoding
    /// (the framecrc muxer marks every non-keyframe with "F=..."), so it is about as fast as reading the file.
    /// </summary>
    public static async Task<double[]?> Keyframes(string file, CancellationToken ct) => (await KeyframeScan(file, ct)).Keyframes;

    /// <summary>
    /// Keyframe times of the first video track, and whether its frames are stored out of display order (B-frames) -
    /// stream-copied pieces of such a video don't join frame-exactly.
    /// </summary>
    public static Task<(double[]? Keyframes, bool Reordered)> KeyframeScan(string file, CancellationToken ct) =>
        Task.Run(() => KeyframeScanCore(file, ct), ct);

    private static async Task<(double[]? Keyframes, bool Reordered)> KeyframeScanCore(string file, CancellationToken ct)
    {
        if (!Available) return (null, true);
        var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-i", file, "-map", "0:v:0", "-c", "copy", "-f", "framecrc", "pipe:1" };
        using var p = Launch(Start(args));
        if (p == null) return (null, true);
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { /* exited already */ }
        p.StandardError.ReadToEndAsync(ct).Forget(); // (read so the pipe never fills up)
        var list = new List<double>();
        double tbNum = 1, tbDen = 1000;
        long maxPts = long.MinValue;
        bool reordered = false;
        try
        {
            string? line;
            while ((line = await p.StandardOutput.ReadLineAsync(ct)) != null)
            {
                if (line.StartsWith("#tb 0:"))
                {
                    var frac = line[6..].Trim().Split('/');
                    if (frac.Length == 2 && double.TryParse(frac[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) &&
                        double.TryParse(frac[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0)
                    { tbNum = n; tbDen = d; }
                    continue;
                }
                if (line.Length == 0 || line[0] == '#') continue;
                var parts = line.Split(',');
                if (parts.Length < 6) continue;
                bool key = true;
                if (parts.Length >= 7)
                {
                    var f = parts[6].Trim();
                    if (f.StartsWith("F=0x") && int.TryParse(f[4..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int flags))
                        key = (flags & 1) != 0 && (flags & 4) == 0;
                }
                if (!long.TryParse(parts[2].Trim(), out long pts)) continue;
                if (pts < maxPts) reordered = true;
                maxPts = Math.Max(maxPts, pts);
                if (key) list.Add(pts * tbNum / tbDen);
            }
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { /* gone */ }
            return (null, true);
        }
        if (list.Count == 0) return (null, reordered);
        list.Sort();
        return (list.ToArray(), reordered);
    }

    /// <summary>
    /// Removes [<paramref name="a"/>, <paramref name="b"/>] and joins what is left - again without re-encoding.
    /// Both halves are stream-copied into temporary files next to the output (each one gets clean timestamps,
    /// B-frame tails included) and then concatenated. <paramref name="b"/> should sit on a keyframe.
    /// </summary>
    public static async Task<(bool ok, string error)> CutOut(string input, string output, double a, double b, double duration, IProgress<double>? progress, CancellationToken ct, double[]? keyframes = null)
    {
        if (!Available) return (false, "ffmpeg.exe not found");
        if (a <= 0.05) return await Trim(input, output, b, duration, progress, ct);
        if (b >= duration - 0.05) return await Trim(input, output, 0, a, progress, ct);

        var ext = Path.GetExtension(input).ToLowerInvariant();
        var dir = Path.GetDirectoryName(Path.GetFullPath(output))!;
        var tag = Guid.NewGuid().ToString("N")[..8];
        var part1 = Path.Combine(dir, $".lf-part1-{tag}{ext}");
        var part2 = Path.Combine(dir, $".lf-part2-{tag}{ext}");
        var list = Path.Combine(dir, $".lf-list-{tag}.ffconcat");
        double len1 = a, len2 = Math.Max(0.05, duration - b), total = len1 + len2;

        // Where to seek so the second half starts exactly on the keyframe at b: aim between b and the next keyframe
        // (seeking just past a keyframe can land one keyframe earlier in some containers, e.g. Matroska).
        double seek2 = b + 0.001;
        if (keyframes is { Length: > 0 })
        {
            int i = Array.BinarySearch(keyframes, b - 0.0005);
            if (i < 0) i = ~i;
            if (i < keyframes.Length && Math.Abs(keyframes[i] - b) < 0.01)
            {
                double next = i + 1 < keyframes.Length ? keyframes[i + 1] : b + 1.0;
                seek2 = b + Math.Clamp((next - b) / 2, 0.001, 0.5);
            }
        }

        List<string> Piece(string outFile, double from, double? len, bool withSubs)
        {
            var x = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
            if (from > 0.001) x.AddRange(new[] { "-ss", F(from) });
            x.AddRange(new[] { "-i", input });
            if (len is double l) x.AddRange(new[] { "-t", F(l) });
            x.AddRange(new[] { "-map", "0:v?", "-map", "0:a?" });
            if (withSubs) x.AddRange(new[] { "-map", "0:s?" });
            x.AddRange(new[] { "-c", "copy", "-avoid_negative_ts", "make_zero", "-progress", "pipe:1", "-nostats", outFile });
            return x;
        }

        List<string> Join(bool withSubs)
        {
            var x = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-f", "concat", "-safe", "0", "-i", list,
                "-t", "0", "-i", input,                       // second input only lends its metadata
                "-map", "0:v?", "-map", "0:a?" };
            if (withSubs) x.AddRange(new[] { "-map", "0:s?" });
            x.AddRange(new[] { "-c", "copy", "-map_metadata", "1", "-avoid_negative_ts", "make_zero" });
            if (MediaFormats.IsMp4Family(input)) x.AddRange(new[] { "-movflags", "+use_metadata_tags" });
            if (ext == ".mp3") x.AddRange(new[] { "-id3v2_version", "3", "-write_xing", "1" });
            x.AddRange(new[] { "-progress", "pipe:1", "-nostats", output });
            return x;
        }

        IProgress<double> Slice(double from, double span) => new Progress<double>(v => progress?.Report(from + v * span));

        async Task<(bool, string)> Attempt(bool withSubs)
        {
            var r = await RunTrim(Piece(part1, 0, len1, withSubs), len1, Slice(0, 0.45 * len1 / total), ct);
            if (!r.Item1) return r;
            // +1 ms so the seek lands on the keyframe at b itself, not the one before
            r = await RunTrim(Piece(part2, seek2, null, withSubs), len2, Slice(0.45 * len1 / total, 0.45 * len2 / total), ct);
            if (!r.Item1) return r;
            static string Esc(string p) => p.Replace('\\', '/').Replace("'", "'\\''");
            File.WriteAllText(list, $"ffconcat version 1.0\nfile '{Esc(part1)}'\nfile '{Esc(part2)}'\n");
            return await RunTrim(Join(withSubs), total, Slice(0.45, 0.55), ct);
        }

        try
        {
            var (ok, err) = await Attempt(withSubs: true);
            if (!ok && !ct.IsCancellationRequested)
            {
                Log.Warn($"Cut with subtitles failed ({err}), retrying without");
                (ok, err) = await Attempt(withSubs: false);
            }
            if (!ok) { try { if (File.Exists(output)) File.Delete(output); } catch { /* ignore */ } }
            return (ok, err);
        }
        finally
        {
            foreach (var f in new[] { part1, part2, list }) { try { if (File.Exists(f)) File.Delete(f); } catch { /* temp */ } }
        }
    }

    /// <summary>
    /// Keeps several pieces of one file and joins them - without re-encoding (the general case of <see cref="CutOut"/>).
    /// FFmpeg's concat list reads the pieces straight from the file (in and out points), so every piece lasts exactly as
    /// long as it should and no temporary files are needed. Every piece after the first must start on a keyframe, and the
    /// video must not have B-frames (<see cref="KeyframeScan"/>) - then the joins are exact to the frame.
    /// </summary>
    public static async Task<(bool ok, string error)> CopyPieces(string input, string output, List<(double In, double Out)> pieces, double[]? keyframes, IProgress<double>? progress, CancellationToken ct)
    {
        if (!Available) return (false, "ffmpeg.exe not found");
        if (pieces.Count == 1) return await Trim(input, output, pieces[0].In, pieces[0].Out, progress, ct);
        var ext = Path.GetExtension(input).ToLowerInvariant();
        var dir = Path.GetDirectoryName(Path.GetFullPath(output))!;
        var list = Path.Combine(dir, $".lf-list-{Guid.NewGuid().ToString("N")[..8]}.ffconcat");
        double total = pieces.Sum(p => p.Out - p.In);
        static string T(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
        static string Esc(string p) => p.Replace('\\', '/').Replace("'", "'\\''");

        var sb = new StringBuilder("ffconcat version 1.0\n");
        string src = Esc(Path.GetFullPath(input));
        foreach (var (a, b) in pieces)
        {
            sb.Append($"file '{src}'\n");
            if (a > 0.0005) sb.Append($"inpoint {T(a)}\n");
            sb.Append($"outpoint {T(b)}\n");
        }

        List<string> Join(bool withSubs)
        {
            var x = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-f", "concat", "-safe", "0", "-i", list, "-t", "0", "-i", input, "-map", "0:v?", "-map", "0:a?" };
            if (withSubs) x.AddRange(new[] { "-map", "0:s?" });
            x.AddRange(new[] { "-c", "copy", "-map_metadata", "1" });
            // MP4/MOV: an edit list hides what comes before the first piece's start (it may begin between keyframes)
            if (!MediaFormats.IsMp4Family(input)) x.AddRange(new[] { "-avoid_negative_ts", "make_zero" });
            else x.AddRange(new[] { "-movflags", "+use_metadata_tags" });
            if (ext == ".mp3") x.AddRange(new[] { "-id3v2_version", "3", "-write_xing", "1" });
            x.AddRange(new[] { "-progress", "pipe:1", "-nostats", output });
            return x;
        }

        try
        {
            await File.WriteAllTextAsync(list, sb.ToString(), ct);
            var (ok, err) = await RunTrim(Join(withSubs: true), total, progress, ct);
            if (!ok && !ct.IsCancellationRequested)
            {
                Log.Warn($"Piece copy with subtitles failed ({err}), retrying without");
                (ok, err) = await RunTrim(Join(withSubs: false), total, progress, ct);
            }
            if (!ok) { try { if (File.Exists(output)) File.Delete(output); } catch { /* ignore */ } }
            return (ok, err);
        }
        finally
        {
            try { if (File.Exists(list)) File.Delete(list); } catch { /* temp */ }
        }
    }

    private static async Task<(bool, string)> RunTrim(List<string> args, double dur, IProgress<double>? progress, CancellationToken ct)
    {
        using var p = await Task.Run(() => Launch(Start(args)), CancellationToken.None);
        if (p == null) return (false, "ffmpeg did not start");
        var err = new StringBuilder();
        var errTask = Task.Run(async () =>
        {
            try
            {
                string? line;
                while ((line = await p.StandardError.ReadLineAsync()) != null)
                    if (err.Length < 4000) err.AppendLine(line);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { /* killed: nothing more to read */ }
        });
        try
        {
            string? line;
            while ((line = await p.StandardOutput.ReadLineAsync(ct)) != null)
            {
                if (line.StartsWith("out_time_us=") || line.StartsWith("out_time_ms="))
                {
                    if (long.TryParse(line.AsSpan(line.IndexOf('=') + 1), out long us) && dur > 0)
                        progress?.Report(Math.Clamp(us / 1_000_000.0 / dur, 0, 1));
                }
            }
            await p.WaitForExitAsync(ct);
            await errTask;
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { /* gone */ }
            return (false, "cancelled");
        }
        string e = err.ToString().Trim();
        if (p.ExitCode != 0) Log.Warn("ffmpeg trim failed: " + e);
        return (p.ExitCode == 0, e.Length > 300 ? e[^300..] : e);
    }
}
