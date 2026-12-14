using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Windows.Media.Control;

namespace FancyEngine;

/// <summary>
/// Zeigt, was Spotify (oder ein anderer Player) gerade spielt: Cover, Titel, Künstler, Fortschritt.
/// Unterstützt optionales Spulen per Klick/Ziehen in der Song-Leiste sowie eine direkte Lautstärke-Bar.
/// Nutzt die Windows-Mediensteuerung – ereignisgesteuert, kein Abfragen von Spotify.
/// </summary>
public sealed class MediaWidget : WidgetWindow
{
    static readonly Brush Dim = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0xB4, 0xFF, 0xFF, 0xFF)));
    static readonly Brush Dimmer = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF)));
    static readonly Brush SpotifyGreen = Theme.Frozen(new SolidColorBrush(Color.FromRgb(0x1E, 0xD7, 0x60)));

    readonly Border _cover = new()
    {
        Width = 82, Height = 82, CornerRadius = new CornerRadius(12),
        Background = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255))),
        BorderBrush = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x36, 255, 255, 255))),
        BorderThickness = new Thickness(1),
        Effect = InfoCard.MakeShadow(14, 3, 0.45),
        SnapsToDevicePixels = true
    };
    readonly TextBlock _coverGlyph = new()
    {
        Text = "", FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
        FontSize = 26, Foreground = Dim,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    readonly Ellipse _liveDot = new()
    {
        Width = 6, Height = 6, Fill = SpotifyGreen, Margin = new Thickness(0, 0, 6, 0),
        VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed
    };
    readonly TextBlock _source = new() { FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = SpotifyGreen, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _title = new() { FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) };
    readonly TextBlock _artist = new() { FontSize = 12, Foreground = Dim, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };

    // Song-Fortschrittsleiste (optional klick- & ziehbar zum Spulen)
    readonly Grid _barHost;
    readonly Border _barFill = new() { Height = 3.5, CornerRadius = new CornerRadius(1.75), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Width = 0 };
    readonly Ellipse _seekThumb = new()
    {
        Width = 10, Height = 10, Fill = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        Effect = InfoCard.MakeShadow(6, 1, 0.45),
        Visibility = Visibility.Collapsed, IsHitTestVisible = false
    };
    readonly TextBlock _timeCur = new() { FontSize = 9.5, Foreground = Dimmer, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock _timeDur = new() { FontSize = 9.5, Foreground = Dimmer, HorizontalAlignment = HorizontalAlignment.Right };

    // Optionale Lautstärke-Leiste direkt im Spotify-Popup
    readonly Grid _volRow;
    readonly Button _volMuteBtn;
    readonly Grid _volTrackHost;
    readonly Border _volFill = new() { Height = 3.5, CornerRadius = new CornerRadius(1.75), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Width = 0 };
    readonly Ellipse _volThumb = new()
    {
        Width = 9, Height = 9, Fill = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        Effect = InfoCard.MakeShadow(5, 1, 0.4),
        IsHitTestVisible = false
    };
    readonly TextBlock _volPct = new() { FontSize = 9.5, Foreground = Dimmer, Width = 30, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

    readonly Button _prev;
    readonly Button _play;
    readonly Button _next;
    readonly Border _trackBg;
    readonly Border _volBg;
    readonly Border _root = new();
    bool _isSpotifySource = true;
    readonly DispatcherTimer _progress = new() { Interval = TimeSpan.FromSeconds(1) };

    GlobalSystemMediaTransportControlsSessionManager? _mgr;
    GlobalSystemMediaTransportControlsSession? _session;
    string _trackKey = "";
    TimeSpan _startTime, _pos, _dur;
    DateTimeOffset _posStamp;
    bool _playing;
    bool _seeking;
    double _seekRatio;
    bool _volDragging;
    float _volValue = 1f;
    bool _volMuted;
    bool _closed;

    const double BarWidth = 210;
    const double VolTrackWidth = 148;

    public MediaWidget() : base("media")
    {
        _barFill.SetResourceReference(Border.BackgroundProperty, "AccentBarBrush");
        _volFill.SetResourceReference(Border.BackgroundProperty, "AccentBarBrush");

        _cover.Child = _coverGlyph;
        _cover.Cursor = Cursors.Hand;
        _cover.MouseLeftButtonUp += (_, _) => { if (!App.Current.EditMode) Launch.Start("spotify:"); };

        _prev = SkipCtrl("", () => _session?.TrySkipPreviousAsync());
        _play = new Button
        {
            Content = "",
            Style = (Style)Application.Current.FindResource("MediaPlayButton"),
            Margin = new Thickness(8, 0, 8, 0),
            Effect = InfoCard.MakeShadow(10, 2, 0.35)
        };
        _play.Click += (_, _) => { try { _session?.TryTogglePlayPauseAsync(); } catch (Exception ex) { Config.Log(ex); } };
        _next = SkipCtrl("", () => _session?.TrySkipNextAsync());

        var header = new StackPanel { Orientation = Orientation.Horizontal, Children = { _liveDot, _source } };

        // ---- Song-Leiste mit Klick-/Zieh-Spulen ----
        _trackBg = new Border { Height = 3.5, CornerRadius = new CornerRadius(1.75), Background = InfoCard.Faint, VerticalAlignment = VerticalAlignment.Center };
        _barHost = new Grid
        {
            Width = BarWidth, Height = 14, Margin = new Thickness(0, 6, 0, 0),
            Background = Brushes.Transparent,
            Children = { _trackBg, _barFill, _seekThumb }
        };
        _barHost.MouseEnter += (_, _) => UpdateSeekThumbVisibility();
        _barHost.MouseLeave += (_, _) => UpdateSeekThumbVisibility();
        _barHost.MouseLeftButtonDown += OnSeekMouseDown;
        _barHost.MouseMove += OnSeekMouseMove;
        _barHost.MouseLeftButtonUp += OnSeekMouseUp;
        _barHost.LostMouseCapture += (_, _) => { if (_seeking) FinishSeek(commit: false); };

        var times = new Grid { Width = BarWidth, Margin = new Thickness(0, 0, 0, 4), Children = { _timeCur, _timeDur } };
        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 1, 0, -2),
            Children = { _prev, _play, _next }
        };

        // ---- Optionale Lautstärke-Bar ----
        _volMuteBtn = new Button
        {
            Content = "\uE767",
            FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
            FontSize = 11.5,
            Foreground = Dim,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Width = 22, Height = 20, Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = "Stummschalten",
            VerticalAlignment = VerticalAlignment.Center
        };
        _volMuteBtn.Click += (_, e) =>
        {
            e.Handled = true;
            if (App.Current.EditMode) return;
            _volMuted = !_volMuted;
            VolumeEngine.SetPlayerVolume(CurrentAppHint(), null, _volMuted);
            RenderVolumeBar();
        };

        _volBg = new Border { Height = 3.5, CornerRadius = new CornerRadius(1.75), Background = InfoCard.Faint, VerticalAlignment = VerticalAlignment.Center };
        _volTrackHost = new Grid
        {
            Width = VolTrackWidth, Height = 14, Margin = new Thickness(4, 0, 6, 0),
            Background = Brushes.Transparent, Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _volBg, _volFill, _volThumb }
        };
        _volTrackHost.MouseLeftButtonDown += OnVolMouseDown;
        _volTrackHost.MouseMove += OnVolMouseMove;
        _volTrackHost.MouseLeftButtonUp += OnVolMouseUp;
        _volTrackHost.LostMouseCapture += (_, _) => { _volDragging = false; };
        _volTrackHost.MouseWheel += OnVolMouseWheel;

        _volRow = new Grid { Width = BarWidth, Margin = new Thickness(0, 6, 0, -2), Visibility = Visibility.Collapsed };
        _volRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _volRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _volRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _volRow.Children.Add(_volMuteBtn);
        Grid.SetColumn(_volTrackHost, 1);
        _volRow.Children.Add(_volTrackHost);
        Grid.SetColumn(_volPct, 2);
        _volRow.Children.Add(_volPct);

        var info = new StackPanel
        {
            Width = BarWidth, Margin = new Thickness(15, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Children = { header, _title, _artist, _barHost, times, controls, _volRow }
        };
        _root.Margin = new Thickness(32, 26, 32, 36);
        _root.Padding = new Thickness(15, 14, 16, 13);
        _root.CornerRadius = new CornerRadius(20);
        _root.SetResourceReference(Border.BackgroundProperty, "CardGlassBrush");
        _root.SetResourceReference(Border.BorderBrushProperty, "CardEdgeBrush");
        _root.BorderThickness = new Thickness(1);
        _root.Effect = InfoCard.CardShadow;
        _root.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _cover, info } };
        SetBody(_root);

        _progress.Tick += (_, _) =>
        {
            if (!_seeking) UpdateBar();
            if (Config.Current.MediaShowVolumeBar && !_volDragging) SyncVolumeFromSystem();
        };
        DesktopLayer.CoveredChanged += OnCovered;
        Closed += (_, _) =>
        {
            _closed = true;
            _progress.Stop();
            DesktopLayer.CoveredChanged -= OnCovered;
            if (_mgr != null)
            {
                _mgr.SessionsChanged -= OnManagerSessionsChanged;
                _mgr.CurrentSessionChanged -= OnManagerCurrentSessionChanged;
            }
            Detach();
        };
        // Erst nach dem ersten Zeichnen verbinden -> blockiert den Start nicht
        Loaded += (_, _) => Dispatcher.BeginInvoke(async () => await Connect(), DispatcherPriority.ApplicationIdle);
        ShowIdle();
    }

    // ---------- Spulen per Klick / Ziehen ----------
    bool CanSeekNow => !App.Current.EditMode && Config.Current.MediaAllowSeek && _session != null && _dur > TimeSpan.Zero;

    void UpdateSeekThumbVisibility()
    {
        _barHost.Cursor = CanSeekNow ? Cursors.Hand : Cursors.Arrow;
        _seekThumb.Visibility = CanSeekNow && (_seeking || _barHost.IsMouseOver) ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnSeekMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!CanSeekNow) return;
        e.Handled = true;
        _seeking = true;
        _barHost.CaptureMouse();
        ApplySeekVisual(e.GetPosition(_barHost).X);
        UpdateSeekThumbVisibility();
    }

    void OnSeekMouseMove(object sender, MouseEventArgs e)
    {
        if (!_seeking) return;
        e.Handled = true;
        ApplySeekVisual(e.GetPosition(_barHost).X);
    }

    void OnSeekMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_seeking) return;
        e.Handled = true;
        ApplySeekVisual(e.GetPosition(_barHost).X);
        FinishSeek(commit: true);
    }

    void ApplySeekVisual(double x)
    {
        _seekRatio = Math.Clamp(x / BarWidth, 0, 1);
        double fillW = _seekRatio * BarWidth;
        _barFill.Width = fillW;
        _seekThumb.Margin = new Thickness(Math.Clamp(fillW - 5, 0, BarWidth - 10), 0, 0, 0);
        _timeCur.Text = FmtTime(TimeSpan.FromTicks((long)(_seekRatio * _dur.Ticks)));
    }

    void FinishSeek(bool commit)
    {
        _seeking = false;
        if (_barHost.IsMouseCaptured) _barHost.ReleaseMouseCapture();
        UpdateSeekThumbVisibility();
        if (!commit || _session == null || _dur <= TimeSpan.Zero) { UpdateBar(); return; }

        var offset = TimeSpan.FromTicks((long)(_seekRatio * _dur.Ticks));
        var targetTicks = (_startTime + offset).Ticks;
        _pos = offset;
        _posStamp = DateTimeOffset.Now;
        UpdateBar();

        var session = _session;
        _ = Task.Run(async () =>
        {
            try { await session.TryChangePlaybackPositionAsync(targetTicks); }
            catch (Exception ex) { Config.Log(ex); }
        });
    }

    // ---------- Lautstärke-Bar ----------
    string? CurrentAppHint()
    {
        var id = _session?.SourceAppUserModelId;
        if (string.IsNullOrWhiteSpace(id)) return Config.Current.MediaSpotifyOnly ? "Spotify" : null;
        if (id.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) return "Spotify";
        if (id.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) return "chrome";
        if (id.Contains("Edge", StringComparison.OrdinalIgnoreCase)) return "msedge";
        if (id.Contains("Firefox", StringComparison.OrdinalIgnoreCase)) return "firefox";
        var bang = id.IndexOf('!');
        var clean = bang > 0 ? id[..bang] : id;
        var dot = clean.LastIndexOf('.');
        return dot >= 0 && dot + 1 < clean.Length ? clean[(dot + 1)..] : clean;
    }

    void SyncVolumeFromSystem()
    {
        var (vol, muted, _) = VolumeEngine.GetPlayerVolume(CurrentAppHint());
        _volValue = Math.Clamp(vol, 0f, 1f);
        _volMuted = muted;
        RenderVolumeBar();
    }

    void RenderVolumeBar()
    {
        float shown = _volMuted ? 0f : _volValue;
        double fillW = shown * VolTrackWidth;
        _volFill.Width = fillW;
        _volThumb.Margin = new Thickness(Math.Clamp(fillW - 4.5, 0, VolTrackWidth - 9), 0, 0, 0);
        _volMuteBtn.Content = _volMuted || _volValue <= 0.005f ? "\uE74F" : (_volValue < 0.5f ? "\uE993" : "\uE767");
        _volPct.Text = _volMuted ? "Aus" : $"{Math.Round(_volValue * 100):0} %";
    }

    void ApplyVolumeFromX(double x)
    {
        _volValue = (float)Math.Clamp(x / VolTrackWidth, 0, 1);
        _volMuted = _volValue <= 0.005f;
        RenderVolumeBar();
        VolumeEngine.SetPlayerVolume(CurrentAppHint(), _volValue, _volMuted);
    }

    void OnVolMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (App.Current.EditMode) return;
        e.Handled = true;
        _volDragging = true;
        _volTrackHost.CaptureMouse();
        ApplyVolumeFromX(e.GetPosition(_volTrackHost).X);
    }

    void OnVolMouseMove(object sender, MouseEventArgs e)
    {
        if (!_volDragging) return;
        e.Handled = true;
        ApplyVolumeFromX(e.GetPosition(_volTrackHost).X);
    }

    void OnVolMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_volDragging) return;
        e.Handled = true;
        ApplyVolumeFromX(e.GetPosition(_volTrackHost).X);
        _volDragging = false;
        if (_volTrackHost.IsMouseCaptured) _volTrackHost.ReleaseMouseCapture();
    }

    void OnVolMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (App.Current.EditMode) return;
        e.Handled = true;
        float step = e.Delta > 0 ? 0.05f : -0.05f;
        _volValue = Math.Clamp(_volValue + step, 0f, 1f);
        _volMuted = _volValue <= 0.005f;
        RenderVolumeBar();
        VolumeEngine.SetPlayerVolume(CurrentAppHint(), _volValue, _volMuted);
    }

    Button SkipCtrl(string glyph, Func<object?> action)
    {
        var b = new Button { Content = glyph, Style = (Style)Application.Current.FindResource("MediaSkipButton") };
        b.Click += (_, _) => { try { action(); } catch (Exception ex) { Config.Log(ex); } };
        return b;
    }

    void ApplyCustomColors()
    {
        bool hasText = TryResolveTextColor(out _);
        var primary = TextBrush(Brushes.White);
        var dim = TextBrush(Dim, 0xB8);
        var dimmer = TextBrush(Dimmer, 0x86);
        var track = TextBrush(InfoCard.Faint, 0x36);

        _title.Foreground = primary;
        _artist.Foreground = dim;
        _coverGlyph.Foreground = dim;
        _volMuteBtn.Foreground = dim;
        _timeCur.Foreground = dimmer;
        _timeDur.Foreground = dimmer;
        _volPct.Foreground = dimmer;
        _trackBg.Background = track;
        _volBg.Background = track;
        _seekThumb.Fill = primary;
        _volThumb.Fill = primary;
        _source.Foreground = hasText ? primary : (_isSpotifySource ? SpotifyGreen : Dim);

        if (hasText)
        {
            _prev.Foreground = TextBrush(Brushes.White, 0xDC);
            _next.Foreground = TextBrush(Brushes.White, 0xDC);
        }
        else
        {
            _prev.ClearValue(Control.ForegroundProperty);
            _next.ClearValue(Control.ForegroundProperty);
        }

        ApplyCardBackground(_root, hasDefaultGlass: true);
    }

    public override void ApplyConfig()
    {
        var f = Txt.Font;
        _title.FontFamily = _artist.FontFamily = _source.FontFamily = _timeCur.FontFamily = _timeDur.FontFamily = _volPct.FontFamily = f;
        ApplyCustomColors();
        _volRow.Visibility = Config.Current.MediaShowVolumeBar ? Visibility.Visible : Visibility.Collapsed;
        if (Config.Current.MediaShowVolumeBar) SyncVolumeFromSystem();
        UpdateSeekThumbVisibility();
        if (_mgr != null) PickSession();
        base.ApplyConfig();
    }

    async Task Connect()
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_closed) return;
            _mgr = mgr;
            _mgr.SessionsChanged += OnManagerSessionsChanged;
            _mgr.CurrentSessionChanged += OnManagerCurrentSessionChanged;
            PickSession();
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    void OnManagerSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args) =>
        Dispatcher.BeginInvoke(PickSession);

    void OnManagerCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) =>
        Dispatcher.BeginInvoke(PickSession);

    void PickSession()
    {
        if (_mgr == null) return;
        var sessions = _mgr.GetSessions();
        var spotify = sessions.FirstOrDefault(s => s.SourceAppUserModelId.Contains("Spotify", StringComparison.OrdinalIgnoreCase));
        var pick = spotify ?? (Config.Current.MediaSpotifyOnly ? null : _mgr.GetCurrentSession());
        if (pick?.SourceAppUserModelId == _session?.SourceAppUserModelId && pick != null && _session != null) return;

        Detach();
        _session = pick;
        if (_session == null) { ShowIdle(); return; }
        _session.MediaPropertiesChanged += OnMediaChanged;
        _session.PlaybackInfoChanged += OnPlaybackChanged;
        _session.TimelinePropertiesChanged += OnTimelineChanged;
        _ = RefreshAll();
    }

    void Detach()
    {
        if (_session == null) return;
        _session.MediaPropertiesChanged -= OnMediaChanged;
        _session.PlaybackInfoChanged -= OnPlaybackChanged;
        _session.TimelinePropertiesChanged -= OnTimelineChanged;
        _session = null;
    }

    void OnMediaChanged(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => Dispatcher.BeginInvoke(async () => await RefreshMedia());
    void OnPlaybackChanged(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => Dispatcher.BeginInvoke(RefreshPlayback);
    void OnTimelineChanged(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs e) => Dispatcher.BeginInvoke(RefreshTimeline);

    async Task RefreshAll()
    {
        await RefreshMedia();
        RefreshPlayback();
        RefreshTimeline();
        if (Config.Current.MediaShowVolumeBar) SyncVolumeFromSystem();
    }

    async Task RefreshMedia()
    {
        var s = _session;
        if (s == null) return;
        try
        {
            var p = await s.TryGetMediaPropertiesAsync();
            if (s != _session || p == null) return;
            bool isSpotify = s.SourceAppUserModelId.Contains("Spotify", StringComparison.OrdinalIgnoreCase);
            _isSpotifySource = isSpotify;
            _source.Text = Txt.Spaced(isSpotify ? "SPOTIFY" : "WIRD ABGESPIELT");
            _source.Foreground = TryResolveTextColor(out _) ? TextBrush(Brushes.White) : (isSpotify ? SpotifyGreen : Dim);
            _title.Text = string.IsNullOrWhiteSpace(p.Title) ? "Unbekannter Titel" : p.Title;
            _artist.Text = string.IsNullOrWhiteSpace(p.Artist) ? p.AlbumArtist : p.Artist;
            _root.Visibility = Visibility.Visible;

            var key = p.Title + "|" + p.Artist + "|" + p.AlbumTitle;
            if (key == _trackKey) return;
            _trackKey = key;
            var img = p.Thumbnail != null ? await LoadCover(p.Thumbnail) : null;
            if (s != _session) return;
            if (img != null)
            {
                var brush = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
                _cover.Background = brush;
                _coverGlyph.Visibility = Visibility.Collapsed;
            }
            else
            {
                _cover.Background = new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255));
                _coverGlyph.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static async Task<BitmapImage?> LoadCover(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        try
        {
            using var ras = await reference.OpenReadAsync();
            using var stream = ras.AsStreamForRead();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = ms;
            bmp.DecodePixelWidth = 220;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    void RefreshPlayback()
    {
        var info = _session?.GetPlaybackInfo();
        _playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        _play.Content = _playing ? "" : "";
        _liveDot.Visibility = _playing ? Visibility.Visible : Visibility.Collapsed;
        RefreshTimeline();
        UpdateTimer();
    }

    void RefreshTimeline()
    {
        var t = _session?.GetTimelineProperties();
        if (t == null) return;
        _startTime = t.StartTime;
        _pos = t.Position - t.StartTime;
        if (_pos < TimeSpan.Zero) _pos = TimeSpan.Zero;
        _dur = t.EndTime - t.StartTime;
        _posStamp = t.LastUpdatedTime;
        if (!_seeking) UpdateBar();
        UpdateSeekThumbVisibility();
    }

    static string FmtTime(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{(int)ts.TotalMinutes}:{ts.Seconds:00}";
    }

    void UpdateBar()
    {
        if (_dur <= TimeSpan.Zero)
        {
            _barFill.Width = 0;
            _seekThumb.Visibility = Visibility.Collapsed;
            _timeCur.Text = "";
            _timeDur.Text = "";
            return;
        }
        var pos = _pos;
        if (_playing && _posStamp.Year > 2000) pos += DateTimeOffset.Now - _posStamp;
        if (pos > _dur) pos = _dur;
        double fillW = Math.Clamp(pos / _dur, 0, 1) * BarWidth;
        _barFill.Width = fillW;
        _seekThumb.Margin = new Thickness(Math.Clamp(fillW - 5, 0, BarWidth - 10), 0, 0, 0);
        _timeCur.Text = FmtTime(pos);
        _timeDur.Text = FmtTime(_dur);
    }

    // Fortschritt nur aktualisieren, wenn Musik läuft und der Desktop sichtbar ist
    void UpdateTimer()
    {
        if ((_playing || Config.Current.MediaShowVolumeBar) && !DesktopLayer.Covered) _progress.Start();
        else _progress.Stop();
    }

    void OnCovered(bool covered) => UpdateTimer();

    void ShowIdle()
    {
        _isSpotifySource = true;
        _source.Text = Txt.Spaced("SPOTIFY");
        _source.Foreground = TryResolveTextColor(out _) ? TextBrush(Brushes.White) : SpotifyGreen;
        _liveDot.Visibility = Visibility.Collapsed;
        _title.Text = "Gerade läuft nichts";
        _artist.Text = "Starte Spotify, um hier den Song zu sehen";
        _trackKey = "";
        _cover.Background = new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255));
        _coverGlyph.Visibility = Visibility.Visible;
        _barFill.Width = 0;
        _seekThumb.Visibility = Visibility.Collapsed;
        _timeCur.Text = "";
        _timeDur.Text = "";
        _play.Content = "";
        _playing = false;
        _dur = TimeSpan.Zero;
        UpdateTimer();
        if (Config.Current.MediaShowVolumeBar) SyncVolumeFromSystem();
        _root.Visibility = Config.Current.MediaHideWhenIdle && !App.Current.EditMode ? Visibility.Hidden : Visibility.Visible;
    }

    protected override Point DefaultPosition(Rect wa, Size s) => new(wa.Right - s.Width - 24, wa.Top + 175);
}
