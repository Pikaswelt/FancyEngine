using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FancyEngine;

/// <summary>
/// Fängt Linksklicks auf das Windows-Start-Symbol sowie auf das Windows-Suchfeld in der Taskleiste ab
/// (Windows 10 &amp; Windows 11, auch Multi-Monitor) und öffnet stattdessen das FancyEngine-Startmenü bzw.
/// die anpassbare Windows-Suche.
///
/// Zweistufige Architektur:
/// 1) Gecachte UI-Automation-Hitboxen im WH_MOUSE_LL-Hook -> 0 ms Reaktionszeit, das native Menü blitzt gar nicht erst auf.
/// 2) Sicherheitsnetz über EVENT_SYSTEM_FOREGROUND (falls sich Taskleisten-Positionen gerade verschoben haben)
///    -> schließt das native Menü sofort, aktualisiert die Hitboxen und zeigt die Custom-Oberfläche.
/// Rechtsklicks (Win+X-Kontextmenü) bleiben zu 100 % unangetastet.
/// </summary>
internal static class TaskbarShellHook
{
    public enum TargetKind { Start, Search }

    public readonly record struct HitTarget(TargetKind Kind, Native.RECT Rect, IntPtr TaskbarHwnd);

    static Native.LowLevelMouseProc? _mouseProc;
    static IntPtr _mouseHook;
    static Native.WinEventProc? _fgProc;
    static IntPtr _fgHook;
    static DispatcherTimer? _refreshTimer;
    static bool _running;

    static volatile HitTarget[] _targets = Array.Empty<HitTarget>();
    static int _refreshing;
    static long _lastRefreshTicks;
    static bool _swallowNextLButtonUp;

    static long _lastStartClickTicks;
    static long _lastSearchClickTicks;
    static long _lastFgRedirectTicks;

    public static event Action? StartButtonClicked;
    public static event Action? NativeStartOpened;
    internal static event Action<Native.POINT>? UnhandledMouseDown;
    public static event Action<Native.RECT>? SearchBoxClicked;

    public static bool RecentlyInterceptedStart => Environment.TickCount64 - Volatile.Read(ref _lastStartClickTicks) < 350;
    internal static void NoteStartRequest() => Volatile.Write(ref _lastStartClickTicks, Environment.TickCount64);
    internal static void NoteSearchRequest() => Volatile.Write(ref _lastSearchClickTicks, Environment.TickCount64);
    public static bool RecentlyInterceptedSearch => Environment.TickCount64 - Volatile.Read(ref _lastSearchClickTicks) < 350;

    static bool WantStartIntercept
    {
        get
        {
            var l = Config.Current.Launcher;
            return l.InterceptStartButton && !string.Equals(l.WinKeyMode, "off", StringComparison.OrdinalIgnoreCase);
        }
    }

    static bool WantSearchIntercept => Config.Current.Search.Enabled;

    public static void Apply()
    {
        bool need = !Preview.Active && (WantStartIntercept || WantSearchIntercept);
        if (!need)
        {
            Stop();
            return;
        }

        if (_running)
        {
            RequestRefreshAsync(force: false);
            return;
        }

        _running = true;
        _swallowNextLButtonUp = false;

        _mouseProc ??= MouseHookCallback;
        _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, Native.GetModuleHandle(null), 0);

        _fgProc ??= ForegroundHookCallback;
        _fgHook = Native.SetWinEventHook(
            Native.EVENT_SYSTEM_FOREGROUND,
            Native.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _fgProc,
            0,
            0,
            Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);

        _refreshTimer ??= new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(4) };
        _refreshTimer.Tick -= OnRefreshTick;
        _refreshTimer.Tick += OnRefreshTick;
        _refreshTimer.Start();

        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

        RequestRefreshAsync(force: true);
    }

    public static void Stop()
    {
        _running = false;
        _swallowNextLButtonUp = false;
        if (_mouseHook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        if (_fgHook != IntPtr.Zero)
        {
            Native.UnhookWinEvent(_fgHook);
            _fgHook = IntPtr.Zero;
        }
        if (_refreshTimer != null)
        {
            _refreshTimer.Stop();
            _refreshTimer.Tick -= OnRefreshTick;
        }
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        _targets = Array.Empty<HitTarget>();
    }

    /// <summary>Liefert das zuletzt erkannte Suchfeld-Rechteck (oder ein sinnvolles Standard-Rechteck über der primären Taskleiste).</summary>
    public static Native.RECT? GetPrimarySearchRect()
    {
        var list = _targets;
        var primaryTb = Native.FindWindow("Shell_TrayWnd", null);
        foreach (var t in list)
            if (t.Kind == TargetKind.Search && (primaryTb == IntPtr.Zero || t.TaskbarHwnd == primaryTb))
                return t.Rect;
        foreach (var t in list)
            if (t.Kind == TargetKind.Search)
                return t.Rect;
        return null;
    }

    static void OnRefreshTick(object? sender, EventArgs e)
    {
        if (_running) RequestRefreshAsync(force: false);
    }

    static void OnDisplayChanged(object? sender, EventArgs e)
    {
        if (_running) RequestRefreshAsync(force: true);
    }

    public static void RequestRefreshAsync(bool force)
    {
        if (!_running) return;
        long now = Environment.TickCount64;
        if (!force && now - Volatile.Read(ref _lastRefreshTicks) < 1500) return;
        if (Interlocked.Exchange(ref _refreshing, 1) != 0) return;

        Task.Run(() =>
        {
            try
            {
                var found = ScanTaskbarTargets();
                if (found.Length > 0 || force)
                    _targets = found;
                Volatile.Write(ref _lastRefreshTicks, Environment.TickCount64);
            }
            catch (Exception ex) { Config.Log(ex); }
            finally { Interlocked.Exchange(ref _refreshing, 0); }
        });
    }

    static IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _running && !App.Current.IsCovered)
        {
            int msg = (int)wParam;
            if (msg == Native.WM_LBUTTONDOWN)
            {
                var info = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                var pt = info.pt;
                if (TryHitTaskbarTarget(pt, out var hit))
                {
                    if (hit.Kind == TargetKind.Start && WantStartIntercept)
                    {
                        _swallowNextLButtonUp = true;
                        NoteStartRequest();
                        Application.Current?.Dispatcher.BeginInvoke(() => StartButtonClicked?.Invoke());
                        return new IntPtr(1);
                    }
                    if (hit.Kind == TargetKind.Search && WantSearchIntercept)
                    {
                        _swallowNextLButtonUp = true;
                        NoteSearchRequest();
                        var rect = hit.Rect;
                        Application.Current?.Dispatcher.BeginInvoke(() => SearchBoxClicked?.Invoke(rect));
                        return new IntPtr(1);
                    }
                }
            }
            else if (msg == Native.WM_LBUTTONUP && _swallowNextLButtonUp)
            {
                _swallowNextLButtonUp = false;
                return new IntPtr(1);
            }
            // Start/Suche wurden oben bereits behandelt. Alle anderen Klicks
            // auch bei unverändertem Vordergrund an das offene Menü melden.
            if (msg is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN)
                UnhandledMouseDown?.Invoke(Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam).pt);
        }
        return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    static bool TryHitTaskbarTarget(Native.POINT pt, out HitTarget match)
    {
        match = default;
        var targets = _targets;
        if (targets.Length == 0) return false;

        // Erst schneller Rechteck-Check (0 µs), erst bei Treffer prüfen ob wirklich die Taskleiste unter der Maus liegt
        HitTarget? candidate = null;
        for (int i = 0; i < targets.Length; i++)
        {
            var r = targets[i].Rect;
            if (pt.x >= r.left && pt.x <= r.right && pt.y >= r.top && pt.y <= r.bottom)
            {
                candidate = targets[i];
                // Start hat bei überlappenden Rändern Vorrang vor Search
                if (targets[i].Kind == TargetKind.Start) break;
            }
        }
        if (candidate == null) return false;

        if (!IsPointOverTaskbar(pt)) return false;

        match = candidate.Value;
        return true;
    }

    static bool IsPointOverTaskbar(Native.POINT pt)
    {
        var under = Native.WindowFromPoint(pt);
        if (under == IntPtr.Zero) return false;
        var root = Native.GetAncestor(under, 2 /* GA_ROOT */);
        if (root == IntPtr.Zero) root = under;
        var cls = ClassName(root);
        return cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }

    // ---------- Layer 2: Sicherheitsnetz für StartMenuExperienceHost & SearchHost ----------
    static void ForegroundHookCallback(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (!_running || idObject != 0 || hwnd == IntPtr.Zero || App.Current.IsCovered) return;
        long now = Environment.TickCount64;
        if (now - Volatile.Read(ref _lastFgRedirectTicks) < 350) return;

        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId) return;

        string procName;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            procName = p.ProcessName;
        }
        catch { return; }

        // Verspätete WinEvents dürfen weder eine zweite Umschaltung noch
        // Escape im inzwischen aktiven FancyEngine-Fenster auslösen.
        if (Native.GetForegroundWindow() != hwnd) return;
        if (WantStartIntercept && procName.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase))
        {
            // Ein direkter Tastendruck oder Klick hat das Menü bereits umgeschaltet.
            // Ein verspätetes Vordergrundereignis darf es nicht erneut umschalten.
            if (RecentlyInterceptedStart)
            {
                if (Native.GetForegroundWindow() == hwnd) DismissNativeShellOverlay();
                return;
            }
            if (IsCursorNearTaskbar())
            {
                Volatile.Write(ref _lastFgRedirectTicks, now);
                Volatile.Write(ref _lastStartClickTicks, now);
                RequestRefreshAsync(force: true);
                DismissNativeShellOverlay();
                Application.Current?.Dispatcher.BeginInvoke(() => NativeStartOpened?.Invoke());
            }
        }
        else if (WantSearchIntercept &&
                 (procName.Equals("SearchHost", StringComparison.OrdinalIgnoreCase) ||
                  procName.Equals("SearchApp", StringComparison.OrdinalIgnoreCase) ||
                  procName.Equals("SearchUI", StringComparison.OrdinalIgnoreCase)))
        {
            Volatile.Write(ref _lastFgRedirectTicks, now);
            if (RecentlyInterceptedSearch) { DismissNativeShellOverlay(); return; }
            Volatile.Write(ref _lastSearchClickTicks, now);
            RequestRefreshAsync(force: true);
            DismissNativeShellOverlay();
            var anchor = GetPrimarySearchRect() ?? default;
            Application.Current?.Dispatcher.BeginInvoke(() => SearchBoxClicked?.Invoke(anchor));
        }
    }

    static bool IsCursorNearTaskbar()
    {
        if (!Native.GetCursorPos(out var pt)) return false;
        if (IsPointOverTaskbar(pt)) return true;
        foreach (var tb in TaskbarEngine.Taskbars())
        {
            if (Native.GetWindowRect(tb, out var r) &&
                pt.x >= r.left - 8 && pt.x <= r.right + 8 &&
                pt.y >= r.top - 12 && pt.y <= r.bottom + 8)
                return true;
        }
        return false;
    }

    static void DismissNativeShellOverlay()
    {
        try
        {
            // Escape sendet dem nativen Windows-Startmenü / SearchHost den sauberen Schließen-Befehl
            var inputs = new[]
            {
                new Native.INPUT { type = 1, U = new Native.InputUnion { ki = new Native.KEYBDINPUT { wVk = 0x1B /* VK_ESCAPE */, dwFlags = 0 } } },
                new Native.INPUT { type = 1, U = new Native.InputUnion { ki = new Native.KEYBDINPUT { wVk = 0x1B /* VK_ESCAPE */, dwFlags = 2 /* KEYEVENTF_KEYUP */ } } }
            };
            Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.INPUT>());
        }
        catch { }
    }

    // ---------- UI Automation Scanner (Windows 11 XAML-Taskleiste + Windows 10 Fallback) ----------
    static HitTarget[] ScanTaskbarTargets()
    {
        var results = new List<HitTarget>(6);

        foreach (var tb in TaskbarEngine.Taskbars())
        {
            if (tb == IntPtr.Zero || !Native.IsWindow(tb) || !Native.IsWindowVisible(tb)) continue;
            if (!Native.GetWindowRect(tb, out var tbRect)) continue;
            if (tbRect.right - tbRect.left < 100 || tbRect.bottom - tbRect.top < 20) continue;

            Native.RECT? startRect = null;
            Native.RECT? searchRect = null;

            try
            {
                var rootEl = AutomationElement.FromHandle(tb);
                if (rootEl != null)
                {
                    var cond = new OrCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Pane),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group));

                    var all = rootEl.FindAll(TreeScope.Descendants, cond);
                    for (int i = 0; i < all.Count; i++)
                    {
                        AutomationElement el;
                        try { el = all[i]; }
                        catch { continue; }

                        string aid, name;
                        Rect br;
                        try
                        {
                            aid = el.Current.AutomationId ?? "";
                            name = el.Current.Name ?? "";
                            br = el.Current.BoundingRectangle;
                        }
                        catch { continue; }

                        if (br.IsEmpty || double.IsInfinity(br.Width) || br.Width < 16 || br.Height < 16) continue;
                        // Nur Elemente innerhalb der Taskleisten-Fläche (keine riesigen Container)
                        if (br.Width > 520 || br.Height > (tbRect.bottom - tbRect.top) + 16) continue;

                        var r = ToRect(br);
                        if (r.right < tbRect.left || r.left > tbRect.right || r.bottom < tbRect.top - 8 || r.top > tbRect.bottom + 8)
                            continue;

                        if (IsStartElement(aid, name))
                        {
                            if (startRect == null || Area(r) < Area(startRect.Value))
                                startRect = r;
                        }
                        else if (IsSearchElement(aid, name))
                        {
                            // Bei Win11 besteht die Suchleiste aus mehreren Teilbereichen (Lupe + Textfeld + Highlight-Icon) -> vereinigen!
                            searchRect = searchRect == null ? r : Union(searchRect.Value, r);
                        }
                    }
                }
            }
            catch { }

            // Win10 / Classic Win32 Fallback falls UIA nichts geliefert hat
            if (startRect == null)
            {
                var hStart = Native.FindWindowEx(tb, IntPtr.Zero, "Start", null);
                if (hStart != IntPtr.Zero && Native.IsWindowVisible(hStart) && Native.GetWindowRect(hStart, out var sr))
                    startRect = sr;
            }
            if (searchRect == null)
            {
                var hSearch = Native.FindWindowEx(tb, IntPtr.Zero, "TrayDummySearchControl", null);
                if (hSearch != IntPtr.Zero && Native.IsWindowVisible(hSearch) && Native.GetWindowRect(hSearch, out var sr) &&
                    sr.right - sr.left > 24)
                    searchRect = sr;
            }

            if (startRect is { } sRect)
                results.Add(new HitTarget(TargetKind.Start, sRect, tb));

            if (searchRect is { } qRect)
            {
                // Überlappung mit Start-Button sauber abschneiden
                if (startRect is { } sr2 && qRect.left < sr2.right && qRect.right > sr2.right)
                    qRect.left = sr2.right + 1;
                if (qRect.right - qRect.left >= 18)
                    results.Add(new HitTarget(TargetKind.Search, qRect, tb));
            }
        }

        return results.ToArray();
    }

    static bool IsStartElement(string aid, string name)
    {
        if (aid.Equals("StartButton", StringComparison.OrdinalIgnoreCase)) return true;
        if (aid.Contains("StartButton", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrEmpty(aid) && name.Equals("Start", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static bool IsSearchElement(string aid, string name)
    {
        if (aid.Equals("SearchButton", StringComparison.OrdinalIgnoreCase) ||
            aid.Equals("SearchBox", StringComparison.OrdinalIgnoreCase) ||
            aid.Equals("SearchBoxTextBlock", StringComparison.OrdinalIgnoreCase) ||
            aid.Equals("TaskbarSearch", StringComparison.OrdinalIgnoreCase) ||
            aid.Equals("4101", StringComparison.OrdinalIgnoreCase))
            return true;
        if (aid.Contains("SearchBox", StringComparison.OrdinalIgnoreCase) ||
            aid.Contains("SearchButton", StringComparison.OrdinalIgnoreCase))
            return true;
        if (name.Equals("Suchen", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Suche", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Search", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Zur Suche hier Text eingeben", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Type here to search", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    static Native.RECT ToRect(Rect r) => new()
    {
        left = (int)Math.Floor(r.Left),
        top = (int)Math.Floor(r.Top),
        right = (int)Math.Ceiling(r.Right),
        bottom = (int)Math.Ceiling(r.Bottom)
    };

    static Native.RECT Union(Native.RECT a, Native.RECT b) => new()
    {
        left = Math.Min(a.left, b.left),
        top = Math.Min(a.top, b.top),
        right = Math.Max(a.right, b.right),
        bottom = Math.Max(a.bottom, b.bottom)
    };

    static long Area(Native.RECT r) => (long)Math.Max(0, r.right - r.left) * Math.Max(0, r.bottom - r.top);

    static string ClassName(IntPtr h)
    {
        var sb = new StringBuilder(64);
        Native.GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }
}
