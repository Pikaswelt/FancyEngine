using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace NovaShell;

/// <summary>
/// Blendet die Taskleiste aus, solange man auf dem leeren Desktop ist. Fährt man mit der Maus an den
/// unteren Rand, klappt sie wieder aus. Sobald ein Fenster offen ist, bleibt sie ganz normal sichtbar.
/// Der Arbeitsbereich bleibt unverändert – Fenster springen dadurch nicht herum.
/// </summary>
public static class TaskbarHider
{
    const int SW_HIDE = 0, SW_SHOWNA = 8;
    static readonly TimeSpan HideDelay = TimeSpan.FromMilliseconds(450);

    // Mausposition nur abfragen, solange eine Taskleiste versteckt ist (ein Aufruf pro Tick, kaum messbar)
    static readonly DispatcherTimer Timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(70) };
    static readonly Dictionary<IntPtr, bool> EmptyDesktop = new();
    static readonly Dictionary<IntPtr, DateTime> PeekUntil = new();
    static readonly HashSet<IntPtr> HiddenByUs = new();
    static bool _running;

    public static void Apply()
    {
        if (Config.Current.TaskbarHideOnDesktop && !Preview.Active)
        {
            if (!_running)
            {
                _running = true;
                Timer.Tick += (_, _) => Tick();
                DesktopLayer.WindowsChanged += Refresh;
                AppDomain.CurrentDomain.ProcessExit += (_, _) => ShowAll();
            }
            DesktopLayer.EnsureHooks();
            Refresh();
        }
        else Stop();
    }

    public static void Stop()
    {
        if (_running) DesktopLayer.WindowsChanged -= Refresh;
        _running = false;
        Timer.Stop();
        ShowAll();
        EmptyDesktop.Clear();
        PeekUntil.Clear();
    }

    /// <summary>Taskleiste in jedem Fall wieder herstellen (Beenden, Sperren, Ausschalten).</summary>
    public static void ShowAll()
    {
        foreach (var tb in HiddenByUs.ToArray())
            if (Native.IsWindow(tb)) Native.ShowWindow(tb, SW_SHOWNA);
        HiddenByUs.Clear();
    }

    /// <summary>Nach Fensterereignissen: auf welchem Bildschirm ist gerade kein Fenster offen?</summary>
    static void Refresh()
    {
        if (!_running) return;
        EmptyDesktop.Clear();
        foreach (var tb in TaskbarEngine.Taskbars())
            EmptyDesktop[tb] = !TaskbarEngine.WindowsOnMonitor(tb).visible;
        Tick();
    }

    static void Tick()
    {
        if (!_running) return;
        bool anyEmpty = false;
        bool menuOpen = ForegroundNeedsTaskbar();
        Native.GetCursorPos(out var cur);
        var now = DateTime.UtcNow;

        foreach (var (tb, empty) in EmptyDesktop)
        {
            if (!Native.IsWindow(tb)) continue; // Explorer neu gestartet -> beim nächsten Refresh neu
            bool show = !empty || menuOpen;
            if (empty)
            {
                anyEmpty = true;
                var screen = WF.Screen.FromHandle(tb).Bounds;
                bool onScreen = cur.x >= screen.Left && cur.x < screen.Right && cur.y >= screen.Top && cur.y < screen.Bottom;
                bool atEdge = onScreen && cur.y >= screen.Bottom - 3;
                bool overBar = onScreen && Native.GetWindowRect(tb, out var r) &&
                               cur.x >= r.left - 6 && cur.x <= r.right + 6 && cur.y >= r.top - 10 && cur.y <= r.bottom + 6;
                bool peeking = PeekUntil.TryGetValue(tb, out var until) && now < until;
                // Rand berührt -> ausklappen; über der Leiste bleiben -> offen lassen
                if (atEdge || (peeking && overBar)) PeekUntil[tb] = until = now + HideDelay;
                show |= now < until;
            }
            SetVisible(tb, show);
        }

        if (anyEmpty) { if (!Timer.IsEnabled) Timer.Start(); }
        else Timer.Stop();
    }

    static void SetVisible(IntPtr tb, bool show)
    {
        bool visible = Native.IsWindowVisible(tb);
        if (show == visible) return;
        if (show)
        {
            Native.ShowWindow(tb, SW_SHOWNA);
            HiddenByUs.Remove(tb);
        }
        else
        {
            Native.ShowWindow(tb, SW_HIDE);
            HiddenByUs.Add(tb);
        }
    }

    /// <summary>Startmenü, Suche, Infobereich, Kalender usw. offen -> Taskleiste gehört dazu.</summary>
    static IntPtr _lastFg;
    static bool _lastNeeds;

    static bool ForegroundNeedsTaskbar()
    {
        var fg = Native.GetForegroundWindow();
        bool vis = fg != IntPtr.Zero && Native.IsWindowVisible(fg);
        if (fg == _lastFg && vis) return _lastNeeds; // nur bei Wechsel neu prüfen (spart Prozessabfragen)
        _lastFg = fg;
        return _lastNeeds = vis && Check(fg);
    }

    static bool Check(IntPtr fg)
    {
        if (TaskbarEngine.ForegroundKind() != "") return true;
        if (Native.IsIconic(fg)) return false;
        Native.GetWindowThreadProcessId(fg, out var pid);
        if (pid == Environment.ProcessId) return false;
        var cls = TaskbarEngine.ClassName(fg);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        // Flyouts der Taskleiste (Infobereich, Kalender, Schnelleinstellungen, Überlaufmenü)
        return cls is "Windows.UI.Core.CoreWindow" or "NotifyIconOverflowWindow"
            or "TopLevelWindowForOverflowXamlIsland" or "Xaml_WindowedPopupClass" or "#32768";
    }
}
