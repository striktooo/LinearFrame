namespace LinearFrame.Core;

/// <summary>
/// LinearFrame's corner of the temporary folder: a banner's sound for the preview, pieces of a film being saved, captures
/// that are only in the clipboard. Each is removed when it is done with - and what a crash left behind after some days.
/// </summary>
internal static class TempFiles
{
    private static string Root => Path.Combine(Path.GetTempPath(), "LinearFrame");

    /// <summary>The folder (or one inside it), there to be written to.</summary>
    public static string Folder(string? inside = null)
    {
        var dir = inside == null ? Root : Path.Combine(Root, inside);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Takes away what is old. Only files and folders with the names LinearFrame gives them. (Any thread.)</summary>
    public static void Tidy() => Tidy(Root);

    internal static int Tidy(string root)
    {
        int gone = 0;
        try
        {
            if (!Directory.Exists(root)) return 0;
            void Clear(IEnumerable<FileSystemInfo> all, double days)
            {
                foreach (var f in all)
                {
                    try
                    {
                        if (DateTime.UtcNow - f.LastWriteTimeUtc < TimeSpan.FromDays(days) || f.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                        if (f is DirectoryInfo d) d.Delete(true); else f.Delete();
                        gone++;
                    }
                    catch { /* in use: another time */ }
                }
            }
            var dir = new DirectoryInfo(root);
            Clear(dir.EnumerateFiles("banner-*.wav"), 14);
            Clear(dir.EnumerateFiles("frame-*.png"), 1);
            Clear(dir.EnumerateDirectories("export-*"), 2);
            var clips = new DirectoryInfo(Path.Combine(root, "clipboard"));
            if (clips.Exists && !clips.Attributes.HasFlag(FileAttributes.ReparsePoint)) Clear(clips.EnumerateFiles("*.png"), 2);
        }
        catch (Exception ex) { Log.Warn("Temporary files: " + ex.Message); }
        if (gone > 0) Log.Info($"Temporary files: {gone} old ones removed");
        return gone;
    }
}
