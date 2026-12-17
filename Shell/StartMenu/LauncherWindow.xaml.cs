using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace FancyEngine;

/// <summary>
/// 100 % konfigurierbares Custom-Startmenü (Windows-Taste, Extra-Menü-Taste oder Strg+Alt+Leertaste):
/// 6 Layout-Modi (Vollbild, Windows-Größe, Win11-Mitte, Klassisch-Links, Seitenleiste, Spotlight), eigene Farben/Bilder/Acryl,
/// Live-Rechner, Websuche, Befehle, Schnellzugriff-Orte, CPU/RAM-Monitor, eigene angeheftete Apps &amp; Mitteilungen.
/// </summary>
public partial class LauncherWindow : Window
{
    static readonly Regex MathExprRx = new(@"^[\d\s\+\-\*\/\(\)\.,%]+$", RegexOptions.Compiled);

    List<AppEntry> _all = new();
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    bool _syncingDnd, _loadingApps;
    bool _suppressSearchChanged;
    long _cpuIdle, _cpuTotal;
    long _openingGuardUntil;
    IntPtr _foregroundAtOpen;
    Action? _smartAction;
    string? _loadedBgMedia;
    readonly PopupPresentation _presentation;
    IntPtr _raisedTaskbar, _fullscreenWindow;
    internal bool IsOpen => _presentation.IsOpen;
    int _openSeq;
    bool _customizationDirty = true;
    Rect _lastWorkArea;
    bool _editMode;
    bool _suppressDeactivateClose;
    readonly DispatcherTimer _powerHideTimer = new() { Interval = TimeSpan.FromMilliseconds(240) };
    bool _bgIsVideo;
    bool _bgVideoOpened;
    bool _videoPlaying;
    bool _usingWebBgVideo;
    WebVideoBackdropWindow? _webBgBackdrop;
    readonly DispatcherTimer _bgVideoWatchdog = new() { Interval = TimeSpan.FromMilliseconds(1300) };
    string? _lastAccentKey;
    string? _pinnedCacheKey;
    List<AppEntry>? _pinnedCache;
    string? _placesCacheKey;
    string? _appliedListLayoutKey;
    (double W, double H, double R) _lastClipKey;
    bool _prewarmed;
    System.Drawing.Rectangle _lastBounds;
    double _menuInnerRadius;

    static readonly System.Windows.Media.Effects.DropShadowEffect ReadableShadow = CreateReadableShadow();
    static System.Windows.Media.Effects.DropShadowEffect CreateReadableShadow()
    {
        var fx = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 10,
            ShadowDepth = 1.5,
            Opacity = 0.85,
            Color = Colors.Black,
            RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance
        };
        fx.Freeze();
        return fx;
    }

    // Frei verschiebbares Startmenü per Drag & Drop
    bool _dragCandidate;
    bool _draggingMenu;
    Point _dragStartScreen;
    double _dragOriginX, _dragOriginY;

    public LauncherWindow()
    {
        InitializeComponent();
        _presentation = new PopupPresentation(this);
        Closed += (_, _) => RestoreTaskbar();
        var name = Environment.UserName;
        UserText.Text = name;
        PcText.Text = Environment.MachineName;
        AvatarText.Text = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?";

        Notes.ItemsSource = NotificationCenter.Items;
        NotificationCenter.Items.CollectionChanged += OnNotesChanged;
        NotificationCenter.StatusChanged += UpdateNotesState;

        CustomBgVideo.MediaOpened += (_, _) =>
        {
            if (_usingWebBgVideo) return;
            bool firstOpen = !_bgVideoOpened;
            _bgVideoOpened = true;
            _bgVideoWatchdog.Stop();
            if (CustomBgVideo.NaturalVideoWidth > 0)
            {
                if (firstOpen && IsOpen)
                {
                    CustomBgVideo.Opacity = 1;
                    CustomBgVideo.BeginAnimation(OpacityProperty,
                        new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)) { FillBehavior = FillBehavior.Stop });
                }
                else
                {
                    CustomBgVideo.BeginAnimation(OpacityProperty, null);
                    CustomBgVideo.Opacity = 1;
                }
            }
            if (!IsOpen)
            {
                // Vorgeladenes Video direkt auf Frame 0 pausieren -> 0 % Idle-CPU & 0 ms Startzeit beim Öffnen
                try { CustomBgVideo.Pause(); } catch { }
                _videoPlaying = false;
            }
        };
        CustomBgVideo.MediaEnded += (_, _) =>
        {
            if (_bgIsVideo && !_usingWebBgVideo && IsOpen)
            {
                CustomBgVideo.Position = TimeSpan.Zero;
                CustomBgVideo.Play();
            }
        };
        CustomBgVideo.MediaFailed += (_, e) =>
        {
            Config.Log(e.ErrorException);
            SwitchBgToWebVideo();
        };
        _bgVideoWatchdog.Tick += (_, _) =>
        {
            _bgVideoWatchdog.Stop();
            if (!_bgIsVideo || _usingWebBgVideo || !IsOpen) return;
            if (!_bgVideoOpened || CustomBgVideo.NaturalVideoWidth <= 0)
                SwitchBgToWebVideo();
        };

        SourceInitialized += (_, _) =>
        {
            Native.PrepareShellPopup(this);
            _lastBounds = Native.PrimaryScreenBounds();
            ApplyWindowBackdrop(Config.Current.Launcher);
        };
        Deactivated += (_, _) => CheckLostFocus();
        DesktopLayer.ForegroundChanged += CheckLostFocus;
        TaskbarShellHook.UnhandledMouseDown += CheckOutsideClick;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (PowerFlyout.Visibility == Visibility.Visible) HidePowerFlyout();
                else if (_editMode) SetEditMode(false);
                else HideLauncher();
                e.Handled = true;
            }
        };
        _powerHideTimer.Tick += (_, _) => { _powerHideTimer.Stop(); HidePowerFlyout(); };
        Closed += (_, _) =>
        {
            DesktopLayer.ForegroundChanged -= CheckLostFocus;
            TaskbarShellHook.UnhandledMouseDown -= CheckOutsideClick;
            _clock.Stop();
            _powerHideTimer.Stop();
            _bgVideoWatchdog.Stop();
            StopBgVideo(release: true);
            _webBgBackdrop?.CloseBackdrop();
            _webBgBackdrop = null;
            NotificationCenter.Items.CollectionChanged -= OnNotesChanged;
            NotificationCenter.StatusChanged -= UpdateNotesState;
        };
        _clock.Tick += (_, _) => { UpdateClock(); UpdateSysStats(); };
    }

    /// <summary>Apps, Layout und Hintergrund ohne sichtbares Fenster vorbereiten.</summary>
    public async void Prewarm()
    {
        if (_prewarmed) return;
        _prewarmed = true;
        try
        {
            var cfg = Config.Current.Launcher;
            ApplyCustomization(cfg);
            _customizationDirty = false;
            LoadPinned();
            LoadQuickPlaces();
            if (_all.Count == 0 && cfg.ShowAllApps)
            {
                _all = await AppIndex.GetAsync();
                if (IsOpen || App.Exiting) return;
                Filter();
            }
            if (IsOpen || App.Exiting) return;
            var helper = new System.Windows.Interop.WindowInteropHelper(this);
            if (helper.Handle == IntPtr.Zero)
                helper.EnsureHandle();
            _lastWorkArea = SystemParameters.WorkArea;
            var size = new Size(SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            Root.Measure(size);
            Root.Arrange(new Rect(size));
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    public void ShowLauncherInEditMode()
    {
        if (!IsOpen) ShowLauncher();
        SetEditMode(true);
    }

    public async void ShowLauncher()
    {
        if (IsOpen) return;
        try
        {
            int seq = ++_openSeq;
            _foregroundAtOpen = Native.GetForegroundWindow();
            var fullscreen = DesktopLayer.ForegroundIsFullscreen() ? _foregroundAtOpen : IntPtr.Zero;
            var scr = Native.PrimaryScreenBounds();
            var cfg = Config.Current.Launcher;
            var anim = (cfg.AnimationStyle ?? "zoom").ToLowerInvariant();
            ClearOpenAnimations();

            // 2) Layout & Design nur bei echter Änderung neu anwenden (spart 100 % unnötigen Layout-Neuaufbau -> instant Öffnen!)
            var curWa = SystemParameters.WorkArea;
            bool needLayout = _customizationDirty || curWa != _lastWorkArea;
            if (needLayout)
            {
                _lastWorkArea = curWa;
                ApplyCustomization(cfg);
                _customizationDirty = false;
            }
            HidePowerFlyout();
            Greeting.Text = Txt.Expand(string.IsNullOrWhiteSpace(cfg.GreetingFormat) ? "{greeting}, {user}" : cfg.GreetingFormat);
            UpdateClock();
            UpdateSysStats();

            if (Search.Text.Length > 0)
            {
                _suppressSearchChanged = true;
                Search.Text = "";
                _suppressSearchChanged = false;
            }

            _syncingDnd = true;
            DndToggle.IsChecked = Config.Current.NotificationsDoNotDisturb;
            _syncingDnd = false;
            UpdateNotesState();
            LoadPinned();
            LoadQuickPlaces();

            if (_all.Count > 0 || !cfg.ShowAllApps)
                Filter();
            else
                SectionTitle.Text = "APPS WERDEN GELADEN …";

            // 3) Fenster-Position & Backdrop VOR Show() setzen – kein Resize-Flash nach dem Anzeigen
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            bool firstShow = hwnd == IntPtr.Zero;
            if (firstShow)
            {
                double dpiX = 1.0, dpiY = 1.0;
                if (SystemParameters.PrimaryScreenWidth > 0 && scr.Width > 0)
                {
                    dpiX = scr.Width / SystemParameters.PrimaryScreenWidth;
                    dpiY = scr.Height / SystemParameters.PrimaryScreenHeight;
                }
                Left = scr.X / Math.Max(0.5, dpiX);
                Top = scr.Y / Math.Max(0.5, dpiY);
                Width = scr.Width / Math.Max(0.5, dpiX);
                Height = scr.Height / Math.Max(0.5, dpiY);
            }
            else
            {
                if (_lastBounds != scr)
                {
                    _lastBounds = scr;
                    Native.PlaceOn(this, scr);
                }
                ApplyWindowBackdrop(cfg);
            }

            if (_bgIsVideo) ResumeBgVideo();

            _openingGuardUntil = Environment.TickCount64 + 350;
            PlayOpenAnimation(anim);
            _presentation.Show();
            if (!IsOpen || seq != _openSeq) return;
            if (fullscreen != IntPtr.Zero) RaiseTaskbar(fullscreen);
            if (needLayout || firstShow)
            {
                UpdateLayout();
                UpdateMenuCardClip();
                UpdateMediaTransform(cfg);
            }
            if (_usingWebBgVideo) SyncWebBgBackdrop(show: true);
            _clock.Start();
            if (cfg.ShowSearch)
            {
                Search.Focus();
                Search.CaretIndex = Search.Text.Length;
            }

            if (_all.Count == 0 && cfg.ShowAllApps)
            {
                if (!_loadingApps)
                {
                    _loadingApps = true;
                    try { _all = await AppIndex.GetAsync(); }
                    catch (Exception ex) { Config.Log(ex); }
                    finally { _loadingApps = false; }
                }
                if (seq == _openSeq) Filter();
            }
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            if (IsOpen) Root.Opacity = 1;
        }
    }

    bool CanDismiss => IsOpen && !_suppressDeactivateClose && Config.Current.Launcher.CloseOnOutsideClick;

    void CheckOutsideClick(Native.POINT pt)
    {
        if (!CanDismiss) return;
        int seq = _openSeq;
        // Keine Layout- oder Fensterarbeit im Maushook. Ein späterer Klick
        // darf keine inzwischen neu geöffnete Instanz schließen.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (seq != _openSeq || !CanDismiss || !IsVisible || MenuCard.IsMouseCaptured) return;
            if (Pinned.ContextMenu?.IsOpen == true || List.ContextMenu?.IsOpen == true) return;
            var local = MenuCard.PointFromScreen(new Point(pt.x, pt.y));
            if (!new Rect(MenuCard.RenderSize).Contains(local)) HideLauncher();
        });
    }

    async void CheckLostFocus()
    {
        if (!CanDismiss) return;
        int seq = _openSeq;
        long remaining = _openingGuardUntil - Environment.TickCount64;
        if (remaining > 0) await Task.Delay((int)remaining);
        if (seq != _openSeq || !CanDismiss) return;
        var foreground = Native.GetForegroundWindow();
        if (foreground == IntPtr.Zero || foreground == Native.Handle(this)) return;
        // Beim Öffnen kann das Spiel den Fokus behalten. Echte Außenklicks
        // werden unabhängig davon sofort über CheckOutsideClick erfasst.
        if (remaining > 0 && foreground == _foregroundAtOpen) return;
        HideLauncher();
    }

    const uint TaskbarFlags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;

    // Explorer setzt die Taskleiste im Vollbild hinter das Spiel. Erst nach
    // Show anheben, damit auch die transparente Startfläche keine Klicks abfängt.
    void RaiseTaskbar(IntPtr fullscreen)
    {
        if (Config.Current.TaskbarCompletelyHidden) return;
        var bar = Native.FindWindow("Shell_TrayWnd", null);
        if (bar == IntPtr.Zero || !Native.IsWindowVisible(bar)) return;
        bool wasTopmost = (Native.GetWindowLong(bar, Native.GWL_EXSTYLE) & Native.WS_EX_TOPMOST) != 0;
        if (Native.SetWindowPos(bar, Native.HWND_TOPMOST, 0, 0, 0, 0, TaskbarFlags) && !wasTopmost)
            (_raisedTaskbar, _fullscreenWindow) = (bar, fullscreen);
    }

    void RestoreTaskbar()
    {
        var (bar, fullscreen) = (_raisedTaskbar, _fullscreenWindow);
        _raisedTaskbar = _fullscreenWindow = IntPtr.Zero;
        if (bar == IntPtr.Zero || bar != Native.FindWindow("Shell_TrayWnd", null)) return;

        // Behält das Spiel den Fokus, setzt HWND_NOTOPMOST die Leiste direkt
        // davor. Nur in diesem Fall zurück nach hinten, bis Explorer übernimmt.
        bool stillPlaying = Native.GetForegroundWindow() == fullscreen && DesktopLayer.ForegroundIsFullscreen();
        var after = stillPlaying ? Native.HWND_BOTTOM : new IntPtr(-2) /* HWND_NOTOPMOST */;
        Native.SetWindowPos(bar, after, 0, 0, 0, 0, TaskbarFlags);
    }

    public void HideLauncher()
    {
        if (!IsOpen) return;
        ++_openSeq;
        RestoreTaskbar();
        _clock.Stop();
        _powerHideTimer.Stop();
        HidePowerFlyout();
        if (_editMode) SetEditMode(false, save: false);
        _bgVideoWatchdog.Stop();
        _dragCandidate = _draggingMenu = false;
        if (MenuCard.IsMouseCaptured) MenuCard.ReleaseMouseCapture();
        PauseBgVideo();
        _webBgBackdrop?.PauseAndHide();
        ClearOpenAnimations();
        Root.Opacity = 0;
        _presentation.HideAfterClear();
    }

    /// <summary>Wendet geänderte Startmenü-Einstellungen (Bild/Video, Zoom, Position, Eckenradius …) live an.</summary>
    public void RefreshLiveCustomization()
    {
        var cfg = Config.Current.Launcher;
        _customizationDirty = true;
        ApplyCustomization(cfg);
        _customizationDirty = false;
        if (IsOpen)
        {
            ApplyWindowBackdrop(cfg);
            UpdateMenuCardClip();
            UpdateMediaTransform(cfg);
            if (_bgIsVideo) ResumeBgVideo();
            if (_usingWebBgVideo) SyncWebBgBackdrop(show: true);
        }
    }

    void ClearOpenAnimations()
    {
        Root.BeginAnimation(OpacityProperty, null);
        Zoom.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        Zoom.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        Slide.BeginAnimation(TranslateTransform.XProperty, null);
        Slide.BeginAnimation(TranslateTransform.YProperty, null);
    }

    void MenuCardInner_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateMenuCardClip();
        UpdateMediaTransform(Config.Current.Launcher);
        if (_usingWebBgVideo && IsOpen) SyncWebBgBackdrop(show: true);
    }

    void UpdateMenuCardClip()
    {
        double w = MenuCardInner.ActualWidth;
        double h = MenuCardInner.ActualHeight;
        if (w <= 0 || h <= 0) return;
        double r = Math.Max(0, _menuInnerRadius);
        var key = (Math.Round(w, 1), Math.Round(h, 1), Math.Round(r, 1));
        if (key == _lastClipKey && MenuCardInner.Clip != null) return;
        _lastClipKey = key;
        var geo = new RectangleGeometry(new Rect(0, 0, w, h), r, r);
        geo.Freeze();
        MenuCardInner.Clip = geo;
    }

    static bool IsVideoMedia(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".webm" or ".gif" || WallpaperEngine.IsVideo(path);
    }

    void SwitchBgToWebVideo()
    {
        if (_usingWebBgVideo || string.IsNullOrWhiteSpace(_loadedBgMedia)) return;
        _usingWebBgVideo = true;
        _bgVideoWatchdog.Stop();
        WallpaperEngine.MarkWebVideo(_loadedBgMedia);
        StopBgVideo(release: true);

        try
        {
            var cfg = Config.Current.Launcher;
            if (_webBgBackdrop == null)
            {
                _webBgBackdrop = new WebVideoBackdropWindow();
                _webBgBackdrop.FirstFrameReady += () => Dispatcher.BeginInvoke(() =>
                {
                    if (!_usingWebBgVideo) return;
                    MediaBgLayer.Opacity = 0;
                    if (IsOpen) SyncWebBgBackdrop(show: true);
                });
            }
            _webBgBackdrop.Load(_loadedBgMedia, cfg.BackgroundVideoMuted, autoplay: IsOpen);
            UpdateMediaTransform(cfg);
            if (IsOpen) SyncWebBgBackdrop(show: true);
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    void SyncWebBgBackdrop(bool show)
    {
        if (_webBgBackdrop == null || !_usingWebBgVideo) return;
        if (!show || !IsOpen)
        {
            _webBgBackdrop.PauseAndHide();
            return;
        }
        var hwnd = Native.Handle(this);
        if (hwnd == IntPtr.Zero || MenuCardInner.ActualWidth < 10 || MenuCardInner.ActualHeight < 10) return;
        try
        {
            var tl = MenuCardInner.PointToScreen(new Point(0, 0));
            var dpi = VisualTreeHelper.GetDpi(this);
            int x = (int)Math.Round(tl.X);
            int y = (int)Math.Round(tl.Y);
            int w = (int)Math.Round(MenuCardInner.ActualWidth * dpi.DpiScaleX);
            int h = (int)Math.Round(MenuCardInner.ActualHeight * dpi.DpiScaleY);
            int r = (int)Math.Round(Math.Max(0, _menuInnerRadius) * dpi.DpiScaleX);
            _webBgBackdrop.SyncToRect(x, y, w, h, hwnd, r, show: true);
        }
        catch { }
    }

    void ResumeBgVideo()
    {
        if (!_bgIsVideo) return;
        if (_usingWebBgVideo)
        {
            _webBgBackdrop?.SetMuted(Config.Current.Launcher.BackgroundVideoMuted);
            _webBgBackdrop?.Play();
            return;
        }
        if (CustomBgVideo.Source == null) return;
        try
        {
            CustomBgVideo.IsMuted = Config.Current.Launcher.BackgroundVideoMuted;
            CustomBgVideo.Visibility = Visibility.Visible;
            if (_bgVideoOpened && CustomBgVideo.NaturalVideoWidth > 0)
                CustomBgVideo.Opacity = 1;
            else
            {
                _bgVideoWatchdog.Stop();
                _bgVideoWatchdog.Start();
            }
            CustomBgVideo.Play();
            _videoPlaying = true;
        }
        catch (Exception ex) { Config.Log(ex); SwitchBgToWebVideo(); }
    }

    void PauseBgVideo()
    {
        if (!_videoPlaying) return;
        _videoPlaying = false;
        try { CustomBgVideo.Pause(); } catch { }
    }

    void StopBgVideo(bool release)
    {
        _videoPlaying = false;
        _bgVideoOpened = false;
        _bgVideoWatchdog.Stop();
        try
        {
            CustomBgVideo.Stop();
            if (release)
            {
                CustomBgVideo.Close();
                CustomBgVideo.Source = null;
            }
        }
        catch { }
        CustomBgVideo.Opacity = 0;
        CustomBgVideo.Visibility = Visibility.Collapsed;
    }

    void UpdateMediaTransform(LauncherSettings cfg)
    {
        if (MediaBgLayer.Visibility != Visibility.Visible && !_usingWebBgVideo) return;
        double scale = Math.Clamp(cfg.BackgroundMediaScale <= 0 ? 1.0 : cfg.BackgroundMediaScale, 1.0, 2.5);
        double ox = Math.Clamp(cfg.BackgroundMediaOffsetX, -1.0, 1.0);
        double oy = Math.Clamp(cfg.BackgroundMediaOffsetY, -1.0, 1.0);
        double w = MenuCardInner.ActualWidth > 10 ? MenuCardInner.ActualWidth : (double.IsNaN(MenuCard.Width) ? SystemParameters.PrimaryScreenWidth : MenuCard.Width);
        double h = MenuCardInner.ActualHeight > 10 ? MenuCardInner.ActualHeight : (double.IsNaN(MenuCard.Height) ? SystemParameters.PrimaryScreenHeight : MenuCard.Height);
        // Verschieben skaliert angenehm mit der Kartengröße (auch bei 100 % Zoom sanft justierbar, bei Zoom voller Spielraum)
        double maxPanX = Math.Max(w * 0.25, w * 0.5 * (scale - 1.0));
        double maxPanY = Math.Max(h * 0.25, h * 0.5 * (scale - 1.0));
        MediaScale.ScaleX = scale;
        MediaScale.ScaleY = scale;
        MediaShift.X = ox * maxPanX;
        MediaShift.Y = oy * maxPanY;
        if (_usingWebBgVideo)
            _webBgBackdrop?.SetTransform(scale, MediaShift.X, MediaShift.Y);
    }

    // ---------- Startmenü frei per Drag & Drop verschieben ----------
    static bool IsInteractiveControl(DependencyObject? d)
    {
        for (var p = d; p != null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is System.Windows.Controls.Primitives.ButtonBase
                or TextBox
                or System.Windows.Controls.Primitives.ScrollBar
                or System.Windows.Controls.Primitives.Thumb
                or ListBoxItem
                or Slider)
                return true;
            if (p is FrameworkElement { Tag: NoteItem }) return true;
        }
        return false;
    }

    void MenuCard_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var cfg = Config.Current.Launcher;
        if (string.Equals(cfg.LayoutMode, "fullscreen", StringComparison.OrdinalIgnoreCase) || !cfg.AllowDragMove)
            return;
        if (IsInteractiveControl(e.OriginalSource as DependencyObject)) return;

        // Doppelklick auf die Kopfzeile setzt die Startmenü-Position auf Standard zurück
        if (e.ClickCount == 2 && e.OriginalSource is DependencyObject dep && IsInside(dep, HeaderRow))
        {
            cfg.CustomOffsetX = null;
            cfg.CustomOffsetY = null;
            DragShift.X = 0;
            DragShift.Y = 0;
            if (_usingWebBgVideo) SyncWebBgBackdrop(show: true);
            try { Config.Save(); } catch { }
            e.Handled = true;
            return;
        }

        _dragCandidate = true;
        _draggingMenu = false;
        _dragStartScreen = PointToScreen(e.GetPosition(this));
        _dragOriginX = DragShift.X;
        _dragOriginY = DragShift.Y;
    }

    void MenuCard_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragCandidate && !_draggingMenu) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndMenuDrag(save: _draggingMenu); return; }

        var cur = PointToScreen(e.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        double dx = (cur.X - _dragStartScreen.X) / Math.Max(0.5, dpi.DpiScaleX);
        double dy = (cur.Y - _dragStartScreen.Y) / Math.Max(0.5, dpi.DpiScaleY);

        if (!_draggingMenu)
        {
            if (Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;
            _draggingMenu = true;
            MenuCard.CaptureMouse();
            Mouse.OverrideCursor = Cursors.SizeAll;
        }

        var (cx, cy) = ClampMenuOffset(_dragOriginX + dx, _dragOriginY + dy);
        DragShift.X = cx;
        DragShift.Y = cy;
        if (_usingWebBgVideo) SyncWebBgBackdrop(show: true);
    }

    void MenuCard_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggingMenu) e.Handled = true;
        EndMenuDrag(save: _draggingMenu);
    }

    void MenuCard_LostMouseCapture(object sender, MouseEventArgs e)
    {
        EndMenuDrag(save: _draggingMenu);
    }

    void EndMenuDrag(bool save)
    {
        bool wasDragging = _draggingMenu;
        _dragCandidate = _draggingMenu = false;
        if (MenuCard.IsMouseCaptured) MenuCard.ReleaseMouseCapture();
        if (wasDragging) Mouse.OverrideCursor = null;
        if (save)
        {
            var cfg = Config.Current.Launcher;
            cfg.CustomOffsetX = Math.Round(DragShift.X);
            cfg.CustomOffsetY = Math.Round(DragShift.Y);
            try { Config.Save(); } catch (Exception ex) { Config.Log(ex); }
        }
    }

    (double X, double Y) ClampMenuOffset(double ox, double oy)
    {
        double rootW = ActualWidth > 100 ? ActualWidth : SystemParameters.PrimaryScreenWidth;
        double rootH = ActualHeight > 100 ? ActualHeight : SystemParameters.PrimaryScreenHeight;
        double cardW = MenuCard.ActualWidth > 50 ? MenuCard.ActualWidth : (double.IsNaN(MenuCard.Width) ? rootW : MenuCard.Width);
        double cardH = MenuCard.ActualHeight > 50 ? MenuCard.ActualHeight : (double.IsNaN(MenuCard.Height) ? rootH : MenuCard.Height);
        var m = MenuCard.Margin;

        double baseX = MenuCard.HorizontalAlignment switch
        {
            HorizontalAlignment.Left => m.Left,
            HorizontalAlignment.Right => rootW - m.Right - cardW,
            _ => m.Left + (rootW - m.Left - m.Right - cardW) / 2.0
        };
        double baseY = MenuCard.VerticalAlignment switch
        {
            VerticalAlignment.Top => m.Top,
            VerticalAlignment.Bottom => rootH - m.Bottom - cardH,
            _ => m.Top + (rootH - m.Top - m.Bottom - cardH) / 2.0
        };

        double minX = 8 - baseX;
        double maxX = Math.Max(minX, rootW - cardW - 8 - baseX);
        double minY = 8 - baseY;
        double maxY = Math.Max(minY, rootH - cardH - 8 - baseY);
        return (Math.Clamp(ox, minX, maxX), Math.Clamp(oy, minY, maxY));
    }

    static bool IsInside(DependencyObject d, DependencyObject ancestor)
    {
        for (var p = d; p != null; p = VisualTreeHelper.GetParent(p))
            if (p == ancestor) return true;
        return false;
    }

    /// <summary>
    /// Ermittelt die Größe und Ausrichtung des nativen Windows-Startmenüs (Windows 11 / 10) in WPF-DIPs.
    /// </summary>
    public static (double Width, double Height, bool AlignLeft, bool IsWin11) GetWindowsStartMenuMetrics()
    {
        var wa = SystemParameters.WorkArea;
        bool isWin11 = Environment.OSVersion.Version.Build >= 22000;
        bool alignLeft = !isWin11;
        if (isWin11)
        {
            try
            {
                var val = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
                    "TaskbarAl", 1);
                if (val is int i) alignLeft = i == 0;
            }
            catch { }
        }

        double w = isWin11 ? 642 : 660;
        double h = isWin11 ? 724 : 560;

        // Falls das echte Startmenü gerade sichtbar ist, dessen reale Pixelgröße (in DIPs) übernehmen
        try
        {
            var startHwnd = Native.FindWindow("Windows.UI.Core.CoreWindow", "Start");
            if (startHwnd != IntPtr.Zero && Native.IsWindowVisible(startHwnd) && Native.GetWindowRect(startHwnd, out var r))
            {
                double dpiScale = Math.Max(1.0, System.Windows.Forms.Screen.PrimaryScreen is { } s && SystemParameters.PrimaryScreenWidth > 0
                    ? s.Bounds.Width / SystemParameters.PrimaryScreenWidth
                    : 1.0);
                double rw = (r.right - r.left) / dpiScale;
                double rh = (r.bottom - r.top) / dpiScale;
                if (rw is >= 380 and <= 1100 && rh is >= 380 and <= 1050)
                {
                    w = Math.Round(rw);
                    h = Math.Round(rh);
                }
            }
        }
        catch { }

        w = Math.Clamp(w, 380, Math.Max(380, wa.Width - 24));
        h = Math.Clamp(h, 380, Math.Max(380, wa.Height - 24));
        return (w, h, alignLeft, isWin11);
    }

    void ApplyCustomization(LauncherSettings cfg)
    {
        var wa = SystemParameters.WorkArea;
        double leftInset = Math.Max(0, wa.Left);
        double topInset = Math.Max(0, wa.Top);
        double rightInset = Math.Max(0, SystemParameters.PrimaryScreenWidth - wa.Right);
        double bottomInset = Math.Max(0, SystemParameters.PrimaryScreenHeight - wa.Bottom);

        var mode = (cfg.LayoutMode ?? "fullscreen").ToLowerInvariant();
        bool isFull = mode == "fullscreen";
        bool isWindows = mode == "windows";
        bool isSpotlight = mode == "spotlight";
        bool isSidebar = mode == "sidebar";

        // ---- Größe, Position & Eckenradius ----
        double radius = isFull ? 0 : Math.Clamp(cfg.CornerRadius, 0, 38);
        MenuCard.CornerRadius = new CornerRadius(radius);
        double borderThick = (isFull || !cfg.OuterBorderVisible) ? 0 : (cfg.AccentBorder ? 1.5 : 1);
        _menuInnerRadius = Math.Max(0, radius - borderThick);

        static double ClampSize(double val, double min, double cap, double avail)
        {
            double hi = Math.Max(160, Math.Min(cap, avail));
            return Math.Clamp(val, Math.Min(min, hi), hi);
        }

        if (isFull)
        {
            MenuCard.HorizontalAlignment = HorizontalAlignment.Stretch;
            MenuCard.VerticalAlignment = VerticalAlignment.Stretch;
            MenuCard.Width = double.NaN;
            MenuCard.Height = double.NaN;
            MenuCard.Margin = new Thickness(0);
            DragShift.X = DragShift.Y = 0;
            Body.MaxWidth = 1240;
            Body.Margin = new Thickness(56, 40, 56, 30);
        }
        else if (isWindows)
        {
            var (winW, winH, alignLeft, _) = GetWindowsStartMenuMetrics();
            MenuCard.HorizontalAlignment = alignLeft ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            MenuCard.VerticalAlignment = VerticalAlignment.Bottom;
            MenuCard.Width = winW;
            MenuCard.Height = winH;
            MenuCard.Margin = new Thickness(leftInset + 12, topInset + 12, rightInset + 12, bottomInset + 12);
            Body.MaxWidth = double.PositiveInfinity;
            Body.Margin = new Thickness(16, 14, 16, 12);
        }
        else if (isSidebar)
        {
            MenuCard.HorizontalAlignment = HorizontalAlignment.Left;
            MenuCard.VerticalAlignment = VerticalAlignment.Stretch;
            MenuCard.Width = ClampSize(cfg.Width, 340, 760, wa.Width - 24);
            MenuCard.Height = double.NaN;
            MenuCard.Margin = new Thickness(leftInset + 12, topInset + 12, 0, bottomInset + 12);
            Body.MaxWidth = double.PositiveInfinity;
            Body.Margin = new Thickness(20, 20, 20, 18);
        }
        else if (isSpotlight)
        {
            MenuCard.HorizontalAlignment = HorizontalAlignment.Center;
            MenuCard.VerticalAlignment = VerticalAlignment.Center;
            MenuCard.Width = ClampSize(cfg.Width, 480, 980, wa.Width - 40);
            MenuCard.Height = ClampSize(cfg.Height, 360, 740, wa.Height - 40);
            MenuCard.Margin = new Thickness(leftInset, topInset, rightInset, bottomInset);
            Body.MaxWidth = double.PositiveInfinity;
            Body.Margin = new Thickness(24, 20, 24, 18);
        }
        else // "center" (Win11) oder "left" (Klassisch)
        {
            MenuCard.HorizontalAlignment = mode == "left" ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            MenuCard.VerticalAlignment = VerticalAlignment.Bottom;
            MenuCard.Width = ClampSize(cfg.Width, 520, 1400, wa.Width - 28);
            MenuCard.Height = ClampSize(cfg.Height, 440, 920, wa.Height - 28);
            MenuCard.Margin = new Thickness(leftInset + (mode == "left" ? 14 : 0), topInset + 14, rightInset, bottomInset + 14);
            Body.MaxWidth = double.PositiveInfinity;
            Body.Margin = new Thickness(24, 20, 24, 18);
        }

        if (!isFull)
        {
            var (cx, cy) = ClampMenuOffset(cfg.CustomOffsetX ?? 0, cfg.CustomOffsetY ?? 0);
            DragShift.X = cx;
            DragShift.Y = cy;
        }

        // Proportionale Abstände & Schriftgrößen für kompakte Windows-Menü-Größe
        HeaderRow.Margin = isWindows ? new Thickness(0, 0, 0, 10) : new Thickness(0, 0, 0, 14);
        HeaderRow.Cursor = !isFull && cfg.AllowDragMove ? Cursors.SizeAll : Cursors.Arrow;
        HeaderRow.ToolTip = !isFull && cfg.AllowDragMove ? "Ziehen zum Verschieben · Doppelklick = Position zurücksetzen" : null;
        Greeting.FontSize = isWindows ? 20 : 28;
        DateText.FontSize = isWindows ? 11.5 : 13;
        ClockText.FontSize = isWindows ? 34 : 52;
        ClockText.Margin = isWindows ? new Thickness(0, -4, 0, 0) : new Thickness(0, -10, 0, 0);
        SearchRow.Margin = isWindows ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 0, 12);
        AppsCard.Padding = isWindows ? new Thickness(10, 10, 6, 8) : new Thickness(14, 12, 8, 10);
        Pinned.MaxHeight = isWindows ? 228 : 244;
        RightPanel.Margin = new Thickness(isWindows ? 10 : 14, 0, 0, 0);
        FooterRow.Margin = isWindows ? new Thickness(2, 10, 0, 0) : new Thickness(2, 14, 0, 0);

        // ---- Hintergrundfarbe, Deckkraft, Karten, Schatten, Bild/Video & Glow ----
        var bgCol = Theme.TryParse(cfg.BackgroundColor, out var parsed) ? parsed : Color.FromRgb(0x14, 0x0E, 0x1E);
        byte alpha = (byte)Math.Clamp(Math.Round(Math.Clamp(cfg.BackgroundOpacity, 0.0, 1.0) * 255), 0, 255);
        if (string.Equals(cfg.BackdropMode, "solid", StringComparison.OrdinalIgnoreCase)) alpha = 255;

        // Bei 0 % Farbe komplett unsichtbar (1/255 Alpha nur für Drag-HitTest) -> 100 % Fokus auf Video/Bild!
        MenuCard.Background = alpha == 0
            ? new SolidColorBrush(Color.FromArgb(1, 0, 0, 0))
            : new SolidColorBrush(Color.FromArgb(alpha, bgCol.R, bgCol.G, bgCol.B));
        if (borderThick <= 0)
            MenuCard.BorderBrush = Brushes.Transparent;
        else if (cfg.AccentBorder)
            MenuCard.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        else
            MenuCard.BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 255, 255, 255));
        MenuCard.BorderThickness = new Thickness(borderThick);

        // Karten-, Rahmen- & Suchfeld-Transparenz (0 % = komplett transparent über Video/Bild)
        byte cardBgA = (byte)Math.Clamp(Math.Round(Math.Clamp(cfg.CardOpacity, 0.0, 0.85) * 255), 0, 255);
        byte cardBdA = (byte)Math.Clamp(Math.Round(Math.Clamp(cfg.CardBorderOpacity, 0.0, 0.60) * 255), 0, 255);
        byte searchBgA = (byte)Math.Clamp(Math.Round(Math.Clamp(cfg.SearchOpacity, 0.0, 0.85) * 255), 0, 255);
        var cardBg = Theme.Frozen(new SolidColorBrush(Color.FromArgb(cardBgA, 255, 255, 255)));
        var cardBd = Theme.Frozen(new SolidColorBrush(Color.FromArgb(cardBdA, 255, 255, 255)));
        var cardThick = new Thickness(cardBdA > 0 ? 1 : 0);
        foreach (var card in new[] { AppsCard, QuickActionsCard, SysStatsCard, NotificationsCard, PowerPill })
        {
            card.Background = cardBg;
            card.BorderBrush = cardBd;
            card.BorderThickness = cardThick;
        }
        SearchBorder.Background = Theme.Frozen(new SolidColorBrush(Color.FromArgb(searchBgA, 255, 255, 255)));
        SearchBorder.BorderBrush = Theme.Frozen(new SolidColorBrush(Color.FromArgb((byte)Math.Min(255, cardBdA + (searchBgA > 0 ? 18 : 0)), 255, 255, 255)));
        SearchBorder.BorderThickness = new Thickness(cardBdA > 0 || searchBgA > 0 ? 1 : 0);

        // Optionaler Text-Schatten für perfekte Lesbarkeit direkt über hellen Videos/Bildern
        var shadow = cfg.TextShadowEnabled ? ReadableShadow : null;
        HeaderRow.Effect = shadow;
        PinnedTitle.Effect = shadow;
        SectionTitle.Effect = shadow;
        FooterRow.Effect = shadow;

        GlowTop.Visibility = GlowBottom.Visibility = cfg.ShowAccentGlow ? Visibility.Visible : Visibility.Collapsed;

        // Eigenes Hintergrundbild ODER Hintergrundvideo
        var backdropMode = (cfg.BackdropMode ?? "acrylic").ToLowerInvariant();
        bool wantMedia = backdropMode is "image" or "video" or "media"
                         && !string.IsNullOrWhiteSpace(cfg.BackgroundImage) && File.Exists(cfg.BackgroundImage);
        if (wantMedia)
        {
            var fullPath = Path.GetFullPath(cfg.BackgroundImage!);
            bool isVid = IsVideoMedia(fullPath);
            if (!string.Equals(_loadedBgMedia, fullPath, StringComparison.OrdinalIgnoreCase) || _bgIsVideo != isVid)
            {
                _loadedBgMedia = fullPath;
                _bgIsVideo = isVid;
                _usingWebBgVideo = false;
                _webBgBackdrop?.PauseAndHide();
                if (isVid)
                {
                    // Poster/Vorschaubild darunter legen, damit beim ersten Öffnen kein schwarzer Frame blitzt
                    try { CustomBgImage.Source = IconLoader.Thumbnail(fullPath, 1920); } catch { CustomBgImage.Source = null; }
                    if (WallpaperEngine.IsWebVideo(fullPath))
                    {
                        SwitchBgToWebVideo();
                    }
                    else
                    {
                        try
                        {
                            _bgVideoOpened = false;
                            CustomBgVideo.Stop();
                            CustomBgVideo.Opacity = 0;
                            CustomBgVideo.Source = new Uri(fullPath, UriKind.Absolute);
                            CustomBgVideo.IsMuted = cfg.BackgroundVideoMuted;
                            CustomBgVideo.Visibility = Visibility.Visible;
                        }
                        catch (Exception ex)
                        {
                            Config.Log(ex);
                            SwitchBgToWebVideo();
                        }
                    }
                }
                else
                {
                    StopBgVideo(release: true);
                    try
                    {
                        var bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                        bi.DecodePixelWidth = 1920;
                        bi.UriSource = new Uri(fullPath, UriKind.Absolute);
                        bi.EndInit();
                        bi.Freeze();
                        CustomBgImage.Source = bi;
                    }
                    catch { CustomBgImage.Source = null; }
                }
            }
            else if (isVid)
            {
                if (_usingWebBgVideo) _webBgBackdrop?.SetMuted(cfg.BackgroundVideoMuted);
                else CustomBgVideo.IsMuted = cfg.BackgroundVideoMuted;
            }

            bool webReady = _usingWebBgVideo && _webBgBackdrop is { IsVideoReady: true };
            MediaBgLayer.Opacity = webReady ? 0 : Math.Clamp(cfg.BackgroundImageOpacity, 0.1, 1.0);
            MediaBgLayer.Visibility = Visibility.Visible;
            CustomBgScrim.Opacity = Math.Clamp(cfg.BackgroundScrimOpacity, 0.0, 0.85);
            CustomBgScrim.Visibility = cfg.BackgroundScrimOpacity > 0.01 ? Visibility.Visible : Visibility.Collapsed;
            UpdateMediaTransform(cfg);
        }
        else
        {
            _bgIsVideo = false;
            _usingWebBgVideo = false;
            _loadedBgMedia = null;
            StopBgVideo(release: true);
            _webBgBackdrop?.PauseAndHide();
            CustomBgImage.Source = null;
            MediaBgLayer.Visibility = Visibility.Collapsed;
            CustomBgScrim.Visibility = Visibility.Collapsed;
        }

        // ---- Module ein-/ausblenden ----
        HeaderRow.Visibility = cfg.ShowHeader ? Visibility.Visible : Visibility.Collapsed;
        ClockText.Visibility = cfg.ShowClock ? Visibility.Visible : Visibility.Collapsed;
        SearchRow.Visibility = cfg.ShowSearch ? Visibility.Visible : Visibility.Collapsed;
        PlacesBar.Visibility = cfg.ShowQuickPlaces && !isSpotlight ? Visibility.Visible : Visibility.Collapsed;

        bool showRight = cfg.ShowRightPanel && !isSidebar && !isSpotlight
                         && (cfg.ShowQuickActions || cfg.ShowSystemStats || cfg.ShowNotifications);
        RightPanel.Visibility = showRight ? Visibility.Visible : Visibility.Collapsed;
        double rightW = showRight ? (isFull ? 350 : isWindows ? 214 : 300) : 0;

        // Spalten tauschbar (Apps links oder rechts)
        if (cfg.SwapColumns && showRight)
        {
            LeftColDef.Width = new GridLength(rightW);
            RightColDef.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(RightPanel, 0);
            Grid.SetColumn(AppsCard, 1);
            RightPanel.Margin = new Thickness(0, 0, isWindows ? 10 : 14, 0);
        }
        else
        {
            LeftColDef.Width = new GridLength(1, GridUnitType.Star);
            RightColDef.Width = new GridLength(rightW);
            Grid.SetColumn(AppsCard, 0);
            Grid.SetColumn(RightPanel, 1);
            RightPanel.Margin = new Thickness(isWindows ? 10 : 14, 0, 0, 0);
        }

        // Reihenfolge der rechten Widgets anwenden (frei verschiebbar im Live-Editor)
        ApplyRightPanelOrder(cfg);

        QuickActionsCard.Visibility = cfg.ShowQuickActions ? Visibility.Visible : Visibility.Collapsed;
        SysStatsCard.Visibility = cfg.ShowSystemStats ? Visibility.Visible : Visibility.Collapsed;
        NotificationsCard.Visibility = cfg.ShowNotifications ? Visibility.Visible : Visibility.Collapsed;

        FooterRow.Visibility = (cfg.ShowFooter || _editMode) ? Visibility.Visible : Visibility.Collapsed;
        UserProfilePanel.Visibility = cfg.ShowUserProfile ? Visibility.Visible : Visibility.Collapsed;
        BtnPowerLock.Visibility = cfg.ShowPowerLock ? Visibility.Visible : Visibility.Collapsed;
        BtnPowerSignOut.Visibility = Visibility.Collapsed;
        BtnPowerSleep.Visibility = Visibility.Collapsed;
        BtnPowerRestart.Visibility = Visibility.Collapsed;
        bool anyPower = cfg.ShowPowerLock || cfg.ShowPowerSignOut || cfg.ShowPowerSleep || cfg.ShowPowerRestart || cfg.ShowPowerShutdown;
        BtnPowerShutdown.Visibility = anyPower ? Visibility.Visible : Visibility.Collapsed;
        PowerPill.Visibility = anyPower ? Visibility.Visible : Visibility.Collapsed;

        // ---- Kachelgröße & Ansicht (Kacheln vs. Liste) – nur bei echter Änderung neu zuweisen (kein Flackern/Neuaufbau!) ----
        bool listMode = string.Equals(cfg.AppsViewMode, "list", StringComparison.OrdinalIgnoreCase) || isSidebar || isSpotlight;
        var tileSize = (cfg.TileSize ?? "medium").ToLowerInvariant();
        var layoutKey = $"{listMode}|{tileSize}";
        if (_appliedListLayoutKey != layoutKey)
        {
            _appliedListLayoutKey = layoutKey;
            var (tileStyleKey, tileTemplateKey) = tileSize switch
            {
                "small" => ("TileItemSmall", "TileTemplateSmall"),
                "large" => ("TileItemLarge", "TileTemplateLarge"),
                _ => ("TileItemMedium", "TileTemplate")
            };
            Pinned.ItemContainerStyle = (Style)FindResource(tileStyleKey);
            Pinned.ItemTemplate = (DataTemplate)FindResource(tileTemplateKey);
            Pinned.ItemsPanel = (ItemsPanelTemplate)FindResource("WrapItems");

            List.ItemContainerStyle = (Style)FindResource(listMode ? "ListRowItem" : tileStyleKey);
            List.ItemTemplate = (DataTemplate)FindResource(listMode ? "ListRowTemplate" : tileTemplateKey);
            List.ItemsPanel = (ItemsPanelTemplate)FindResource(listMode ? "StackItems" : "WrapItems");
        }
        List.Visibility = cfg.ShowAllApps ? Visibility.Visible : Visibility.Collapsed;
        SectionTitle.Visibility = cfg.ShowAllApps ? Visibility.Visible : Visibility.Collapsed;
    }

    void ApplyWindowBackdrop(LauncherSettings cfg)
    {
        var hwnd = Native.Handle(this);
        bool fullAcrylic = string.Equals(cfg.LayoutMode, "fullscreen", StringComparison.OrdinalIgnoreCase)
                           && string.Equals(cfg.BackdropMode, "acrylic", StringComparison.OrdinalIgnoreCase);
        string key;
        if (fullAcrylic && cfg.BackgroundOpacity > 0.01)
        {
            var bg = Theme.TryParse(cfg.BackgroundColor, out var c) ? c : Color.FromRgb(0x14, 0x0E, 0x1E);
            byte a = (byte)Math.Clamp(Math.Round(Math.Clamp(cfg.BackgroundOpacity, 0.0, 0.95) * 200), 10, 210);
            uint abgr = (uint)(a << 24 | bg.B << 16 | bg.G << 8 | bg.R);
            key = $"4:{abgr:X8}";
            if (key == _lastAccentKey) return;
            _lastAccentKey = key;
            Native.SetAccent(hwnd, 4 /* ACCENT_ENABLE_ACRYLICBLURBEHIND */, abgr);
        }
        else
        {
            key = "0";
            if (key == _lastAccentKey) return;
            _lastAccentKey = key;
            Native.SetAccent(hwnd, 0, 0);
        }
    }

    void PlayOpenAnimation(string anim)
    {
        // Endwerte als Basiswerte setzen + FillBehavior.Stop -> nach der Animation hält kein Clock mehr Opacity fest!
        Root.Opacity = 1;
        Zoom.ScaleX = Zoom.ScaleY = 1;
        Slide.X = Slide.Y = 0;

        if (PerformanceManager.ReduceMotion || anim == "none") return;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        // Zoom und Verschieben starten sichtbar, ohne nach dem ersten
        // präsentierten Bild noch einmal auf volle Transparenz zu wechseln.
        if (anim == "fade")
            Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)) { FillBehavior = FillBehavior.Stop });
        else if (anim == "zoom")
        {
            var z = new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
            Zoom.BeginAnimation(ScaleTransform.ScaleXProperty, z);
            Zoom.BeginAnimation(ScaleTransform.ScaleYProperty, z);
        }
        else if (anim == "slide-up")
        {
            Slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(28, 0, TimeSpan.FromMilliseconds(210)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        }
        else if (anim == "slide-left")
        {
            Slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-34, 0, TimeSpan.FromMilliseconds(210)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        }
    }

    void UpdateClock()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString(Config.Current.Clock24h ? "HH:mm" : "h:mm", CultureInfo.CurrentCulture);
        DateText.Text = now.ToString("dddd, d. MMMM yyyy", CultureInfo.CurrentCulture);
    }

    void UpdateSysStats()
    {
        if (!Config.Current.Launcher.ShowSystemStats || RightPanel.Visibility != Visibility.Visible) return;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            long i = idle, t = kernel + user;
            long di = i - _cpuIdle, dt = t - _cpuTotal;
            if (_cpuTotal != 0 && dt > 0)
            {
                double cpu = Math.Clamp(1 - (double)di / dt, 0, 1);
                CpuValText.Text = $"{cpu * 100:0} %";
                double cpuMaxW = CpuBar.Parent is FrameworkElement cp && cp.ActualWidth > 10 ? cp.ActualWidth : 118;
                CpuBar.Width = cpuMaxW * cpu;
            }
            _cpuIdle = i; _cpuTotal = t;
        }
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
        {
            double used = (mem.ullTotalPhys - mem.ullAvailPhys) / 1073741824.0;
            double total = mem.ullTotalPhys / 1073741824.0;
            RamValText.Text = $"{used:0.0}/{total:0} GB";
            double ramMaxW = RamBar.Parent is FrameworkElement rp && rp.ActualWidth > 10 ? rp.ActualWidth : 118;
            RamBar.Width = ramMaxW * Math.Clamp(used / total, 0, 1);
        }
    }

    List<DockItem> GetPinnedSource()
    {
        var cfg = Config.Current.Launcher;
        if (cfg.PinnedApps == null)
        {
            cfg.PinnedApps = Config.Current.DockItems
                .Select(d => new DockItem { Name = d.Name, Path = d.Path, Args = d.Args }).ToList();
        }
        return cfg.PinnedApps;
    }

    void LoadPinned()
    {
        var src = GetPinnedSource();
        var key = string.Join("|", src.Select(d => d.Name + "\t" + d.Path));
        if (_pinnedCache != null && _pinnedCacheKey == key)
        {
            if (!ReferenceEquals(Pinned.ItemsSource, _pinnedCache)) Pinned.ItemsSource = _pinnedCache;
            return;
        }
        _pinnedCacheKey = key;
        _pinnedCache = src
            .Select(d => new AppEntry(d.Name, d.Path) { Icon = IconLoader.Load(Environment.ExpandEnvironmentVariables(d.Path), 48) })
            .ToList();
        Pinned.ItemsSource = _pinnedCache;
    }

    void LoadQuickPlaces()
    {
        var cfg = Config.Current.Launcher;
        if (!cfg.ShowQuickPlaces)
        {
            if (PlacesBar.Children.Count > 0) PlacesBar.Children.Clear();
            _placesCacheKey = null;
            return;
        }
        cfg.QuickPlaces ??= LauncherSettings.DefaultQuickPlaces();
        var key = string.Join("|", cfg.QuickPlaces.Select(p => p.Name + "\t" + p.Path));
        if (_placesCacheKey == key && PlacesBar.Children.Count == cfg.QuickPlaces.Count) return;
        _placesCacheKey = key;
        PlacesBar.Children.Clear();
        foreach (var place in cfg.QuickPlaces)
        {
            var b = new Button
            {
                Content = place.Name,
                Style = (Style)Application.Current.FindResource("FlatButton"),
                Padding = new Thickness(11, 5, 11, 5),
                FontSize = 12,
                Margin = new Thickness(0, 0, 6, 6),
                ToolTip = place.Path
            };
            var captured = place;
            b.Click += (_, _) => { HideLauncher(); Launch.Start(captured.Path, captured.Args); };
            PlacesBar.Children.Add(b);
        }
    }

    void Filter()
    {
        var cfg = Config.Current.Launcher;
        var q = Search.Text.Trim();
        Placeholder.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool searching = q.Length > 0;
        Pinned.Visibility = PinnedTitle.Visibility =
            (!cfg.ShowPinned || searching || Pinned.Items.Count == 0) ? Visibility.Collapsed : Visibility.Visible;

        // Smart-Bar: Live-Rechner, Befehle & Websuche
        UpdateSmartBar(q, cfg);

        if (!cfg.ShowAllApps && !searching)
        {
            if (List.ItemsSource != null) List.ItemsSource = null;
            return;
        }

        List.Visibility = Visibility.Visible;
        SectionTitle.Visibility = Visibility.Visible;

        if (!searching)
        {
            SectionTitle.Text = $"ALLE APPS ({_all.Count})";
            // Bestehende Bindung beibehalten -> verhindert Zerstören & Neuaufbauen aller 200+ Kacheln (kein ~1s-Flackern!)
            if (!ReferenceEquals(List.ItemsSource, _all))
            {
                List.ItemsSource = _all;
                if (_all.Count > 0) List.ScrollIntoView(_all[0]);
            }
            if (List.SelectedIndex != -1) List.SelectedIndex = -1;
            return;
        }

        var list = AppIndex.Search(q).ToList();
        List.ItemsSource = list;
        SectionTitle.Text = $"ERGEBNISSE ({list.Count})";
        if (list.Count > 0)
        {
            List.SelectedIndex = 0;
            List.ScrollIntoView(list[0]);
        }
    }

    void UpdateSmartBar(string q, LauncherSettings cfg)
    {
        _smartAction = null;
        SmartBar.Visibility = Visibility.Collapsed;
        if (string.IsNullOrWhiteSpace(q)) return;

        // 1) Live-Rechner (z. B. "128*4" oder "(45+15)/2")
        if (cfg.EnableCalculator && q.Length >= 3 && MathExprRx.IsMatch(q) && q.Any(c => c is '+' or '-' or '*' or '/'))
        {
            try
            {
                var expr = q.Replace(',', '.');
                using var dt = new DataTable();
                var val = dt.Compute(expr, null);
                if (val is IConvertible conv)
                {
                    var dec = Convert.ToDecimal(conv);
                    string res = dec.ToString("0.######", CultureInfo.CurrentCulture);
                    SmartBarText.Text = $"= {res}";
                    SmartBarHint.Text = "Klicken / Enter kopiert Ergebnis";
                    _smartAction = () =>
                    {
                        try { Clipboard.SetText(res); } catch { }
                        HideLauncher();
                    };
                    SmartBar.Visibility = Visibility.Visible;
                    return;
                }
            }
            catch { }
        }

        // 2) Schnellbefehle
        var lower = q.ToLowerInvariant();
        (string Label, Action Act)? cmd = lower switch
        {
            "settings" or "einstellungen" => ("FancyEngine-Einstellungen öffnen", () => { HideLauncher(); App.Current.OpenSettings(); }),
            "discord" => ("Discord-Widget ein-/ausschalten", () => { HideLauncher(); ToggleDiscordWidget(); }),
            "rgb" => ("PC-Beleuchtung (RGB) öffnen", () => { HideLauncher(); App.Current.OpenSettings(page: "rgb"); }),
            "lock" or "sperren" => ("PC jetzt sperren", () => { HideLauncher(); App.Current.Lock(); }),
            "sleep" or "standby" => ("Energie sparen (Standby)", () => { HideLauncher(); WF.Application.SetSuspendState(WF.PowerState.Suspend, false, false); }),
            "restart" or "neustart" => ("PC neu starten", () => Power("neu starten", "/r /t 0")),
            "shutdown" or "herunterfahren" => ("PC herunterfahren", () => Power("herunterfahren", "/s /t 0")),
            "stats" or "spielzeit" or "nutzungszeit" => ("Nutzungszeit anzeigen", () => { HideLauncher(); App.Current.OpenSettings("usage"); }),
            "fenster" => ("Offene Fenster anordnen", () => { HideLauncher(); App.Current.OpenSettings("windows-live"); }),
            "taskmgr" or "task-manager" or "taskmanager" => ("Task-Manager öffnen", () => { HideLauncher(); App.Current.OpenTaskManager(); }),
            "cmd" or "terminal" => ("Terminal / Eingabeaufforderung öffnen", () => { HideLauncher(); Launch.Start("cmd.exe"); }),
            "explorer" => ("Windows Explorer öffnen", () => { HideLauncher(); Launch.Start("explorer.exe"); }),
            _ => null
        };
        if (cmd != null)
        {
            SmartBarText.Text = "⚡ " + cmd.Value.Label;
            SmartBarHint.Text = "Enter / Klicken";
            _smartAction = cmd.Value.Act;
            SmartBar.Visibility = Visibility.Visible;
            return;
        }

        // 3) Direkte Web-Suche (bei "g ...", "yt ..." oder wenn keine App passt)
        if (cfg.EnableWebSearch)
        {
            if (lower.StartsWith("yt ") && q.Length > 3)
            {
                var term = q[3..].Trim();
                SmartBarText.Text = $"▶ Auf YouTube suchen: „{term}“";
                SmartBarHint.Text = "Im Browser öffnen";
                _smartAction = () => { HideLauncher(); Launch.Start("https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(term)); };
                SmartBar.Visibility = Visibility.Visible;
                return;
            }
            if ((lower.StartsWith("g ") && q.Length > 2) || !_all.Any(a => a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)))
            {
                var term = lower.StartsWith("g ") ? q[2..].Trim() : q;
                SmartBarText.Text = $"🌐 Im Web suchen: „{term}“";
                SmartBarHint.Text = "Enter / Klicken";
                _smartAction = () => { HideLauncher(); Launch.Start("https://www.google.com/search?q=" + Uri.EscapeDataString(term)); };
                SmartBar.Visibility = Visibility.Visible;
            }
        }
    }

    void SmartBar_Click(object sender, MouseButtonEventArgs e) => _smartAction?.Invoke();

    void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_suppressSearchChanged) Filter();
    }

    void Search_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        int count = List.Items.Count;
        double tileW = Config.Current.Launcher.TileSize switch { "small" => 94, "large" => 138, _ => 116 };
        var mode = (Config.Current.Launcher.LayoutMode ?? "").ToLowerInvariant();
        bool listMode = string.Equals(Config.Current.Launcher.AppsViewMode, "list", StringComparison.OrdinalIgnoreCase)
                        || mode is "sidebar" or "spotlight";
        int cols = listMode ? 1 : Math.Max(1, (int)(List.ActualWidth / tileW));
        int i = List.SelectedIndex;
        int Move(int d) => Math.Clamp(i < 0 ? 0 : i + d, 0, count - 1);
        switch (e.Key)
        {
            case Key.Right when !listMode && count > 0: Select(Move(1)); break;
            case Key.Left when !listMode && count > 0 && Search.Text.Length == 0: Select(Move(-1)); break;
            case Key.Down when count > 0: Select(i < 0 ? 0 : Move(cols)); break;
            case Key.Up when count > 0: Select(Move(-cols)); break;
            case Key.Enter:
                if (List.SelectedItem is AppEntry sel) Open(sel);
                else if (_smartAction != null && count == 0) _smartAction();
                else if (count > 0 && List.Items[0] is AppEntry first) Open(first);
                else _smartAction?.Invoke();
                break;
            default: return;
        }
        e.Handled = true;

        void Select(int idx)
        {
            List.SelectedIndex = idx;
            List.ScrollIntoView(List.SelectedItem);
        }
    }

    void Tile_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox lb && ItemsControl.ContainerFromElement(lb, (DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: AppEntry a })
            Open(a);
    }

    void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!Config.Current.Launcher.CloseOnOutsideClick) return;
        if (e.OriginalSource == Root) HideLauncher();
    }

    void Open(AppEntry a)
    {
        HideLauncher();
        Launch.Start(a.Target);
    }

    void PinLauncher_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not AppEntry a) return;
        var list = GetPinnedSource();
        if (!list.Any(x => string.Equals(x.Path, a.Target, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(new DockItem { Name = a.Name, Path = a.Target });
            try { Config.Save(); } catch { }
            LoadPinned();
            Filter();
        }
    }

    void UnpinLauncher_Click(object sender, RoutedEventArgs e)
    {
        if (Pinned.SelectedItem is not AppEntry a) return;
        var list = GetPinnedSource();
        list.RemoveAll(x => string.Equals(x.Path, a.Target, StringComparison.OrdinalIgnoreCase));
        try { Config.Save(); } catch { }
        LoadPinned();
        Filter();
    }

    void PinPinnedToDock_Click(object sender, RoutedEventArgs e)
    {
        if (Pinned.SelectedItem is AppEntry a) App.Current.PinToDock(a.Name, a.Target);
    }

    void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is AppEntry a) App.Current.PinToDock(a.Name, a.Target);
    }

    void Desktop_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is AppEntry a) App.Current.AddDesktopApp(a.Name, a.Target);
    }

    // ---------- Mitteilungen ----------
    void OnNotesChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateNotesState();

    void UpdateNotesState()
    {
        bool any = NotificationCenter.Items.Count > 0;
        ClearAll.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        NotesEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        NotesEmpty.Text = !Config.Current.NotificationsEnabled ? "Eigene Benachrichtigungen sind ausgeschaltet"
            : NotificationCenter.Running ? "Keine neuen Mitteilungen"
            : NotificationCenter.Status;
    }

    void Note_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<Button>(d) != null) return;
        if (sender is FrameworkElement { Tag: NoteItem n })
        {
            Native.AllowSetForegroundWindow(Native.ASFW_ANY);
            NotificationCenter.Open(n);
            HideLauncher();
        }
    }

    void NoteClose_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { Tag: NoteItem n }) NotificationCenter.Dismiss(n);
    }

    void ClearAll_Click(object sender, RoutedEventArgs e) => NotificationCenter.ClearAll();

    static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var p = d; p != null; p = VisualTreeHelper.GetParent(p))
            if (p is T t) return t;
        return null;
    }

    // ---------- Schnellzugriff ----------
    void Dnd_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingDnd) return;
        Config.Current.NotificationsDoNotDisturb = DndToggle.IsChecked == true;
        try { Config.Save(); } catch (Exception ex) { Config.Log(ex); }
    }

    static void ToggleDiscordWidget()
    {
        var w = Config.Current.Widget("discord");
        w.Enabled = !w.Enabled;
        try { Config.Save(); } catch { }
        App.Current.ApplySettings();
    }

    void Arrange_Click(object sender, RoutedEventArgs e) { HideLauncher(); App.Current.SetEditMode(true); }
    void Wallpaper_Click(object sender, RoutedEventArgs e) { HideLauncher(); App.Current.OpenSettings(page: "wallpaper"); }
    void Discord_Click(object sender, RoutedEventArgs e) { HideLauncher(); ToggleDiscordWidget(); }
    void Volume_Click(object sender, RoutedEventArgs e) { HideLauncher(); App.Current.OpenSettings(page: "volume"); }
    void StartMenuCfg_Click(object sender, RoutedEventArgs e) => SetEditMode(!_editMode);
    void Settings_Click(object sender, RoutedEventArgs e) { HideLauncher(); App.Current.OpenSettings(); }
    void Lock_Click(object sender, RoutedEventArgs e) { HideLauncher(); App.Current.Lock(); }
    void SignOut_Click(object sender, RoutedEventArgs e) => Power("abmelden", "/l");
    void Restart_Click(object sender, RoutedEventArgs e) => Power("neu starten", "/r /t 0");
    void Shutdown_Click(object sender, RoutedEventArgs e) => Power("herunterfahren", "/s /t 0");

    void Sleep_Click(object sender, RoutedEventArgs e)
    {
        HideLauncher();
        WF.Application.SetSuspendState(WF.PowerState.Suspend, false, false);
    }

    // ---------- Hover-Energie-Menü (Herunterfahren, Energiesparen, Neu starten, Updates laden) ----------
    void PowerArea_MouseEnter(object sender, MouseEventArgs e)
    {
        _powerHideTimer.Stop();
        ShowPowerFlyout();
    }

    void PowerArea_MouseLeave(object sender, MouseEventArgs e)
    {
        _powerHideTimer.Stop();
        _powerHideTimer.Start();
    }

    void PowerMenuToggle_Click(object sender, RoutedEventArgs e)
    {
        if (PowerFlyout.Visibility == Visibility.Visible) HidePowerFlyout();
        else ShowPowerFlyout();
    }

    void ShowPowerFlyout()
    {
        BuildPowerFlyoutItems();
        PowerFlyout.Visibility = Visibility.Visible;
    }

    void HidePowerFlyout()
    {
        PowerFlyout.Visibility = Visibility.Collapsed;
    }

    void BuildPowerFlyoutItems()
    {
        PowerFlyoutItems.Children.Clear();
        var cfg = Config.Current.Launcher;
        var iconFont = (FontFamily)FindResource("IconFont");
        bool winUpdate = WinLockPolicy.IsWindowsUpdatePending();

        void AddItem(string glyph, string label, string? sub, Action onClick, bool highlight = false)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var ic = new TextBlock
            {
                Text = glyph, FontFamily = iconFont, FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
                Foreground = highlight ? (Brush)FindResource("AccentBrush") : Brushes.White
            };
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock
            {
                Text = label, FontSize = 13, FontWeight = highlight ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = Brushes.White
            });
            if (!string.IsNullOrEmpty(sub))
                sp.Children.Add(new TextBlock { Text = sub, FontSize = 10.5, Foreground = (Brush)FindResource("SubtleTextBrush") });
            Grid.SetColumn(sp, 1);
            row.Children.Add(ic);
            row.Children.Add(sp);

            var btn = new Button
            {
                Content = row,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Style = (Style)FindResource("FlatButton"),
                Background = highlight ? (Brush)FindResource("AccentSoftBrush") : Brushes.Transparent,
                Padding = new Thickness(10, 7, 12, 7),
                Margin = new Thickness(0, 1, 0, 1)
            };
            btn.Click += (_, _) => { HidePowerFlyout(); onClick(); };
            PowerFlyoutItems.Children.Add(btn);
        }

        void AddSep() => PowerFlyoutItems.Children.Add(new Border
        {
            Height = 1, Margin = new Thickness(6, 5, 6, 5),
            Background = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255))
        });

        if (winUpdate)
        {
            AddItem("\uE895", "Aktualisieren & neu starten", "Windows-Update ist bereit", () => Power("aktualisieren und neu starten", "/r /t 0"), highlight: true);
            AddItem("\uE895", "Aktualisieren & herunterfahren", "Windows-Update beim Ausschalten installieren", () => Power("aktualisieren und herunterfahren", "/s /t 0"), highlight: true);
            AddSep();
        }

        if (cfg.ShowPowerLock) AddItem("\uE72E", "Sperren", "Win+L · Animierter Sperrbildschirm", () => { HideLauncher(); App.Current.Lock(); });
        if (cfg.ShowPowerSleep) AddItem("\uE708", "Energie sparen", "Standby-Modus", () => { HideLauncher(); WF.Application.SetSuspendState(WF.PowerState.Suspend, false, false); });
        if (cfg.ShowPowerSignOut) AddItem("\uF3B1", "Abmelden", null, () => Power("abmelden", "/l"));
        if (cfg.ShowPowerRestart) AddItem("\uE777", "Neu starten", null, () => Power("neu starten", "/r /t 0"));
        if (cfg.ShowPowerShutdown) AddItem("\uE7E8", "Herunterfahren", null, () => Power("herunterfahren", "/s /t 0"));

        AddSep();
        AddItem("\uE895", "Windows-Updates prüfen", "Windows Update öffnen", () => { HideLauncher(); Launch.Start("ms-settings:windowsupdate"); });
    }

    // ---------- 1-Klick Live-Editor direkt im Startmenü ----------
    static List<string> NormalizeRightOrder(List<string>? order)
    {
        var list = new List<string>();
        if (order != null)
            foreach (var k in order)
                if (k is "quick" or "stats" or "notes" && !list.Contains(k)) list.Add(k);
        foreach (var def in new[] { "quick", "stats", "notes" })
            if (!list.Contains(def)) list.Add(def);
        return list;
    }

    void ApplyRightPanelOrder(LauncherSettings cfg)
    {
        var order = NormalizeRightOrder(cfg.RightPanelOrder);
        var rows = new[] { RightRow0, RightRow1, RightRow2 };
        for (int i = 0; i < 3; i++)
        {
            string key = order[i];
            Border card = key switch
            {
                "quick" => QuickActionsCard,
                "stats" => SysStatsCard,
                _ => NotificationsCard
            };
            Grid.SetRow(card, i);
            rows[i].Height = key == "notes" ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            card.Margin = i < 2 ? new Thickness(0, 0, 0, 12) : new Thickness(0);
        }
    }

    void ToggleEditMode_Click(object sender, RoutedEventArgs e) => SetEditMode(!_editMode);

    void SetEditMode(bool on, bool save = true)
    {
        _editMode = on;
        EditToolbar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        QuickEditBtns.Visibility = StatsEditBtns.Visibility = NotesEditBtns.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        BtnEditMenuText.Text = on ? "Fertig" : "Bearbeiten";
        BtnEditMenu.Style = (Style)FindResource(on ? "AccentButton" : "FlatButton");
        if (on) BuildEditToolbar();
        if (save && !on) try { Config.Save(); } catch { }
        RefreshLiveCustomization();
    }

    void ApplyEditChange(Action mutate)
    {
        mutate();
        try { Config.Save(); } catch { }
        RefreshLiveCustomization();
        LoadPinned();
        LoadQuickPlaces();
        Filter();
        if (_editMode) BuildEditToolbar();
    }

    void WidgetMoveUp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key }) MoveRightWidget(key, -1);
    }

    void WidgetMoveDown_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key }) MoveRightWidget(key, +1);
    }

    void MoveRightWidget(string key, int dir)
    {
        ApplyEditChange(() =>
        {
            var cfg = Config.Current.Launcher;
            var order = NormalizeRightOrder(cfg.RightPanelOrder);
            int idx = order.IndexOf(key);
            int target = idx + dir;
            if (idx < 0 || target < 0 || target >= order.Count) return;
            (order[idx], order[target]) = (order[target], order[idx]);
            cfg.RightPanelOrder = order;
        });
    }

    void WidgetHide_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string key }) return;
        ApplyEditChange(() =>
        {
            var cfg = Config.Current.Launcher;
            if (key == "quick") cfg.ShowQuickActions = false;
            else if (key == "stats") cfg.ShowSystemStats = false;
            else if (key == "notes") cfg.ShowNotifications = false;
        });
    }

    void BuildEditToolbar()
    {
        EditToolbarContent.Children.Clear();
        var cfg = Config.Current.Launcher;
        var flatStyle = (Style)FindResource("FlatButton");
        var accentStyle = (Style)FindResource("AccentButton");

        Button Chip(string text, bool active, Action onClick)
        {
            var b = new Button
            {
                Content = text,
                Style = active ? accentStyle : flatStyle,
                Padding = new Thickness(9, 4, 9, 4),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 5, 5)
            };
            b.Click += (_, _) => onClick();
            return b;
        }

        // Zeile 1: Titel + Spalten tauschen + Bild/Video wählen + Fertig
        var top = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        top.Children.Add(new TextBlock
        {
            Text = "● Startmenü-Editor  (Ziehen = verschieben · Klick = ein/aus)",
            FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center
        });
        var topBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        topBtns.Children.Add(Chip("Spalten ⇄", cfg.SwapColumns, () => ApplyEditChange(() => cfg.SwapColumns = !cfg.SwapColumns)));
        topBtns.Children.Add(Chip("Bild / Video …", !string.IsNullOrWhiteSpace(cfg.BackgroundImage), PickMediaInEditor));
        topBtns.Children.Add(Chip("Alle Optionen", false, () => { HideLauncher(); App.Current.OpenSettings(page: "startmenu"); }));
        topBtns.Children.Add(Chip("Fertig ✓", true, () => SetEditMode(false)));
        top.Children.Add(topBtns);
        EditToolbarContent.Children.Add(top);

        // Zeile 2: Alle Module / Widgets mit 1 Klick hinzufügen oder entfernen
        var modWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        modWrap.Children.Add(Chip("Kopfzeile", cfg.ShowHeader, () => ApplyEditChange(() => cfg.ShowHeader = !cfg.ShowHeader)));
        modWrap.Children.Add(Chip("Uhr", cfg.ShowClock, () => ApplyEditChange(() => cfg.ShowClock = !cfg.ShowClock)));
        modWrap.Children.Add(Chip("Suche", cfg.ShowSearch, () => ApplyEditChange(() => cfg.ShowSearch = !cfg.ShowSearch)));
        modWrap.Children.Add(Chip("Orte", cfg.ShowQuickPlaces, () => ApplyEditChange(() => cfg.ShowQuickPlaces = !cfg.ShowQuickPlaces)));
        modWrap.Children.Add(Chip("Angeheftete", cfg.ShowPinned, () => ApplyEditChange(() => cfg.ShowPinned = !cfg.ShowPinned)));
        modWrap.Children.Add(Chip("Alle Apps", cfg.ShowAllApps, () => ApplyEditChange(() => cfg.ShowAllApps = !cfg.ShowAllApps)));
        modWrap.Children.Add(Chip("Rechte Spalte", cfg.ShowRightPanel, () => ApplyEditChange(() => cfg.ShowRightPanel = !cfg.ShowRightPanel)));
        modWrap.Children.Add(Chip("Schnellzugriff", cfg.ShowQuickActions, () => ApplyEditChange(() => { cfg.ShowQuickActions = !cfg.ShowQuickActions; if (cfg.ShowQuickActions) cfg.ShowRightPanel = true; })));
        modWrap.Children.Add(Chip("CPU / RAM", cfg.ShowSystemStats, () => ApplyEditChange(() => { cfg.ShowSystemStats = !cfg.ShowSystemStats; if (cfg.ShowSystemStats) cfg.ShowRightPanel = true; })));
        modWrap.Children.Add(Chip("Mitteilungen", cfg.ShowNotifications, () => ApplyEditChange(() => { cfg.ShowNotifications = !cfg.ShowNotifications; if (cfg.ShowNotifications) cfg.ShowRightPanel = true; })));
        modWrap.Children.Add(Chip("Profil", cfg.ShowUserProfile, () => ApplyEditChange(() => cfg.ShowUserProfile = !cfg.ShowUserProfile)));
        EditToolbarContent.Children.Add(modWrap);

        // Zeile 3: Stil, Look-Presets & Live-Transparenz
        var styleWrap = new WrapPanel();
        foreach (var (modeKey, label) in new[] { ("windows", "Win-Größe"), ("fullscreen", "Vollbild"), ("center", "Mitte"), ("left", "Links"), ("sidebar", "Sidebar"), ("spotlight", "Spotlight") })
            styleWrap.Children.Add(Chip(label, string.Equals(cfg.LayoutMode, modeKey, StringComparison.OrdinalIgnoreCase), () => ApplyEditChange(() => cfg.LayoutMode = modeKey)));

        styleWrap.Children.Add(Chip("Voller Fokus", cfg.BackgroundOpacity <= 0.01 && cfg.CardOpacity <= 0.01, () => ApplyEditChange(() =>
        {
            cfg.BackdropMode = "image"; cfg.BackgroundOpacity = 0; cfg.BackgroundImageOpacity = 1; cfg.BackgroundScrimOpacity = 0;
            cfg.CardOpacity = 0; cfg.CardBorderOpacity = 0; cfg.SearchOpacity = 0.08;
            cfg.ShowAccentGlow = false; cfg.OuterBorderVisible = false; cfg.TextShadowEnabled = true;
        })));
        styleWrap.Children.Add(Chip("Glas", cfg.BackgroundOpacity is > 0.01 and <= 0.25, () => ApplyEditChange(() =>
        {
            cfg.BackgroundOpacity = 0.08; cfg.BackgroundScrimOpacity = 0.18; cfg.CardOpacity = 0.08;
            cfg.CardBorderOpacity = 0.14; cfg.SearchOpacity = 0.14; cfg.OuterBorderVisible = true; cfg.TextShadowEnabled = true;
        })));
        styleWrap.Children.Add(Chip("Acryl", cfg.BackgroundOpacity > 0.25 && cfg.BackdropMode == "acrylic", () => ApplyEditChange(() =>
        {
            cfg.BackdropMode = "acrylic"; cfg.BackgroundOpacity = 0.80; cfg.BackgroundScrimOpacity = 0.38;
            cfg.CardOpacity = 0.09; cfg.CardBorderOpacity = 0.12; cfg.OuterBorderVisible = true;
        })));
        styleWrap.Children.Add(Chip("Schatten", cfg.TextShadowEnabled, () => ApplyEditChange(() => cfg.TextShadowEnabled = !cfg.TextShadowEnabled)));
        styleWrap.Children.Add(Chip("Rahmen", cfg.OuterBorderVisible, () => ApplyEditChange(() => cfg.OuterBorderVisible = !cfg.OuterBorderVisible)));
        styleWrap.Children.Add(Chip("Glow", cfg.ShowAccentGlow, () => ApplyEditChange(() => cfg.ShowAccentGlow = !cfg.ShowAccentGlow)));
        EditToolbarContent.Children.Add(styleWrap);

        // Zeile 4: Kompakte Live-Slider für Farbe, Karten & Abdunklung
        var sliders = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        void AddMiniSlider(string name, double min, double max, double cur, Action<double> set)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 2), VerticalAlignment = VerticalAlignment.Center };
            var lbl = new TextBlock { Text = $"{name}: {(cur <= 0.005 ? "Aus" : $"{cur * 100:0}%")}", FontSize = 11, Foreground = Brushes.White, Width = 86, VerticalAlignment = VerticalAlignment.Center };
            var sl = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(cur, min, max), Width = 84, VerticalAlignment = VerticalAlignment.Center, SmallChange = 0.02, LargeChange = 0.1 };
            sl.ValueChanged += (_, ev) =>
            {
                double v = Math.Round(ev.NewValue, 2);
                lbl.Text = $"{name}: {(v <= 0.005 ? "Aus" : $"{v * 100:0}%")}";
                set(v);
                RefreshLiveCustomization();
            };
            sl.PreviewMouseLeftButtonUp += (_, _) => { try { Config.Save(); } catch { } };
            sp.Children.Add(lbl);
            sp.Children.Add(sl);
            sliders.Children.Add(sp);
        }
        AddMiniSlider("Farbe", 0, 1, cfg.BackgroundOpacity, v => cfg.BackgroundOpacity = v);
        AddMiniSlider("Karten", 0, 0.85, cfg.CardOpacity, v => { cfg.CardOpacity = v; cfg.CardBorderOpacity = v <= 0.01 ? 0 : Math.Min(0.4, v + 0.05); });
        AddMiniSlider("Schleier", 0, 0.85, cfg.BackgroundScrimOpacity, v => cfg.BackgroundScrimOpacity = v);
        EditToolbarContent.Children.Add(sliders);
    }

    void PickMediaInEditor()
    {
        _suppressDeactivateClose = true;
        try
        {
            var d = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Bilder & Videos|*.mp4;*.m4v;*.wmv;*.mov;*.avi;*.mkv;*.webm;*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.jfif|Alle Dateien|*.*"
            };
            if (d.ShowDialog(this) == true)
            {
                string imported;
                try { imported = WallpaperEngine.Import(d.FileName); }
                catch { imported = d.FileName; }
                ApplyEditChange(() =>
                {
                    Config.Current.Launcher.BackgroundImage = imported;
                    Config.Current.Launcher.BackdropMode = "image";
                });
            }
        }
        finally
        {
            _openingGuardUntil = Environment.TickCount64 + 350;
            _suppressDeactivateClose = false;
            Native.ForceForeground(this);
        }
    }

    void Power(string what, string args)
    {
        HideLauncher();
        if (!Config.Current.Launcher.ConfirmPowerActions ||
            MessageBox.Show($"Wirklich {what}? Nicht gespeicherte Arbeit geht verloren.", "FancyEngine",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            Launch.Run("shutdown.exe", args);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}
