using System.Buffers.Binary;
using System.Windows.Media.Imaging;
using LinearFrame.Core;

namespace LinearFrame.Player;

/// <summary>
/// The cover inside a song - ID3 tags (MP3), the iTunes list of an M4A, a FLAC picture block - read straight from the
/// file: a few milliseconds instead of starting ffmpeg.exe for it. Files come from anywhere: every length is checked
/// against what is really there, and anything unusual is left to FFmpeg.
/// </summary>
internal static class SongCover
{
    private const int MaxTag = 48 << 20, MaxPicture = 32 << 20;

    /// <summary>The cover (null: none), and whether that is for sure - otherwise FFmpeg should have a look.</summary>
    public static (BitmapSource? Cover, bool Sure) Read(string file, int maxWidth)
    {
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            var (picture, sure) = Path.GetExtension(file).ToLowerInvariant() switch
            {
                ".mp3" => Id3(fs),
                ".m4a" or ".m4b" => Mp4(fs),
                ".flac" => Flac(fs),
                _ => (null, false),
            };
            if (picture == null) return (null, sure);
            var bmp = Decode(picture, maxWidth);
            return (bmp, bmp != null);
        }
        catch (Exception ex)
        {
            Log.Warn("Cover: " + ex.Message);
            return (null, false);
        }
    }

    private static BitmapSource? Decode(byte[] data, int maxWidth)
    {
        try
        {
            int width;
            using (var head = new MemoryStream(data, writable: false))
                width = BitmapDecoder.Create(head, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0].PixelWidth;
            using var ms = new MemoryStream(data, writable: false);
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (width > maxWidth) bi.DecodePixelWidth = maxWidth;
            bi.StreamSource = ms;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }

    private static byte[]? Take(Stream s, long count, long limit)
    {
        if (count <= 0 || count > limit || count > s.Length - s.Position) return null;
        var b = new byte[count];
        s.ReadExactly(b);
        return b;
    }

    // ------------------------------------------------------------------ MP3: ID3v2 at the start of the file

    private static int SynchSafe(ReadOnlySpan<byte> b) => (b[0] & 0x7F) << 21 | (b[1] & 0x7F) << 14 | (b[2] & 0x7F) << 7 | b[3] & 0x7F;

    private static (byte[]?, bool) Id3(Stream s)
    {
        Span<byte> h = stackalloc byte[10];
        if (s.ReadAtLeast(h, 10, false) < 10 || h[0] != 'I' || h[1] != 'D' || h[2] != '3') return (null, false); // no tag here (an old one at the end holds no picture)
        int version = h[3];
        bool unsync = (h[5] & 0x80) != 0, extended = (h[5] & 0x40) != 0;
        if (version is < 2 or > 4 || extended) return (null, false);
        var tag = Take(s, SynchSafe(h[6..]), MaxTag);
        if (tag == null) return (null, false);
        if (unsync && version < 4) tag = Resync(tag);

        int head = version == 2 ? 6 : 10;
        byte[]? any = null;
        for (int at = 0; at + head <= tag.Length && tag[at] != 0;)
        {
            var f = tag.AsSpan(at);
            string id = System.Text.Encoding.Latin1.GetString(f[..(version == 2 ? 3 : 4)]);
            int size = version switch
            {
                2 => f[3] << 16 | f[4] << 8 | f[5],
                3 => BinaryPrimitives.ReadInt32BigEndian(f[4..]),
                _ => SynchSafe(f[4..]),
            };
            if (size < 0 || size > tag.Length - at - head) return (any, any != null);
            at += head;
            if (id is not ("APIC" or "PIC")) { at += size; continue; }
            var body = tag.AsSpan(at, size).ToArray();
            at += size;
            if (version >= 3)
            {
                int flags = f[9];
                if (version == 3 ? (flags & 0xC0) != 0 : (flags & 0x0C) != 0) return (null, false); // packed or encrypted
                if (version == 3 && (flags & 0x20) != 0) body = body.AsSpan(Math.Min(1, body.Length)).ToArray();   // a group's number in front
                if (version == 4)
                {
                    if ((flags & 0x40) != 0) body = body.AsSpan(Math.Min(1, body.Length)).ToArray();
                    if ((flags & 0x01) != 0) body = body.AsSpan(Math.Min(4, body.Length)).ToArray();              // its length once more
                    if ((flags & 0x02) != 0 || unsync) body = Resync(body);
                }
            }
            var (type, data) = Picture(body, version);
            if (data == null) continue;
            if (type == 3) return (data, true); // the front cover
            any ??= data;
        }
        return (any, true);
    }

    /// <summary>Encoding, kind of file, kind of picture, description, picture.</summary>
    private static (int Type, byte[]? Data) Picture(byte[] b, int version)
    {
        if (b.Length < 8) return (0, null);
        int at = 1;
        if (version == 2) at += 3; // "JPG" / "PNG"
        else
        {
            int end = Array.IndexOf(b, (byte)0, at);
            if (end < 0 || end - at > 64) return (0, null);
            if (System.Text.Encoding.Latin1.GetString(b, at, end - at) == "-->") return (0, null); // an address, not a picture
            at = end + 1;
        }
        if (at >= b.Length) return (0, null);
        int type = b[at++];
        if (b[0] is 1 or 2)
        {
            while (at + 1 < b.Length && (b[at] | b[at + 1]) != 0) at += 2; // UTF-16
            at += 2;
        }
        else
        {
            while (at < b.Length && b[at] != 0) at++;
            at++;
        }
        return at >= b.Length || b.Length - at > MaxPicture ? (type, null) : (type, b.AsSpan(at).ToArray());
    }

    /// <summary>Takes out the zeros that keep FF bytes in a tag from looking like the start of sound.</summary>
    private static byte[] Resync(byte[] b)
    {
        var r = new byte[b.Length];
        int n = 0;
        for (int i = 0; i < b.Length; i++)
        {
            r[n++] = b[i];
            if (b[i] == 0xFF && i + 1 < b.Length && b[i + 1] == 0) i++;
        }
        return r.AsSpan(0, n).ToArray();
    }

    // ------------------------------------------------------------------ M4A: moov / udta / meta / ilst / covr / data

    private static (byte[]?, bool) Mp4(Stream s)
    {
        long from = 0, to = s.Length;
        foreach (var name in new[] { "moov", "udta", "meta", "ilst", "covr", "data" })
        {
            var found = Atom(s, from, to, name);
            if (found == null) return (null, from > 0); // no such list: no cover (without "moov" it is no M4A at all)
            (from, to) = found.Value;
            if (name == "meta") from += 4;
        }
        // "data": the kind of picture and a language in front of it
        s.Position = from + 8;
        return to - from <= 8 ? (null, false) : Take(s, to - from - 8, MaxPicture) is { } pic ? (pic, true) : (null, false);
    }

    private static (long From, long To)? Atom(Stream s, long from, long to, string name)
    {
        Span<byte> h = stackalloc byte[16];
        for (int guard = 0; guard < 4096 && from + 8 <= to; guard++)
        {
            s.Position = from;
            if (s.ReadAtLeast(h[..8], 8, false) < 8) return null;
            long size = BinaryPrimitives.ReadUInt32BigEndian(h), head = 8;
            if (size == 1)
            {
                if (s.ReadAtLeast(h[8..], 8, false) < 8) return null;
                size = BinaryPrimitives.ReadInt64BigEndian(h[8..]);
                head = 16;
            }
            else if (size == 0) size = to - from;
            if (size < head || size > to - from) return null;
            if (h[4] == name[0] && h[5] == name[1] && h[6] == name[2] && h[7] == name[3]) return (from + head, from + size);
            from += size;
        }
        return null;
    }

    // ------------------------------------------------------------------ FLAC: picture blocks before the sound

    private static (byte[]?, bool) Flac(Stream s)
    {
        Span<byte> h = stackalloc byte[4];
        if (s.ReadAtLeast(h, 4, false) < 4 || !h.SequenceEqual("fLaC"u8)) return (null, false);
        byte[]? any = null;
        for (int guard = 0; guard < 256; guard++)
        {
            if (s.ReadAtLeast(h, 4, false) < 4) return (any, any != null);
            bool last = (h[0] & 0x80) != 0;
            int kind = h[0] & 0x7F, size = h[1] << 16 | h[2] << 8 | h[3];
            long next = s.Position + size;
            if (next > s.Length) return (any, any != null);
            if (kind == 6 && Take(s, size, MaxPicture) is { } b)
            {
                int at = 4;
                int Number() { int v = at + 4 <= b.Length ? BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(at)) : -1; at += 4; return v; }
                int type = b.Length >= 4 ? BinaryPrimitives.ReadInt32BigEndian(b) : 0;
                int mime = Number();
                if (mime < 0 || mime > 256) return (any, false);
                bool address = mime == 3 && at + 3 <= b.Length && b.AsSpan(at, 3).SequenceEqual("-->"u8);
                at += mime;
                int text = Number();
                if (text < 0 || text > b.Length) return (any, false);
                at += text + 16; // the description; width, height, depth, colours
                int length = Number();
                if (length <= 0 || length > b.Length - at) return (any, false);
                if (!address)
                {
                    var data = b.AsSpan(at, length).ToArray();
                    if (type == 3) return (data, true);
                    any ??= data;
                }
            }
            if (last) return (any, true);
            s.Position = next;
        }
        return (any, any != null);
    }
}
