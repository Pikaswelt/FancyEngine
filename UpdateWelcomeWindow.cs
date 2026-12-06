using System;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;

namespace FancyEngine;

public sealed record AppBackdropPreset(string Id, string Title, string Category, string FileName, string Accent);

/// <summary>Verwaltet den Standard-App-Hintergrund (Porsche 911 GT3 RS) sowie eigene App-Hintergrundbilder.</summary>
public static class AppBackdrops
{
    public static string CurrentUpdateTag => AutoUpdater.CurrentVersionText;
    public const string DefaultFileName = "02_Porsche_911_GT3RS_Alpine.png";

    public static readonly AppBackdropPreset[] All =
    [
        new("porsche_gt3rs", "Standard", "STANDARD", DefaultFileName, "#38C6F4"),
    ];

    public static string StarterDir => Path.Combine(AppContext.BaseDirectory, "StarterWallpapers");

    public static string? ResolvePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (File.Exists(value)) return value;
        var bundled = Path.Combine(StarterDir, Path.GetFileName(value));
        if (File.Exists(bundled)) return bundled;
        return null;
    }

    public static BitmapSource? LoadBitmap(string? path, int decodeWidth = 0)
    {
        var resolved = ResolvePath(path);
        if (resolved == null) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.UriSource = new Uri(resolved, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return null;
        }
    }

    public static bool HasAnyBundled() => All.Any(p => ResolvePath(p.FileName) != null);
}
