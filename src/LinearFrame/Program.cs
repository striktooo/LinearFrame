using System.Runtime.InteropServices;
using LinearFrame.Core;

// The libraries of Windows come from Windows' own folder - never from a file of the same name that lies beside
// LinearFrame.exe (somebody may run it right out of "Downloads").
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace LinearFrame;

/// <summary>
/// The entry point. A second start while LinearFrame already runs - a file opened from Explorer, the Start menu entry,
/// "Trim with LinearFrame" - only has to hand its command line over to the running copy: that is done right here,
/// before any of the UI libraries are loaded, so a double-clicked video reaches the player without that detour.
/// </summary>
internal static class Program
{
    /// <summary>Commands that run on their own (no single-instance hand-over): the elevated HD set-up helper and the dev tools.</summary>
    internal static bool IsStandaloneCommand(string[] args) => args.Length > 0 && args[0] is "--hd-setup" or "--selftest" or "--make-icon"
        or "--icon-preview" or "--qr-test" or "--ocr-test" or "--ocr-file" or "--ocr-exp" or "--render-ui" or "--marketing" or "--compose";

    /// <summary>
    /// What build.ps1 asks the finished package: does it start at all, and on the .NET in its own "runtime" folder?
    /// (Exit code 0 = yes. No window, no single-instance lock, nothing written.)
    /// </summary>
    private static int RuntimeCheck()
    {
        string own = Path.Combine(AppContext.BaseDirectory, "runtime") + Path.DirectorySeparatorChar;
        bool Ours(Type t) => t.Assembly.Location.StartsWith(own, StringComparison.OrdinalIgnoreCase);
        return Ours(typeof(object)) && Ours(typeof(System.Windows.Window)) ? 0 : 3;
    }

    /// <summary>The command line, file names in full.</summary>
    internal static string[] Args { get; private set; } = Array.Empty<string>();

    /// <summary>
    /// A file opened from Explorer starts LinearFrame in that file's folder. It must not stay there: Windows also looks
    /// for programs and libraries in the current folder, and the folder could not be deleted, nor its USB stick be
    /// taken out, for as long as LinearFrame sits in the tray.
    /// </summary>
    internal static void LeaveFolder()
    {
        try { Environment.CurrentDirectory = AppContext.BaseDirectory; } catch { /* stays where it is */ }
    }

    private static void CompleteFileNames(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--") && !File.Exists(args[i])) continue;
            try { args[i] = Path.GetFullPath(args[i]); } catch { /* not a file name */ }
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        Native.SetDllDirectory(""); // = libraries are not looked for in the current folder
        if (args.Length == 1 && args[0] == "--runtime-check") return RuntimeCheck();
        StartupTrace.Begin();
        Args = args;
        if (!IsStandaloneCommand(args))
        {
            CompleteFileNames(args);
            LeaveFolder();
            if (SingleInstance.RunsAlready() && SingleInstance.HandOver(Args)) return 0;
        }
        StartupTrace.Mark("runtime");
        var app = new App();
        app.InitializeComponent();
        StartupTrace.Mark("app");
        return app.Run();
    }
}
