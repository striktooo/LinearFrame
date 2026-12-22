namespace LinearFrame.Core;

internal static class AppPaths
{
    public const string AppName = "LinearFrame";

    /// <summary>Settings and small state (roaming).</summary>
    public static string DataDir { get; } = Init(
        Environment.GetEnvironmentVariable("LINEARFRAME_DATA_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName));

    /// <summary>Logs and caches (local).</summary>
    public static string LocalDir { get; } = Init(
        Environment.GetEnvironmentVariable("LINEARFRAME_DATA_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName));

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string LogFile => Path.Combine(LocalDir, "log.txt");

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, AppName + ".exe");
    public static string BaseDir => AppContext.BaseDirectory;

    /// <summary>A development build runs from bin\Debug or bin\Release - such builds never touch autostart.</summary>
    public static bool IsDevBuild =>
        BaseDir.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase) ||
        BaseDir.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// LINEARFRAME_INSTANCE=name runs a second, separate copy next to the normal one (own single-instance lock and
    /// message window) - for testing updates and the like without touching the installed app.
    /// </summary>
    public static string Instance { get; } = (Environment.GetEnvironmentVariable("LINEARFRAME_INSTANCE") ?? "").Trim();

    /// <summary>
    /// LINEARFRAME_GHOST=1 (test copies only): every window stays out of sight and never takes the focus - what happens
    /// when a file is opened can then be checked on the real thing (sizes, timing, the log) while somebody is using
    /// the computer, even playing full screen.
    /// </summary>
    public static bool Ghost { get; } = Instance.Length > 0 && Environment.GetEnvironmentVariable("LINEARFRAME_GHOST") == "1";

    /// <summary>A copy for trying things out: the switches made for tests (another update source, player options) only work there.</summary>
    public static bool IsTestCopy => Instance.Length > 0 || IsDevBuild;

    /// <summary>Only the real, installed app registers itself with Windows (autostart, Start menu entry).</summary>
    public static bool RegistersWithWindows => !IsDevBuild && Instance.Length == 0;

    public static string DefaultScreenshotDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), AppName);

    /// <summary>
    /// A file of the "engine" folder (libmpv-2.dll, ffmpeg.exe, the text models...). Only ever from there: beside
    /// LinearFrame.exe, or along PATH, could lie anybody's file of that name.
    /// </summary>
    public static string? FindEngineFile(string fileName)
    {
        string file = Path.Combine(BaseDir, "engine", fileName);
        return File.Exists(file) ? file : null;
    }

    private static string Init(string dir)
    {
        try { Directory.CreateDirectory(dir); } catch { /* read-only location - ignore */ }
        return dir;
    }
}
