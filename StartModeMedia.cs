using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FancyEngine;

/// <summary>
/// Ein Bildplatz auf dem Startbildschirm: zeigt ein Bild, GIF oder Video (in Schleife, ohne <see cref="SetVolume"/> stumm).
/// Unter dem Video liegt immer ein Standbild – kann Windows das Format nicht abspielen, bleibt es stehen.
/// </summary>
internal sealed class ModeMedia : Grid, IDisposable
{
    public static readonly string[] Extensions =
        [.. WallpaperEngine.ImageExt, ".tif", ".tiff", ".gif", .. WallpaperEngine.VideoExt];

    public static readonly string DialogFilter = BuildFilter();

    readonly string? path;
    readonly Stretch stretch;
    MediaElement? video;
    bool disposed;
    double volume;

    /// <summary>Windows kann das Video nicht abspielen.</summary>
    public event Action? Failed;

    public ModeMedia(string? path, ImageSource? fallback, int width, Stretch stretch = Stretch.UniformToFill)
    {
        this.stretch = stretch;
        this.path = Usable(path) ? path : null;
        ClipToBounds = true;
        Children.Add(new Image { Source = (this.path == null ? null : Still(this.path, width)) ?? fallback, Stretch = stretch,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
    }

    public static bool Usable(string? path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path) &&
        Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static bool Moves(string path) => WallpaperEngine.IsVideo(path) || path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);

    static string BuildFilter()
    {
        static string List(IEnumerable<string> ext) => string.Join(";", ext.Select(e => "*" + e));
        var moving = WallpaperEngine.VideoExt.Append(".gif").ToArray();
        return $"Bilder und Videos|{List(Extensions)}|Bilder|{List(Extensions.Except(moving))}|Videos und GIFs|{List(moving)}";
    }

    static ImageSource? Still(string path, int width)
    {
        if (WallpaperEngine.IsVideo(path)) return IconLoader.Thumbnail(path, Math.Min(width, 1200));
        try
        {
            using var stream = File.OpenRead(path);
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.DecodePixelWidth = width;
            b.StreamSource = stream;
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception ex) { Config.Log(ex); return null; }
    }

    public void Play()
    {
        if (disposed || path == null || !Moves(path)) return;
        if (video != null) { video.Play(); return; }
        var v = video = new MediaElement
        {
            LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual,
            IsMuted = volume <= 0, Volume = volume, Stretch = stretch, Opacity = 0,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        v.MediaOpened += (_, _) => v.Opacity = 1;
        // GIFs springen bei Position 0 nicht zurück
        v.MediaEnded += (_, _) => { v.Position = TimeSpan.FromMilliseconds(1); v.Play(); };
        v.MediaFailed += (_, e) =>
        {
            Config.Log(e.ErrorException);
            Unload();
            Failed?.Invoke();
        };
        Children.Add(v);
        try { v.Source = new Uri(Path.GetFullPath(path)); v.Play(); }
        catch (Exception ex) { Config.Log(ex); Unload(); }
    }

    public void Pause() => video?.Pause();

    /// <summary>0 = stumm. Gilt auch für ein Video, das erst später startet.</summary>
    public void SetVolume(double value)
    {
        volume = Math.Clamp(value, 0, 1);
        if (video is not { } v) return;
        v.Volume = volume;
        v.IsMuted = volume <= 0;
    }

    void Unload()
    {
        if (video is not { } v) return;
        video = null;
        Children.Remove(v);
        try { v.Close(); } catch { }
    }

    public void Dispose() { disposed = true; Unload(); }
}
