using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using LinearFrame.Player;
using LinearFrame.UI;
using LinearFrame.Viewer;

namespace LinearFrame.Core;

/// <summary>
/// Where you put the window of a film, a song or a picture: the next file - whatever it is - opens in the same spot.
/// A window in a corner stays in that corner, just as far from the edges, also when the next file needs a window of
/// another size; one around the middle stays around the middle. All numbers are physical pixels.
/// </summary>
public sealed class WindowSpot
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    /// <summary>The work area of the screen the window was on, and how much that screen enlarges things.</summary>
    public int AreaX { get; set; }
    public int AreaY { get; set; }
    public int AreaWidth { get; set; }
    public int AreaHeight { get; set; }
    public double Scale { get; set; } = 1;

    /// <summary>The spot a window is in now (null = it can't be told).</summary>
    internal static WindowSpot? Of(IntPtr hwnd)
    {
        if (!Native.GetWindowRect(hwnd, out var r) || r.Width <= 0 || r.Height <= 0) return null;
        if (!ScreenOf(Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST), out var area, out double scale)) return null;
        return new WindowSpot
        {
            X = r.Left, Y = r.Top, Width = r.Width, Height = r.Height,
            AreaX = area.Left, AreaY = area.Top, AreaWidth = area.Width, AreaHeight = area.Height, Scale = scale,
        };
    }

    /// <summary>The screen of this spot as it is now; false = there is no screen there any more (a monitor was unplugged).</summary>
    internal bool Screen(out Native.RECT area, out double scale)
    {
        area = default;
        scale = 1;
        if (AreaWidth <= 0 || AreaHeight <= 0) return false;
        var middle = new Native.POINT { X = AreaX + AreaWidth / 2, Y = AreaY + AreaHeight / 2 };
        return ScreenOf(Native.MonitorFromPoint(middle, Native.MONITOR_DEFAULTTONULL), out area, out scale);
    }

    internal static bool ScreenOf(IntPtr monitor, out Native.RECT area, out double scale)
    {
        area = default;
        scale = 1;
        var info = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
        if (monitor == IntPtr.Zero || !Native.GetMonitorInfo(monitor, ref info)) return false;
        area = info.rcWork;
        if (Native.GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi > 0) scale = dpi / 96.0;
        return area.Width > 0 && area.Height > 0;
    }

    /// <summary>Where a window of this size goes on the spot's screen (always whole on it).</summary>
    internal Native.RECT Place(int width, int height, Native.RECT area, double scale)
    {
        double k = Scale > 0 ? scale / Scale : 1;
        int x = area.Left + Along(X - AreaX, Width, AreaWidth, width, area.Width, k);
        int y = area.Top + Along(Y - AreaY, Height, AreaHeight, height, area.Height, k);
        return new Native.RECT { Left = x, Top = y, Right = x + width, Bottom = y + height };
    }

    /// <summary>
    /// One direction of it. <paramref name="near"/>: how far the window was from the left (or upper) edge of an area
    /// <paramref name="oldLength"/> long; <paramref name="size"/>: the new window's size, <paramref name="length"/>
    /// the area's length now, <paramref name="k"/> how much bigger a unit is on it.
    /// </summary>
    internal static int Along(int near, int oldSize, int oldLength, int size, int length, double k)
    {
        int free = length - size;
        if (free <= 0) return 0;
        int far = oldLength - near - oldSize;
        double edge = oldLength * 0.10, pos;
        if (size == oldSize && length == oldLength) pos = near;             // the same window: the very same place
        else if (near + far <= oldLength * 0.06) pos = free / 2.0;          // it went from edge to edge: it had no side
        else if (near <= edge && near <= far) pos = near * k;               // kept at this edge...
        else if (far <= edge) pos = free - far * k;                         // ...or at that one
        else pos = free * (near / (double)(near + far));                    // somewhere between: as much to this side as before
        return (int)Math.Round(Math.Clamp(pos, 0, free));
    }
}

/// <summary>What LinearFrame remembers about the windows files open in. Sizes are in units at 100 % scaling; 0 = never changed by you.</summary>
public sealed class FileWindowSettings
{
    /// <summary>Where such a window was put last (null = none was ever moved: files open in the middle of the screen).</summary>
    public WindowSpot? Spot { get; set; }
    /// <summary>A film's window by the size of its picture (the side of a square just as big) - every film has a shape of its own.</summary>
    public double Film { get; set; }
    public double SongWidth { get; set; }
    public double SongHeight { get; set; }
    public double PictureWidth { get; set; }
    public double PictureHeight { get; set; }
}

/// <summary>Finds the place for the window of a file, and notices when you give it another one.</summary>
internal static class FileWindows
{
    /// <summary>
    /// The place (physical pixels) for a window: where you left the last one - or, when none was ever moved, in the
    /// middle of the screen the file was opened on (<paramref name="appearing"/>: a new window) or the window is on.
    /// </summary>
    /// <param name="plain">Take the middle whatever is remembered (a file going straight into the editor).</param>
    /// <param name="size">How big the window is on a screen with this work area and scaling.</param>
    public static Native.RECT Place(Window w, IntPtr hwnd, bool appearing, bool plain, Func<Native.RECT, double, (int Width, int Height)> size)
    {
        if (!plain && App.Instance?.Settings.Files.Spot is { } spot && spot.Screen(out var area, out double scale))
        {
            var (sw, sh) = size(area, scale);
            var r = spot.Place(sw, sh, area, scale);
            if (!Covers(w, r)) return r;
        }
        IntPtr mon;
        if (appearing || hwnd == IntPtr.Zero)
        {
            Native.GetCursorPos(out var cursor);
            mon = Native.MonitorFromPoint(cursor, Native.MONITOR_DEFAULTTONEAREST);
        }
        else mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        if (!WindowSpot.ScreenOf(mon, out area, out scale)) return default;
        var (cw, ch) = size(area, scale);
        int x = area.Left + (area.Width - cw) / 2, y = area.Top + (area.Height - ch) / 2;
        return new Native.RECT { Left = x, Top = y, Right = x + cw, Bottom = y + ch };
    }

    /// <summary>
    /// A window there would lie on top of another open one (a picture opened while a film plays in the remembered
    /// corner): then the new window doesn't go there.
    /// </summary>
    private static bool Covers(Window self, Native.RECT r)
    {
        foreach (Window other in Application.Current.Windows)
        {
            if (ReferenceEquals(other, self) || other is not (PlayerWindow or ImageViewerWindow) || !other.IsVisible || other.WindowState == WindowState.Minimized) continue;
            if (WindowHelper.IsRehearsal(other)) continue;
            if (!Native.GetWindowRect(new WindowInteropHelper(other).Handle, out var o)) continue;
            long w = Math.Min(r.Right, o.Right) - Math.Max(r.Left, o.Left), h = Math.Min(r.Bottom, o.Bottom) - Math.Max(r.Top, o.Top);
            if (w > 0 && h > 0 && w * h * 2 > Math.Min((long)r.Width * r.Height, (long)o.Width * o.Height)) return true;
        }
        return false;
    }

    /// <summary>
    /// Calls <paramref name="moved"/> whenever you have moved or resized the window yourself (mouse, keyboard, Windows'
    /// snapping) - never for what the app or a change of the screens does to it. The flag: its size was changed too.
    /// </summary>
    public static void Watch(Window w, Action<bool> moved)
    {
        Native.RECT before = default, last = default;
        double scaleBefore = 1;
        bool wasMaximized = false, wasArranged = false;

        w.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            HwndSource.FromHwnd(hwnd)?.AddHook((IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
            {
                if (msg == Native.WM_ENTERSIZEMOVE)
                {
                    Native.GetWindowRect(h, out before);
                    scaleBefore = Scale(h);
                    wasMaximized = w.WindowState == WindowState.Maximized;
                    wasArranged = Native.IsArranged(h);
                }
                else if (msg == Native.WM_EXITSIZEMOVE)
                {
                    // (as the next thing this window does: Windows may still be putting it into a snapped place)
                    w.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                    {
                        if (w.WindowState != WindowState.Normal || !Native.GetWindowRect(h, out var now) || now.Equals(before)) return;
                        double k = Scale(h) / scaleBefore; // (a screen with another scaling changes a window's pixels, not its size)
                        bool sameSize = Math.Abs(now.Width - before.Width * k) < 6 && Math.Abs(now.Height - before.Height * k) < 6;
                        last = now;
                        moved(!wasMaximized && (!sameSize || wasArranged));
                    }));
                }
                return IntPtr.Zero;
            });
        };
        // snapped with the keyboard (Win + arrow) there was nothing to hear: looked at when the window goes
        w.Closing += (_, e) =>
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (e.Cancel || hwnd == IntPtr.Zero || w.WindowState != WindowState.Normal || !Native.IsArranged(hwnd)) return;
            if (Native.GetWindowRect(hwnd, out var now) && !now.Equals(last)) moved(true);
        };
    }

    private static double Scale(IntPtr hwnd) => Native.GetDpiForWindow(hwnd) is var dpi and > 0 ? dpi / 96.0 : 1;

    /// <summary>Keeps where the window is now - and, through <paramref name="sizes"/>, how big it is.</summary>
    public static void Remember(IntPtr hwnd, string what, Action<FileWindowSettings, WindowSpot>? sizes)
    {
        if (App.Instance?.Settings is not { } s || WindowSpot.Of(hwnd) is not { } spot) return;
        s.Files.Spot = spot;
        sizes?.Invoke(s.Files, spot);
        s.Save();
        Log.Info($"Window place kept ({what}{(sizes != null ? ", with its size" : "")}): {spot.Width}x{spot.Height} at {spot.X},{spot.Y} on {spot.AreaWidth}x{spot.AreaHeight} at {spot.AreaX},{spot.AreaY}");
    }
}
