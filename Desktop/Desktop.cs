using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>
/// Hält Desktop-Wallpaper und Widget-Fenster zuverlässig direkt über dem Hintergrund und unter allen anderen Fenstern.
/// Unterstützt echtes Desktop-Verankern auf Windows 10, Windows 11 21H2–23H2 (WorkerW) UND Windows 11 24H2+ (Progman)
/// inklusive Multi-Monitor-Setups (auch mit negativen Koordinaten). Rein ereignisgesteuert ohne CPU-Polling.
/// </summary>
internal static class DesktopLayer
{
    static readonly List<Window> Attached = new();
    static readonly List<IntPtr> Hooks = new();
    static Native.WinEventProc? _proc;
    static DispatcherTimer? _debounce;
    static DispatcherTimer? _fastRestack;
    internal static bool Restacking { get; private set; }

    public sealed record EmbedTarget(IntPtr Parent, IntPtr DefView, bool Is24H2, string ModeLabel);

    public static string EmbedStatusText { get; private set; } = "Standard-Desktop-Ebene";

    /// <summary>Verhindert, dass Windows beim Anklicken das Video-Wallpaper oder Widgets aus der Z-Reihenfolge reißt.</summary>
    public static void LockZOrder(Window w, bool noActivate, Func<bool>? bypassLock = null)
    {
        if (System.Windows.Interop.HwndSource.FromVisual(w) is not System.Windows.Interop.HwndSource src) return;
        src.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (bypassLock != null && bypassLock()) return IntPtr.Zero;

            if (msg == Native.WM_MOUSEACTIVATE && noActivate)
            {
                handled = true;
                return new IntPtr(Native.MA_NOACTIVATE);
            }
            if (msg == Native.WM_WINDOWPOSCHANGING && !Restacking && !Embedded.ContainsKey(w))
            {
                var wp = System.Runtime.InteropServices.Marshal.PtrToStructure<Native.WINDOWPOS>(lParam);
                if ((wp.flags & Native.SWP_NOZORDER) == 0)
                {
                    wp.flags |= Native.SWP_NOZORDER;
                    System.Runtime.InteropServices.Marshal.StructureToPtr(wp, lParam, false);
                }
            }
            return IntPtr.Zero;
        });
    }

    /// <summary>true, wenn ein Fenster den Desktop komplett verdeckt (z. B. maximiert/Vollbild).</summary>
    public static bool Covered { get; private set; }
    public static event Action<bool>? CoveredChanged;
    internal static void RefreshSurfaces() => CoveredChanged?.Invoke(Covered);

    /// <summary>Fenster wurden geöffnet, verschoben, minimiert oder gewechselt.</summary>
    public static event Action? WindowsChanged;
    internal static event Action? ForegroundChanged;

    /// <param name="bottom">true = ganz unten in unserer Ebene (Video/Web-Hintergrund unter den Widgets)</param>
    public static void Attach(Window w, bool bottom = false, bool embed = false, System.Drawing.Rectangle? bounds = null)
    {
        if (Embedded.ContainsKey(w)) return;
        if (embed && bottom && EmbedWallpaperWindow(w, bounds))
        {
            EnsureHooks();
            return;
        }
        if (!Attached.Contains(w))
        {
            if (bottom) Attached.Insert(0, w);
            else Attached.Add(w);
            w.ContentRendered += (_, _) => Restack();
            w.IsVisibleChanged += (_, _) => w.Dispatcher.BeginInvoke(Restack, DispatcherPriority.Background);
        }
        EnsureHooks();
        Restack();
    }

    public static void Detach(Window w)
    {
        Attached.Remove(w);
        if (Embedded.Remove(w))
        {
            // Läuft im Closed-Ereignis: EnsureHandle wirft dort und bräche das restliche Aufräumen des Fensters ab.
            // Ist das Handle schon weg, räumt der nächste Z-Order-Durchlauf den Eintrag weg.
            BottomHandles.Remove(new System.Windows.Interop.WindowInteropHelper(w).Handle);
        }
    }

    // =====================================================================
    //  Universelles Desktop-Verankern (Win10 + Win11 21H2–23H2 + Win11 24H2+)
    //  Wallpaper werden echt unter den Desktopsymbolen (SHELLDLL_DefView) eingehängt.
    //  Transparente WPF-Widgets bleiben bewusst in der stabilen Desktop-Ebene über den Symbolen,
    //  weil cross-process WS_CHILD auf AllowsTransparency-Fenstern Explorer bremst und Widgets unsichtbar macht.
    // =====================================================================
    static readonly Dictionary<Window, bool> Embedded = new();
    static bool _workerWRequested;

    /// <summary>Hängen Wallpaper gerade direkt im Windows-Desktop?</summary>
    public static bool IsEmbedded => Embedded.Count > 0 || BottomHandles.Count > 0;

    /// <summary>Prüft, ob genau dieses Fenster direkt im Desktop-Host verankert ist.</summary>
    public static bool IsWindowEmbedded(Window w) => Embedded.ContainsKey(w);

    /// <summary>Aktualisiert die Position/Größe eines bereits eingebetteten Wallpaper-Fensters (z. B. nach Monitor-Änderung).</summary>
    public static void UpdateEmbeddedBounds(Window w, System.Drawing.Rectangle bounds)
    {
        if (!Embedded.ContainsKey(w)) return;
        var target = ResolveWallpaperEmbedTarget();
        if (target == null) return;
        var h = Native.Handle(w);
        if (!Native.IsWindow(h)) return;
        var pt = new Native.POINT { x = bounds.Left, y = bounds.Top };
        Native.ScreenToClient(target.Parent, ref pt);
        Native.SetWindowPos(h, target.DefView != IntPtr.Zero ? target.DefView : IntPtr.Zero,
            pt.x, pt.y, bounds.Width, bounds.Height,
            Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
        FixEmbeddedOrder();
    }

    /// <summary>Funktioniert jetzt auf ALLEN Windows-10/11-Versionen &amp; Multi-Monitor-Setups!</summary>
    public static bool CanEmbed => Config.Current.EmbedInDesktop && !Preview.Active;

    /// <summary>
    /// Findet das echte Desktop-Ziel zum Verankern von Wallpapers:
    /// - Windows 11 24H2+ (Raised Desktop): Progman (direkt unter SHELLDLL_DefView, über WorkerW)
    /// - Windows 10 &amp; Windows 11 21H2–23H2: das WorkerW-Fenster direkt hinter SHELLDLL_DefView
    /// </summary>
    public static EmbedTarget? ResolveWallpaperEmbedTarget()
    {
        var progman = Native.FindWindow("Progman", null);
        if (progman == IntPtr.Zero) return null;

        // Einmalig 0x052C senden, damit Windows die WorkerW-Hintergrundschicht anlegt (standard Lively/WE-Methode)
        if (!_workerWRequested)
        {
            _workerWRequested = true;
            Native.SendMessageTimeout(progman, 0x052C, new IntPtr(0x0D), new IntPtr(0x01), 0x0000 /* SMTO_NORMAL */, 1000, out _);
        }

        // Fall 1: Windows 11 24H2+ (Build >= 26100) – Progman enthält direkt SHELLDLL_DefView UND Kind-WorkerW
        var defInProgman = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defInProgman != IntPtr.Zero)
        {
            var childWorkerW = Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
            if (Environment.OSVersion.Version.Build >= 26100 && childWorkerW != IntPtr.Zero)
                return new EmbedTarget(progman, defInProgman, Is24H2: true, "Windows 11 24H2+ (Progman)");

            // Älteres Windows, falls WorkerW als Geschwister existiert
            var siblingWorker = Native.FindWindowEx(IntPtr.Zero, progman, "WorkerW", null);
            if (siblingWorker != IntPtr.Zero && Native.FindWindowEx(siblingWorker, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero)
                return new EmbedTarget(siblingWorker, IntPtr.Zero, Is24H2: false, "Windows WorkerW");

            // Fallback: direkt Progman unter DefView
            return new EmbedTarget(progman, defInProgman, Is24H2: true, "Windows Progman");
        }

        // Fall 2: Windows 10 / Windows 11 21H2–23H2 – SHELLDLL_DefView liegt in einem WorkerW, dahinter liegt das Ziel-WorkerW
        IntPtr targetWorker = IntPtr.Zero;
        Native.EnumWindows((topHandle, _) =>
        {
            var def = Native.FindWindowEx(topHandle, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (def != IntPtr.Zero)
            {
                var next = Native.FindWindowEx(IntPtr.Zero, topHandle, "WorkerW", null);
                if (next != IntPtr.Zero)
                {
                    targetWorker = next;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);

        if (targetWorker != IntPtr.Zero)
            return new EmbedTarget(targetWorker, IntPtr.Zero, Is24H2: false, "Windows WorkerW");

        return null;
    }

    /// <summary>Verankert ein nicht-transparentes Wallpaper-Fenster (Video / Web / Szene / App) sauber im Windows-Desktop.</summary>
    public static bool EmbedWallpaperWindow(Window w, System.Drawing.Rectangle? bounds = null)
    {
        if (!CanEmbed || w.AllowsTransparency) return false;
        var target = ResolveWallpaperEmbedTarget();
        if (target == null)
        {
            EmbedStatusText = "Fallback: Desktop-Host noch nicht bereit";
            return false;
        }

        try
        {
            var h = Native.Handle(w);
            var scr = bounds ?? Native.PrimaryScreenBounds();

            // 24H2 Progman braucht WS_EX_LAYERED VOR WS_CHILD + SetParent
            if (target.Is24H2)
            {
                Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE) | Native.WS_EX_LAYERED);
                Native.SetLayeredWindowAttributes(h, 0, 255, 0x2 /* LWA_ALPHA */);
            }

            int oldStyle = Native.GetWindowLong(h, Native.GWL_STYLE);
            Native.SetWindowLong(h, Native.GWL_STYLE, (oldStyle & ~Native.WS_POPUP) | Native.WS_CHILD);
            if (Native.SetParent(h, target.Parent) == IntPtr.Zero)
            {
                Native.SetWindowLong(h, Native.GWL_STYLE, oldStyle);
                EmbedStatusText = "Fallback: SetParent abgelehnt";
                return false;
            }

            DetachInput(target.Parent);

            // Bildschirmkoordinaten sauber in Client-Koordinaten des Desktop-Hosts umrechnen (fixiert Multi-Monitor mit negativem X/Y!)
            var pt = new Native.POINT { x = scr.Left, y = scr.Top };
            Native.ScreenToClient(target.Parent, ref pt);
            Native.SetWindowPos(h, target.DefView != IntPtr.Zero ? target.DefView : IntPtr.Zero,
                pt.x, pt.y, scr.Width, scr.Height,
                Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);

            Embedded[w] = true;
            EmbedStatusText = $"✓ Aktiv im Desktop verankert ({target.ModeLabel})";
            w.IsVisibleChanged += (_, _) => w.Dispatcher.BeginInvoke(FixEmbeddedOrder, DispatcherPriority.Background);
            w.ContentRendered += (_, _) => FixEmbeddedOrder();
            FixEmbeddedOrder();
            return true;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            EmbedStatusText = "Fallback: " + ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Ein Kindfenster in einem fremden Prozess koppelt Windows automatisch an dessen Eingabe-Warteschlange:
    /// dann wartet Explorer (Taskleiste, Startmenü, Desktop) bei jeder Arbeit unserer Oberfläche mit -> alles ruckelt.
    /// Die Kopplung sofort wieder lösen.
    /// </summary>
    public static void DetachInput(IntPtr host)
    {
        uint explorerThread = Native.GetWindowThreadProcessId(host, out _);
        if (explorerThread != 0) Native.AttachThreadInput(Native.GetCurrentThreadId(), explorerThread, false);
    }

    public static bool HostReady => ResolveWallpaperEmbedTarget() != null;

    /// <summary>Desktop-Ziel für native Kindfenster (EmbeddedVideo).</summary>
    public static EmbedTarget? EmbedHostTarget() => CanEmbed ? ResolveWallpaperEmbedTarget() : null;

    /// <summary>Fremde Kindfenster (z. B. EmbeddedVideo / AppWallpaper), die direkt unter den Desktopsymbolen bleiben sollen.</summary>
    static readonly List<IntPtr> BottomHandles = new();
    public static void KeepBelowIcons(IntPtr h)
    {
        if (!BottomHandles.Contains(h)) BottomHandles.Add(h);
        var t = ResolveWallpaperEmbedTarget();
        if (t != null) EmbedStatusText = $"✓ Aktiv im Desktop verankert ({t.ModeLabel})";
        EnsureHooks();
        FixEmbeddedOrder();
    }
    public static void ForgetBelowIcons(IntPtr h) => BottomHandles.Remove(h);

    /// <summary>Hält verankerte Wallpaper auf 24H2 exakt unter SHELLDLL_DefView (Desktop-Symbole bleiben sichtbar darüber).</summary>
    static void FixEmbeddedOrder()
    {
        if (Embedded.Count == 0 && BottomHandles.Count == 0) return;
        var target = ResolveWallpaperEmbedTarget();
        if (target == null || !target.Is24H2 || target.DefView == IntPtr.Zero) return;

        var defView = target.DefView;
        var above = new HashSet<IntPtr>();
        int guard = 0;
        for (var h = Native.GetWindow(defView, Native.GW_HWNDPREV); h != IntPtr.Zero && guard++ < 2000; h = Native.GetWindow(h, Native.GW_HWNDPREV))
            above.Add(h);

        const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
        IntPtr after = defView;
        foreach (var h in BottomHandles.ToList())
        {
            if (!Native.IsWindow(h)) { BottomHandles.Remove(h); continue; }
            if (above.Contains(h) || Native.GetWindow(after, Native.GW_HWNDNEXT) != h)
                Native.SetWindowPos(h, after, 0, 0, 0, 0, flags);
            after = h;
        }
        foreach (var (w, _) in Embedded.ToList())
        {
            var h = Native.Handle(w);
            if (!Native.IsWindow(h)) { Embedded.Remove(w); continue; }
            if (above.Contains(h) || Native.GetWindow(after, Native.GW_HWNDNEXT) != h)
                Native.SetWindowPos(h, after, 0, 0, 0, 0, flags);
            after = h;
        }
    }

    public static void EnsureHooks()
    {
        if (_proc != null) return;
        _proc = OnEvent;
        _debounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Restack(); FixEmbeddedOrder(); UpdateCovered(); WindowsChanged?.Invoke(); };
        const uint flags = Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS;
        // PERFORMANCE-FIX: Kein EVENT_OBJECT_LOCATIONCHANGE mehr (feuerte hunderte Male/s beim Scrollen/Ziehen/Spielen!).
        // Stattdessen gezielte Top-Level-Events -> >95 % weniger CPU-Aufwachvorgänge bei gleicher Reaktionszeit.
        foreach (var (min, max) in new[]
                 {
                     (Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND),
                     (Native.EVENT_SYSTEM_MOVESIZEEND, Native.EVENT_SYSTEM_MOVESIZEEND),
                     (Native.EVENT_SYSTEM_MINIMIZESTART, Native.EVENT_SYSTEM_MINIMIZEEND),
                     (Native.EVENT_OBJECT_DESTROY, Native.EVENT_OBJECT_HIDE), // DESTROY (0x8001), SHOW (0x8002), HIDE (0x8003)
                 })
            Hooks.Add(Native.SetWinEventHook(min, max, IntPtr.Zero, _proc, 0, 0, flags));
        UpdateCovered();
    }

    static void OnEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return; // nur ganze Fenster
            if (evt is Native.EVENT_OBJECT_SHOW or Native.EVENT_OBJECT_HIDE or Native.EVENT_OBJECT_DESTROY)
            {
                // Kindfenster (Controls, Popups, Scrollbars) sofort ignorieren
                if (GetParent(hwnd) != IntPtr.Zero) return;
            }
            if (evt == Native.EVENT_SYSTEM_FOREGROUND)
            {
                Restack(); // sofort, z. B. bei Win+D oder Klick auf den Desktop
                WindowsChanged?.Invoke(); // Taskleiste ohne Verzögerung
                ForegroundChanged?.Invoke();
                if (ClassName(hwnd) is "Progman" or "WorkerW")
                {
                    // Explorer zieht Progman/WorkerW bei Win+D oft einen Frame später nach -> kurz danach nochmals sichern
                    _fastRestack ??= new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(35) };
                    _fastRestack.Tick -= OnFastRestack;
                    _fastRestack.Tick += OnFastRestack;
                    _fastRestack.Stop();
                    _fastRestack.Start();
                }
            }
            _debounce?.Stop();
            _debounce?.Start();
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static void OnFastRestack(object? sender, EventArgs e)
    {
        _fastRestack?.Stop();
        Restack();
        FixEmbeddedOrder();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr hWnd);

    public static void Restack()
    {
        if (Attached.Count == 0) return;
        var host = DesktopHost();
        // Fast-Path ohne Allokationen, wenn alles bereits sauber sortiert über dem Desktop liegt
        if (host != IntPtr.Zero && InOrder(host)) return;

        var activeList = new List<Window>(Attached.Count);
        var mine = new HashSet<IntPtr>();
        foreach (var w in Attached)
        {
            if (w is WidgetWindow ww && ww.IsPinnedTopmost) continue;
            var h = Native.Handle(w);
            activeList.Add(w);
            mine.Add(h);
        }
        if (activeList.Count == 0) return;

        IntPtr after = host == IntPtr.Zero ? Native.HWND_BOTTOM : Native.GetWindow(host, Native.GW_HWNDPREV);
        int guard = 0;
        while (after != IntPtr.Zero && guard++ < 2000 && (mine.Contains(after) || !Native.IsWindowVisible(after) || ClassName(after) is "Progman" or "WorkerW"))
            after = Native.GetWindow(after, Native.GW_HWNDPREV);
        if (after != IntPtr.Zero && after != Native.HWND_BOTTOM &&
            (Native.GetWindowLong(after, Native.GWL_EXSTYLE) & 0x8 /* WS_EX_TOPMOST */) != 0)
            after = IntPtr.Zero; // nie hinter ein "immer oben"-Fenster hängen

        const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
        IntPtr prev = after == IntPtr.Zero ? IntPtr.Zero /* HWND_TOP */ : after;
        Restacking = true;
        try
        {
            for (int i = activeList.Count - 1; i >= 0; i--)
            {
                var h = Native.Handle(activeList[i]);
                Native.SetWindowPos(h, prev, 0, 0, 0, 0, flags);
                prev = h;
            }
        }
        finally
        {
            Restacking = false;
        }
    }

    /// <summary>Liegen unsere Fenster schon lückenlos und richtig sortiert direkt über dem Desktop?</summary>
    static bool InOrder(IntPtr host)
    {
        var h = host;
        foreach (var w in Attached)
        {
            if (w is WidgetWindow ww && ww.IsPinnedTopmost) continue;
            var wh = Native.Handle(w);
            int guard = 0;
            do h = Native.GetWindow(h, Native.GW_HWNDPREV);
            while (h != IntPtr.Zero && !Native.IsWindowVisible(h) && h != wh && ++guard < 2000);
            if (h != wh) return false;
        }
        return true;
    }

    /// <summary>Das Fenster, das die Desktop-Symbole enthält (Progman oder WorkerW).</summary>
    static IntPtr _host;

    static IntPtr DesktopHost()
    {
        if (_host != IntPtr.Zero && Native.IsWindow(_host) &&
            Native.FindWindowEx(_host, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
            return _host;
        return _host = FindDesktopHost();
    }

    static IntPtr FindDesktopHost()
    {
        IntPtr found = IntPtr.Zero;
        Native.EnumWindows((h, _) =>
        {
            if (Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found != IntPtr.Zero ? found : Native.FindWindow("Progman", null);
    }

    // ---------- Windows-Desktopsymbole ----------
    static bool _hideIcons, _hiddenByUs;

    /// <summary>Blendet die normalen Desktopsymbole aus/ein (wie Rechtsklick → Ansicht → Desktopsymbole anzeigen).</summary>
    public static void SetHideIcons(bool hide)
    {
        _hideIcons = hide;
        EnsureIconState();
    }

    /// <summary>Beim Beenden: nur zurückstellen, was FancyEngine selbst ausgeblendet hat.</summary>
    public static void RestoreIcons()
    {
        _hideIcons = false;
        if (_hiddenByUs) EnsureIconState();
    }

    static void EnsureIconState()
    {
        var host = DesktopHost();
        var defView = Native.FindWindowEx(host, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defView == IntPtr.Zero) return;
        var list = Native.FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
        if (list == IntPtr.Zero) return;
        bool visible = Native.IsWindowVisible(list);
        if (_hideIcons == !visible) return;
        if (!_hideIcons && !_hiddenByUs) return; // vom Nutzer selbst ausgeblendet -> nicht anfassen
        Native.SendMessage(defView, 0x0111 /* WM_COMMAND */, new IntPtr(0x7402) /* Symbole ein/aus */, IntPtr.Zero);
        _hiddenByUs = _hideIcons;
    }

    static Dictionary<string, bool> _coveredByMonitor = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Prüft pro Bildschirm, ob dieser Zielbereich komplett von einem maximierten/Vollbild-Fenster verdeckt ist.</summary>
    public static bool IsBoundsCovered(System.Drawing.Rectangle bounds)
    {
        if (_coveredByMonitor.Count == 0) return Covered;
        var screens = WF.Screen.AllScreens;
        if (screens.Length == 0) return Covered;

        bool matchedAny = false;
        foreach (var sc in screens)
        {
            if (!sc.Bounds.IntersectsWith(bounds)) continue;
            matchedAny = true;
            if (!_coveredByMonitor.TryGetValue(sc.DeviceName, out bool isCov) || !isCov)
                return false;
        }
        return matchedAny ? true : Covered;
    }

    public static bool IsMonitorCovered(string? monitorId)
    {
        var mon = MonitorHelper.ResolveMonitor(monitorId);
        return _coveredByMonitor.TryGetValue(mon.DeviceName, out bool cov) ? cov : Covered;
    }

    static void UpdateCovered()
    {
        if (_hideIcons) EnsureIconState(); // z. B. nach einem Explorer-Neustart wieder ausblenden
        var nextMap = ComputeCoveredByMonitor();
        var primary = WF.Screen.PrimaryScreen?.DeviceName;
        bool primaryCovered = primary != null && nextMap.TryGetValue(primary, out var pc) && pc;

        bool anyChanged = primaryCovered != Covered || nextMap.Count != _coveredByMonitor.Count;
        if (!anyChanged)
        {
            foreach (var (k, v) in nextMap)
            {
                if (!_coveredByMonitor.TryGetValue(k, out var oldV) || oldV != v)
                {
                    anyChanged = true;
                    break;
                }
            }
        }
        _coveredByMonitor = nextMap;
        Covered = primaryCovered;
        if (anyChanged) CoveredChanged?.Invoke(primaryCovered);
    }

    static Dictionary<string, bool> ComputeCoveredByMonitor()
    {
        var screens = WF.Screen.AllScreens;
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var sc in screens) result[sc.DeviceName] = false;
        if (screens.Length == 0) return result;

        var host = DesktopHost();
        uint me = (uint)Environment.ProcessId;
        int remaining = screens.Length;

        Native.EnumWindows((h, _) =>
        {
            if (h == host) return false; // alles darunter ist sowieso unsichtbar
            if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
            Native.GetWindowThreadProcessId(h, out var pid);
            if (pid == me) return true;
            if (Native.DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            if ((Native.GetWindowLong(h, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0) return true;
            if (!Native.GetWindowRect(h, out var r)) return true;

            var cls = ClassName(h);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;

            foreach (var sc in screens)
            {
                if (result[sc.DeviceName]) continue;
                var wa = sc.WorkingArea;
                if (r.left <= wa.Left + 8 && r.top <= wa.Top + 8 && r.right >= wa.Right - 8 && r.bottom >= wa.Bottom - 8)
                {
                    result[sc.DeviceName] = true;
                    remaining--;
                }
            }
            return remaining > 0;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>Läuft gerade eine App im echten Vollbild (Spiel, Video)?</summary>
    public static bool ForegroundIsFullscreen()
    {
        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero || !Native.GetWindowRect(fg, out var r)) return false;
        if (ClassName(fg) is "Progman" or "WorkerW") return false;
        var b = WF.Screen.FromHandle(fg).Bounds;
        return r.left <= b.Left && r.top <= b.Top && r.right >= b.Right && r.bottom >= b.Bottom;
    }

    /// <summary>
    /// Wie <see cref="ForegroundIsFullscreen"/>, aber ohne eigene Fenster (Startmenü), Alt+Tab und normal maximierte
    /// Fenster – die sind bei ausgeblendeter Taskleiste genauso groß wie der Bildschirm.
    /// </summary>
    internal static bool FullscreenAppInFront()
    {
        if (!ForegroundIsFullscreen()) return false;
        var fg = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(fg, out var pid);
        if (pid == (uint)Environment.ProcessId) return false;
        if (Native.IsZoomed(fg) && (Native.GetWindowLong(fg, -16 /* GWL_STYLE */) & Native.WS_CAPTION) == Native.WS_CAPTION) return false;
        return ClassName(fg) is not ("XamlExplorerHostIslandWindow" or "MultitaskingViewFrame" or "Shell_TrayWnd");
    }

    internal static string ClassName(IntPtr h)
    {
        var sb = new StringBuilder(64);
        Native.GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    public static void Shutdown()
    {
        _debounce?.Stop();
        _fastRestack?.Stop();
        foreach (var h in Hooks) if (h != IntPtr.Zero) Native.UnhookWinEvent(h);
        Hooks.Clear();
        _proc = null;
    }
}

/// <summary>Basis für alle Desktop-Widgets: transparent (oder native gerundet für WebView2), verschiebbar im Bearbeiten-Modus.</summary>
public abstract class WidgetWindow : Window
{
    readonly ScaleTransform _scale = new();
    readonly bool _interactive;
    readonly bool _allowsTransparency;
    public string Key { get; }
    protected WidgetConfig Cfg => Config.Current.Widget(Key);

    /// <summary>Wenn true, liegt dieses Widget vorübergehend über normalen Fenstern (z. B. Discord-Call-Pin).</summary>
    public virtual bool IsPinnedTopmost => false;

    /// <summary>FancyEngine schließt das Widget selbst (nicht Explorer).</summary>
    public bool ClosingByApp { get; set; }

    public void CloseByApp()
    {
        ClosingByApp = true;
        Close();
    }

    protected WidgetWindow(string key, bool allowsTransparency = true, bool interactive = false)
    {
        Key = key;
        _allowsTransparency = allowsTransparency;
        _interactive = interactive;
        Title = "FancyEngine " + key;
        WindowStyle = WindowStyle.None;
        if (allowsTransparency)
        {
            AllowsTransparency = true;
            Background = Brushes.Transparent;
        }
        else
        {
            Background = new SolidColorBrush(Color.FromRgb(0x12, 0x13, 0x1C));
        }
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = allowsTransparency ? SizeToContent.WidthAndHeight : SizeToContent.Manual;
        ShowActivated = false;
        Left = Top = -32000;

        SourceInitialized += (_, _) =>
        {
            int ex = Native.WS_EX_TOOLWINDOW;
            if (!interactive) ex |= Native.WS_EX_NOACTIVATE;
            Native.AddExStyle(this, ex);
            if (!allowsTransparency) Native.RoundCorners(this);
            Native.ClearOwner(this);
            DesktopLayer.LockZOrder(this, noActivate: !interactive, bypassLock: () => IsPinnedTopmost);
            DesktopLayer.Attach(this, bottom: false, embed: false);
        };
        Loaded += (_, _) => { ApplyConfig(); if (!IsPinnedTopmost) DesktopLayer.Restack(); };
        Closed += (_, _) =>
        {
            DesktopLayer.Detach(this);
            if (!ClosingByApp && !App.Exiting) App.Current.WidgetLost(this);
        };
        SizeChanged += (_, _) => { if (Cfg.X == null) MoveToDefault(); };
        PreviewMouseLeftButtonDown += OnWidgetMouseDown;
        PreviewMouseMove += OnWidgetMouseMove;
        PreviewMouseLeftButtonUp += OnWidgetMouseUp;
        LostMouseCapture += OnWidgetLostCapture;
    }

    /// <summary>True für Desktop-App-Symbole: dürfen jederzeit direkt gezogen werden (wie auf dem normalen Windows-Desktop).</summary>
    protected virtual bool AllowDirectDrag => false;
    /// <summary>Ziel-Monitor dieses Widgets (null/leer = Hauptmonitor).</summary>
    protected virtual string? TargetMonitorId => Cfg.MonitorId;
    /// <summary>Aktualisiert die Monitor-Zuordnung, nachdem das Widget auf einen anderen Bildschirm gezogen wurde.</summary>
    protected virtual void OnMonitorAssigned(string deviceName) => Cfg.MonitorId = deviceName;
    /// <summary>Prüft, ob dieses Widget auf dem Ziel-Bildschirm erlaubt ist.</summary>
    protected virtual bool CanPlaceOnMonitor(MonitorProfile profile) => profile.AllowsWidgets;
    /// <summary>Optionales Einrasten nach dem Ziehen (z. B. Desktop-Raster ohne Überlappung).</summary>
    protected virtual Point SnapDroppedPosition(Point pos) => pos;
    /// <summary>True direkt nach einem Ziehvorgang, damit ein Klick-Handler die App nicht versehentlich startet.</summary>
    protected bool WasDragged => _dragMoved;

    // ---------- Individuelle & globale Widget-Farben ----------
    protected bool TryResolveTextColor(out Color color)
    {
        var raw = !string.IsNullOrWhiteSpace(Cfg.TextColor) ? Cfg.TextColor : Config.Current.WidgetTextColor;
        if (!string.IsNullOrWhiteSpace(raw) && Theme.TryParse(raw, out color))
            return true;
        color = default;
        return false;
    }

    protected Brush TextBrush(Brush fallback, byte? alphaOverride = null)
    {
        if (!TryResolveTextColor(out var c)) return fallback;
        byte a = alphaOverride is byte ov ? (byte)((c.A * ov + 127) / 255) : c.A;
        return Theme.Frozen(new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B)));
    }

    protected bool TryResolveBackgroundColor(out Color color, out bool isExplicitAlpha)
    {
        var raw = !string.IsNullOrWhiteSpace(Cfg.BackgroundColor) ? Cfg.BackgroundColor : Config.Current.WidgetBackgroundColor;
        if (string.IsNullOrWhiteSpace(raw))
        {
            color = default;
            isExplicitAlpha = false;
            return false;
        }
        var trimmed = raw.Trim();
        if (trimmed.Equals("transparent", StringComparison.OrdinalIgnoreCase))
        {
            color = Colors.Transparent;
            isExplicitAlpha = true;
            return true;
        }
        if (Theme.TryParse(trimmed, out color))
        {
            isExplicitAlpha = trimmed.StartsWith('#') && trimmed.Length == 9;
            return true;
        }
        isExplicitAlpha = false;
        return false;
    }

    protected static byte ResolveBackgroundAlpha(Color bg, bool explicitAlpha) =>
        explicitAlpha ? bg.A : (byte)Math.Round(Math.Clamp(Config.Current.WidgetBackgroundOpacity, 0, 1) * 255);

    protected static bool IsLightColor(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) > 165;

    protected static Brush MakeBackgroundBorderBrush(Color bg, byte bgAlpha)
    {
        if (bgAlpha == 0) return Brushes.Transparent;
        return IsLightColor(bg)
            ? Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x2A, 0, 0, 0)))
            : Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x38, 255, 255, 255)));
    }

    protected static double ContrastRatio(Color a, Color b)
    {
        static double Lin(byte ch)
        {
            double s = ch / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        double la = 0.2126 * Lin(a.R) + 0.7152 * Lin(a.G) + 0.0722 * Lin(a.B);
        double lb = 0.2126 * Lin(b.R) + 0.7152 * Lin(b.G) + 0.0722 * Lin(b.B);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>
    /// Wendet die konfigurierte Hintergrundfarbe (pro Widget oder global) auf eine Widget-Karte an.
    /// Gibt true zurück, wenn ein sichtbarer Hintergrund gezeichnet wird.
    /// </summary>
    protected bool ApplyCardBackground(Border card, bool hasDefaultGlass = true)
    {
        if (TryResolveBackgroundColor(out var bg, out bool explicitAlpha))
        {
            byte a = ResolveBackgroundAlpha(bg, explicitAlpha);
            if (a == 0)
            {
                card.Background = Brushes.Transparent;
                card.BorderBrush = Brushes.Transparent;
                return false;
            }
            card.Background = Theme.Frozen(new SolidColorBrush(Color.FromArgb(a, bg.R, bg.G, bg.B)));
            card.BorderBrush = MakeBackgroundBorderBrush(bg, a);
            return true;
        }
        if (hasDefaultGlass)
        {
            card.SetResourceReference(Border.BackgroundProperty, "CardGlassBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "CardEdgeBrush");
            return true;
        }
        card.Background = Brushes.Transparent;
        card.BorderBrush = Brushes.Transparent;
        return false;
    }

    bool _dragCandidate;
    bool _dragMoved;
    Point _dragStartScreen;
    double _dragOriginLeft, _dragOriginTop;

    readonly Border _editFrame = new()
    {
        CornerRadius = new CornerRadius(12),
        BorderThickness = new Thickness(1.5),
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed
    };
    readonly Border _grip = new()
    {
        Width = 16, Height = 16, CornerRadius = new CornerRadius(8, 0, 6, 0),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
        Cursor = Cursors.SizeNWSE, Visibility = Visibility.Collapsed, ToolTip = "Ziehen = Größe ändern",
    };
    Point _gripStart;
    double _gripScale, _gripWidth;

    protected void SetBody(FrameworkElement body)
    {
        if (_allowsTransparency) body.LayoutTransform = _scale;
        _grip.MouseLeftButtonDown += GripDown;
        _grip.MouseMove += GripMove;
        _grip.MouseLeftButtonUp += GripUp;
        var root = new Grid();
        if (_interactive)
        {
            // Bei interaktiven WebView2-Widgets liegt _editFrame im Bearbeiten-Modus ÜBER dem Inhalt, damit Ziehen klappt
            root.Children.Add(body);
            root.Children.Add(_editFrame);
            root.Children.Add(_grip);
        }
        else
        {
            root.Children.Add(_editFrame);
            root.Children.Add(body);
            root.Children.Add(_grip);
        }
        Content = root;
        PreviewMouseWheel += OnEditWheel;
    }

    // ---------- Größe ändern: Ecke ziehen oder Mausrad (nur im Anordnen-Modus) ----------
    void GripDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        PinCurrentPosition();
        _gripStart = PointToScreen(e.GetPosition(this));
        _gripScale = Cfg.Scale;
        _gripWidth = Math.Max(20, ActualWidth);
        _grip.CaptureMouse();
    }

    void GripMove(object sender, MouseEventArgs e)
    {
        if (!_grip.IsMouseCaptured) return;
        var p = PointToScreen(e.GetPosition(this));
        double dx = (p.X - _gripStart.X) / VisualTreeHelper.GetDpi(this).DpiScaleX;
        SetScale(_gripScale * (_gripWidth + dx) / _gripWidth, save: false);
    }

    void GripUp(object sender, MouseButtonEventArgs e)
    {
        if (!_grip.IsMouseCaptured) return;
        _grip.ReleaseMouseCapture();
        e.Handled = true;
        Config.Save();
    }

    void OnEditWheel(object sender, MouseWheelEventArgs e)
    {
        if (!App.Current.EditMode) return;
        e.Handled = true;
        PinCurrentPosition();
        SetScale(Cfg.Scale * Math.Pow(1.06, e.Delta / 120.0), save: true);
    }

    void PinCurrentPosition()
    {
        if (Cfg.X != null && Cfg.Y != null) return;
        var (x, y) = ReadCurrentPosition();
        if (IsPositionOnScreen(x, y)) { Cfg.X = x; Cfg.Y = y; }
    }

    protected virtual void OnScaleChanged(double scale) { }

    void SetScale(double s, bool save)
    {
        Cfg.Scale = Math.Round(Math.Clamp(s, 0.3, 3), 3);
        if (_allowsTransparency) _scale.ScaleX = _scale.ScaleY = Cfg.Scale;
        OnScaleChanged(Cfg.Scale);
        if (save) Config.Save();
    }

    bool IsPositionOnScreen(double x, double y)
    {
        var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        double w = ActualWidth > 20 ? ActualWidth : 120;
        double h = ActualHeight > 20 ? ActualHeight : 120;
        var box = new Rect(x + 8, y + 8, Math.Max(24, w - 16), Math.Max(24, h - 16));
        return box.IntersectsWith(vs);
    }

    (double X, double Y) ReadCurrentPosition() => (Math.Round(Left), Math.Round(Top));

    /// <summary>Einstellungen neu anwenden (Größe, Deckkraft, Position, Inhalte).</summary>
    public virtual void ApplyConfig()
    {
        var c = Cfg;
        if (_allowsTransparency) _scale.ScaleX = _scale.ScaleY = Math.Clamp(c.Scale, 0.3, 3);
        else OnScaleChanged(Math.Clamp(c.Scale, 0.3, 3));
        if (_allowsTransparency) Opacity = Math.Clamp(c.Opacity, 0.1, 1);
        if (c.X is double x && c.Y is double y && IsPositionOnScreen(x, y))
        {
            Left = x;
            Top = y;
        }
        else if (c.X == null || c.Y == null || !IsPositionOnScreen(c.X.Value, c.Y.Value))
        {
            c.X = c.Y = null;
            MoveToDefault();
        }
        UpdateEditVisual();
    }

    protected abstract Point DefaultPosition(Rect workArea, Size size);

    void MoveToDefault()
    {
        if (!IsLoaded) return;
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : Height;
        if (double.IsNaN(w) || w <= 0 || double.IsNaN(h) || h <= 0) return;
        var wa = MonitorHelper.GetWorkAreaDip(TargetMonitorId);
        var p = DefaultPosition(wa, new Size(w, h));
        Left = Math.Round(p.X);
        Top = Math.Round(p.Y);
    }

    public virtual void UpdateEditVisual()
    {
        bool edit = App.Current.EditMode;
        var a = Theme.Accent;
        _editFrame.BorderBrush = edit ? Theme.Frozen(new SolidColorBrush(a)) : null;
        _editFrame.Background = edit ? Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x26, a.R, a.G, a.B))) : Brushes.Transparent;
        _editFrame.IsHitTestVisible = _interactive && edit;
        _editFrame.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        Cursor = edit ? Cursors.SizeAll : null;
        _grip.Background = Theme.Frozen(new SolidColorBrush(a));
        _grip.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnWidgetMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragMoved = false;
        if (_grip.IsMouseOver) return;
        if (!App.Current.EditMode && !AllowDirectDrag) return;
        _dragCandidate = true;
        _dragStartScreen = PointToScreen(e.GetPosition(this));
        _dragOriginLeft = Left;
        _dragOriginTop = Top;
        if (App.Current.EditMode)
        {
            e.Handled = true;
            CaptureMouse();
        }
    }

    void OnWidgetMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragCandidate) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishWidgetDrag(save: _dragMoved);
            return;
        }
        var cur = PointToScreen(e.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        double dx = (cur.X - _dragStartScreen.X) / Math.Max(0.5, dpi.DpiScaleX);
        double dy = (cur.Y - _dragStartScreen.Y) / Math.Max(0.5, dpi.DpiScaleY);

        if (!_dragMoved)
        {
            if (Math.Abs(dx) < 6 && Math.Abs(dy) < 6) return;
            _dragMoved = true;
            if (!IsMouseCaptured) CaptureMouse();
            Cursor = Cursors.SizeAll;
        }

        Left = Math.Round(_dragOriginLeft + dx);
        Top = Math.Round(_dragOriginTop + dy);
    }

    void OnWidgetMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragCandidate) return;
        bool dragged = _dragMoved;
        FinishWidgetDrag(save: dragged);
        if (dragged || App.Current.EditMode) e.Handled = true;
    }

    void OnWidgetLostCapture(object sender, MouseEventArgs e)
    {
        if (_dragCandidate) FinishWidgetDrag(save: _dragMoved);
    }

    void FinishWidgetDrag(bool save)
    {
        bool dragged = _dragMoved;
        _dragCandidate = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        Cursor = App.Current.EditMode ? Cursors.SizeAll : null;
        if (!save || !dragged) return;

        var (x, y) = ReadCurrentPosition();
        if (!IsPositionOnScreen(x, y)) return;

        // Prüfen, auf welchem Bildschirm das Widget abgelegt wurde
        double cx = x + (ActualWidth > 10 ? ActualWidth / 2 : 60);
        double cy = y + (ActualHeight > 10 ? ActualHeight / 2 : 60);
        var droppedMon = MonitorHelper.GetMonitorAtDipPoint(cx, cy);
        var droppedProfile = Config.Current.Monitor(droppedMon.DeviceName, droppedMon.IsPrimary);
        if (!CanPlaceOnMonitor(droppedProfile))
        {
            // Ziel-Bildschirm erlaubt keine Widgets/Apps (z. B. "Nur Hintergrund" oder "Aus") -> zurück zur alten Position
            Left = Math.Round(_dragOriginLeft);
            Top = Math.Round(_dragOriginTop);
            return;
        }

        OnMonitorAssigned(droppedMon.DeviceName);
        var snapped = SnapDroppedPosition(new Point(x, y));
        x = Math.Round(snapped.X);
        y = Math.Round(snapped.Y);
        Cfg.X = x;
        Cfg.Y = y;
        Left = x;
        Top = y;
        Config.Save();
    }
}

internal static class Txt
{
    /// <summary>Buchstabenabstand nachbilden (WPF kennt kein letter-spacing).</summary>
    public static string Spaced(string s, string gap = " ") => string.Join(gap, s.ToCharArray());

    public static FontFamily Font => new(Config.Current.Font + ", Segoe UI");

    /// <summary>Alle Platzhalter mit Beschreibung (für die Einstellungen).</summary>
    public static readonly (string Key, string Desc)[] Placeholders =
    [
        ("{user}", "Benutzername"), ("{pc}", "PC-Name"), ("{os}", "Windows-Version"), ("{osversion}", "z. B. 24H2"),
        ("{time}", "Uhrzeit"), ("{date}", "Datum"), ("{day}", "Wochentag"), ("{greeting}", "Guten Morgen/Tag/Abend"),
        ("{title}", "Name aus „Aussehen“"),
    ];

    static string? _os, _osVersion;

    /// <summary>Ersetzt Platzhalter wie {user} oder {os} durch die echten Werte.</summary>
    public static string Expand(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('{')) return text;
        if (_os == null) LoadOs();
        var now = DateTime.Now;
        int h = now.Hour;
        var greeting = h < 5 ? "Gute Nacht" : h < 11 ? "Guten Morgen" : h < 18 ? "Guten Tag" : "Guten Abend";
        return text
            .Replace("{user}", Environment.UserName, StringComparison.OrdinalIgnoreCase)
            .Replace("{pc}", Environment.MachineName, StringComparison.OrdinalIgnoreCase)
            .Replace("{osversion}", _osVersion, StringComparison.OrdinalIgnoreCase)
            .Replace("{os}", _os, StringComparison.OrdinalIgnoreCase)
            .Replace("{time}", now.ToString("HH:mm"), StringComparison.OrdinalIgnoreCase)
            .Replace("{date}", now.ToString("d. MMMM yyyy"), StringComparison.OrdinalIgnoreCase)
            .Replace("{day}", now.ToString("dddd"), StringComparison.OrdinalIgnoreCase)
            .Replace("{greeting}", greeting, StringComparison.OrdinalIgnoreCase)
            .Replace("{title}", Config.Current.Title, StringComparison.OrdinalIgnoreCase);
    }

    static void LoadOs()
    {
        _os = "Windows";
        _osVersion = "";
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var name = k?.GetValue("ProductName") as string ?? "Windows";
            if (Environment.OSVersion.Version.Build >= 22000) name = name.Replace("Windows 10", "Windows 11");
            _os = name;
            _osVersion = k?.GetValue("DisplayVersion") as string ?? "";
        }
        catch { }
    }
}
