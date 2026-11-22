using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace FancyEngine;

public static class Theme
{
    public static Color Accent { get; private set; }

    public static bool TryParse(string hex, out Color c)
    {
        try { c = (Color)ColorConverter.ConvertFromString(hex.Trim()); return true; }
        catch { c = default; return false; }
    }

    public static void Apply(string hex)
    {
        if (!TryParse(hex, out var c)) c = Color.FromRgb(0x7C, 0x5C, 0xFF);
        Accent = c;
        var r = Application.Current.Resources;
        r["AccentColor"] = c;
        r["AccentBrush"] = Frozen(new SolidColorBrush(c));
        r["AccentSoftBrush"] = Frozen(new SolidColorBrush(Color.FromArgb(0x55, c.R, c.G, c.B)));
    }

    public static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
}

/// <summary>Startet Programme, Dateien und Store-Apps.</summary>
public static class Launch
{
    public static void Start(string target, string? args = null)
    {
        try
        {
            var t = Environment.ExpandEnvironmentVariables(target);
            var psi = t.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                ? new ProcessStartInfo("explorer.exe", $"\"{t}\"") { UseShellExecute = true }
                : new ProcessStartInfo(t) { UseShellExecute = true, Arguments = args ?? "" };
            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Konnte nicht gestartet werden:\n{target}\n\n{ex.Message}", "FancyEngine",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public static void Run(string exe, string args)
    {
        try { Process.Start(new ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false })?.Dispose(); }
        catch (Exception ex) { Config.Log(ex); }
    }
}

/// <summary>Lädt scharfe Icons (auch für Store-Apps) über die Windows-Shell und cached sie.</summary>
public static class IconLoader
{
    static readonly ConcurrentDictionary<string, ImageSource?> Cache = new();

    public static ImageSource? Load(string target, int size) =>
        Cache.GetOrAdd(size + "|" + target, _ => LoadCore(target, size, SIIGBF_ICONONLY));

    /// <summary>Vorschaubild (z. B. erstes Bild eines Videos) statt Icon.</summary>
    public static ImageSource? Thumbnail(string path, int size) =>
        Cache.GetOrAdd("t" + size + "|" + path, _ => LoadCore(path, size, 0));

    static ImageSource? LoadCore(string target, int size, int flags)
    {
        var path = Environment.ExpandEnvironmentVariables(target);
        if (!path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) && !File.Exists(path) && !Directory.Exists(path))
            return null;

        IntPtr hbmp = IntPtr.Zero;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory);
            int hr = factory.GetImage(new SIZE { cx = size, cy = size }, flags, out hbmp);
            Marshal.ReleaseComObject(factory);
            return hr == 0 && hbmp != IntPtr.Zero ? FromHBitmap(hbmp) : null;
        }
        catch { return null; }
        finally { if (hbmp != IntPtr.Zero) DeleteObject(hbmp); }
    }

    static BitmapSource? FromHBitmap(IntPtr hbmp)
    {
        if (GetObject(hbmp, Marshal.SizeOf<BITMAP>(), out var bm) == 0) return null;
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        var bi = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32
        };
        var px = new byte[w * h * 4];
        var dc = GetDC(IntPtr.Zero);
        try { if (GetDIBits(dc, hbmp, 0, (uint)h, px, ref bi, 0) == 0) return null; }
        finally { ReleaseDC(IntPtr.Zero, dc); }

        // Manche alten Icons haben keinen Alphakanal -> sonst unsichtbar
        bool hasAlpha = false;
        for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { hasAlpha = true; break; }
        if (!hasAlpha) for (int i = 3; i < px.Length; i += 4) px[i] = 255;

        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
        src.Freeze();
        return src;
    }

    const int SIIGBF_ICONONLY = 0x4;

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm); }

    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] static extern int GetObject(IntPtr h, int size, out BITMAP bm);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFOHEADER bmi, uint usage);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
}

public sealed class AppEntry : INotifyPropertyChanged
{
    public AppEntry(string name, string target) { Name = name; Target = target; }
    public string Name { get; }
    public string Target { get; }
    public string Letter => Name.Length > 0 ? char.ToUpperInvariant(Name[0]).ToString() : "?";

    ImageSource? _icon;
    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            PropertyChanged?.Invoke(this, new(nameof(Icon)));
            PropertyChanged?.Invoke(this, new(nameof(LetterVisibility)));
        }
    }
    public Visibility LetterVisibility => _icon == null ? Visibility.Visible : Visibility.Collapsed;
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Liste aller installierten Apps (wie "Alle Apps" im Startmenü, inkl. Store-Apps).</summary>
public static class AppIndex
{
    static Task<List<AppEntry>>? _loading;
    static readonly string[] Skip = ["uninstall", "deinstall", "readme", "liesmich"];

    public static Task<List<AppEntry>> GetAsync() => _loading ??= LoadAsync();

    static async Task<List<AppEntry>> LoadAsync()
    {
        var list = await RunSta(Scan);
        // Icons im Hintergrund nachladen – die Liste ist sofort benutzbar
        var t = new Thread(() =>
        {
            foreach (var a in list) a.Icon = IconLoader.Load(a.Target, 48);
            Native.TrimMemory(); // Zwischenspeicher der Shell wieder freigeben
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return list;
    }

    static List<AppEntry> Scan()
    {
        var list = new List<AppEntry>();
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            dynamic folder = shell.NameSpace("shell:::{4234d49b-0245-4df3-b780-3893943456e1}"); // AppsFolder
            dynamic items = folder.Items();
            int n = items.Count;
            for (int i = 0; i < n; i++)
            {
                dynamic it = items.Item(i);
                string name = it.Name, path = it.Path;
                if (string.IsNullOrWhiteSpace(name) || path.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new AppEntry(name, @"shell:AppsFolder\" + path));
            }
            Marshal.FinalReleaseComObject(shell);
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            list = ScanStartMenu();
        }

        return list
            .Where(a => !Skip.Any(s => a.Name.Contains(s, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    static List<AppEntry> ScanStartMenu()
    {
        var list = new List<AppEntry>();
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                     Environment.GetFolderPath(Environment.SpecialFolder.Programs)
                 })
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var f in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                    list.Add(new AppEntry(Path.GetFileNameWithoutExtension(f), f));
            }
            catch { }
        }
        return list;
    }

    static Task<T> RunSta<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { tcs.SetResult(f()); }
            catch (Exception ex) { tcs.SetException(ex); }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task;
    }
}

/// <summary>Weichgezeichnetes Hintergrundbild – einmal klein berechnet statt dauerhaft per Effekt.</summary>
public static class WallpaperProvider
{
    public static ImageSource? GetBlurred(double aspect)
    {
        var path = FindPath();
        if (path == null) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(path);
            bmp.DecodePixelWidth = 640;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.EndInit();
            bmp.Freeze();

            const int w = 480;
            int h = Math.Max(1, (int)(w / aspect));
            const int pad = 24; // Rand, damit die Kanten beim Blur nicht dunkel werden
            var img = new System.Windows.Controls.Image
            {
                Source = bmp, Stretch = Stretch.UniformToFill,
                Effect = new BlurEffect { Radius = 14, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality }
            };
            img.Measure(new Size(w + 2 * pad, h + 2 * pad));
            img.Arrange(new Rect(-pad, -pad, w + 2 * pad, h + 2 * pad));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(img);
            rtb.Freeze();
            return rtb;
        }
        catch (Exception ex) { Config.Log(ex); return null; }
    }

    /// <summary>Scharfes Hintergrundbild in Bildschirmbreite (für die Uhr-Ansicht des Sperrbildschirms).</summary>
    public static ImageSource? GetSharp(int width)
    {
        var path = FindPath();
        if (path == null) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(path);
            bmp.DecodePixelWidth = Math.Clamp(width, 640, 3840);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) { Config.Log(ex); return null; }
    }

    static string? FindPath()
    {
        var custom = Config.Current.WallpaperPath;
        if (!string.IsNullOrWhiteSpace(custom) && File.Exists(custom)) return custom;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            if (k?.GetValue("WallPaper") is string wp && File.Exists(wp)) return wp;
        }
        catch { }
        var transcoded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Windows\Themes\TranscodedWallpaper");
        return File.Exists(transcoded) ? transcoded : null;
    }
}
