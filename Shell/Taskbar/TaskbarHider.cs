using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Media;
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
    const uint SlideFlags = Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_NOSENDCHANGING;
    const uint RestoreFlags = Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
    static readonly TimeSpan HideDelay = TimeSpan.FromMilliseconds(180);

    // Schnelle Rand-Erkennung (16 ms mit Input-Priorität -> kein spürbares Delay beim Berühren des Rands)
    static readonly DispatcherTimer Timer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
    static readonly Dictionary<IntPtr, bool> EmptyDesktop = new();
    static readonly Dictionary<IntPtr, DateTime> PeekUntil = new();
    static readonly HashSet<IntPtr> HiddenByUs = new();
    static readonly object StateLock = new();
    static Native.POINT _lastCursor;
    static bool _running, _renderingHooked, _processExitHooked;

    public static void Apply()
    {
        if ((Config.Current.TaskbarHideOnDesktop || Config.Current.TaskbarCompletelyHidden) && !Preview.Active)
        {
            if (!_running)
            {
                _running = true;
                Timer.Tick -= OnTimerTick;
                Timer.Tick += OnTimerTick;
                DesktopLayer.WindowsChanged += Refresh;
                if (!_processExitHooked)
                {
                    _processExitHooked = true;
                    AppDomain.CurrentDomain.ProcessExit += (_, _) => ShowAll();
                }
            }
            DesktopLayer.EnsureHooks();
            Refresh();
        }
        else Stop();
    }

    static void OnTimerTick(object? sender, EventArgs e) => Tick();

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
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess())
            StopRendering();

        KeyValuePair<IntPtr, Slide>[] slides;
        IntPtr[] hidden;
        lock (StateLock)
        {
            slides = Slides.ToArray();
            Slides.Clear();
            hidden = HiddenByUs.ToArray();
            HiddenByUs.Clear();
        }

        foreach (var (tb, sl) in slides)
        {
            if (Native.IsWindow(tb) && Native.GetWindowRect(tb, out var r))
                Native.SetWindowPos(tb, IntPtr.Zero, r.left, sl.Home, 0, 0, RestoreFlags);
        }
        foreach (var tb in hidden)
        {
            if (!Native.IsWindow(tb)) continue;
            if (HomeTop.TryGetValue(tb, out var home) && Native.GetWindowRect(tb, out var r))
                Native.SetWindowPos(tb, IntPtr.Zero, r.left, home, 0, 0, RestoreFlags);
            Native.ShowWindow(tb, SW_SHOWNA);
        }
    }

    /// <summary>Nach Fensterereignissen: auf welchem Bildschirm ist gerade kein Fenster offen?</summary>
    static void Refresh()
    {
        if (!_running) return;
        EmptyDesktop.Clear();
        var active = new HashSet<IntPtr>();
        foreach (var tb in TaskbarEngine.Taskbars())
        {
            active.Add(tb);
            EmptyDesktop[tb] = !TaskbarEngine.WindowsOnMonitor(tb).visible;
        }
        foreach (var stale in HomeTop.Keys.Where(k => !active.Contains(k)).ToArray()) HomeTop.Remove(stale);
        foreach (var stale in PeekUntil.Keys.Where(k => !active.Contains(k)).ToArray()) PeekUntil.Remove(stale);
        Tick();
    }

    static void Tick()
    {
        if (!_running) return;

        // Modus: Taskleiste dauerhaft komplett ausblenden (fährt auch am unteren Rand nicht wieder auf)
        if (Config.Current.TaskbarCompletelyHidden)
        {
            foreach (var tb in TaskbarEngine.Taskbars())
            {
                if (!Native.IsWindow(tb)) continue;
                if (Native.IsWindowVisible(tb))
                {
                    if (Native.GetWindowRect(tb, out var r)) HomeTop[tb] = r.top;
                    Native.ShowWindow(tb, SW_HIDE);
                }
                HiddenByUs.Add(tb);
            }
            if (Timer.Interval != TimeSpan.FromMilliseconds(300))
                Timer.Interval = TimeSpan.FromMilliseconds(300);
            if (!Timer.IsEnabled) Timer.Start();
            return;
        }

        bool near = false;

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
                near |= onScreen && cur.y >= screen.Bottom - 100;
                bool atEdge = onScreen && cur.y >= screen.Bottom - 4;
                int barTop = HomeTop.TryGetValue(tb, out var ht) ? ht : (Native.GetWindowRect(tb, out var rr) ? rr.top : screen.Bottom - 48);
                bool overBar = onScreen && cur.y >= barTop - 8;
                bool peeking = PeekUntil.TryGetValue(tb, out var until) && now < until;
                // Rand berührt -> sofort ausklappen; über der Leiste bleiben -> offen lassen
                if (atEdge || (peeking && overBar)) PeekUntil[tb] = until = now + HideDelay;
                show |= now < until;
            }
            SetVisible(tb, show);
        }

        var interval = PerformanceManager.EdgeInterval(near, cur.x != _lastCursor.x || cur.y != _lastCursor.y);
        _lastCursor = cur;
        if (Timer.Interval != interval) Timer.Interval = interval;
        if (anyEmpty) { if (!Timer.IsEnabled) Timer.Start(); }
        else Timer.Stop();
    }

    // ---------- VSync-synchronisiertes, butterweiches Ein-/Ausfahren (60–240 Hz) ----------
    sealed class Slide
    {
        public long StartTicks;
        public double DurationMs;
        public int Left, From, To, Home, Height, LastY;
        public bool Show;
    }

    static readonly Dictionary<IntPtr, Slide> Slides = new();
    static readonly Dictionary<IntPtr, int> HomeTop = new();

    static void SetVisible(IntPtr tb, bool show)
    {
        if (Slides.TryGetValue(tb, out var running))
        {
            if (running.Show == show) return; // fährt schon in die richtige Richtung
            Begin(tb, show, running.Left, running.Home, running.Height, running.LastY); // nahtlos umkehren
            return;
        }

        bool hidden = HiddenByUs.Contains(tb) || !Native.IsWindowVisible(tb);
        if (show != hidden) return;

        // Solange Sperrbildschirm oder Intro darüberliegen, sieht niemand die Bewegung -> sofort
        bool hasRect = Native.GetWindowRect(tb, out var r);
        bool instant = Preview.Active || App.Current.IsCovered
            || !hasRect || (!hidden && !IsBottomBar(tb, r));
        if (instant)
        {
            if (show)
            {
                if (HomeTop.TryGetValue(tb, out var home) && Native.GetWindowRect(tb, out var rr))
                    Native.SetWindowPos(tb, IntPtr.Zero, rr.left, home, 0, 0, RestoreFlags);
                Native.ShowWindow(tb, SW_SHOWNA);
                HiddenByUs.Remove(tb);
            }
            else
            {
                if (Native.GetWindowRect(tb, out var rr)) HomeTop[tb] = rr.top;
                Native.ShowWindow(tb, SW_HIDE);
                HiddenByUs.Add(tb);
            }
            return;
        }

        int h = Math.Max(32, r.bottom - r.top);
        if (show)
        {
            int home = HomeTop.TryGetValue(tb, out var hy) ? hy : (WF.Screen.FromHandle(tb).Bounds.Bottom - h);
            int offscreen = home + h + 2;
            // Erst unterhalb des Bildschirms positionieren (mit SWP_NOSENDCHANGING gegen Explorer-Snap), dann einblenden
            Native.SetWindowPos(tb, IntPtr.Zero, r.left, offscreen, 0, 0, SlideFlags);
            Native.ShowWindow(tb, SW_SHOWNA);
            HiddenByUs.Remove(tb);
            Begin(tb, true, r.left, home, h, offscreen);
        }
        else
        {
            HomeTop[tb] = r.top;
            HiddenByUs.Add(tb);
            Begin(tb, false, r.left, r.top, h, r.top);
        }
    }

    static bool IsBottomBar(IntPtr tb, Native.RECT r)
    {
        var screen = WF.Screen.FromHandle(tb).Bounds;
        return r.bottom >= screen.Bottom - 4 && (r.right - r.left) > (r.bottom - r.top);
    }

    static void Begin(IntPtr tb, bool show, int left, int home, int height, int fromTop)
    {
        int to = show ? home : home + height + 2;
        double fullDist = Math.Max(1, height + 2);
        double distRatio = Math.Clamp(Math.Abs(to - fromTop) / fullDist, 0.25, 1.0);
        double baseMs = show ? 220.0 : 190.0;

        Slides[tb] = new Slide
        {
            StartTicks = Stopwatch.GetTimestamp(),
            DurationMs = baseMs * distRatio,
            Left = left,
            From = fromTop,
            To = to,
            Home = home,
            Height = height,
            LastY = fromTop,
            Show = show
        };
        EnsureRendering();
    }

    static void EnsureRendering()
    {
        if (_renderingHooked) return;
        _renderingHooked = true;
        AnimationEngine.Frame += OnRenderFrame;
    }

    static void StopRendering()
    {
        if (!_renderingHooked) return;
        _renderingHooked = false;
        AnimationEngine.Frame -= OnRenderFrame;
    }

    static void OnRenderFrame(object? sender, EventArgs e)
    {
        if (Slides.Count == 0) { StopRendering(); return; }

        long now = Stopwatch.GetTimestamp();
        double tickToMs = 1000.0 / Stopwatch.Frequency;

        foreach (var (tb, s) in Slides.ToArray())
        {
            if (!Native.IsWindow(tb)) { Slides.Remove(tb); continue; }

            double elapsedMs = (now - s.StartTicks) * tickToMs;
            double t = Math.Clamp(elapsedMs / s.DurationMs, 0, 1);
            // Quartic Ease-Out: startet ohne Verzögerung und bremst extrem weich ab
            double ease = 1 - Math.Pow(1 - t, 4);
            int y = (int)Math.Round(s.From + (s.To - s.From) * ease);

            if (y != s.LastY)
            {
                s.LastY = y;
                Native.SetWindowPos(tb, IntPtr.Zero, s.Left, y, 0, 0, SlideFlags);
            }

            if (t >= 1)
            {
                Slides.Remove(tb);
                if (s.Show)
                {
                    // Final sauber auf Home-Position einrasten
                    Native.SetWindowPos(tb, IntPtr.Zero, s.Left, s.Home, 0, 0, RestoreFlags);
                }
                else
                {
                    Native.ShowWindow(tb, SW_HIDE);
                    Native.SetWindowPos(tb, IntPtr.Zero, s.Left, s.Home, 0, 0, SlideFlags);
                }
            }
        }

        if (Slides.Count == 0) StopRendering();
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
