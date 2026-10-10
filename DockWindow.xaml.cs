using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace NovaShell;

public sealed class DockEntry
{
    public DockEntry(DockItem item)
    {
        Item = item;
        Icon = IconLoader.Load(item.Path, 64);
    }
    public DockItem Item { get; }
    public string Name => Item.Name;
    public ImageSource? Icon { get; }
    public string Letter => Name.Length > 0 ? char.ToUpperInvariant(Name[0]).ToString() : "?";
    public Visibility LetterVisibility => Icon == null ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>
/// Dock am unteren Bildschirmrand. Registriert sich als AppBar, damit maximierte Fenster
/// es nicht verdecken, und versteckt sich automatisch bei Vollbild-Apps (Spiele, Videos).
/// </summary>
public partial class DockWindow : Window
{
    const double BarHeight = 78; // DIP
    uint _cbMsg;
    bool _registered, _positioning;
    readonly DispatcherTimer _clock = new();

    public bool FullscreenAppActive { get; private set; }

    public DockWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            Native.AddExStyle(this, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            HwndSource.FromHwnd(Native.Handle(this))!.AddHook(WndProc);
            RegisterBar();
        };
        Closing += (_, _) => UnregisterBar();
        _clock.Tick += (_, _) => UpdateClock();
        UpdateClock();
        Refresh();
    }

    public void Refresh() => Items.ItemsSource = Config.Current.DockItems.Select(i => new DockEntry(i)).ToList();

    void UpdateClock()
    {
        var now = DateTime.Now;
        TimeText.Text = now.ToString("HH:mm");
        DateText.Text = now.ToString("ddd, dd.MM.");
        _clock.Interval = TimeSpan.FromSeconds(60 - now.Second) + TimeSpan.FromMilliseconds(50);
        _clock.Start();
    }

    void Launcher_Click(object sender, RoutedEventArgs e) => App.Current.ToggleLauncher();

    void Item_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is DockEntry d) Launch.Start(d.Item.Path, d.Item.Args);
    }

    void Unpin_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is DockEntry d) App.Current.UnpinFromDock(d.Item);
    }

    // ---------- AppBar ----------
    Native.APPBARDATA NewData() => new()
    {
        cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.APPBARDATA>(),
        hWnd = Native.Handle(this),
        uCallbackMessage = _cbMsg
    };

    void RegisterBar()
    {
        _cbMsg = Native.RegisterWindowMessage("NovaShell.AppBar");
        var abd = NewData();
        Native.SHAppBarMessage(Native.ABM_NEW, ref abd);
        _registered = true;
        SetBarPos();
    }

    public void UnregisterBar()
    {
        if (!_registered) return;
        _registered = false;
        var abd = NewData();
        Native.SHAppBarMessage(Native.ABM_REMOVE, ref abd);
    }

    void SetBarPos()
    {
        if (!_registered || _positioning) return;
        _positioning = true;
        try
        {
            var scr = WF.Screen.PrimaryScreen!.Bounds;
            int h = (int)Math.Ceiling(BarHeight * VisualTreeHelper.GetDpi(this).DpiScaleY);
            var abd = NewData();
            abd.uEdge = Native.ABE_BOTTOM;
            abd.rc = new Native.RECT { left = scr.Left, right = scr.Right, top = scr.Bottom - h, bottom = scr.Bottom };
            Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref abd); // Windows schiebt uns über die Taskleiste
            abd.rc.top = abd.rc.bottom - h;
            Native.SHAppBarMessage(Native.ABM_SETPOS, ref abd);
            Native.SetWindowPos(abd.hWnd, IntPtr.Zero, abd.rc.left, abd.rc.top, abd.rc.right - abd.rc.left, h,
                Native.SWP_NOACTIVATE | Native.SWP_NOZORDER);
        }
        finally { _positioning = false; }
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!_registered) return IntPtr.Zero;

        if (msg == _cbMsg)
        {
            switch ((int)wParam)
            {
                case Native.ABN_POSCHANGED:
                    SetBarPos();
                    break;
                case Native.ABN_FULLSCREENAPP:
                    FullscreenAppActive = lParam != IntPtr.Zero;
                    Topmost = !FullscreenAppActive;
                    if (FullscreenAppActive)
                        Native.SetWindowPos(hwnd, Native.HWND_BOTTOM, 0, 0, 0, 0,
                            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                    break;
            }
        }
        else if (msg == Native.WM_ACTIVATE)
        {
            var abd = NewData();
            Native.SHAppBarMessage(Native.ABM_ACTIVATE, ref abd);
        }
        else if (msg == Native.WM_WINDOWPOSCHANGED && !_positioning)
        {
            var abd = NewData();
            Native.SHAppBarMessage(Native.ABM_WINDOWPOSCHANGED, ref abd);
        }
        else if (msg is Native.WM_DISPLAYCHANGE or Native.WM_DPICHANGED)
        {
            Dispatcher.BeginInvoke(SetBarPos, DispatcherPriority.Background);
        }
        return IntPtr.Zero;
    }
}
