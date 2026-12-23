using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FancyEngine;

/// <summary>
/// Hintergrund-Videos von Startmenü und Suche bleiben nach dem Schließen pausiert geöffnet, bei 4K rund 300 MB.
/// Einige Zeit nach dem Schließen wird das Video hier freigegeben. Das letzte Bild bleibt als Standbild stehen,
/// beim nächsten Öffnen läuft das Video genau dort weiter.
/// </summary>
internal sealed class IdleVideoRelease
{
    const int MaxStillWidth = 1920;

    readonly MediaElement _video;
    readonly Image _still;
    readonly Action _release;
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
    TimeSpan? _resumeAt;

    /// <param name="release">Schließt das Video; danach darf es keine Quelle mehr haben.</param>
    public IdleVideoRelease(MediaElement video, Image still, Action release)
    {
        (_video, _still, _release) = (video, still, release);
        _timer.Tick += (_, _) => { _timer.Stop(); Release(); };
    }

    /// <summary>Fenster ist zu: nach einer Weile freigeben.</summary>
    public void Schedule()
    {
        _timer.Stop();
        if (_video.Source != null) _timer.Start();
    }

    /// <summary>Anderes oder kein Video mehr: nichts merken, nichts freigeben.</summary>
    public void Reset()
    {
        _timer.Stop();
        _resumeAt = null;
    }

    /// <summary>Fenster geht auf: Video behalten bzw. ein freigegebenes an der gemerkten Stelle wieder öffnen.</summary>
    public void Restore(string? file)
    {
        _timer.Stop();
        if (_resumeAt is not { } position || string.IsNullOrEmpty(file)) return;
        _resumeAt = null;
        _video.Source = new Uri(file, UriKind.Absolute);
        _video.Position = position;
    }

    void Release()
    {
        if (_video.Source == null) return;
        try
        {
            var position = _video.Position;
            var frame = CaptureFrame();
            _release();
            // Ohne brauchbares Bild bleibt das Vorschaubild stehen – das zeigt den Anfang, also auch dort weiterspielen
            if (frame != null) _still.Source = frame;
            _resumeAt = frame != null ? position : TimeSpan.Zero;
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    BitmapSource? CaptureFrame()
    {
        if (_video.NaturalVideoWidth <= 0 || _video.NaturalVideoHeight <= 0 || _video.ActualWidth < 2 || _video.ActualHeight < 2) return null;
        int w = Math.Min(MaxStillWidth, _video.NaturalVideoWidth);
        int h = Math.Max(1, (int)Math.Round((double)w * _video.NaturalVideoHeight / _video.NaturalVideoWidth));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawRectangle(new VisualBrush(_video) { Stretch = Stretch.Fill }, null, new Rect(0, 0, w, h));
        var frame = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        frame.Render(visual);
        frame.Freeze();
        return WallpaperPoster.IsBlank(frame) ? null : frame;
    }
}
