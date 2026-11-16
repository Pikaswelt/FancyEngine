using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;

namespace FancyEngine;

/// <summary>
/// Zeigt, was Spotify (oder ein anderer Player) gerade spielt: Cover, Titel, Künstler, Fortschritt.
/// Nutzt die Windows-Mediensteuerung – ereignisgesteuert, kein Abfragen von Spotify.
/// </summary>
public sealed class MediaWidget : WidgetWindow
{
    static readonly Brush Dim = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)));
    static readonly Brush SpotifyGreen = Theme.Frozen(new SolidColorBrush(Color.FromRgb(0x1E, 0xD7, 0x60)));

    readonly Border _cover = new() { Width = 76, Height = 76, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)) };
    readonly TextBlock _coverGlyph = new() { Text = "", FontSize = 26, Foreground = Dim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _source = new() { FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = SpotifyGreen };
    readonly TextBlock _title = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) };
    readonly TextBlock _artist = new() { FontSize = 12, Foreground = Dim, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
    readonly Border _barFill = new() { Height = 3, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    readonly Button _play;
    readonly Border _root = new();
    readonly DispatcherTimer _progress = new() { Interval = TimeSpan.FromSeconds(1) };

    GlobalSystemMediaTransportControlsSessionManager? _mgr;
    GlobalSystemMediaTransportControlsSession? _session;
    string _trackKey = "";
    TimeSpan _pos, _dur;
    DateTimeOffset _posStamp;
    bool _playing;
    const double BarWidth = 196;

    public MediaWidget() : base("media")
    {
        _barFill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        _cover.Child = _coverGlyph;
        _cover.Cursor = System.Windows.Input.Cursors.Hand;
        _cover.MouseLeftButtonUp += (_, _) => { if (!App.Current.EditMode) Launch.Start("spotify:"); };

        var prev = Ctrl("", () => _session?.TrySkipPreviousAsync());
        _play = Ctrl("", () => _session?.TryTogglePlayPauseAsync());
        _play.FontSize = 18;
        var next = Ctrl("", () => _session?.TrySkipNextAsync());

        var bar = new Grid
        {
            Width = BarWidth, Margin = new Thickness(0, 9, 0, 4),
            Children = { new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)) }, _barFill }
        };
        var info = new StackPanel
        {
            Width = BarWidth, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Children = { _source, _title, _artist, bar, new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 0, 0, 0), Children = { prev, _play, next } } }
        };
        _root.Margin = new Thickness(12);
        _root.Padding = new Thickness(14);
        _root.CornerRadius = new CornerRadius(18);
        _root.Background = InfoCard.GlassFill;
        _root.BorderBrush = InfoCard.GlassEdge;
        _root.BorderThickness = new Thickness(1);
        _root.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 22, ShadowDepth = 5, Direction = 270, Opacity = 0.4 };
        _root.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _cover, info } };
        SetBody(_root);

        _progress.Tick += (_, _) => UpdateBar();
        DesktopLayer.CoveredChanged += OnCovered;
        Closed += (_, _) => { _progress.Stop(); DesktopLayer.CoveredChanged -= OnCovered; Detach(); };
        // Erst nach dem ersten Zeichnen verbinden -> blockiert den Start nicht
        Loaded += (_, _) => Dispatcher.BeginInvoke(async () => await Connect(), DispatcherPriority.ApplicationIdle);
        ShowIdle();
    }

    Button Ctrl(string glyph, Func<object?> action)
    {
        var b = new Button { Content = glyph, Style = (Style)Application.Current.FindResource("IconButton"), Width = 34, Height = 30, FontSize = 14, Foreground = Brushes.White };
        b.Click += (_, _) => { try { action(); } catch (Exception ex) { Config.Log(ex); } };
        return b;
    }

    public override void ApplyConfig()
    {
        var f = Txt.Font;
        _title.FontFamily = _artist.FontFamily = _source.FontFamily = f;
        if (_mgr != null) PickSession();
        base.ApplyConfig();
    }

    async Task Connect()
    {
        try
        {
            _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _mgr.SessionsChanged += (_, _) => Dispatcher.BeginInvoke(PickSession);
            _mgr.CurrentSessionChanged += (_, _) => Dispatcher.BeginInvoke(PickSession);
            PickSession();
        }
        catch (Exception ex) { Config.Log(ex); }
    }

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
            _source.Text = Txt.Spaced(isSpotify ? "SPOTIFY" : "WIRD ABGESPIELT");
            _source.Foreground = isSpotify ? SpotifyGreen : Dim;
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
                _cover.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
                _coverGlyph.Visibility = Visibility.Collapsed;
            }
            else
            {
                _cover.Background = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255));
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
            var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = ms;
            bmp.DecodePixelWidth = 160;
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
        RefreshTimeline();
        UpdateTimer();
    }

    void RefreshTimeline()
    {
        var t = _session?.GetTimelineProperties();
        if (t == null) return;
        _pos = t.Position;
        _dur = t.EndTime - t.StartTime;
        _posStamp = t.LastUpdatedTime;
        UpdateBar();
    }

    void UpdateBar()
    {
        if (_dur <= TimeSpan.Zero) { _barFill.Width = 0; return; }
        var pos = _pos;
        if (_playing && _posStamp.Year > 2000) pos += DateTimeOffset.Now - _posStamp;
        _barFill.Width = Math.Clamp(pos / _dur, 0, 1) * BarWidth;
    }

    // Fortschritt nur aktualisieren, wenn Musik läuft und der Desktop sichtbar ist
    void UpdateTimer()
    {
        if (_playing && !DesktopLayer.Covered) _progress.Start();
        else _progress.Stop();
    }

    void OnCovered(bool covered) => UpdateTimer();

    void ShowIdle()
    {
        _source.Text = Txt.Spaced("SPOTIFY");
        _source.Foreground = SpotifyGreen;
        _title.Text = "Gerade läuft nichts";
        _artist.Text = "Starte Spotify, um hier den Song zu sehen";
        _trackKey = "";
        _cover.Background = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255));
        _coverGlyph.Visibility = Visibility.Visible;
        _barFill.Width = 0;
        _play.Content = "";
        _playing = false;
        _progress.Stop();
        _root.Visibility = Config.Current.MediaHideWhenIdle && !App.Current.EditMode ? Visibility.Hidden : Visibility.Visible;
    }

    protected override Point DefaultPosition(Rect wa, Size s) => new(wa.Right - s.Width - 24, wa.Top + 175);
}
