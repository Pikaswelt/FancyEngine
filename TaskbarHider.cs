using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>
/// Blendet die Taskleiste aus, solange man auf dem leeren Desktop ist. Fährt man mit der Maus an den
/// unteren Rand, klappt sie wieder aus. Sobald ein Fenster offen ist, bleibt sie ganz normal sichtbar.
/// Der Arbeitsbereich bleibt unverändert – Fenster springen dadurch nicht herum.
/// </summary>
public static class TaskbarHider
{
    const int SW_HIDE = 0, SW_SHOWNA = 8;
    static readonly TimeSpan HideDelay = TimeSpan.FromMilliseconds(250);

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
        foreach (var (tb, sl) in Slides.ToArray())
        {
            sl.Timer.Stop();
            if (Native.IsWindow(tb) && Native.GetWindowRect(tb, out var r))
                Native.SetWindowPos(tb, IntPtr.Zero, r.left, sl.Home, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
        Slides.Clear();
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

    // ---------- Weiches Ein-/Ausfahren statt abruptem Verschwinden ----------
    sealed class Slide
    {
        public DispatcherTimer Timer = null!;
        public DateTime Start;
        public TimeSpan Duration;
        public int From, To, Home;
        public bool Show;
    }

    static readonly Dictionary<IntPtr, Slide> Slides = new();

    static void SetVisible(IntPtr tb, bool show)
    {
        if (Slides.TryGetValue(tb, out var running))
        {
            if (running.Show == show) return;           // fährt schon in die richtige Richtung
            Begin(tb, show, running.Home, CurrentTop(tb));  // Richtung umkehren, ohne Sprung
            return;
        }

        bool visible = Native.IsWindowVisible(tb);
        if (show == visible) return;

        // Solange Sperrbildschirm oder Intro darüberliegen, sieht niemand die Bewegung -> sofort
        bool instant = Preview.Active || App.Current.IsCovered
            || !Native.GetWindowRect(tb, out var r) || !IsBottomBar(tb, r);
        if (instant)
        {
            if (show) { Native.ShowWindow(tb, SW_SHOWNA); HiddenByUs.Remove(tb); }
            else { Native.ShowWindow(tb, SW_HIDE); HiddenByUs.Add(tb); }
            return;
        }

        Native.GetWindowRect(tb, out r);
        int h = r.bottom - r.top;
        if (show)
        {
            // Liegt versteckt: unterhalb des Bildschirms einblenden und hochfahren
            int home = HomeTop.TryGetValue(tb, out var hy) ? hy : r.top;
            Native.SetWindowPos(tb, IntPtr.Zero, r.left, home + h, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            Native.ShowWindow(tb, SW_SHOWNA);
            HiddenByUs.Remove(tb);
            Begin(tb, true, home, home + h);
        }
        else
        {
            HomeTop[tb] = r.top;
            HiddenByUs.Add(tb);
            Begin(tb, false, r.top, r.top);
        }
    }

    static readonly Dictionary<IntPtr, int> HomeTop = new();

    static bool IsBottomBar(IntPtr tb, Native.RECT r)
    {
        var screen = WF.Screen.FromHandle(tb).Bounds;
        return r.bottom >= screen.Bottom - 2 && (r.right - r.left) > (r.bottom - r.top);
    }

    static int CurrentTop(IntPtr tb) => Native.GetWindowRect(tb, out var r) ? r.top : 0;

    static void Begin(IntPtr tb, bool show, int home, int fromTop)
    {
        if (Slides.TryGetValue(tb, out var old)) old.Timer.Stop();
        Native.GetWindowRect(tb, out var r);
        int h = r.bottom - r.top;
        var s = new Slide
        {
            Start = DateTime.UtcNow,
            Duration = TimeSpan.FromMilliseconds(show ? 240 : 170),
            From = fromTop, To = show ? home : home + h, Home = home, Show = show
        };
        s.Timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(8) };
        s.Timer.Tick += (_, _) => Step(tb, s);
        Slides[tb] = s;
        s.Timer.Start();
    }

    static void Step(IntPtr tb, Slide s)
    {
        if (!Native.IsWindow(tb)) { s.Timer.Stop(); Slides.Remove(tb); return; }
        double t = Math.Clamp((DateTime.UtcNow - s.Start) / s.Duration, 0, 1);
        double k = 1 - Math.Pow(1 - t, 3);   // sofort losfahren, am Ende sanft abbremsen
        int y = (int)Math.Round(s.From + (s.To - s.From) * k);
        Native.GetWindowRect(tb, out var r);
        Native.SetWindowPos(tb, IntPtr.Zero, r.left, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        if (t < 1) return;

        s.Timer.Stop();
        Slides.Remove(tb);
        if (!s.Show)
        {
            Native.ShowWindow(tb, SW_HIDE);
            Native.SetWindowPos(tb, IntPtr.Zero, r.left, s.Home, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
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
