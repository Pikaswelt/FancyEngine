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
/// Hält die Widget-Fenster direkt über dem Desktop-Hintergrund und unter allen anderen Fenstern.
/// Rein ereignisgesteuert (WinEvents) – kein Polling.
/// </summary>
internal static class DesktopLayer
{
    static readonly List<Window> Attached = new();
    static readonly List<IntPtr> Hooks = new();
    static Native.WinEventProc? _proc;
    static DispatcherTimer? _debounce;
    static DispatcherTimer? _fastRestack;
    internal static bool Restacking { get; private set; }

    /// <summary>Verhindert, dass Windows beim Anklicken das Video-Wallpaper oder Widgets aus der Z-Reihenfolge reißt.</summary>
    public static void LockZOrder(Window w, bool noActivate)
    {
        if (System.Windows.Interop.HwndSource.FromVisual(w) is not System.Windows.Interop.HwndSource src) return;
        src.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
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

    /// <summary>Fenster wurden geöffnet, verschoben, minimiert oder gewechselt.</summary>
    public static event Action? WindowsChanged;

    /// <param name="bottom">true = ganz unten in unserer Ebene (Video-Hintergrund unter den Widgets)</param>
    public static void Attach(Window w, bool bottom = false, bool embed = true)
    {
        if (Embedded.ContainsKey(w)) return;
        if (embed && Embed(w, bottom))
        {
            EnsureHooks();
            return;
        }
        if (!Attached.Contains(w))
        {
            if (bottom) Attached.Insert(0, w);
            else Attached.Add(w);
            // WPF zeigt das Fenster erst nach Loaded an und schiebt es dabei nach oben -> danach neu einreihen
            w.ContentRendered += (_, _) => Restack();
            w.IsVisibleChanged += (_, _) => w.Dispatcher.BeginInvoke(Restack, DispatcherPriority.Background);
        }
        EnsureHooks();
        Restack();
    }

    public static void Detach(Window w)
    {
        Attached.Remove(w);
        Embedded.Remove(w);
    }

    // =====================================================================
    //  Fest im Desktop verankern
    //  Windows 11 24H2+: Progman enthält Symbole (SHELLDLL_DefView) und Hintergrund (WorkerW) als Kindfenster.
    //  Unsere Widgets werden echte Kindfenster von Progman – genau wie die Desktopsymbole selbst:
    //  nie über anderen Fenstern, kein Nachsortieren, Win+D zeigt sie sofort, kein Overlay.
    // =====================================================================
    static readonly Dictionary<Window, bool> Embedded = new(); // Fenster -> ganz unten (Video)

    /// <summary>Hängen die Widgets gerade direkt im Windows-Desktop?</summary>
    public static bool IsEmbedded => Embedded.Count > 0 || (CanEmbed && EmbedHost() != IntPtr.Zero);

    /// <summary>
    /// Nur auf Windows 11 24H2+ (neuer Desktop-Aufbau) und wenn der Bildschirm bei 0,0 beginnt –
    /// dann sind Bildschirm- und Desktop-Koordinaten identisch.
    /// </summary>
    public static bool CanEmbed =>
        Config.Current.EmbedInDesktop &&
        Environment.OSVersion.Version.Build >= 26100 &&
        SystemParameters.VirtualScreenLeft == 0 && SystemParameters.VirtualScreenTop == 0;

    static IntPtr EmbedHost()
    {
        var p = Native.FindWindow("Progman", null);
        if (p == IntPtr.Zero || Native.FindWindowEx(p, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero) return IntPtr.Zero;
        return p;
    }

    static bool Embed(Window w, bool bottom)
    {
        if (!CanEmbed) return false;
        var host = EmbedHost();
        if (host == IntPtr.Zero) return false;
        var h = Native.Handle(w);

        if (!w.AllowsTransparency)
        {
            // Progman zeichnet seit 24H2 per DirectComposition: Kindfenster müssen "layered" sein, sonst bleiben sie unsichtbar.
            // Muss VOR WS_CHILD passieren – einem Kindfenster lässt Windows den Stil nachträglich nicht mehr setzen.
            Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE) | Native.WS_EX_LAYERED);
            Native.SetLayeredWindowAttributes(h, 0, 255, 0x2 /* LWA_ALPHA */);
        }
        int style = Native.GetWindowLong(h, Native.GWL_STYLE);
        Native.SetWindowLong(h, Native.GWL_STYLE, (style & ~Native.WS_POPUP) | Native.WS_CHILD);
        if (Native.SetParent(h, host) == IntPtr.Zero)
        {
            Native.SetWindowLong(h, Native.GWL_STYLE, style);
            return false;
        }
        DetachInput(host);
        Embedded[w] = bottom;
        w.IsVisibleChanged += (_, _) => w.Dispatcher.BeginInvoke(FixEmbeddedOrder, DispatcherPriority.Background);
        w.ContentRendered += (_, _) => FixEmbeddedOrder();
        FixEmbeddedOrder();
        return true;
    }

    /// <summary>
    /// Ein Kindfenster in einem fremden Prozess koppelt Windows automatisch an dessen Eingabe-Warteschlange:
    /// dann wartet Explorer (Taskleiste, Startmenü, Desktop) bei jeder Arbeit unserer Oberfläche mit -> alles ruckelt.
    /// Die Kopplung wieder lösen.
    /// </summary>
    public static void DetachInput(IntPtr host)
    {
        uint explorerThread = Native.GetWindowThreadProcessId(host, out _);
        if (explorerThread != 0) Native.AttachThreadInput(Native.GetCurrentThreadId(), explorerThread, false);
    }

    /// <summary>
    /// Ist der Windows-Desktop (Progman mit den Symbolen) schon da? Direkt nach der Anmeldung startet FancyEngine
    /// vor Explorer – dann gibt es noch nichts zum Einhängen.
    /// </summary>
    public static bool HostReady => EmbedHost() != IntPtr.Zero;

    /// <summary>Progman, falls Einbetten möglich ist (sonst 0).</summary>
    public static IntPtr EmbedHostHandle() => CanEmbed ? EmbedHost() : IntPtr.Zero;

    /// <summary>Fremde Kindfenster (z. B. das Video), die direkt unter den Desktopsymbolen bleiben sollen.</summary>
    static readonly List<IntPtr> BottomHandles = new();
    public static void KeepBelowIcons(IntPtr h) { if (!BottomHandles.Contains(h)) BottomHandles.Add(h); EnsureHooks(); FixEmbeddedOrder(); }
    public static void ForgetBelowIcons(IntPtr h) => BottomHandles.Remove(h);

    /// <summary>Widgets über den Desktopsymbolen, Video-Hintergrund darunter (über dem Windows-Hintergrund).</summary>
    static void FixEmbeddedOrder()
    {
        if (Embedded.Count == 0 && BottomHandles.Count == 0) return;
        var host = EmbedHost();
        if (host == IntPtr.Zero) return;
        var defView = Native.FindWindowEx(host, IntPtr.Zero, "SHELLDLL_DefView", null);

        // Was liegt gerade über den Symbolen?
        var above = new HashSet<IntPtr>();
        for (var h = Native.GetWindow(defView, Native.GW_HWNDPREV); h != IntPtr.Zero; h = Native.GetWindow(h, Native.GW_HWNDPREV))
            above.Add(h);

        const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
        foreach (var h in BottomHandles.ToList())
        {
            if (!Native.IsWindow(h)) { BottomHandles.Remove(h); continue; }
            if (above.Contains(h) || Native.GetWindow(defView, 2 /* GW_HWNDNEXT */) != h)
                Native.SetWindowPos(h, defView, 0, 0, 0, 0, flags);
        }
        foreach (var (w, bottom) in Embedded)
        {
            var h = Native.Handle(w);
            if (bottom)
            {
                if (above.Contains(h) || Native.GetWindow(defView, 2 /* GW_HWNDNEXT */) != h)
                    Native.SetWindowPos(h, defView, 0, 0, 0, 0, flags); // direkt unter die Symbole
            }
            else if (!above.Contains(h))
                Native.SetWindowPos(h, IntPtr.Zero /* HWND_TOP */, 0, 0, 0, 0, flags);
        }
    }

    public static void EnsureHooks()
    {
        if (_proc != null) return;
        _proc = OnEvent;
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Restack(); FixEmbeddedOrder(); UpdateCovered(); WindowsChanged?.Invoke(); };
        const uint flags = Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS;
        foreach (var (min, max) in new[]
                 {
                     (Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND),
                     (Native.EVENT_SYSTEM_MOVESIZEEND, Native.EVENT_SYSTEM_MOVESIZEEND),
                     (Native.EVENT_SYSTEM_MINIMIZESTART, Native.EVENT_SYSTEM_MINIMIZEEND),
                     (Native.EVENT_OBJECT_LOCATIONCHANGE, Native.EVENT_OBJECT_LOCATIONCHANGE),
                     (0x8001u, 0x8001u), // EVENT_OBJECT_DESTROY: Fenster geschlossen
                     (0x8003u, 0x8003u), // EVENT_OBJECT_HIDE
                 })
            Hooks.Add(Native.SetWinEventHook(min, max, IntPtr.Zero, _proc, 0, 0, flags));
        UpdateCovered();
    }

    static void OnEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return; // nur ganze Fenster
        if (evt == Native.EVENT_OBJECT_LOCATIONCHANGE && (!Native.IsWindowVisible(hwnd) ||
            (Native.GetWindow(hwnd, 4 /* GW_OWNER */) == IntPtr.Zero && GetParent(hwnd) != IntPtr.Zero))) return; // unsichtbare / Kind-Fenster ignorieren
        if (evt == Native.EVENT_SYSTEM_FOREGROUND)
        {
            Restack(); // sofort, z. B. bei Win+D oder Klick auf den Desktop
            WindowsChanged?.Invoke(); // Taskleiste ohne Verzögerung (Startmenü auf/zu)
            if (ClassName(hwnd) is "Progman" or "WorkerW")
            {
                // Explorer zieht Progman/WorkerW manchmal einen Frame später nach -> kurz danach nochmals prüfen
                _fastRestack ??= new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(25) };
                _fastRestack.Tick -= OnFastRestack;
                _fastRestack.Tick += OnFastRestack;
                _fastRestack.Stop();
                _fastRestack.Start();
            }
        }
        _debounce!.Stop();
        _debounce.Start();
    }

    static void OnFastRestack(object? sender, EventArgs e)
    {
        _fastRestack?.Stop();
        Restack();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr hWnd);

    public static void Restack()
    {
        if (Attached.Count == 0) return;
        var mine = new HashSet<IntPtr>(Attached.Select(Native.Handle));
        var host = DesktopHost();
        IntPtr after = host == IntPtr.Zero ? Native.HWND_BOTTOM : Native.GetWindow(host, Native.GW_HWNDPREV);
        while (after != IntPtr.Zero && (mine.Contains(after) || !Native.IsWindowVisible(after) || ClassName(after) is "Progman" or "WorkerW"))
            after = Native.GetWindow(after, Native.GW_HWNDPREV);
        if (after != IntPtr.Zero && after != Native.HWND_BOTTOM &&
            (Native.GetWindowLong(after, Native.GWL_EXSTYLE) & 0x8 /* WS_EX_TOPMOST */) != 0)
            after = IntPtr.Zero; // nie hinter ein "immer oben"-Fenster hängen
        // Reihenfolge: das zuerst gesetzte Fenster landet ganz unten (Video-Hintergrund zuerst)
        if (host != IntPtr.Zero && InOrder(host)) return; // nichts zu tun -> kein Flackern
        // von oben nach unten einreihen: oberstes Widget direkt unter "after", jedes weitere darunter,
        // der Video-Hintergrund (Attached[0]) landet ganz unten direkt über dem Desktop
        const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
        IntPtr prev = after == IntPtr.Zero ? IntPtr.Zero /* HWND_TOP */ : after;
        Restacking = true;
        try
        {
            for (int i = Attached.Count - 1; i >= 0; i--)
            {
                var h = Native.Handle(Attached[i]);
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
            do h = Native.GetWindow(h, Native.GW_HWNDPREV);
            while (h != IntPtr.Zero && !Native.IsWindowVisible(h) && h != Native.Handle(w));
            if (h != Native.Handle(w)) return false;
        }
        return true;
    }

    /// <summary>Das Fenster, das die Desktop-Symbole enthält (Progman oder WorkerW).</summary>
    static IntPtr _host;

    static IntPtr DesktopHost()
    {
        // gemerkt, solange es noch die Symbole enthält (bei jedem Fensterwechsel alle Fenster zu durchsuchen wäre teuer)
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

    static void UpdateCovered()
    {
        if (_hideIcons) EnsureIconState(); // z. B. nach einem Explorer-Neustart wieder ausblenden
        bool c = ComputeCovered();
        if (c == Covered) return;
        Covered = c;
        CoveredChanged?.Invoke(c);
    }

    static bool ComputeCovered()
    {
        var wa = WF.Screen.PrimaryScreen!.WorkingArea;
        var host = DesktopHost();
        uint me = (uint)Environment.ProcessId;
        bool covered = false;
        Native.EnumWindows((h, _) =>
        {
            if (h == host) return false; // alles darunter ist sowieso unsichtbar
            if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
            Native.GetWindowThreadProcessId(h, out var pid);
            if (pid == me) return true;
            if (Native.DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            if ((Native.GetWindowLong(h, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0) return true;
            if (!Native.GetWindowRect(h, out var r)) return true;
            if (r.left <= wa.Left + 8 && r.top <= wa.Top + 8 && r.right >= wa.Right - 8 && r.bottom >= wa.Bottom - 8)
            {
                var cls = ClassName(h);
                if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd") return true;
                covered = true;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return covered;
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

    static readonly StringBuilder _clsBuf = new(64);
    static string ClassName(IntPtr h)
    {
        _clsBuf.Clear();
        Native.GetClassName(h, _clsBuf, _clsBuf.Capacity);
        return _clsBuf.ToString();
    }

    public static void Shutdown()
    {
        foreach (var h in Hooks) if (h != IntPtr.Zero) Native.UnhookWinEvent(h);
        Hooks.Clear();
    }
}

/// <summary>Basis für alle Desktop-Widgets: transparent, nicht aktivierbar, verschiebbar im Bearbeiten-Modus.</summary>
public abstract class WidgetWindow : Window
{
    readonly ScaleTransform _scale = new();
    public string Key { get; }
    protected WidgetConfig Cfg => Config.Current.Widget(Key);

    /// <summary>FancyEngine schließt das Widget selbst (nicht Explorer).</summary>
    public bool ClosingByApp { get; set; }

    public void CloseByApp()
    {
        ClosingByApp = true;
        Close();
    }

    protected WidgetWindow(string key)
    {
        Key = key;
        Title = "FancyEngine " + key;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowActivated = false;
        Left = Top = -32000; // erst nach dem Messen an die richtige Stelle

        SourceInitialized += (_, _) =>
        {
            Native.AddExStyle(this, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            Native.ClearOwner(this);
            DesktopLayer.LockZOrder(this, noActivate: false);
            DesktopLayer.Attach(this);
        };
        Loaded += (_, _) => { ApplyConfig(); DesktopLayer.Restack(); };
        Closed += (_, _) =>
        {
            DesktopLayer.Detach(this);
            // Explorer neu gestartet -> der Desktop hat unser Kindfenster mitgenommen -> neu anlegen
            if (!ClosingByApp && !App.Exiting) App.Current.WidgetLost(this);
        };
        SizeChanged += (_, _) => { if (Cfg.X == null) MoveToDefault(); };
        PreviewMouseLeftButtonDown += OnEditDrag;
    }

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
        body.LayoutTransform = _scale;
        _grip.MouseLeftButtonDown += GripDown;
        _grip.MouseMove += GripMove;
        _grip.MouseLeftButtonUp += GripUp;
        Content = new Grid { Children = { _editFrame, body, _grip } };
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

    /// <summary>Hält die aktuelle Position fest, bevor skaliert wird – sonst springt SizeChanged zurück auf DefaultPosition.</summary>
    void PinCurrentPosition()
    {
        if (Cfg.X != null && Cfg.Y != null) return;
        var (x, y) = ReadCurrentPosition();
        if (IsPositionOnScreen(x, y)) { Cfg.X = x; Cfg.Y = y; }
    }

    void SetScale(double s, bool save)
    {
        Cfg.Scale = Math.Round(Math.Clamp(s, 0.3, 3), 3);
        _scale.ScaleX = _scale.ScaleY = Cfg.Scale;
        if (save) Config.Save();
    }

    bool IsPositionOnScreen(double x, double y)
    {
        var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        // Sichtbarer Bereich inkl. Schatten-Rand (darf bis zu ~50 px über die Bildschirmkante ragen, damit Widgets bündig anliegen können)
        double w = ActualWidth > 20 ? ActualWidth : 120;
        double h = ActualHeight > 20 ? ActualHeight : 120;
        var box = new Rect(x + 8, y + 8, Math.Max(24, w - 16), Math.Max(24, h - 16));
        return box.IntersectsWith(vs);
    }

    (double X, double Y) ReadCurrentPosition()
    {
        // Im normalen Fenstermodus liefert WPF exakt die logischen DIP-Koordinaten, die ApplyConfig() 1:1 wieder setzt
        if (!DesktopLayer.IsEmbedded)
            return (Math.Round(Left), Math.Round(Top));

        // Bei eingebetteten Fenstern meldet WPF teilweise Unsinn -> echte Bildschirmposition aus Win32 lesen
        if (Native.GetWindowRect(Native.Handle(this), out var r))
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            return (Math.Round(r.left / dpi.DpiScaleX), Math.Round(r.top / dpi.DpiScaleY));
        }
        return (Math.Round(Left), Math.Round(Top));
    }

    /// <summary>Einstellungen neu anwenden (Größe, Deckkraft, Position, Inhalte).</summary>
    public virtual void ApplyConfig()
    {
        var c = Cfg;
        _scale.ScaleX = _scale.ScaleY = Math.Clamp(c.Scale, 0.3, 3);
        Opacity = Math.Clamp(c.Opacity, 0.1, 1);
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
        if (!IsLoaded || ActualWidth <= 0) return;
        var p = DefaultPosition(SystemParameters.WorkArea, new Size(ActualWidth, ActualHeight));
        Left = Math.Round(p.X);
        Top = Math.Round(p.Y);
    }

    public void UpdateEditVisual()
    {
        bool edit = App.Current.EditMode;
        var a = Theme.Accent;
        // Overlay statt Window.BorderThickness: ändert die Fenstergröße um exakt 0 px -> kein Verschieben beim Beenden!
        _editFrame.BorderBrush = edit ? new SolidColorBrush(a) : null;
        _editFrame.Background = edit ? new SolidColorBrush(Color.FromArgb(0x26, a.R, a.G, a.B)) : Brushes.Transparent;
        _editFrame.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        Cursor = edit ? Cursors.SizeAll : null;
        _grip.Background = new SolidColorBrush(a);
        _grip.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnEditDrag(object sender, MouseButtonEventArgs e)
    {
        if (!App.Current.EditMode || _grip.IsMouseOver) return;
        e.Handled = true;
        try { DragMove(); } catch { }
        var (x, y) = ReadCurrentPosition();
        if (!IsPositionOnScreen(x, y)) return; // nie eine komplett unsichtbare Position speichern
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
            // Windows 11 meldet sich in der Registry noch als "Windows 10"
            if (Environment.OSVersion.Version.Build >= 22000) name = name.Replace("Windows 10", "Windows 11");
            _os = name;
            _osVersion = k?.GetValue("DisplayVersion") as string ?? "";
        }
        catch { }
    }
}
