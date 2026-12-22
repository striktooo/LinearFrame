using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LinearFrame.Core;

/// <summary>Hidden top-level window that receives hotkeys, tray callbacks, IPC and system broadcasts.</summary>
internal sealed class MessageWindow : IDisposable
{
    public static string Title => Ipc.WindowTitle;
    private readonly HwndSource _source;
    private readonly List<Func<int, IntPtr, IntPtr, bool>> _handlers = new();

    public IntPtr Handle => _source.Handle;

    public MessageWindow()
    {
        var p = new HwndSourceParameters(Title)
        {
            WindowStyle = unchecked((int)Native.WS_POPUP),
            ExtendedWindowStyle = Native.WS_EX_TOOLWINDOW,
            Width = 0,
            Height = 0,
            PositionX = -32000,
            PositionY = -32000,
        };
        _source = new HwndSource(p);
        _source.AddHook(Hook);
    }

    public void AddHandler(Func<int, IntPtr, IntPtr, bool> handler) => _handlers.Add(handler);

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        foreach (var h in _handlers)
        {
            try
            {
                if (h(msg, wParam, lParam)) { handled = true; return new IntPtr(1); }
            }
            catch (Exception ex) { Log.Error("Message handler failed", ex); }
        }
        return IntPtr.Zero;
    }

    public void Dispose() => _source.Dispose();
}

/// <summary>Notification-area icon built on Shell_NotifyIcon (no WinForms dependency).</summary>
internal sealed class TrayIcon : IDisposable
{
    public const int CallbackMessage = Native.WM_APP + 1;
    public static readonly int TaskbarCreated = (int)Native.RegisterWindowMessage("TaskbarCreated");

    private readonly IntPtr _hwnd;
    private readonly object _sync = new();
    private IntPtr _icon;
    private string _tip;
    private volatile bool _added, _disposed;
    private int _showing;

    public event Action? Click;
    public event Action<int, int>? ContextMenu;
    public event Action? BalloonClick;

    public TrayIcon(IntPtr hwnd, IntPtr icon, string tip)
    {
        _hwnd = hwnd;
        _icon = icon;
        _tip = tip;
    }

    private Native.NOTIFYICONDATA Data() => new()
    {
        cbSize = Marshal.SizeOf<Native.NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = _tip.Length > 127 ? _tip[..127] : _tip,
        szInfo = "",
        szInfoTitle = "",
    };

    /// <summary>
    /// Puts the icon into the notification area - on a thread of its own: right after Windows starts, the taskbar can
    /// keep a caller waiting for 10 s and then still refuse, and the UI thread must stay free for the screenshot
    /// shortcut meanwhile. Tries again until the taskbar takes it.
    /// </summary>
    public void Show()
    {
        if (AppPaths.Ghost) return; // a test copy that must not be seen: no second icon next to the clock
        if (Interlocked.Exchange(ref _showing, 1) == 1) return;
        var t = new Thread(() =>
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int attempts = 0;
                while (!_disposed && attempts < 60)
                {
                    attempts++;
                    if (TryAdd()) break;
                    Thread.Sleep(attempts < 10 ? 1500 : 5000);
                }
                Log.Info($"Tray icon added: {_added} ({sw.ElapsedMilliseconds} ms, {attempts} attempt{(attempts == 1 ? "" : "s")})");
            }
            catch (Exception ex) { Log.Error("Tray icon", ex); }
            finally { Interlocked.Exchange(ref _showing, 0); }
        }) { IsBackground = true, Name = "tray icon" };
        t.Start();
    }

    private bool TryAdd()
    {
        lock (_sync)
        {
            if (_disposed) return false;
            var d = Data();
            d.uFlags = Native.NIF_MESSAGE | Native.NIF_ICON | Native.NIF_TIP | Native.NIF_SHOWTIP;
            // already there (e.g. the first try timed out but went through, or after an explorer hiccup): update it
            bool ok = Native.Shell_NotifyIcon(Native.NIM_ADD, ref d) || Native.Shell_NotifyIcon(Native.NIM_MODIFY, ref d);
            if (ok)
            {
                d.uVersion = Native.NOTIFYICON_VERSION_4;
                Native.Shell_NotifyIcon(Native.NIM_SETVERSION, ref d);
            }
            _added = ok;
            if (ok && _unsaid is { } said)
            {
                _unsaid = null;
                Say(said.Title, said.Text);
            }
            return ok;
        }
    }

    private (string Title, string Text)? _unsaid; // a message from before the taskbar took the icon

    public bool IsVisible => _added;

    public void SetTip(string tip)
    {
        _tip = tip;
        if (!_added) return;
        var d = Data();
        d.uFlags = Native.NIF_TIP | Native.NIF_SHOWTIP;
        Native.Shell_NotifyIcon(Native.NIM_MODIFY, ref d);
    }

    public void SetIcon(IntPtr icon)
    {
        var old = _icon;
        _icon = icon;
        if (_added)
        {
            var d = Data();
            d.uFlags = Native.NIF_ICON;
            Native.Shell_NotifyIcon(Native.NIM_MODIFY, ref d);
        }
        if (old != IntPtr.Zero && old != icon) Native.DestroyIcon(old);
    }

    /// <summary>A message next to the clock - as soon as the icon is there (right after Windows starts that can take a while).</summary>
    public void ShowInfo(string title, string text)
    {
        lock (_sync)
        {
            if (_added) Say(title, text);
            else _unsaid = (title, text);
        }
    }

    private void Say(string title, string text)
    {
        var d = Data();
        d.uFlags = Native.NIF_INFO;
        d.szInfoTitle = title.Length > 63 ? title[..63] : title;
        d.szInfo = text.Length > 255 ? text[..255] : text;
        d.dwInfoFlags = Native.NIIF_USER | Native.NIIF_LARGE_ICON;
        d.hBalloonIcon = _icon;
        Native.Shell_NotifyIcon(Native.NIM_MODIFY, ref d);
    }

    public bool Handle(int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == TaskbarCreated)
        {
            _added = false;
            Show();
            return false;
        }
        if (msg != CallbackMessage) return false;

        int evt = Native.LoWord(lParam);
        switch (evt)
        {
            case Native.NIN_SELECT:
            case Native.NIN_KEYSELECT:
                Click?.Invoke();
                break;
            case Native.WM_CONTEXTMENU:
                ContextMenu?.Invoke(Native.LoWord(wParam), Native.HiWord(wParam));
                break;
            case Native.NIN_BALLOONUSERCLICK:
                BalloonClick?.Invoke();
                break;
        }
        return true;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            if (_added)
            {
                var d = Data();
                Native.Shell_NotifyIcon(Native.NIM_DELETE, ref d);
                _added = false;
            }
            if (_icon != IntPtr.Zero) { Native.DestroyIcon(_icon); _icon = IntPtr.Zero; }
        }
    }
}

/// <summary>
/// System-wide shortcuts. Keys (combinations or a single key like End) go through RegisterHotKey - zero CPU while idle.
/// Mouse buttons need a low-level mouse hook, which only exists while a mouse button is actually bound.
/// </summary>
internal sealed class HotkeyManager
{
    private const uint MOD_NOREPEAT = 0x4000;
    public const int MouseShortcutMessage = Native.WM_APP + 7;
    private readonly IntPtr _hwnd;
    private readonly Dictionary<int, Action> _actions = new();
    private readonly List<Action> _mouseActions = new();
    private readonly List<(HotMouse Button, uint Mods)> _mouseBindings = new();
    private MouseShortcutHook? _hook;
    private int _nextId = 0x100;

    public HotkeyManager(IntPtr hwnd) { _hwnd = hwnd; }

    public bool Register(HotkeyGesture gesture, Action action)
    {
        if (gesture.IsEmpty) return true;
        if (gesture.IsMouse)
        {
            _mouseBindings.Add((gesture.Mouse, gesture.Win32Modifiers));
            _mouseActions.Add(action);
            _hook ??= new MouseShortcutHook(_hwnd, MouseShortcutMessage);
            _hook.SetBindings(_mouseBindings.ToArray());
            return _hook.IsActive;
        }
        int id = _nextId++;
        bool ok = Native.RegisterHotKey(_hwnd, id, gesture.Win32Modifiers | MOD_NOREPEAT, gesture.VirtualKey);
        if (ok) _actions[id] = action;
        else Log.Warn($"RegisterHotKey failed for {gesture} (error {Marshal.GetLastWin32Error()})");
        return ok;
    }

    public void UnregisterAll()
    {
        foreach (var id in _actions.Keys) Native.UnregisterHotKey(_hwnd, id);
        _actions.Clear();
        _mouseBindings.Clear();
        _mouseActions.Clear();
        _hook?.Dispose();
        _hook = null;
    }

    public bool Handle(int msg, IntPtr wParam)
    {
        if (msg == MouseShortcutMessage)
        {
            int i = wParam.ToInt32();
            if (i >= 0 && i < _mouseActions.Count) _mouseActions[i]();
            return true;
        }
        if (msg != Native.WM_HOTKEY) return false;
        if (_actions.TryGetValue(wParam.ToInt32(), out var action))
        {
            action();
            return true;
        }
        return false;
    }
}

/// <summary>
/// Low-level mouse hook for the side buttons (Mouse 4 / Mouse 5). It runs on its own small thread, so the mouse never
/// waits for the UI thread, and the callback does nothing but compare two numbers for every other mouse event.
/// The bound click is swallowed (down and up), so e.g. a browser doesn't also go "Forward".
/// </summary>
internal sealed class MouseShortcutHook : IDisposable
{
    private readonly IntPtr _notify;
    private readonly int _message;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private Native.HookProc? _proc; // must stay referenced while the hook exists
    private IntPtr _hook;
    private uint _threadId;
    private volatile (HotMouse Button, uint Mods)[] _bindings = Array.Empty<(HotMouse, uint)>();
    private HotMouse _swallowUp; // hook thread only

    public bool IsActive => _hook != IntPtr.Zero;

    public MouseShortcutHook(IntPtr notify, int message)
    {
        _notify = notify;
        _message = message;
        _thread = new Thread(Run) { IsBackground = true, Name = "LinearFrame mouse shortcuts", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _ready.Wait(3000);
    }

    public void SetBindings((HotMouse Button, uint Mods)[] bindings) => _bindings = bindings;

    private void Run()
    {
        _threadId = Native.GetCurrentThreadId();
        _proc = Proc;
        _hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _proc, Native.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) Log.Warn($"Mouse hook failed (error {Marshal.GetLastWin32Error()})");
        else Log.Info("Mouse shortcut hook on");
        _ready.Set();
        if (_hook == IntPtr.Zero) return;
        while (Native.GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
        Native.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        Log.Info("Mouse shortcut hook off");
    }

    private IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int msg = (int)wParam;
            if (msg is Native.WM_XBUTTONDOWN or Native.WM_XBUTTONUP or Native.WM_MBUTTONDOWN or Native.WM_MBUTTONUP)
            {
                var button = msg is Native.WM_MBUTTONDOWN or Native.WM_MBUTTONUP ? HotMouse.Middle
                    : ((Marshal.ReadInt32(lParam, 8) >> 16) & 0xFFFF) == 1 ? HotMouse.XButton1 : HotMouse.XButton2;
                if (msg is Native.WM_XBUTTONUP or Native.WM_MBUTTONUP)
                {
                    if (_swallowUp == button) { _swallowUp = HotMouse.None; return new IntPtr(1); }
                }
                else
                {
                    var bindings = _bindings;
                    uint mods = CurrentModifiers();
                    for (int i = 0; i < bindings.Length; i++)
                    {
                        if (bindings[i].Button != button || bindings[i].Mods != mods) continue;
                        _swallowUp = button;
                        Native.PostMessage(_notify, _message, new IntPtr(i), IntPtr.Zero);
                        return new IntPtr(1);
                    }
                }
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private static uint CurrentModifiers()
    {
        uint m = 0;
        if (Down(0x12)) m |= 0x1;                 // Alt
        if (Down(0x11)) m |= 0x2;                 // Ctrl
        if (Down(0x10)) m |= 0x4;                 // Shift
        if (Down(0x5B) || Down(0x5C)) m |= 0x8;   // Win
        return m;
        static bool Down(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
    }

    public void Dispose()
    {
        if (_threadId != 0) Native.PostThreadMessage(_threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(1500);
        _ready.Dispose();
    }
}

/// <summary>
/// "Start with Windows". Programs in the Run key are held back by Windows for 20–30 s after you sign in, so a
/// screenshot right after a restart did nothing. A scheduled task of your own with a sign-in trigger starts LinearFrame
/// at once - it needs no admin rights. Where the task can't be created, the Run key is used as before.
/// Everything here talks to Task Scheduler / the registry: call it off the UI thread.
/// </summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    /// <summary>Bumped when the task definition changes - older tasks are then rewritten.</summary>
    private const string DefinitionVersion = "1";
    private static readonly object Gate = new();

    public enum TaskState { Missing, Current, Outdated, Disabled }

    /// <summary>Task names are per computer, so every Windows user gets their own.</summary>
    public static string TaskName
    {
        get
        {
            var user = new string(Environment.UserName.Where(c => "\\/:*?\"<>|".IndexOf(c) < 0).ToArray()).Trim();
            return $"{AppPaths.AppName} ({(user.Length > 0 ? user : "user")})";
        }
    }

    /// <summary>The switch in Settings was flipped.</summary>
    public static void Apply(bool enable)
    {
        lock (Gate)
        {
            try
            {
                if (enable)
                {
                    ClearTaskManagerSwitch();
                    if (Query(TaskName, AppPaths.ExePath) == TaskState.Current || Register(TaskName, AppPaths.ExePath)) RemoveRunValue();
                    else WriteRunValue();
                }
                else
                {
                    Delete(TaskName);
                    RemoveRunValue();
                }
            }
            catch (Exception ex) { Log.Error("Autostart change failed", ex); }
        }
    }

    /// <summary>
    /// At every start: make sure LinearFrame really starts at sign-in (moves the old Run entry over to the task, follows
    /// a moved folder). If you switched it off outside the app - in Task Manager's "Startup apps" or in Task Scheduler -
    /// that wins: returns false and the setting should follow.
    /// </summary>
    public static bool EnsureOnStart()
    {
        lock (Gate)
        {
            try
            {
                bool runEntry = RunValueExists();
                if (runEntry && SwitchedOffInTaskManager())
                {
                    RemoveRunValue();
                    ClearTaskManagerSwitch();
                    Log.Info("Autostart: switched off in Task Manager - setting follows");
                    return false;
                }
                var state = Query(TaskName, AppPaths.ExePath);
                if (state == TaskState.Disabled)
                {
                    RemoveRunValue();
                    Log.Info("Autostart: the task is disabled in Task Scheduler - setting follows");
                    return false;
                }
                if (state == TaskState.Current)
                {
                    if (runEntry) RemoveRunValue();
                    return true;
                }
                if (Register(TaskName, AppPaths.ExePath))
                {
                    RemoveRunValue();
                    ClearTaskManagerSwitch();
                    Log.Info($"Autostart: sign-in task '{TaskName}' {(state == TaskState.Missing ? "created" : "updated")}");
                }
                else WriteRunValue();
            }
            catch (Exception ex) { Log.Error("Autostart check failed", ex); }
            return true;
        }
    }

    // ------------------------------------------------------------------ Task Scheduler (COM, no admin rights)

    private static dynamic? RootFolder()
    {
        var t = Type.GetTypeFromProgID("Schedule.Service");
        if (t == null) return null;
        dynamic svc = Activator.CreateInstance(t)!;
        svc.Connect();
        return svc.GetFolder("\\");
    }

    internal static string BuildXml(string exe)
    {
        string user = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? $"{Environment.UserDomainName}\\{Environment.UserName}";
        static string E(string? s) => System.Security.SecurityElement.Escape(s ?? "") ?? "";
        // Priority 5 = a normal process (a task's default, 7, would make LinearFrame "below normal").
        // No time limit (the default stops a task after 3 days), and it also starts on battery power.
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Author>LinearFrame</Author>
                <Version>{DefinitionVersion}</Version>
                <Description>{E(L.T("Startup.TaskDescription"))}</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{E(user)}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{E(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>"{E(exe)}"</Command>
                  <Arguments>--tray</Arguments>
                  <WorkingDirectory>{E(Path.GetDirectoryName(exe))}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    internal static bool Register(string name, string exe)
    {
        try
        {
            var root = RootFolder();
            if (root == null) return false;
            // 6 = create or update, 3 = run as the signed-in user (no password stored)
            root.RegisterTask(name, BuildXml(exe), 6, null, null, 3, null);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Autostart: sign-in task could not be registered ({ex.Message}) - using the Run key");
            return false;
        }
    }

    internal static TaskState Query(string name, string exe)
    {
        string xml;
        try
        {
            var root = RootFolder();
            if (root == null) return TaskState.Missing;
            dynamic task = root.GetTask(name);
            xml = (string)task.Xml;
        }
        catch { return TaskState.Missing; }
        try
        {
            var doc = System.Xml.Linq.XDocument.Parse(xml);
            System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
            var task = doc.Root!;
            var trigger = task.Element(ns + "Triggers")?.Element(ns + "LogonTrigger");
            if (task.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value == "false" || trigger?.Element(ns + "Enabled")?.Value == "false")
                return TaskState.Disabled;
            var exec = task.Element(ns + "Actions")?.Element(ns + "Exec");
            string cmd = (exec?.Element(ns + "Command")?.Value ?? "").Trim().Trim('"');
            bool current = trigger != null
                && string.Equals(cmd, exe, StringComparison.OrdinalIgnoreCase)
                && (exec?.Element(ns + "Arguments")?.Value ?? "").Trim() == "--tray"
                && task.Element(ns + "RegistrationInfo")?.Element(ns + "Version")?.Value == DefinitionVersion;
            return current ? TaskState.Current : TaskState.Outdated;
        }
        catch { return TaskState.Outdated; }
    }

    internal static void Delete(string name)
    {
        try { RootFolder()?.DeleteTask(name, 0); }
        catch { /* not there */ }
    }

    // ------------------------------------------------------------------ Run key (fallback) and Task Manager's switch

    private static bool RunValueExists()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(AppPaths.AppName) != null;
    }

    private static void WriteRunValue()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(AppPaths.AppName, $"\"{AppPaths.ExePath}\" --tray");
    }

    private static void RemoveRunValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(AppPaths.AppName, false);
    }

    /// <summary>Task Manager → Startup apps keeps its on/off switch here (odd first byte = off).</summary>
    private static bool SwitchedOffInTaskManager()
    {
        using var key = Registry.CurrentUser.OpenSubKey(ApprovedKey);
        return key?.GetValue(AppPaths.AppName) is byte[] b && b.Length > 0 && (b[0] & 1) == 1;
    }

    private static void ClearTaskManagerSwitch()
    {
        using var key = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
        key?.DeleteValue(AppPaths.AppName, false);
    }
}

/// <summary>
/// Start menu entry, so LinearFrame can be found by typing its name. Created once; if the folder is moved later, the
/// entry is pointed at the new place. If you delete it, it stays deleted.
/// </summary>
internal static class StartMenuShortcut
{
    public static string LinkPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppPaths.AppName + ".lnk");

    public static void Ensure(AppSettings s)
    {
        try
        {
            string link = LinkPath;
            if (!s.StartMenuShortcutDone)
            {
                Create(link);
                s.StartMenuShortcutDone = true;
                s.Save();
            }
            else if (File.Exists(link) && !string.Equals(ReadTarget(link), AppPaths.ExePath, StringComparison.OrdinalIgnoreCase))
            {
                Create(link);
            }
        }
        catch (Exception ex) { Log.Error("Start menu shortcut failed", ex); }
    }

    public static void Create(string link)
    {
        var sl = (IShellLinkW)new ShellLink();
        try
        {
            sl.SetPath(AppPaths.ExePath);
            sl.SetWorkingDirectory(Path.GetDirectoryName(AppPaths.ExePath) ?? "");
            sl.SetDescription(L.T("App.Tagline"));
            sl.SetIconLocation(AppPaths.ExePath, 0);
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)sl).Save(link, true);
            Log.Info($"Start menu shortcut written: {link}");
        }
        finally { Marshal.FinalReleaseComObject(sl); }
    }

    public static string? ReadTarget(string link)
    {
        var sl = (IShellLinkW)new ShellLink();
        try
        {
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)sl).Load(link, 0);
            var sb = new StringBuilder(1024);
            sl.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            return sb.ToString();
        }
        finally { Marshal.FinalReleaseComObject(sl); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}

/// <summary>
/// A second click on the button that opened a menu or a popup closes it. Windows closes a menu or a popup on any click
/// outside it - on its own button too - and the same click then reached the button, which opened it again right away
/// (it "blinked"). The click that closed it is remembered for a moment and the button lets it go.
/// </summary>
internal static class PopupToggle
{
    private static WeakReference<FrameworkElement>? _owner;
    private static long _closedAt;

    /// <summary>The menu / popup of <paramref name="owner"/> just closed; remembered when that happened by a click on the owner.</summary>
    public static void Closed(FrameworkElement owner)
    {
        if (!UnderCursor(owner)) return;
        _owner = new WeakReference<FrameworkElement>(owner);
        _closedAt = Stopwatch.GetTimestamp();
    }

    /// <summary>The click being handled is the one that just closed this owner's menu / popup: don't open it again.</summary>
    public static bool JustClosed(FrameworkElement owner)
    {
        if (_owner == null || !_owner.TryGetTarget(out var o) || !ReferenceEquals(o, owner)) return false;
        _owner = null;
        return Stopwatch.GetElapsedTime(_closedAt).TotalMilliseconds < 500;
    }

    /// <summary>Wires a WPF popup to the button that opens it (call <see cref="JustClosed"/> in the button's click).</summary>
    public static void Attach(System.Windows.Controls.Primitives.Popup popup, FrameworkElement button) =>
        popup.Closed += (_, _) => Closed(button);

    private static bool UnderCursor(FrameworkElement e)
    {
        if (!e.IsVisible || PresentationSource.FromVisual(e) == null) return false;
        Native.GetCursorPos(out var pt);
        var p = e.PointFromScreen(new Point(pt.X, pt.Y));
        return p.X >= 0 && p.Y >= 0 && p.X <= e.ActualWidth && p.Y <= e.ActualHeight;
    }
}

/// <summary>Win32 popup menu - native look (rounded, dark mode aware) and zero WPF overhead.</summary>
internal sealed class NativeMenu : IDisposable
{
    private readonly IntPtr _handle;
    private readonly Dictionary<int, Action> _actions;
    private readonly List<NativeMenu> _children = new();
    private readonly int[] _counter;

    public NativeMenu() : this(new Dictionary<int, Action>(), new[] { 1 }) { }

    private NativeMenu(Dictionary<int, Action> actions, int[] counter)
    {
        _handle = Native.CreatePopupMenu();
        _actions = actions;
        _counter = counter;
    }

    public NativeMenu Add(string text, Action action, bool isChecked = false, bool enabled = true, bool isDefault = false)
    {
        int id = _counter[0]++;
        _actions[id] = action;
        uint flags = Native.MF_STRING | (isChecked ? Native.MF_CHECKED : 0) | (enabled ? 0 : Native.MF_GRAYED);
        Native.AppendMenu(_handle, flags, (UIntPtr)id, text);
        if (isDefault) Native.SetMenuDefaultItem(_handle, (uint)id, 0);
        return this;
    }

    public NativeMenu Separator()
    {
        Native.AppendMenu(_handle, Native.MF_SEPARATOR, UIntPtr.Zero, null);
        return this;
    }

    public NativeMenu Sub(string text, Action<NativeMenu> build, bool enabled = true)
    {
        var child = new NativeMenu(_actions, _counter);
        build(child);
        _children.Add(child);
        Native.AppendMenu(_handle, Native.MF_POPUP | (enabled ? 0 : Native.MF_GRAYED), (UIntPtr)(ulong)child._handle.ToInt64(), text);
        return this;
    }

    /// <summary>Shows the menu at screen pixel coordinates and runs the chosen action afterwards.</summary>
    public void Show(IntPtr owner, int x, int y, bool forceDark = false, bool alignBottom = false)
    {
        Native.TrySetMenuMode(forceDark ? 2 : 1, owner);
        Native.SetForegroundWindow(owner);
        uint flags = Native.TPM_RETURNCMD | Native.TPM_RIGHTBUTTON | Native.TPM_NONOTIFY | (alignBottom ? Native.TPM_BOTTOMALIGN : 0);
        int cmd = Native.TrackPopupMenuEx(_handle, flags, x, y, owner, IntPtr.Zero);
        Native.PostMessage(owner, Native.WM_NULL, IntPtr.Zero, IntPtr.Zero);
        if (forceDark) Native.TrySetMenuMode(1, owner);
        if (cmd > 0 && _actions.TryGetValue(cmd, out var action))
            Dispatcher.CurrentDispatcher.BeginInvoke(action, DispatcherPriority.Input);
        Dispose();
    }

    /// <summary>Shows the menu right under (or above) a WPF element - the button that opened it closes it again.</summary>
    public void ShowFor(FrameworkElement anchor, bool forceDark = false, bool above = false)
    {
        if (PopupToggle.JustClosed(anchor)) { Dispose(); return; }
        var window = Window.GetWindow(anchor);
        var hwnd = window != null ? new WindowInteropHelper(window).Handle : IntPtr.Zero;
        var p = anchor.PointToScreen(above ? new Point(0, 0) : new Point(0, anchor.ActualHeight + 4));
        Show(hwnd, (int)p.X, (int)p.Y - (above ? 4 : 0), forceDark, alignBottom: above);
        PopupToggle.Closed(anchor);
    }

    public void Dispose()
    {
        // DestroyMenu also destroys attached submenus.
        Native.DestroyMenu(_handle);
    }
}

internal static class ShellUtil
{
    public static void Reveal(string path)
    {
        // (by its full name: "explorer.exe" alone would be looked for beside LinearFrame and in the current folder first)
        try
        {
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            using var p = Process.Start(new ProcessStartInfo(explorer, $"/select,\"{path}\"") { UseShellExecute = false });
        }
        catch (Exception ex) { Log.Error("Reveal failed", ex); }
    }

    public static void Open(string pathOrUrl)
    {
        try { using var p = Process.Start(new ProcessStartInfo(pathOrUrl) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Open failed", ex); }
    }

    /// <summary>Moves a file to the Recycle Bin (silently). Returns false if the file is still there.</summary>
    public static bool MoveToRecycleBin(string path)
    {
        try
        {
            var op = new Native.SHFILEOPSTRUCT
            {
                wFunc = Native.FO_DELETE,
                pFrom = path + "\0",
                fFlags = (ushort)(Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMATION | Native.FOF_SILENT | Native.FOF_NOERRORUI),
            };
            int r = Native.SHFileOperation(ref op);
            return r == 0 && !File.Exists(path);
        }
        catch (Exception ex)
        {
            Log.Error("Recycle failed", ex);
            return false;
        }
    }
}

/// <summary>
/// Registers the app in "Open with" for media files (per user, no admin). Every format is a file type of its own
/// ("LinearFrame.mp4"...) with its own icon - a film, a note or a picture in its colour and the format on a label - so
/// once LinearFrame opens them, a folder shows at a glance what is what.
/// </summary>
internal static class FileAssociations
{
    private const string OldProgId = "LinearFrame.Media";
    private const string StateKey = @"Software\LinearFrame";

    private static string ProgIdOf(string ext) => "LinearFrame" + ext.ToLowerInvariant();

    private static string TypeName(string ext)
    {
        string e = ext.TrimStart('.').ToUpperInvariant();
        return FileTypeIcons.KindOf(ext) switch
        {
            FileTypeIcons.Kind.Video => L.F("Assoc.Video", e),
            FileTypeIcons.Kind.Audio => L.F("Assoc.Audio", e),
            FileTypeIcons.Kind.Animated => L.F("Assoc.Animated", e),
            _ => L.F("Assoc.Image", e),
        };
    }

    /// <summary>Registered before (by "Set as default" in Settings): icons and names are brought up to date quietly.</summary>
    public static void RefreshIfRegistered(IEnumerable<string> extensions)
    {
        try
        {
            using var state = Registry.CurrentUser.OpenSubKey(StateKey);
            using var caps = Registry.CurrentUser.OpenSubKey(StateKey + @"\Capabilities");
            if (caps == null) return;
            string want = $"{FileTypeIcons.DesignVersion}|{AppPaths.ExePath}|{(L.IsPolish ? "pl" : "en")}";
            if (state?.GetValue("FileTypes") as string == want) return;
            Register(extensions);
        }
        catch (Exception ex) { Log.Error("File types refresh", ex); }
    }

    /// <summary>
    /// Writes the file types (makes the icons on a thread of its own - WPF draws them - so nobody waits for it).
    /// </summary>
    public static Task Register(IEnumerable<string> extensions)
    {
        var list = extensions.ToList();
        var done = new TaskCompletionSource();
        var t = new Thread(() =>
        {
            try { RegisterCore(list); }
            catch (Exception ex) { Log.Error("File association failed", ex); }
            finally { done.TrySetResult(); }
        }) { IsBackground = true, Name = "file types" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return done.Task;
    }

    private static void RegisterCore(List<string> extensions)
    {
        {
            string exe = AppPaths.ExePath;
            string cmd = $"\"{exe}\" \"%1\"";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using (var prog = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{OldProgId}"))
            {
                // the type of 1.0.x (one for everything) keeps working for files that were set to it
                prog.SetValue("", "LinearFrame media");
                prog.SetValue("FriendlyTypeName", "LinearFrame media");
                using (var icon = prog.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{exe}\",0");
                using (var open = prog.CreateSubKey(@"shell\open\command")) open.SetValue("", cmd);
            }

            using var app = Registry.CurrentUser.CreateSubKey($@"Software\Classes\Applications\{Path.GetFileName(exe)}");
            app.SetValue("FriendlyAppName", "LinearFrame");
            using (var open = app.CreateSubKey(@"shell\open\command")) open.SetValue("", cmd);
            using var supported = app.CreateSubKey("SupportedTypes");

            using var caps = Registry.CurrentUser.CreateSubKey(@"Software\LinearFrame\Capabilities");
            caps.SetValue("ApplicationName", "LinearFrame");
            caps.SetValue("ApplicationDescription", L.T("App.Tagline"));
            using var capsAssoc = caps.CreateSubKey("FileAssociations");

            foreach (var ext in extensions)
            {
                string progId = ProgIdOf(ext), name = TypeName(ext);
                string icon;
                try { icon = FileTypeIcons.Ensure(ext); }
                catch (Exception ex) { Log.Warn($"Icon for {ext}: {ex.Message}"); icon = $"{exe},0"; }
                using (var prog = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{progId}"))
                {
                    prog.SetValue("", name);
                    prog.SetValue("FriendlyTypeName", name);
                    using (var di = prog.CreateSubKey("DefaultIcon")) di.SetValue("", icon);
                    using (var open = prog.CreateSubKey(@"shell\open\command")) open.SetValue("", cmd);
                }
                using (var e = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}\OpenWithProgids"))
                {
                    e.SetValue(progId, Array.Empty<byte>(), RegistryValueKind.None);
                    if (e.GetValue(OldProgId) != null) e.DeleteValue(OldProgId, false); // LinearFrame once in "Open with"
                }
                supported.SetValue(ext, "");
                capsAssoc.SetValue(ext, progId);
            }
            using (var state = Registry.CurrentUser.CreateSubKey(StateKey))
                state.SetValue("FileTypes", $"{FileTypeIcons.DesignVersion}|{exe}|{(L.IsPolish ? "pl" : "en")}");

            using (var reg = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
                reg.SetValue("LinearFrame", @"Software\LinearFrame\Capabilities");

            // "Trim with LinearFrame" in the classic context menu of video files (independent of the default app)
            foreach (var ext in extensions.Where(e => Player.MediaFormats.Video.Contains(e)))
            {
                using var verb = Registry.CurrentUser.CreateSubKey($@"Software\Classes\SystemFileAssociations\{ext}\shell\LinearFrame.Trim");
                verb.SetValue("MUIVerb", L.T("Player.TrimVerb"));
                verb.SetValue("Icon", $"\"{exe}\",0");
                using var c = verb.CreateSubKey("command");
                c.SetValue("", $"\"{exe}\" --trim \"%1\"");
            }

            Native.SHChangeNotify(Native.SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
            Log.Info($"File types registered: {extensions.Count} formats with their icons ({sw.ElapsedMilliseconds} ms)");
        }
    }

    public static void OpenDefaultAppsSettings()
    {
        ShellUtil.Open("ms-settings:defaultapps?registeredAppUser=LinearFrame");
    }
}

/// <summary>Single instance + forwarding command lines through WM_COPYDATA.</summary>
internal static class Ipc
{
    public const int CopyDataId = 0x4C46; // 'LF'

    /// <summary>The title the running copy's hidden message window is found by.</summary>
    public static readonly string WindowTitle = "LinearFrame.MessageWindow" + AppPaths.Instance;

    /// <summary>True once the running copy has taken the command line (or has it waiting: it is busy).</summary>
    public static bool TrySendToRunningInstance(IReadOnlyList<string> args)
    {
        var hwnd = Native.FindWindow(null, WindowTitle);
        if (hwnd == IntPtr.Zero) return false;

        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        Native.AllowSetForegroundWindow((int)pid);

        var list = new List<string>();
        foreach (var a in args)
            list.Add(!a.StartsWith("--") && !a.StartsWith("/") || File.Exists(a) ? SafeFullPath(a) : a);
        string payload = list.Count == 0 ? "--show" : string.Join("\n", list);

        byte[] bytes = Encoding.Unicode.GetBytes(payload + "\0");
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var cds = new Native.COPYDATASTRUCT
            {
                dwData = new IntPtr(CopyDataId),
                cbData = bytes.Length,
                lpData = handle.AddrOfPinnedObject(),
            };
            if (Native.SendMessageTimeout(hwnd, Native.WM_COPYDATA, IntPtr.Zero, ref cds, 0, 15000, out var answer) == IntPtr.Zero)
                return Marshal.GetLastWin32Error() == Native.ERROR_TIMEOUT; // it hangs - sent again, the file would open twice once it is back
            return answer != IntPtr.Zero; // 0: the window is there, but nobody listens yet
        }
        finally { handle.Free(); }
    }

    public static string[]? ReadCopyData(IntPtr lParam)
    {
        var cds = Marshal.PtrToStructure<Native.COPYDATASTRUCT>(lParam);
        if (cds.dwData.ToInt64() != CopyDataId || cds.cbData <= 0) return null;
        string s = Marshal.PtrToStringUni(cds.lpData, cds.cbData / 2).TrimEnd('\0');
        return s.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private static string SafeFullPath(string p)
    {
        try { return Path.GetFullPath(p); } catch { return p; }
    }
}

/// <summary>
/// Gives memory back to Windows, in two steps. The garbage of the last capture / edit / export (screen-sized bitmaps) goes
/// a few seconds after it was made - always, also while a window is open. The memory pages of the app itself go only
/// once LinearFrame has been left alone for a while: taking them away right after every screenshot made the next one
/// fetch everything back first (measured in real use: the overlay came up in 72 ms instead of 43, every tenth time in
/// over 200 ms) - and screenshots come in bursts.
/// </summary>
internal static class Memory
{
    /// <summary>How long nothing must have happened before the pages go back to Windows (LINEARFRAME_IDLE_SECONDS overrides it for tests).</summary>
    internal static TimeSpan IdleAfter { get; set; } =
        int.TryParse(Environment.GetEnvironmentVariable("LINEARFRAME_IDLE_SECONDS"), out int seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds) : TimeSpan.FromMinutes(10);

    private static DispatcherTimer? _timer, _idle;

    public static void TrimSoon(int delayMs = 2500)
    {
        if (Application.Current == null) return;
        if (_timer == null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle, Application.Current.Dispatcher);
            _timer.Tick += OnTick;
        }
        _timer.Stop();
        _timer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _timer.Start();
        Used();
    }

    /// <summary>LinearFrame was just used: its pages stay for another while.</summary>
    private static void Used()
    {
        if (_idle == null)
        {
            _idle = new DispatcherTimer(DispatcherPriority.ApplicationIdle, Application.Current.Dispatcher);
            _idle.Tick += OnIdle;
        }
        _idle.Stop();
        _idle.Interval = IdleAfter;
        _idle.Start();
    }

    private static void OnTick(object? sender, EventArgs e)
    {
        _timer?.Stop();
        if (Capture.CaptureSession.Current != null) { TrimSoon(3000); return; } // a capture is on screen - come back later
        TrimNow(releasePages: false);
    }

    private static void OnIdle(object? sender, EventArgs e)
    {
        // Still in use (a window of ours in front, a video open, a capture on screen): look again later - under your
        // hands handing the pages back would cost a moment of stutter, in the background it costs nothing.
        if (Capture.CaptureSession.Current != null || InUse()) return;
        _idle?.Stop();
        TrimNow(releasePages: true);
    }

    private static bool InUse()
    {
        if (Application.Current.Windows.OfType<Player.PlayerWindow>().Any(w => w.IsVisible)) return true; // playback must stay smooth
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    /// <summary>
    /// What native libraries (the player, text recognition) have freed stays with the process as free room in its heaps:
    /// Windows takes it back when asked. (Any thread, a few ms.)
    /// </summary>
    public static void GiveBackHeaps()
    {
        try
        {
            var how = new Native.HEAP_OPTIMIZE_RESOURCES_INFORMATION { Version = 1 };
            Native.HeapSetInformation(IntPtr.Zero, Native.HeapOptimizeResources, ref how, (nuint)Marshal.SizeOf(how));
            Native.HeapCompact(Native.GetProcessHeap(), 0);
        }
        catch { /* only a nicety */ }
    }

    public static void TrimNow(bool releasePages = true)
    {
        try
        {
            long before = Environment.WorkingSet;
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, releasePages ? GCCollectionMode.Aggressive : GCCollectionMode.Forced, true, true);
            GC.WaitForPendingFinalizers(); // WPF bitmaps free their (unmanaged) pixels in finalizers...
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, false); // ...and what those kept alive goes now
            GiveBackHeaps();
            bool ok = releasePages && Native.SetProcessWorkingSetSizeEx(Native.GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1), 0);
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            // what holds memory besides the GC heap: if the private bytes ever stay high, these tell where to look
            Log.Info($"Trim{(releasePages ? "" : " (garbage only)")}: ws {before / 1048576} MB -> {Environment.WorkingSet / 1048576} MB, private {me.PrivateMemorySize64 / 1048576} MB, gc heap {GC.GetTotalMemory(false) / 1048576} MB, overlays alive {Capture.CaptureOverlayWindow.Alive}, " +
                     $"mpv {Player.MpvPlayer.Alive}, OCR {(Imaging.PaddleOcr.Loaded ? "loaded" : "off")}, threads {me.Threads.Count}, handles {me.HandleCount}{(releasePages && !ok ? ", pages not released" : "")}");
        }
        catch (Exception ex) { Log.Error("Trim failed", ex); }
    }
}
