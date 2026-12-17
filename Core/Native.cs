using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace FancyEngine;

/// <summary>Win32-Aufrufe, die WPF nicht direkt anbietet.</summary>
internal static class Native
{
    // ---------- Fenster ----------
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public static readonly IntPtr HWND_BOTTOM = new(1);
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x0020, SWP_NOOWNERZORDER = 0x200, SWP_NOSENDCHANGING = 0x0400, SWP_ASYNCWINDOWPOS = 0x4000;
    public const int GWL_EXSTYLE = -20, GWL_STYLE = -16;
    public const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOPMOST = 0x08, WS_EX_APPWINDOW = 0x00040000;
    public const int WS_CHILD = 0x40000000, WS_POPUP = unchecked((int)0x80000000);
    public const int WS_CAPTION = 0x00C00000, WS_SYSMENU = 0x00080000, WS_THICKFRAME = 0x00040000, WS_MINIMIZEBOX = 0x00020000, WS_MAXIMIZEBOX = 0x00010000;
    public const int SW_SHOW = 5, SW_RESTORE = 9;
    public const uint ASFW_ANY = unchecked((uint)-1);
    public const int WM_ACTIVATE = 0x0006, WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3, WM_WINDOWPOSCHANGING = 0x0046, WM_WINDOWPOSCHANGED = 0x0047, WM_DISPLAYCHANGE = 0x007E, WM_DPICHANGED = 0x02E0;

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int index, int value);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(uint dwProcessId);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hWnd, int attr, ref int value, int size);

    public static IntPtr Handle(Window w) => new WindowInteropHelper(w).EnsureHandle();

    public static void AddExStyle(Window w, int style)
    {
        var h = Handle(w);
        SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | style);
    }

    public static void RemoveExStyle(Window w, int style)
    {
        var h = Handle(w);
        SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) & ~style);
    }

    public static System.Drawing.Rectangle PrimaryScreenBounds() =>
        System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);

    public static System.Drawing.Rectangle PrimaryWorkingArea() =>
        System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea ?? new System.Drawing.Rectangle(0, 0, 1920, 1040);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int index, IntPtr value);
    static IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, index, value) : new IntPtr(SetWindowLong(hWnd, index, value.ToInt32()));

    /// <summary>
    /// Löst das unsichtbare WPF-Besitzerfenster (ShowInTaskbar=False). Ein besessenes Fenster klebt immer
    /// über seinem Besitzer – das bringt die Reihenfolge auf dem Desktop durcheinander.
    /// </summary>
    public static void ClearOwner(Window w) => SetWindowLongPtr(Handle(w), -8 /* GWLP_HWNDPARENT */, IntPtr.Zero);

    /// <summary>Positioniert ein Fenster in physischen Pixeln – klappt auch bei Monitoren mit unterschiedlicher Skalierung.</summary>
    public static void PlaceOn(Window w, System.Drawing.Rectangle r, bool topmost = true) =>
        SetWindowPos(Handle(w), topmost ? HWND_TOPMOST : IntPtr.Zero, r.X, r.Y, r.Width, r.Height,
            SWP_NOACTIVATE | (topmost ? 0 : SWP_NOZORDER));

    // Frisches, transparentes Fenster. WPF animiert den Inhalt, DWM soll keine
    // zweite Ein-/Ausblendung über dem letzten Fensterbild abspielen.
    internal static void PrepareShellPopup(Window window, System.Drawing.Rectangle? bounds = null)
    {
        AddExStyle(window, WS_EX_TOOLWINDOW);
        SetDwmAttributeInt(Handle(window), 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, 1);
        PlaceOn(window, bounds ?? PrimaryScreenBounds());
    }

    /// <summary>Holt ein Fenster zuverlässig in den Vordergrund (Windows blockiert das sonst oft).</summary>
    public static void ForceForeground(Window w)
    {
        var hwnd = Handle(w);
        // Ganz nach oben holen, auch wenn Windows die Aktivierung verweigert
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        if (!w.Topmost)
            SetWindowPos(hwnd, new IntPtr(-2) /* HWND_NOTOPMOST */, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        var fg = GetForegroundWindow();
        if (fg == hwnd) return;
        uint fgThread = GetWindowThreadProcessId(fg, out _);
        uint me = GetCurrentThreadId();
        if (fgThread != 0 && fgThread != me)
        {
            AttachThreadInput(me, fgThread, true);
            SetForegroundWindow(hwnd);
            AttachThreadInput(me, fgThread, false);
        }
        else SetForegroundWindow(hwnd);
        if (GetForegroundWindow() != hwnd)
        {
            SwitchToThisWindow(hwnd, true);
            SetForegroundWindow(hwnd);
        }
        w.Activate();
    }

    /// <summary>Holt ein externes Anwendungsfenster (auch minimiert oder im System-Tray) zuverlässig in den Vordergrund.</summary>
    public static bool BringToForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;

        if (!IsWindowVisible(hwnd))
            ShowWindow(hwnd, SW_SHOW);
        if (IsIconic(hwnd))
            ShowWindow(hwnd, SW_RESTORE);

        uint targetThread = GetWindowThreadProcessId(hwnd, out uint targetPid);
        if (targetPid != 0) AllowSetForegroundWindow(targetPid);

        var fg = GetForegroundWindow();
        uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
        uint me = GetCurrentThreadId();

        bool attachedFg = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        bool attachedTarget = targetThread != 0 && targetThread != me && targetThread != fgThread && AttachThreadInput(me, targetThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attachedTarget) AttachThreadInput(me, targetThread, false);
            if (attachedFg) AttachThreadInput(me, fgThread, false);
        }

        if (GetForegroundWindow() != hwnd)
        {
            bool wasTopmost = (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
            if (!wasTopmost)
            {
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
                SetWindowPos(hwnd, new IntPtr(-2) /* HWND_NOTOPMOST */, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
            }
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        if (GetForegroundWindow() != hwnd)
            SwitchToThisWindow(hwnd, true);
        return true;
    }

    [DllImport("user32.dll")] static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);

    public static void UseDarkTitleBar(Window w)
    {
        int on = 1;
        DwmSetWindowAttribute(Handle(w), 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
    }

    // ---------- Leerlauf ----------
    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    public static TimeSpan IdleTime()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime));
    }

    // ---------- Hotkeys ----------
    public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;
    public const int WM_HOTKEY = 0x0312;
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    // ---------- Tastatur-Hook ----------
    public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc proc, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string? name);

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint type; public InputUnion U; }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint count, INPUT[] inputs, int size);

    // ---------- Maus-Hook & Desktop-Hit-Test (für interaktive Web-/Scene-/App-Games) ----------
    public const int WH_MOUSE_LL = 14, WH_KEYBOARD_LL = 13;
    public const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101;
    public const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202,
        WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205, WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208,
        WM_MOUSEWHEEL = 0x020A, WM_ACTIVATEAPP = 0x001C;

    /// <summary>True, wenn aktuell der leere Windows-Desktop (Progman/WorkerW) oder unser Wallpaper-Fenster im Vordergrund ist (keine App aktiv).</summary>
    public static bool IsDesktopForeground(IntPtr ownWallpaperHwnd)
    {
        try
        {
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return true;
            if (ownWallpaperHwnd != IntPtr.Zero && fg == ownWallpaperHwnd) return true;
            var sb = new System.Text.StringBuilder(64);
            GetClassName(fg, sb, sb.Capacity);
            return sb.ToString() is "Progman" or "WorkerW" or "SHELLDLL_DefView" or "SysListView32";
        }
        catch { return false; }
    }

    public delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc proc, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT pt);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    /// <summary>True, wenn der Punkt (x,y) direkt über dem Windows-Desktop oder unserem eigenen Wallpaper-Fenster liegt (kein App-Fenster/Widget darüber).</summary>
    public static bool IsPointOverDesktop(int x, int y, IntPtr ownWallpaperHwnd)
    {
        try
        {
            var h = WindowFromPoint(new POINT { x = x, y = y });
            if (h == IntPtr.Zero) return false;
            if (ownWallpaperHwnd != IntPtr.Zero && (h == ownWallpaperHwnd || GetAncestor(h, 2 /* GA_ROOT */) == ownWallpaperHwnd))
                return true;
            var root = GetAncestor(h, 2 /* GA_ROOT */);
            var sb = new System.Text.StringBuilder(64);
            GetClassName(h, sb, sb.Capacity);
            string cls = sb.ToString();
            if (cls is "Progman" or "WorkerW" or "SHELLDLL_DefView" or "SysListView32") return true;
            if (root != IntPtr.Zero && root != h)
            {
                sb.Clear();
                GetClassName(root, sb, sb.Capacity);
                string rcls = sb.ToString();
                if (rcls is "Progman" or "WorkerW") return true;
            }
            return false;
        }
        catch { return false; }
    }

    // ---------- Prozess-Suspend/Resume (echte GPU/CPU-Pause für App-/Game-Wallpaper) ----------
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr handle);
    [DllImport("ntdll.dll")] static extern int NtResumeProcess(IntPtr handle);

    public static void SetProcessTreeSuspended(uint rootPid, bool suspend)
    {
        if (rootPid == 0 || rootPid == (uint)Environment.ProcessId) return;
        foreach (var pid in GetProcessTreePids(rootPid))
        {
            if (pid == 0 || pid == (uint)Environment.ProcessId) continue;
            var h = OpenProcess(0x0800 /* PROCESS_SUSPEND_RESUME */, false, pid);
            if (h == IntPtr.Zero) continue;
            try
            {
                if (suspend) NtSuspendProcess(h);
                else NtResumeProcess(h);
            }
            catch { }
            finally { CloseHandle(h); }
        }
    }

    // ---------- Desktop-Ebene ----------
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int left, top, right, bottom; }

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    public delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    public const uint GW_HWNDNEXT = 2, GW_HWNDPREV = 3, GW_OWNER = 4;
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_SYSTEM_MOVESIZEEND = 0x000B,
        EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017,
        EVENT_OBJECT_DESTROY = 0x8001, EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_HIDE = 0x8003,
        EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    public const uint WINEVENT_OUTOFCONTEXT = 0, WINEVENT_SKIPOWNPROCESS = 2;

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out int value, int size);
    [DllImport("user32.dll")]
    public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);

    [DllImport("user32.dll")] public static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr hWnd, ref POINT p);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr hWnd, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x, y; }

    // ---------- Taskleisten-Effekte (wie TranslucentTB) ----------
    [StructLayout(LayoutKind.Sequential)]
    public struct AccentPolicy { public int AccentState, AccentFlags; public uint GradientColor; public int AnimationId; }
    [StructLayout(LayoutKind.Sequential)]
    public struct WinCompAttrData { public int Attribute; public IntPtr Data; public int SizeOfData; }
    [DllImport("user32.dll")] public static extern int SetWindowCompositionAttribute(IntPtr hWnd, ref WinCompAttrData data);

    public static void SetAccent(IntPtr hwnd, int state, uint abgr, int flags = 2)
    {
        var policy = new AccentPolicy { AccentState = state, AccentFlags = flags, GradientColor = abgr };
        int size = Marshal.SizeOf<AccentPolicy>();
        IntPtr p = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(policy, p, false);
            var data = new WinCompAttrData { Attribute = 19 /* WCA_ACCENT_POLICY */, Data = p, SizeOfData = size };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    public static void SetDwmAttributeInt(IntPtr hwnd, int attr, int value) =>
        DwmSetWindowAttribute(hwnd, attr, ref value, sizeof(int));

    // ---------- Sonstiges ----------
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SystemParametersInfo(uint action, uint param, string? pv, uint winIni);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", CharSet = CharSet.Unicode)]
    static extern bool SystemParametersInfoSb(uint action, uint param, System.Text.StringBuilder pv, uint winIni);

    /// <summary>Pfad des aktuellen Windows-Hintergrundbilds.</summary>
    public static void GetDeskWallpaper(System.Text.StringBuilder sb) =>
        SystemParametersInfoSb(0x0073 /* SPI_GETDESKWALLPAPER */, (uint)sb.Capacity, sb, 0);

    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] public static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    public static bool BatterySaverOn() => GetSystemPowerStatus(out var s) && s.SystemStatusFlag == 1;

    /// <summary>Abgerundete Ecken (Windows 11) für normale Fenster.</summary>
    public static void RoundCorners(Window w)
    {
        int pref = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(Handle(w), 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref pref, sizeof(int));
    }

    // ---------- Speicher ----------
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

    /// <summary>Gibt nicht mehr benötigten Arbeitsspeicher ans System zurück (z. B. nach Animationen).</summary>
    public static void TrimMemory()
    {
        GC.Collect(2, GCCollectionMode.Optimized, false);
        SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
    }

    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr hIcon);

    // ---------- Anmeldung ----------
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetUserObjectInformation(IntPtr obj, int index, System.Text.StringBuilder info, int length, out int needed);

    /// <summary>
    /// true, sobald der Benutzer-Desktop ("Default") auf dem Bildschirm ist. Direkt nach der Anmeldung zeigt Windows
    /// noch den "Willkommen"-Bildschirm (Winlogon-Desktop) – ein Intro, das dann läuft, sieht niemand.
    /// </summary>
    public static bool UserDesktopVisible()
    {
        var d = OpenInputDesktop(0, false, 0x0001 /* DESKTOP_READOBJECTS */);
        if (d == IntPtr.Zero) return false; // sicherer Desktop (Winlogon/UAC) ist aktiv
        try
        {
            var sb = new System.Text.StringBuilder(64);
            return GetUserObjectInformation(d, 2 /* UOI_NAME */, sb, sb.Capacity * 2, out _) &&
                   string.Equals(sb.ToString(), "Default", StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseDesktop(d); }
    }

    /// <summary>Sekunden seit dem Systemstart (für Messwerte).</summary>
    public static double SinceBoot() => Environment.TickCount64 / 1000.0;

    /// <summary>Millisekunden seit dem Start des Programms (für Messwerte mit FANCYENGINE_TRACE=1).</summary>
    public static double SinceStart()
    {
        using var proc = System.Diagnostics.Process.GetCurrentProcess();
        return (DateTime.Now - proc.StartTime).TotalMilliseconds;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W pe);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W pe);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    /// <summary>Liefert alle Prozess-IDs ausgehend von den angegebenen Wurzel-PIDs inkl. Kind-/Enkelprozesse.</summary>
    public static System.Collections.Generic.HashSet<uint> GetProcessTreePids(params uint[] roots)
    {
        var owned = new System.Collections.Generic.HashSet<uint>();
        var queue = new System.Collections.Generic.Queue<uint>();
        foreach (var r in roots)
        {
            if (r != 0 && owned.Add(r)) queue.Enqueue(r);
        }
        if (queue.Count == 0) return owned;
        var snap = CreateToolhelp32Snapshot(0x00000002 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return owned;
        try
        {
            var children = new System.Collections.Generic.Dictionary<uint, System.Collections.Generic.List<uint>>();
            var pe = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (Process32FirstW(snap, ref pe))
            {
                do
                {
                    if (!children.TryGetValue(pe.th32ParentProcessID, out var list))
                        children[pe.th32ParentProcessID] = list = new();
                    list.Add(pe.th32ProcessID);
                } while (Process32NextW(snap, ref pe));
            }
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                if (!children.TryGetValue(cur, out var kids)) continue;
                foreach (var k in kids)
                    if (owned.Add(k)) queue.Enqueue(k);
            }
        }
        finally { CloseHandle(snap); }
        return owned;
    }

    /// <summary>Liefert die PID von FancyEngine sowie alle Kind-/Enkelprozesse (z. B. WebView2 Audio-Service &amp; App-Wallpaper).</summary>
    public static System.Collections.Generic.HashSet<uint> GetOwnProcessTreePids(params uint[] extraRoots)
    {
        var roots = new uint[1 + extraRoots.Length];
        roots[0] = (uint)Environment.ProcessId;
        Array.Copy(extraRoots, 0, roots, 1, extraRoots.Length);
        return GetProcessTreePids(roots);
    }

    // ---------- Custom Mauszeiger ----------
    public const uint SPI_SETCURSORS = 0x0057;
    public const uint SPIF_SENDCHANGE = 0x0002;
    public const uint IMAGE_CURSOR = 2;
    public const uint LR_LOADFROMFILE = 0x0010;
    public const uint OCR_NORMAL = 32512;
    public const uint OCR_IBEAM = 32513;
    public const uint OCR_HAND = 32649;

    [StructLayout(LayoutKind.Sequential)]
    public struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    public static extern bool SystemParametersInfoRaw(uint action, uint param, IntPtr pv, uint winIni);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr LoadCursorFromFile(string lpFileName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr LoadImage(IntPtr hInst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetSystemCursor(IntPtr hcur, uint id);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr CopyIcon(IntPtr hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool DestroyCursor(IntPtr hCursor);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, IntPtr lpBits);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern bool DeleteObject(IntPtr hObject);

    public static readonly IntPtr HWND_BROADCAST = new(0xffff);
    public const uint WM_SETTINGCHANGE = 0x001A;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool SendNotifyMessage(IntPtr hWnd, uint Msg, UIntPtr wParam, string? lParam);
}
