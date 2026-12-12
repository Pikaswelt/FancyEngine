using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace FancyEngine;

/// <summary>
/// Anpassbare Windows-11-Such-Oberfläche (1:1-Look mit „Aktuelle Suchen“, Hover-Aktionen, Live-App-Suche,
/// Windows-Einstellungen, Rechner, Websuche, eigenem Hintergrundbild/-video, freier Größe &amp; Live-Anpassung).
/// </summary>
public partial class SearchWindow : Window
{
    static readonly Regex MathExprRx = new(@"^[\d\s\+\-\*\/\(\)\.,%]+$", RegexOptions.Compiled);
    const int DWMWA_CLOAK = 13;

    static readonly (string Title, string Keywords, string Target, string Glyph)[] BuiltInSettings =
    [
        ("Anzeige-Einstellungen", "display monitor bildschirm auflösung hz helligkeit", "ms-settings:display", "\uE7F4"),
        ("Sound-Einstellungen", "audio ton lautstärke mikrofon kopfhörer", "ms-settings:sound", "\uE767"),
        ("Bluetooth & Geräte", "bluetooth geräte maus tastatur controller", "ms-settings:bluetooth", "\uE702"),
        ("WLAN & Netzwerk", "wifi wlan internet netzwerk ethernet", "ms-settings:network-status", "\uE701"),
        ("Windows Update", "update aktualisieren windows", "ms-settings:windowsupdate", "\uE895"),
        ("Installierte Apps", "apps programme deinstallieren", "ms-settings:appsfeatures", "\uE71D"),
        ("Personalisierung", "design farbe hintergrund taskleiste sperrbildschirm", "ms-settings:personalization", "\uE771"),
        ("Speicher", "speicher festplatte laufwerk datenträger", "ms-settings:storagesense", "\uEDA2"),
        ("Task-Manager", "taskmgr prozesse leistung cpu ram gpu", "taskmgr.exe", "\uE9D9"),
        ("Systemsteuerung", "control panel systemsteuerung", "control.exe", "\uE713"),
        ("Eingabeaufforderung (CMD)", "cmd konsole terminal eingabeaufforderung", "cmd.exe", "\uE756"),
        ("Windows PowerShell", "powershell terminal ps", "powershell.exe", "\uE756"),
        ("Datei-Explorer", "explorer dateien ordner", "explorer.exe", "\uE8B7"),
        ("Geräte-Manager", "devmgmt treiber geräte hardware", "devmgmt.msc", "\uE7F4"),
        ("FancyEngine Einstellungen", "fancyengine einstellungen settings", "fancy:settings", "\uE790"),
    ];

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

    sealed class SearchResultVm
    {
        public string Title { get; init; } = "";
        public string Subtitle { get; init; } = "";
        public string Target { get; init; } = "";
        public string Kind { get; init; } = "app";
        public string TimeAgo { get; init; } = "";
        public ImageSource? Icon { get; init; }
        public string Glyph { get; init; } = "\uE721";
        public bool IsPinned { get; init; }
        public bool IsRecentRow { get; init; }
        public Action? CustomAction { get; init; }
        public SearchRecentItem? RecentRef { get; init; }

        public Visibility IconVisibility => Icon != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility GlyphVisibility => Icon == null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PinnedBadgeVisibility => IsPinned ? Visibility.Visible : Visibility.Collapsed;
        public Visibility TimeVisibility => !string.IsNullOrEmpty(TimeAgo) ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ActionLocationVisibility => Kind is "app" or "folder" or "web" ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ActionPinVisibility => IsRecentRow || Kind is "app" or "setting" or "folder" ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ActionRemoveVisibility => IsRecentRow ? Visibility.Visible : Visibility.Collapsed;
        public string PinTooltip => IsPinned ? "Lösen" : "Oben anheften";
    }

    List<AppEntry> _allApps = new();
    bool _prewarmed;
    int _openSeq;
    long _openingGuardUntil;
    bool _suppressDeactivateClose;
    bool _suppressQueryChanged;
    bool _quickCustomizeOpen;
    Native.RECT? _anchorRect;
    double _cardInnerRadius;
    (double W, double H, double R) _lastClipKey;
    string? _loadedBgMedia;
    bool _bgIsVideo;
    bool _bgVideoOpened;
    bool _videoPlaying;
    System.Drawing.Rectangle _lastBounds;

    // Ziehen zum Verschieben
    bool _dragCandidate;
    bool _draggingCard;
    Point _dragStartScreen;
    double _dragOriginX, _dragOriginY;

    // Ziehen an Ecke zum Größe ändern
    bool _resizingCard;
    Point _resizeStartScreen;
    double _resizeOrigW, _resizeOrigH;

    public SearchWindow()
    {
        InitializeComponent();

        CustomBgVideo.MediaOpened += (_, _) =>
        {
            _bgVideoOpened = true;
            if (CustomBgVideo.NaturalVideoWidth > 0) CustomBgVideo.Opacity = 1;
            if (!IsVisible) { try { CustomBgVideo.Pause(); } catch { } _videoPlaying = false; }
        };
        CustomBgVideo.MediaEnded += (_, _) =>
        {
            if (_bgIsVideo && IsVisible) { CustomBgVideo.Position = TimeSpan.Zero; CustomBgVideo.Play(); }
        };

        SourceInitialized += (_, _) =>
        {
            Native.AddExStyle(this, Native.WS_EX_TOOLWINDOW);
            SetCloaked(true);
            var scr = Native.PrimaryScreenBounds();
            _lastBounds = scr;
            Native.PlaceOn(this, scr);
            ApplyWindowBackdrop(Config.Current.Search);
        };

        Deactivated += (_, _) =>
        {
            if (_suppressDeactivateClose || Environment.TickCount64 < _openingGuardUntil || TaskbarShellHook.RecentlyInterceptedSearch)
                return;
            if (Config.Current.Search.CloseOnOutsideClick)
                HideSearch();
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (!string.IsNullOrEmpty(QueryBox.Text))
                {
                    QueryBox.Text = "";
                    QueryBox.Focus();
                }
                else if (_quickCustomizeOpen)
                {
                    SetQuickCustomize(false);
                }
                else
                {
                    HideSearch();
                }
                e.Handled = true;
            }
        };

        Closed += (_, _) => StopBgVideo(release: true);
    }

    void SetCloaked(bool cloaked)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            Native.SetDwmAttributeInt(hwnd, DWMWA_CLOAK, cloaked ? 1 : 0);
    }

    public async void Prewarm()
    {
        if (_prewarmed) return;
        _prewarmed = true;
        try
        {
            ApplyCustomization(Config.Current.Search);
            if (_allApps.Count == 0)
                _allApps = await AppIndex.GetAsync();
            EnsureSeededRecent();
            var helper = new System.Windows.Interop.WindowInteropHelper(this);
            if (helper.Handle == IntPtr.Zero) helper.EnsureHandle();
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    internal async void ShowSearch(Native.RECT? anchorRect = null, bool openCustomizer = false)
    {
        int seq = ++_openSeq;
        _anchorRect = anchorRect is { right: > 0 } r ? r : TaskbarShellHook.GetPrimarySearchRect();
        var scr = Native.PrimaryScreenBounds();
        var cfg = Config.Current.Search;
        _openingGuardUntil = Environment.TickCount64 + 280;

        SetCloaked(true);
        Root.BeginAnimation(OpacityProperty, null);
        Slide.BeginAnimation(TranslateTransform.YProperty, null);
        Root.Opacity = 0;
        Slide.Y = 18;

        ApplyCustomization(cfg);

        if (QueryBox.Text.Length > 0)
        {
            _suppressQueryChanged = true;
            QueryBox.Text = "";
            _suppressQueryChanged = false;
        }
        QueryPlaceholder.Visibility = Visibility.Visible;
        ClearQueryBtn.Visibility = Visibility.Collapsed;
        SetQuickCustomize(openCustomizer);

        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        bool firstShow = hwnd == IntPtr.Zero;
        if (firstShow)
        {
            double dpiX = SystemParameters.PrimaryScreenWidth > 0 && scr.Width > 0 ? scr.Width / SystemParameters.PrimaryScreenWidth : 1.0;
            double dpiY = SystemParameters.PrimaryScreenHeight > 0 && scr.Height > 0 ? scr.Height / SystemParameters.PrimaryScreenHeight : 1.0;
            Left = scr.X / Math.Max(0.5, dpiX);
            Top = scr.Y / Math.Max(0.5, dpiY);
            Width = scr.Width / Math.Max(0.5, dpiX);
            Height = scr.Height / Math.Max(0.5, dpiY);
        }
        else if (_lastBounds != scr)
        {
            _lastBounds = scr;
            Native.PlaceOn(this, scr);
        }

        if (_bgIsVideo) ResumeBgVideo();

        RefreshList();

        Show();
        UpdateLayout();
        UpdateCardClip();
        UpdateMediaTransform(cfg);

        Native.ForceForeground(this);
        QueryBox.Focus();
        QueryBox.CaretIndex = QueryBox.Text.Length;

        int waitFrames = firstShow ? 2 : 1;
        int frames = 0;
        void OnRender(object? s, EventArgs e)
        {
            if (++frames < waitFrames) return;
            CompositionTarget.Rendering -= OnRender;
            if (seq != _openSeq || !IsVisible) return;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(150);
            Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
            Slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(18, 0, dur) { EasingFunction = ease });
            SetCloaked(false);
        }
        CompositionTarget.Rendering += OnRender;

        if (_allApps.Count == 0)
        {
            try { _allApps = await AppIndex.GetAsync(); }
            catch (Exception ex) { Config.Log(ex); }
            if (seq == _openSeq)
            {
                EnsureSeededRecent();
                RefreshList();
            }
        }
    }

    public void HideSearch()
    {
        ++_openSeq;
        _dragCandidate = _draggingCard = _resizingCard = false;
        if (SearchCard.IsMouseCaptured) SearchCard.ReleaseMouseCapture();
        if (ResizeGripTopRight.IsMouseCaptured) ResizeGripTopRight.ReleaseMouseCapture();
        SetQuickCustomize(false);
        SetCloaked(true);
        PauseBgVideo();
        Root.BeginAnimation(OpacityProperty, null);
        Slide.BeginAnimation(TranslateTransform.YProperty, null);
        Root.Opacity = 0;
        Hide();
    }

    public void RefreshLiveCustomization()
    {
        ApplyCustomization(Config.Current.Search);
        if (IsVisible)
        {
            ApplyWindowBackdrop(Config.Current.Search);
            UpdateCardClip();
            UpdateMediaTransform(Config.Current.Search);
            RefreshList();
        }
    }

    // =====================================================================
    //  Optik, Größe, Position & Hintergrundbild/-video
    // =====================================================================
    void ApplyCustomization(SearchSettings cfg)
    {
        var wa = SystemParameters.WorkArea;
        double leftInset = Math.Max(0, wa.Left);
        double topInset = Math.Max(0, wa.Top);
        double rightInset = Math.Max(0, SystemParameters.PrimaryScreenWidth - wa.Right);
        double bottomInset = Math.Max(0, SystemParameters.PrimaryScreenHeight - wa.Bottom);

        double w = Math.Clamp(cfg.Width, 440, Math.Min(1200, wa.Width - 24));
        double h = Math.Clamp(cfg.Height, 360, Math.Min(960, wa.Height - 24));
        double r = Math.Clamp(cfg.CornerRadius, 0, 32);

        SearchCard.Width = w;
        SearchCard.Height = h;
        SearchCard.CornerRadius = new CornerRadius(r);
        double borderThick = !cfg.OuterBorderVisible ? 0 : (cfg.AccentBorder ? 1.5 : 1);
        _cardInnerRadius = Math.Max(0, r - borderThick);

        string align = (cfg.AlignMode ?? "auto").ToLowerInvariant();
        if (align == "left")
        {
            SearchCard.HorizontalAlignment = HorizontalAlignment.Left;
            SearchCard.VerticalAlignment = VerticalAlignment.Bottom;
            SearchCard.Margin = new Thickness(leftInset + 12, topInset + 12, rightInset + 12, bottomInset + 12);
        }
        else if (align == "auto" && _anchorRect is { right: > 0 } anchor)
        {
            var scr = Native.PrimaryScreenBounds();
            double dpiX = SystemParameters.PrimaryScreenWidth > 0 && scr.Width > 0 ? scr.Width / SystemParameters.PrimaryScreenWidth : 1.0;
            double anchorCenterDip = ((anchor.left + anchor.right) / 2.0 - scr.X) / Math.Max(0.5, dpiX);
            double desiredLeft = Math.Clamp(anchorCenterDip - w / 2.0, leftInset + 12, Math.Max(leftInset + 12, SystemParameters.PrimaryScreenWidth - rightInset - w - 12));
            SearchCard.HorizontalAlignment = HorizontalAlignment.Left;
            SearchCard.VerticalAlignment = VerticalAlignment.Bottom;
            SearchCard.Margin = new Thickness(desiredLeft, topInset + 12, 0, bottomInset + 12);
        }
        else
        {
            SearchCard.HorizontalAlignment = HorizontalAlignment.Center;
            SearchCard.VerticalAlignment = VerticalAlignment.Bottom;
            SearchCard.Margin = new Thickness(leftInset, topInset + 12, rightInset, bottomInset + 12);
        }

        DragShift.X = cfg.CustomOffsetX ?? 0;
        DragShift.Y = cfg.CustomOffsetY ?? 0;

        // Farbe & Deckkraft
        var bgCol = Theme.TryParse(cfg.BackgroundColor, out var parsed) ? parsed : Color.FromRgb(0x20, 0x20, 0x24);
        byte alpha = (byte)Math.Clamp(Math.Round(Math.Clamp(cfg.BackgroundOpacity, 0.0, 1.0) * 255), 0, 255);
        if (string.Equals(cfg.BackdropMode, "solid", StringComparison.OrdinalIgnoreCase)) alpha = 255;

        SearchCard.Background = alpha == 0
            ? new SolidColorBrush(Color.FromArgb(1, 0, 0, 0))
            : new SolidColorBrush(Color.FromArgb(alpha, bgCol.R, bgCol.G, bgCol.B));

        if (borderThick <= 0) SearchCard.BorderBrush = Brushes.Transparent;
        else if (cfg.AccentBorder) SearchCard.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        else SearchCard.BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255));
        SearchCard.BorderThickness = new Thickness(borderThick);

        Body.Effect = cfg.TextShadowEnabled ? ReadableShadow : null;

        // Eigenes Hintergrundbild oder -video
        var mode = (cfg.BackdropMode ?? "acrylic").ToLowerInvariant();
        bool wantMedia = mode is "image" or "video" or "media" &&
                         !string.IsNullOrWhiteSpace(cfg.BackgroundImage) &&
                         File.Exists(cfg.BackgroundImage);
        if (wantMedia)
        {
            var fullPath = Path.GetFullPath(cfg.BackgroundImage!);
            bool isVid = WallpaperEngine.IsVideo(fullPath);
            if (!string.Equals(_loadedBgMedia, fullPath, StringComparison.OrdinalIgnoreCase) || _bgIsVideo != isVid)
            {
                _loadedBgMedia = fullPath;
                _bgIsVideo = isVid;
                if (isVid)
                {
                    try { CustomBgImage.Source = IconLoader.Thumbnail(fullPath, 1600); } catch { CustomBgImage.Source = null; }
                    try
                    {
                        _bgVideoOpened = false;
                        CustomBgVideo.Stop();
                        CustomBgVideo.Opacity = 0;
                        CustomBgVideo.Source = new Uri(fullPath, UriKind.Absolute);
                        CustomBgVideo.IsMuted = cfg.BackgroundVideoMuted;
                        CustomBgVideo.Visibility = Visibility.Visible;
                    }
                    catch (Exception ex) { Config.Log(ex); }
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
                        bi.DecodePixelWidth = 1600;
                        bi.UriSource = new Uri(fullPath, UriKind.Absolute);
                        bi.EndInit();
                        bi.Freeze();
                        CustomBgImage.Source = bi;
                    }
                    catch { CustomBgImage.Source = null; }
                }
            }
            MediaBgLayer.Opacity = Math.Clamp(cfg.BackgroundImageOpacity, 0.05, 1.0);
            MediaBgLayer.Visibility = Visibility.Visible;
            CustomBgScrim.Opacity = Math.Clamp(cfg.BackgroundScrimOpacity, 0.0, 0.90);
            CustomBgScrim.Visibility = CustomBgScrim.Opacity > 0.01 ? Visibility.Visible : Visibility.Collapsed;
            if (isVid && IsVisible) ResumeBgVideo();
        }
        else
        {
            _loadedBgMedia = null;
            _bgIsVideo = false;
            StopBgVideo(release: true);
            CustomBgImage.Source = null;
            MediaBgLayer.Visibility = Visibility.Collapsed;
            CustomBgScrim.Visibility = Visibility.Collapsed;
        }

        HeaderRow.Cursor = cfg.AllowDragMove ? Cursors.SizeAll : Cursors.Arrow;
        UpdateMediaTransform(cfg);
    }

    void ApplyWindowBackdrop(SearchSettings cfg)
    {
        // Fenster selbst bleibt transparent (AllowsTransparency=True), Backdrop liegt im SearchCard-Look
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        Native.SetAccent(hwnd, 0, 0, 0);
    }

    void CardInner_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateCardClip();
        UpdateMediaTransform(Config.Current.Search);
    }

    void UpdateCardClip()
    {
        double w = CardInner.ActualWidth;
        double h = CardInner.ActualHeight;
        if (w <= 0 || h <= 0) return;
        double r = Math.Max(0, _cardInnerRadius);
        var key = (Math.Round(w, 1), Math.Round(h, 1), Math.Round(r, 1));
        if (key == _lastClipKey && CardInner.Clip != null) return;
        _lastClipKey = key;
        var geo = new RectangleGeometry(new Rect(0, 0, w, h), r, r);
        geo.Freeze();
        CardInner.Clip = geo;
    }

    void UpdateMediaTransform(SearchSettings cfg)
    {
        if (MediaBgLayer.Visibility != Visibility.Visible) return;
        double scale = Math.Clamp(cfg.BackgroundMediaScale <= 0 ? 1.0 : cfg.BackgroundMediaScale, 1.0, 2.5);
        double ox = Math.Clamp(cfg.BackgroundMediaOffsetX, -1.0, 1.0);
        double oy = Math.Clamp(cfg.BackgroundMediaOffsetY, -1.0, 1.0);
        double w = CardInner.ActualWidth > 10 ? CardInner.ActualWidth : cfg.Width;
        double h = CardInner.ActualHeight > 10 ? CardInner.ActualHeight : cfg.Height;
        MediaScale.ScaleX = scale;
        MediaScale.ScaleY = scale;
        MediaShift.X = ox * Math.Max(w * 0.25, w * 0.5 * (scale - 1.0));
        MediaShift.Y = oy * Math.Max(h * 0.25, h * 0.5 * (scale - 1.0));
    }

    void ResumeBgVideo()
    {
        if (!_bgIsVideo || CustomBgVideo.Source == null) return;
        try
        {
            CustomBgVideo.IsMuted = Config.Current.Search.BackgroundVideoMuted;
            CustomBgVideo.Visibility = Visibility.Visible;
            if (_bgVideoOpened && CustomBgVideo.NaturalVideoWidth > 0) CustomBgVideo.Opacity = 1;
            CustomBgVideo.Play();
            _videoPlaying = true;
        }
        catch { }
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
        try
        {
            CustomBgVideo.Stop();
            if (release) { CustomBgVideo.Close(); CustomBgVideo.Source = null; }
        }
        catch { }
        CustomBgVideo.Opacity = 0;
        CustomBgVideo.Visibility = Visibility.Collapsed;
    }

    // =====================================================================
    //  Aktuelle Suchen & Live-Suche
    // =====================================================================
    void EnsureSeededRecent()
    {
        var cfg = Config.Current.Search;
        if (cfg.RecentItems.Count > 0) return;

        // Beim ersten Start sinnvoll aus Dock & installierten Apps vorbefüllen, damit die Liste direkt lebendig ist
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int daysAgo = 0;
        foreach (var d in Config.Current.DockItems)
        {
            if (string.IsNullOrWhiteSpace(d.Name) || string.IsNullOrWhiteSpace(d.Path)) continue;
            if (!seen.Add(d.Name)) continue;
            cfg.RecentItems.Add(new SearchRecentItem
            {
                Title = d.Name,
                Subtitle = "App",
                Target = d.Path,
                Kind = "app",
                LastUsedUtc = DateTime.UtcNow.AddDays(-daysAgo)
            });
            daysAgo++;
            if (cfg.RecentItems.Count >= 10) break;
        }
        foreach (var a in _allApps)
        {
            if (cfg.RecentItems.Count >= 12) break;
            if (!seen.Add(a.Name)) continue;
            cfg.RecentItems.Add(new SearchRecentItem
            {
                Title = a.Name,
                Subtitle = "App",
                Target = a.Target,
                Kind = "app",
                LastUsedUtc = DateTime.UtcNow.AddDays(-daysAgo)
            });
            daysAgo++;
        }
    }

    void RecordRecent(string title, string subtitle, string target, string kind)
    {
        var cfg = Config.Current.Search;
        var existing = cfg.RecentItems.FirstOrDefault(r =>
            string.Equals(r.Target, target, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.Title, title, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.LastUsedUtc = DateTime.UtcNow;
            existing.Subtitle = subtitle;
        }
        else
        {
            cfg.RecentItems.Insert(0, new SearchRecentItem
            {
                Title = title,
                Subtitle = subtitle,
                Target = target,
                Kind = kind,
                LastUsedUtc = DateTime.UtcNow
            });
        }

        // Ungepinnte alte Einträge begrenzen
        int max = Math.Clamp(cfg.MaxRecentItems, 6, 30);
        while (cfg.RecentItems.Count > max)
        {
            var lastUnpinned = cfg.RecentItems.LastOrDefault(x => !x.Pinned);
            if (lastUnpinned == null) break;
            cfg.RecentItems.Remove(lastUnpinned);
        }
        try { Config.Save(); } catch { }
    }

    void RefreshList()
    {
        var cfg = Config.Current.Search;
        var q = QueryBox.Text.Trim();
        var items = new List<SearchResultVm>();

        if (string.IsNullOrEmpty(q))
        {
            SectionHeader.Text = "Aktuelle Suchen";
            EnsureSeededRecent();

            var ordered = cfg.RecentItems
                .OrderByDescending(r => r.Pinned)
                .ThenByDescending(r => r.LastUsedUtc)
                .Take(Math.Clamp(cfg.MaxRecentItems, 6, 30));

            foreach (var r in ordered)
            {
                ImageSource? icon = r.Kind == "app" ? ResolveAppIcon(r.Target, r.Title) : null;
                string glyph = r.Kind switch
                {
                    "web" => "\uE721",
                    "setting" => "\uE713",
                    "folder" => "\uE8B7",
                    _ => "\uE71D"
                };
                items.Add(new SearchResultVm
                {
                    Title = r.Title,
                    Subtitle = r.Subtitle,
                    Target = r.Target,
                    Kind = r.Kind,
                    TimeAgo = cfg.ShowRecentTimestamps ? FormatTimeAgo(r.LastUsedUtc) : "",
                    Icon = icon,
                    Glyph = glyph,
                    IsPinned = r.Pinned,
                    IsRecentRow = true,
                    RecentRef = r
                });
            }
        }
        else
        {
            SectionHeader.Text = "Suchergebnisse";

            // 1) Live-Rechner
            if (cfg.EnableCalculator && TryEvalMath(q, out var calcResult))
            {
                items.Add(new SearchResultVm
                {
                    Title = $"= {calcResult}",
                    Subtitle = "Rechner · Klicken oder Enter zum Kopieren",
                    Target = calcResult,
                    Kind = "calc",
                    Glyph = "\uE8EF",
                    CustomAction = () =>
                    {
                        try { Clipboard.SetText(calcResult); } catch { }
                        HideSearch();
                    }
                });
            }

            // 2) Installierte Apps (Präfix-Treffer zuerst)
            var appHits = _allApps
                .Where(a => a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase))
                .OrderByDescending(a => a.Name.StartsWith(q, StringComparison.CurrentCultureIgnoreCase))
                .ThenBy(a => a.Name.Length)
                .Take(10);

            foreach (var a in appHits)
            {
                items.Add(new SearchResultVm
                {
                    Title = a.Name,
                    Subtitle = "App",
                    Target = a.Target,
                    Kind = "app",
                    Icon = a.Icon ?? IconLoader.Load(a.Target, 48)
                });
            }

            // 3) Windows-Einstellungen & System-Tools
            foreach (var s in BuiltInSettings)
            {
                if (s.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                    s.Keywords.Contains(q, StringComparison.CurrentCultureIgnoreCase))
                {
                    items.Add(new SearchResultVm
                    {
                        Title = s.Title,
                        Subtitle = "Einstellung",
                        Target = s.Target,
                        Kind = "setting",
                        Glyph = s.Glyph
                    });
                }
            }

            // 4) Schnell-Ordner
            foreach (var place in Config.Current.Launcher.QuickPlaces ?? LauncherSettings.DefaultQuickPlaces())
            {
                if (place.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase))
                {
                    items.Add(new SearchResultVm
                    {
                        Title = place.Name,
                        Subtitle = "Ordner",
                        Target = place.Path,
                        Kind = "folder",
                        Glyph = "\uE8B7"
                    });
                }
            }

            // 5) Websuche (Bing / Google / DuckDuckGo)
            if (cfg.ShowWebSuggestions)
            {
                var (engineName, url) = BuildWebSearch(cfg.SearchEngine, q);
                items.Add(new SearchResultVm
                {
                    Title = q,
                    Subtitle = engineName,
                    Target = url,
                    Kind = "web",
                    Glyph = "\uE721"
                });
            }
        }

        ResultsList.ItemsSource = items;
        if (items.Count > 0 && !string.IsNullOrEmpty(q))
            ResultsList.SelectedIndex = 0;
    }

    ImageSource? ResolveAppIcon(string target, string title)
    {
        var match = _allApps.FirstOrDefault(a =>
            string.Equals(a.Target, target, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a.Name, title, StringComparison.OrdinalIgnoreCase));
        if (match?.Icon != null) return match.Icon;
        if (!string.IsNullOrWhiteSpace(target)) return IconLoader.Load(target, 48);
        return null;
    }

    static (string Label, string Url) BuildWebSearch(string? engine, string query)
    {
        var enc = Uri.EscapeDataString(query);
        return (engine ?? "bing").ToLowerInvariant() switch
        {
            "google" => ("Google-Websuche", $"https://www.google.com/search?q={enc}"),
            "duckduckgo" => ("DuckDuckGo-Websuche", $"https://duckduckgo.com/?q={enc}"),
            _ => ("Microsoft Bing-Websuche", $"https://www.bing.com/search?q={enc}")
        };
    }

    static string FormatTimeAgo(DateTime utc)
    {
        var days = (int)Math.Floor((DateTime.Now.Date - utc.ToLocalTime().Date).TotalDays);
        if (days <= 0) return "Heute";
        if (days == 1) return "1 Tag zuvor";
        return $"{days} Tage zuvor";
    }

    static bool TryEvalMath(string expr, out string result)
    {
        result = "";
        if (expr.Length < 3 || !MathExprRx.IsMatch(expr) || !expr.Any(c => c is '+' or '-' or '*' or '/'))
            return false;
        try
        {
            var normalized = expr.Replace(',', '.').Replace("%", "/100.0");
            var val = new DataTable().Compute(normalized, null);
            if (val is IConvertible c)
            {
                double d = Convert.ToDouble(c, CultureInfo.InvariantCulture);
                if (double.IsFinite(d))
                {
                    result = Math.Abs(d - Math.Round(d)) < 1e-9
                        ? Math.Round(d).ToString("0", CultureInfo.CurrentCulture)
                        : d.ToString("0.######", CultureInfo.CurrentCulture);
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    void ExecuteItem(SearchResultVm item)
    {
        if (item.CustomAction != null)
        {
            item.CustomAction();
            return;
        }
        if (string.Equals(item.Target, "fancy:settings", StringComparison.OrdinalIgnoreCase))
        {
            HideSearch();
            App.Current.OpenSettings();
            return;
        }
        if (item.Kind != "calc")
            RecordRecent(item.Title, item.Subtitle, item.Target, item.Kind);
        HideSearch();
        Launch.Start(item.Target);
    }

    // =====================================================================
    //  Eingabe & Zeilen-Aktionen
    // =====================================================================
    void QueryBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressQueryChanged) return;
        bool empty = string.IsNullOrEmpty(QueryBox.Text);
        QueryPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearQueryBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        RefreshList();
    }

    void ClearQuery_Click(object sender, RoutedEventArgs e)
    {
        QueryBox.Text = "";
        QueryBox.Focus();
    }

    void QueryBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && ResultsList.Items.Count > 0)
        {
            ResultsList.SelectedIndex = Math.Min(ResultsList.Items.Count - 1, ResultsList.SelectedIndex + 1);
            ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && ResultsList.Items.Count > 0)
        {
            ResultsList.SelectedIndex = Math.Max(0, ResultsList.SelectedIndex - 1);
            ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (ResultsList.SelectedItem is SearchResultVm sel)
                ExecuteItem(sel);
            else if (ResultsList.Items.Count > 0 && ResultsList.Items[0] is SearchResultVm first)
                ExecuteItem(first);
            e.Handled = true;
        }
    }

    void ResultsList_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Klicks auf die 3 rechten Hover-Buttons nicht als Zeilen-Start ausführen
        for (var p = e.OriginalSource as DependencyObject; p != null; p = VisualTreeHelper.GetParent(p))
            if (p is System.Windows.Controls.Primitives.ButtonBase) return;

        if (ResultsList.SelectedItem is SearchResultVm item)
            ExecuteItem(item);
    }

    void RowOpenLocation_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { Tag: SearchResultVm item }) return;
        if (item.Kind == "web")
        {
            try { Clipboard.SetText(item.Target); } catch { }
            return;
        }
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(item.Target);
            if (File.Exists(expanded))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{expanded}\"") { UseShellExecute = true })?.Dispose();
            else if (Directory.Exists(expanded))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{expanded}\"") { UseShellExecute = true })?.Dispose();
            else
                ExecuteItem(item);
            HideSearch();
        }
        catch { }
    }

    void RowPin_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { Tag: SearchResultVm item }) return;
        var cfg = Config.Current.Search;
        if (item.RecentRef != null)
        {
            item.RecentRef.Pinned = !item.RecentRef.Pinned;
        }
        else
        {
            cfg.RecentItems.Insert(0, new SearchRecentItem
            {
                Title = item.Title,
                Subtitle = item.Subtitle,
                Target = item.Target,
                Kind = item.Kind,
                LastUsedUtc = DateTime.UtcNow,
                Pinned = true
            });
        }
        try { Config.Save(); } catch { }
        RefreshList();
    }

    void RowRemove_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { Tag: SearchResultVm item } || item.RecentRef == null) return;
        Config.Current.Search.RecentItems.Remove(item.RecentRef);
        try { Config.Save(); } catch { }
        RefreshList();
    }

    void OpenSearchSettings_Click(object sender, RoutedEventArgs e)
    {
        HideSearch();
        App.Current.OpenSettings(page: "search");
    }

    // =====================================================================
    //  Live-Schnell-Anpassung (Hintergrundbild, Größe, Deckkraft, Ecken)
    // =====================================================================
    void ToggleQuickCustomize_Click(object sender, RoutedEventArgs e) => SetQuickCustomize(!_quickCustomizeOpen);

    void SetQuickCustomize(bool on)
    {
        _quickCustomizeOpen = on;
        QuickCustomizeBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on) BuildQuickCustomizeBar();
    }

    void BuildQuickCustomizeBar()
    {
        var cfg = Config.Current.Search;
        QuickCustomizeContent.Children.Clear();

        void ApplyLive()
        {
            ApplyCustomization(cfg);
            UpdateCardClip();
            UpdateMediaTransform(cfg);
            try { Config.Save(); } catch { }
        }

        // Zeile 1: Hintergrundbild wählen / entfernen + Vollständige Einstellungen
        var topBtns = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        Button MakeBtn(string text, Action click, bool accent = false)
        {
            var b = new Button
            {
                Content = text,
                Style = (Style)FindResource(accent ? "AccentButton" : "FlatButton"),
                Padding = new Thickness(11, 5, 11, 5),
                FontSize = 12,
                Margin = new Thickness(0, 0, 6, 4)
            };
            b.Click += (_, _) => click();
            return b;
        }

        topBtns.Children.Add(MakeBtn("Hintergrundbild / Video …", () =>
        {
            _suppressDeactivateClose = true;
            try
            {
                var d = new OpenFileDialog
                {
                    Filter = "Bilder & Videos|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.mp4;*.webm;*.mov;*.wmv|Alle Dateien|*.*"
                };
                if (d.ShowDialog(this) == true)
                {
                    try { cfg.BackgroundImage = WallpaperEngine.Import(d.FileName); }
                    catch { cfg.BackgroundImage = d.FileName; }
                    cfg.BackdropMode = "image";
                    ApplyLive();
                    BuildQuickCustomizeBar();
                }
            }
            finally { _suppressDeactivateClose = false; Native.ForceForeground(this); }
        }, accent: true));

        if (!string.IsNullOrWhiteSpace(cfg.BackgroundImage))
        {
            topBtns.Children.Add(MakeBtn("Bild entfernen", () =>
            {
                cfg.BackgroundImage = null;
                cfg.BackdropMode = "acrylic";
                ApplyLive();
                BuildQuickCustomizeBar();
            }));
        }

        topBtns.Children.Add(MakeBtn("Position zurücksetzen", () =>
        {
            cfg.CustomOffsetX = null;
            cfg.CustomOffsetY = null;
            ApplyLive();
        }));
        topBtns.Children.Add(MakeBtn("Alle Optionen →", () => { HideSearch(); App.Current.OpenSettings(page: "search"); }));
        QuickCustomizeContent.Children.Add(topBtns);

        // Zeile 2: Kompakte Regler (Breite, Höhe, Deckkraft, Abdunklung, Ecken)
        UIElement SliderRow(string label, double min, double max, double val, double step, Func<double, string> fmt, Action<double> onChange)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });

            var l = new TextBlock { Text = label, FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center };
            var sl = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(val, min, max), TickFrequency = step, IsSnapToTickEnabled = step > 0, VerticalAlignment = VerticalAlignment.Center };
            var v = new TextBlock { Text = fmt(sl.Value), FontSize = 11.5, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            sl.ValueChanged += (_, e) => { v.Text = fmt(e.NewValue); onChange(e.NewValue); ApplyLive(); };
            Grid.SetColumn(sl, 1);
            Grid.SetColumn(v, 2);
            g.Children.Add(l);
            g.Children.Add(sl);
            g.Children.Add(v);
            return g;
        }

        QuickCustomizeContent.Children.Add(SliderRow("Breite", 440, 1200, cfg.Width, 10, x => $"{x:0} px", x => cfg.Width = Math.Round(x)));
        QuickCustomizeContent.Children.Add(SliderRow("Höhe", 360, 920, cfg.Height, 10, x => $"{x:0} px", x => cfg.Height = Math.Round(x)));
        QuickCustomizeContent.Children.Add(SliderRow("Deckkraft", 0.15, 1.0, cfg.BackgroundOpacity, 0.02, x => $"{x * 100:0} %", x => cfg.BackgroundOpacity = Math.Round(x, 2)));
        if (!string.IsNullOrWhiteSpace(cfg.BackgroundImage))
        {
            QuickCustomizeContent.Children.Add(SliderRow("Bild-Stärke", 0.10, 1.0, cfg.BackgroundImageOpacity, 0.02, x => $"{x * 100:0} %", x => cfg.BackgroundImageOpacity = Math.Round(x, 2)));
            QuickCustomizeContent.Children.Add(SliderRow("Abdunklung", 0.0, 0.85, cfg.BackgroundScrimOpacity, 0.02, x => $"{x * 100:0} %", x => cfg.BackgroundScrimOpacity = Math.Round(x, 2)));
        }
        QuickCustomizeContent.Children.Add(SliderRow("Eckenradius", 0, 32, cfg.CornerRadius, 2, x => $"{x:0} px", x => cfg.CornerRadius = Math.Round(x)));
    }

    // =====================================================================
    //  Klick außerhalb, Ziehen & Ecken-Größenänderung
    // =====================================================================
    void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Root && Config.Current.Search.CloseOnOutsideClick)
            HideSearch();
    }

    static bool IsInteractive(DependencyObject? d)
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
        }
        return false;
    }

    void SearchCard_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!Config.Current.Search.AllowDragMove) return;
        if (e.OriginalSource == ResizeGripTopRight || IsInteractive(e.OriginalSource as DependencyObject)) return;

        if (e.ClickCount == 2)
        {
            Config.Current.Search.CustomOffsetX = null;
            Config.Current.Search.CustomOffsetY = null;
            DragShift.X = DragShift.Y = 0;
            try { Config.Save(); } catch { }
            e.Handled = true;
            return;
        }

        _dragCandidate = true;
        _draggingCard = false;
        _dragStartScreen = PointToScreen(e.GetPosition(this));
        _dragOriginX = DragShift.X;
        _dragOriginY = DragShift.Y;
    }

    void SearchCard_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragCandidate && !_draggingCard) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(save: _draggingCard); return; }

        var cur = PointToScreen(e.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        double dx = (cur.X - _dragStartScreen.X) / Math.Max(0.5, dpi.DpiScaleX);
        double dy = (cur.Y - _dragStartScreen.Y) / Math.Max(0.5, dpi.DpiScaleY);

        if (!_draggingCard)
        {
            if (Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;
            _draggingCard = true;
            SearchCard.CaptureMouse();
            Mouse.OverrideCursor = Cursors.SizeAll;
        }

        DragShift.X = _dragOriginX + dx;
        DragShift.Y = _dragOriginY + dy;
    }

    void SearchCard_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggingCard) e.Handled = true;
        EndDrag(save: _draggingCard);
    }

    void SearchCard_LostMouseCapture(object sender, MouseEventArgs e) => EndDrag(save: _draggingCard);

    void EndDrag(bool save)
    {
        bool wasDragging = _draggingCard;
        _dragCandidate = _draggingCard = false;
        if (SearchCard.IsMouseCaptured) SearchCard.ReleaseMouseCapture();
        if (wasDragging) Mouse.OverrideCursor = null;
        if (save)
        {
            Config.Current.Search.CustomOffsetX = Math.Round(DragShift.X);
            Config.Current.Search.CustomOffsetY = Math.Round(DragShift.Y);
            try { Config.Save(); } catch { }
        }
    }

    void ResizeGrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _resizingCard = true;
        _resizeStartScreen = PointToScreen(e.GetPosition(this));
        _resizeOrigW = SearchCard.Width;
        _resizeOrigH = SearchCard.Height;
        ResizeGripTopRight.CaptureMouse();
    }

    void ResizeGrip_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_resizingCard) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndResize(); return; }
        var cur = PointToScreen(e.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        double dx = (cur.X - _resizeStartScreen.X) / Math.Max(0.5, dpi.DpiScaleX);
        double dy = (cur.Y - _resizeStartScreen.Y) / Math.Max(0.5, dpi.DpiScaleY);
        var wa = SystemParameters.WorkArea;
        double newW = Math.Clamp(_resizeOrigW + dx, 440, Math.Min(1200, wa.Width - 24));
        double newH = Math.Clamp(_resizeOrigH - dy, 360, Math.Min(960, wa.Height - 24));
        Config.Current.Search.Width = Math.Round(newW);
        Config.Current.Search.Height = Math.Round(newH);
        SearchCard.Width = Config.Current.Search.Width;
        SearchCard.Height = Config.Current.Search.Height;
        UpdateCardClip();
    }

    void ResizeGrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_resizingCard) e.Handled = true;
        EndResize();
    }

    void EndResize()
    {
        if (!_resizingCard) return;
        _resizingCard = false;
        if (ResizeGripTopRight.IsMouseCaptured) ResizeGripTopRight.ReleaseMouseCapture();
        try { Config.Save(); } catch { }
    }
}
