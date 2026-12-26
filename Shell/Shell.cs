using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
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
        r["OnAccentBrush"] = Contrast(c) < 2.4 ? Frozen(new SolidColorBrush(Color.FromRgb(0x1D, 0x1D, 0x1F))) : Brushes.White;
        r["AccentSoftBrush"] = Frozen(new SolidColorBrush(Color.FromArgb(0x55, c.R, c.G, c.B)));

        // Leuchtender Verlauf für Fortschritts- & Systembalken
        var hi = Color.FromRgb(
            (byte)Math.Min(255, c.R + (255 - c.R) * 0.42),
            (byte)Math.Min(255, c.G + (255 - c.G) * 0.42),
            (byte)Math.Min(255, c.B + (255 - c.B) * 0.42));
        r["AccentBarBrush"] = Frozen(new LinearGradientBrush(c, hi, new Point(0, 0), new Point(1, 0)));

        // Premium-Glas: dezenter Akzent-Schimmer oben links, tiefes dunkles Rauchglas darunter
        byte r0 = (byte)(0x16 + c.R * 0.14);
        byte g0 = (byte)(0x14 + c.G * 0.14);
        byte b0 = (byte)(0x20 + c.B * 0.14);
        byte r1 = (byte)(0x0F + c.R * 0.04);
        byte g1 = (byte)(0x0E + c.G * 0.04);
        byte b1 = (byte)(0x16 + c.B * 0.04);
        r["CardGlassBrush"] = Frozen(new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0xD8, r0, g0, b0), 0),
                new(Color.FromArgb(0xCA, r1, g1, b1), 0.50),
                new(Color.FromArgb(0xDC, 0x0A, 0x09, 0x11), 1),
            }, new Point(0, 0), new Point(1, 1)));

        r["CardEdgeBrush"] = Frozen(new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0x88, (byte)Math.Min(255, 190 + c.R / 4), (byte)Math.Min(255, 190 + c.G / 4), (byte)Math.Min(255, 190 + c.B / 4)), 0),
                new(Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF), 0.35),
                new(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF), 1),
            }, new Point(0, 0), new Point(1, 1)));
    }

    /// <summary>Kontrast von weißer Schrift auf dieser Farbe (WCAG).</summary>
    static double Contrast(Color c)
    {
        static double Part(byte v) { double x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 1.05 / (0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B) + 0.05);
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
            var t = Environment.ExpandEnvironmentVariables(target).Trim();
            if (Config.Current.TaskManagerEnabled)
            {
                string app = t;
                string? launchArgs = args;
                if (string.IsNullOrWhiteSpace(args) && t.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(t))
                {
                    var link = ReadShortcut(t);
                    if (link.TargetPath != null)
                    {
                        app = Environment.ExpandEnvironmentVariables(link.TargetPath);
                        launchArgs = link.Arguments;
                    }
                }
                if (ShellActions.IsTaskManager(app, Environment.SystemDirectory, launchArgs))
                {
                    App.Current.Dispatcher.InvokeAsync(() => App.Current.OpenTaskManager());
                    return;
                }
            }
            if (TryFocusSingleInstanceApp(t, args))
                return;

            Native.AllowSetForegroundWindow(Native.ASFW_ANY);
            if (t.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            {
                var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                psi.ArgumentList.Add(t);
                Process.Start(psi)?.Dispose();
            }
            else
            {
                var psi = new ProcessStartInfo(t) { UseShellExecute = true, Arguments = args ?? "" };
                Process.Start(psi)?.Dispose();
            }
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

    /// <summary>Holt eine bereits laufende App (auch minimiert oder im System-Tray) zuverlässig in den Vordergrund.</summary>
    public static bool TryFocusRunningApp(string processName)
    {
        var hwnd = FindMainAppWindow(processName);
        return hwnd != IntPtr.Zero && Native.BringToForeground(hwnd);
    }

    static bool TryFocusSingleInstanceApp(string target, string? args)
    {
        if (string.IsNullOrWhiteSpace(target) || IconLoader.IsWebUrl(target)) return false;
        var procName = ResolveSingleInstanceProcess(target, args);
        return !string.IsNullOrEmpty(procName) && TryFocusRunningApp(procName);
    }

    static string? ResolveSingleInstanceProcess(string target, string? args)
    {
        // 1) Squirrel AppsFolder-Einträge (z. B. shell:AppsFolder\com.squirrel.Discord.Discord)
        const string squirrelPrefix = @"shell:AppsFolder\com.squirrel.";
        if (target.StartsWith(squirrelPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var parts = target[squirrelPrefix.Length..].Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0) return parts[^1];
        }

        if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            return MatchDiscordToken(target);

        var ext = Path.GetExtension(target);
        var stem = Path.GetFileNameWithoutExtension(target);

        // 2) Direkt auf .exe (z. B. Discord.exe oder Squirrel Update.exe)
        if (string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase))
        {
            var exact = MatchExactDiscordName(stem);
            if (exact != null) return exact;

            if (string.Equals(stem, "Update", StringComparison.OrdinalIgnoreCase))
            {
                var fromArgs = ExtractProcessStartArg(args);
                if (fromArgs != null) return fromArgs;
                return MatchDiscordFolder(Path.GetDirectoryName(target));
            }
            return null;
        }

        // 3) Verknüpfung (.lnk) – fängt Discord.lnk sowie umbenannte Shortcuts auf Squirrel Update.exe ab
        if (string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var exact = MatchExactDiscordName(stem);
            if (exact != null) return exact;

            if (File.Exists(target))
            {
                var (lnkTarget, lnkArgs) = ReadShortcut(target);
                if (!string.IsNullOrWhiteSpace(lnkTarget))
                {
                    var lnkStem = Path.GetFileNameWithoutExtension(lnkTarget);
                    var lnkExact = MatchExactDiscordName(lnkStem);
                    if (lnkExact != null) return lnkExact;

                    if (string.Equals(lnkStem, "Update", StringComparison.OrdinalIgnoreCase))
                    {
                        var fromArgs = ExtractProcessStartArg(lnkArgs);
                        if (fromArgs != null) return fromArgs;
                        return MatchDiscordFolder(Path.GetDirectoryName(lnkTarget));
                    }
                }
            }
        }

        return null;
    }

    static string? MatchExactDiscordName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var n = name.Trim();
        if (n.Equals("Discord", StringComparison.OrdinalIgnoreCase)) return "Discord";
        if (n.Equals("DiscordPTB", StringComparison.OrdinalIgnoreCase) || n.Equals("Discord PTB", StringComparison.OrdinalIgnoreCase)) return "DiscordPTB";
        if (n.Equals("DiscordCanary", StringComparison.OrdinalIgnoreCase) || n.Equals("Discord Canary", StringComparison.OrdinalIgnoreCase)) return "DiscordCanary";
        return null;
    }

    static string? MatchDiscordFolder(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return null;
        return MatchExactDiscordName(Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
    }

    static string? MatchDiscordToken(string value)
    {
        if (value.Contains("DiscordCanary", StringComparison.OrdinalIgnoreCase)) return "DiscordCanary";
        if (value.Contains("DiscordPTB", StringComparison.OrdinalIgnoreCase)) return "DiscordPTB";
        if (value.Contains("Discord", StringComparison.OrdinalIgnoreCase)) return "Discord";
        return null;
    }

    static string? ExtractProcessStartArg(string? args)
    {
        if (string.IsNullOrWhiteSpace(args)) return null;
        const string marker = "--processStart";
        int idx = args.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var rest = args[(idx + marker.Length)..].TrimStart();
        if (rest.Length == 0) return null;
        string token;
        if (rest[0] == '"')
        {
            int end = rest.IndexOf('"', 1);
            token = end > 1 ? rest[1..end] : rest[1..];
        }
        else
        {
            int end = rest.IndexOf(' ');
            token = end > 0 ? rest[..end] : rest;
        }
        var name = Path.GetFileNameWithoutExtension(token.Trim());
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    static (string? TargetPath, string? Arguments) ReadShortcut(string lnkPath)
    {
        object? wsh = null;
        object? sc = null;
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return (null, null);
            wsh = Activator.CreateInstance(t);
            if (wsh == null) return (null, null);
            dynamic shell = wsh;
            dynamic shortcut = shell.CreateShortcut(lnkPath);
            sc = shortcut;
            return (shortcut.TargetPath as string, shortcut.Arguments as string);
        }
        catch { return (null, null); }
        finally
        {
            if (sc != null) try { Marshal.FinalReleaseComObject(sc); } catch { }
            if (wsh != null) try { Marshal.FinalReleaseComObject(wsh); } catch { }
        }
    }

    static IntPtr FindMainAppWindow(string processName)
    {
        var pids = new HashSet<uint>();
        Process[] procs;
        try { procs = Process.GetProcessesByName(processName); }
        catch { return IntPtr.Zero; }

        foreach (var p in procs)
        {
            try { pids.Add((uint)p.Id); }
            catch { }
            finally { p.Dispose(); }
        }
        if (pids.Count == 0) return IntPtr.Zero;

        IntPtr best = IntPtr.Zero;
        int bestScore = int.MinValue;

        Native.EnumWindows((h, _) =>
        {
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (!pids.Contains(pid)) return true;
            if (Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return true;
            if ((Native.GetWindowLong(h, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0) return true;

            int style = Native.GetWindowLong(h, Native.GWL_STYLE);
            bool appStyle = (style & (Native.WS_THICKFRAME | Native.WS_MINIMIZEBOX | Native.WS_MAXIMIZEBOX)) != 0
                            || (style & (Native.WS_CAPTION | Native.WS_SYSMENU)) == (Native.WS_CAPTION | Native.WS_SYSMENU);
            if (!appStyle) return true;

            int titleLen = Native.GetWindowTextLength(h);
            if (titleLen <= 0) return true;
            var sb = new System.Text.StringBuilder(titleLen + 1);
            Native.GetWindowText(h, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (title.Length == 0) return true;
            if (title.Equals("Default IME", StringComparison.OrdinalIgnoreCase) ||
                title.Equals("MSCTFIME UI", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("Updater", StringComparison.OrdinalIgnoreCase))
                return true;

            bool visible = Native.IsWindowVisible(h);
            bool iconic = Native.IsIconic(h);
            int w = 0, height = 0;
            if (Native.GetWindowRect(h, out var r))
            {
                w = r.right - r.left;
                height = r.bottom - r.top;
            }
            if (!iconic && (w < 200 || height < 150)) return true;

            int score = 0;
            if (visible) score += 100;
            if (title.Contains(processName, StringComparison.OrdinalIgnoreCase) ||
                (processName.StartsWith("Discord", StringComparison.OrdinalIgnoreCase) &&
                 title.Contains("Discord", StringComparison.OrdinalIgnoreCase)))
                score += 50;
            if (title.Contains("Popout", StringComparison.OrdinalIgnoreCase)) score -= 40;
            if (iconic || (w >= 600 && height >= 400)) score += 20;

            if (score > bestScore)
            {
                bestScore = score;
                best = h;
            }
            return true;
        }, IntPtr.Zero);

        return best;
    }
}

/// <summary>Lädt gestochen scharfe 256px-Icons (auch für Store-Apps) über die Windows-Shell mit sauberem Alpha-Kanal.</summary>
public static class IconLoader
{
    static readonly ConcurrentDictionary<string, ImageSource?> Cache = new();
    static readonly ConcurrentDictionary<string, byte> FaviconInFlight = new(StringComparer.OrdinalIgnoreCase);
    static readonly HttpClient FaviconHttp = CreateFaviconClient();
    static int _faviconRefreshQueued;

    static HttpClient CreateFaviconClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) FancyEngine");
        return c;
    }

    public static bool IsWebUrl(string? target) =>
        !string.IsNullOrWhiteSpace(target) &&
        (target.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
         target.StartsWith("http://", StringComparison.OrdinalIgnoreCase));

    public static ImageSource? Load(string target, int size)
    {
        if (IsWebUrl(target))
            return LoadWebFavicon(target);
        // Kleine Startmenü-/Suchsymbole brauchen keine 256px-Jumbobitmaps.
        int req = Math.Max(size, 64);
        int flags = req >= 256 ? SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK : SIIGBF_ICONONLY;
        return Cache.GetOrAdd("i" + req + "|" + target, _ => LoadCore(target, req, flags));
    }

    static ImageSource? LoadWebFavicon(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host))
            return null;

        var host = uri.Host.ToLowerInvariant();
        var cacheKey = "web|" + host;
        if (Cache.TryGetValue(cacheKey, out var cached) && cached != null)
            return cached;

        var favDir = Path.Combine(Config.Dir, "Favicons");
        var safeHost = new string(host.Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' ? c : '_').ToArray());
        var localFile = Path.Combine(favDir, safeHost + ".png");

        if (File.Exists(localFile))
        {
            var bmp = LoadLocalBitmap(localFile);
            if (bmp != null)
            {
                Cache[cacheKey] = bmp;
                return bmp;
            }
        }

        // Im Hintergrund hochauflösendes Favicon laden und danach Desktop/Settings aktualisieren
        if (FaviconInFlight.TryAdd(host, 0))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    Directory.CreateDirectory(favDir);
                    byte[]? data = null;
                    foreach (var favUrl in new[]
                             {
                                 $"https://www.google.com/s2/favicons?domain={Uri.EscapeDataString(host)}&sz=128",
                                 $"https://{host}/favicon.ico"
                             })
                    {
                        try
                        {
                            var bytes = await FaviconHttp.GetByteArrayAsync(favUrl);
                            if (bytes.Length >= 64 && bytes.Length <= 2 * 1024 * 1024) { data = bytes; break; }
                        }
                        catch { }
                    }

                    if (data != null)
                    {
                        var tmp = localFile + ".tmp";
                        await File.WriteAllBytesAsync(tmp, data);
                        File.Move(tmp, localFile, overwrite: true);
                        var bmp = LoadLocalBitmap(localFile);
                        if (bmp != null)
                        {
                            Cache[cacheKey] = bmp;
                            if (Interlocked.Exchange(ref _faviconRefreshQueued, 1) == 0)
                            {
                                Application.Current?.Dispatcher.BeginInvoke(async () =>
                                {
                                    await Task.Delay(250);
                                    Interlocked.Exchange(ref _faviconRefreshQueued, 0);
                                    if (!App.Exiting) App.Current.ApplySettings();
                                });
                            }
                        }
                    }
                }
                catch { }
                finally { FaviconInFlight.TryRemove(host, out _); }
            });
        }
        return null;
    }

    static BitmapImage? LoadLocalBitmap(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>Vorschaubild (z. B. erstes Bild eines Videos) statt Icon.</summary>
    public static ImageSource? Thumbnail(string path, int size) =>
        Cache.GetOrAdd("t" + size + "|" + path, _ => LoadCore(path, size, 0));

    static ImageSource? LoadCore(string target, int size, int flags)
    {
        var path = Environment.ExpandEnvironmentVariables(target);
        if (!path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) && !File.Exists(path) && !Directory.Exists(path))
            return null;

        IntPtr hbmp = IntPtr.Zero;
        IShellItemImageFactory? factory = null;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);
            int hr = factory.GetImage(new SIZE { cx = size, cy = size }, flags, out hbmp);
            if (hr != 0 && (flags & SIIGBF_BIGGERSIZEOK) != 0)
                hr = factory.GetImage(new SIZE { cx = size, cy = size }, flags & ~SIIGBF_BIGGERSIZEOK, out hbmp);
            return hr == 0 && hbmp != IntPtr.Zero ? FromHBitmap(hbmp, isIcon: (flags & SIIGBF_ICONONLY) != 0) : null;
        }
        catch { return null; }
        finally
        {
            if (factory != null) try { Marshal.ReleaseComObject(factory); } catch { }
            if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
        }
    }

    static BitmapSource? FromHBitmap(IntPtr hbmp, bool isIcon)
    {
        if (GetObject(hbmp, Marshal.SizeOf<BITMAP>(), out var bm) == 0) return null;
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        if (w <= 0 || h <= 0) return null;
        var bi = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32
        };
        var px = new byte[w * h * 4];
        var dc = GetDC(IntPtr.Zero);
        try { if (GetDIBits(dc, hbmp, 0, (uint)h, px, ref bi, 0) == 0) return null; }
        finally { ReleaseDC(IntPtr.Zero, dc); }

        // Prüfen, ob ein Alphakanal existiert und ob die Pixel gerade (straight) statt premultiplied sind.
        // Straight-BGRA in Pbgra32 erzeugt genau die pixeligen/ausgefransten Ecken bei App-Icons!
        bool hasAlpha = false;
        bool isStraightAlpha = false;
        for (int i = 0; i < px.Length; i += 4)
        {
            byte a = px[i + 3];
            if (a != 0) hasAlpha = true;
            if (a > 0 && a < 255 && (px[i] > a || px[i + 1] > a || px[i + 2] > a))
            {
                isStraightAlpha = true;
                break;
            }
        }

        if (!hasAlpha)
        {
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;
        }
        else if (isStraightAlpha)
        {
            // Sauberes Premultiply für butterweiche, artefaktfreie Anti-Aliasing-Kanten in WPF
            for (int i = 0; i < px.Length; i += 4)
            {
                byte a = px[i + 3];
                if (a == 255) continue;
                if (a == 0) { px[i] = px[i + 1] = px[i + 2] = 0; continue; }
                px[i] = (byte)((px[i] * a + 127) / 255);
                px[i + 1] = (byte)((px[i + 1] * a + 127) / 255);
                px[i + 2] = (byte)((px[i + 2] * a + 127) / 255);
            }
        }
        else
        {
            // Auch bei bereits premultiplied Bitmaps: RGB darf nie größer als Alpha sein + tote 0-Alpha-Reste säubern
            for (int i = 0; i < px.Length; i += 4)
            {
                byte a = px[i + 3];
                if (a == 0) { px[i] = px[i + 1] = px[i + 2] = 0; }
                else if (a < 255)
                {
                    if (px[i] > a) px[i] = a;
                    if (px[i + 1] > a) px[i + 1] = a;
                    if (px[i + 2] > a) px[i + 2] = a;
                }
            }
        }

        // Mini-Icons in 256px-Windows-Jumbo-Rahmen (dünner Außenrand + kleines 32/48px-Icon in der Mitte)
        // sowie Icons mit übermäßigen transparenten Rändern oder Randkontakt (oben abgeschnitten) sauber freistellen
        if (isIcon && w >= 64 && h >= 64)
        {
            int minX = w, minY = h, maxX = -1, maxY = -1;
            int nonZero = 0;
            for (int y = 0; y < h; y++)
            {
                int row = y * w * 4;
                for (int x = 0; x < w; x++)
                {
                    if (px[row + x * 4 + 3] > 6)
                    {
                        nonZero++;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }
            if (maxX >= minX && maxY >= minY)
            {
                int cw = maxX - minX + 1, ch = maxY - minY + 1;
                int contentMax = Math.Max(cw, ch);
                double fill = (double)nonZero / (w * h);

                // 1) Direkt zu kleines Icon ohne Außenrahmen -> zentriert zuschneiden
                if (contentMax >= 16 && contentMax < w * 0.78)
                    return CropIconCentered(px, w, minX, minY, cw, ch);

                // 2) Windows-Jumbo-Rahmen erkennen: dünner Rand bei 0..ring, dann komplett transparenter Graben,
                //    darin ein kleines 32/48px-"Mini-Baby-Icon" in der Mitte -> nur das echte Icon ausschneiden!
                int ring = Math.Max(8, w / 16);
                int inMinX = w, inMinY = h, inMaxX = -1, inMaxY = -1;
                int innerNonZero = 0;
                for (int y = ring; y < h - ring; y++)
                {
                    int row = y * w * 4;
                    for (int x = ring; x < w - ring; x++)
                    {
                        if (px[row + x * 4 + 3] > 6)
                        {
                            innerNonZero++;
                            if (x < inMinX) inMinX = x;
                            if (x > inMaxX) inMaxX = x;
                            if (y < inMinY) inMinY = y;
                            if (y > inMaxY) inMaxY = y;
                        }
                    }
                }
                if (inMaxX >= inMinX && inMaxY >= inMinY)
                {
                    int iw = inMaxX - inMinX + 1, ih = inMaxY - inMinY + 1;
                    int inMax = Math.Max(iw, ih);
                    bool hasMoat = inMinX >= ring + 6 && inMinY >= ring + 6 &&
                                   inMaxX <= w - 1 - ring - 6 && inMaxY <= h - 1 - ring - 6;
                    double outerRatio = (double)(nonZero - innerNonZero) / (w * h);
                    if (hasMoat && inMax >= 16 && inMax < w * 0.72 && outerRatio < 0.18)
                        return CropIconCentered(px, w, inMinX, inMinY, iw, ih);
                }

                // 3) Icons, die direkt an y=0 / Rand stoßen (keine vollflächigen Kacheln), minimal einrücken -> nie oben abgeschnitten
                bool touchesEdge = minY <= 1 || minX <= 1 || maxY >= h - 2 || maxX >= w - 2;
                if (touchesEdge && fill < 0.92)
                    return CropIconCentered(px, w, minX, minY, cw, ch, padRatio: 0.045);
            }
        }

        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
        src.Freeze();
        return src;
    }

    static BitmapSource CropIconCentered(byte[] px, int srcW, int minX, int minY, int cw, int ch, double padRatio = 0.08)
    {
        int contentMax = Math.Max(cw, ch);
        int pad = Math.Max(3, (int)Math.Ceiling(contentMax * padRatio));
        int side = contentMax + pad * 2;
        var cropped = new byte[side * side * 4];
        int dstX0 = (side - cw) / 2;
        int dstY0 = (side - ch) / 2;
        for (int y = 0; y < ch; y++)
        {
            int srcOff = ((minY + y) * srcW + minX) * 4;
            int dstOff = ((dstY0 + y) * side + dstX0) * 4;
            Buffer.BlockCopy(px, srcOff, cropped, dstOff, cw * 4);
        }
        var trimmed = BitmapSource.Create(side, side, 96, 96, PixelFormats.Pbgra32, null, cropped, side * 4);
        trimmed.Freeze();
        return trimmed;
    }

    const int SIIGBF_BIGGERSIZEOK = 0x1;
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
    static SearchIndex<AppEntry>? searchIndex;
    internal static IEnumerable<AppEntry> Search(string query) => searchIndex?.Find(query) ?? [];
    static readonly string[] Skip = ["uninstall", "deinstall", "readme", "liesmich"];

    public static Task<List<AppEntry>> GetAsync() => _loading ??= LoadAsync();

    static async Task<List<AppEntry>> LoadAsync()
    {
        var list = await RunSta(() =>
        {
            var apps = Scan();
            searchIndex = new(apps, a => a.Name);
            return apps;
        });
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
        object? shellObj = null, folderObj = null, itemsObj = null;
        try
        {
            shellObj = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            dynamic shell = shellObj;
            folderObj = shell.NameSpace("shell:::{4234d49b-0245-4df3-b780-3893943456e1}"); // AppsFolder
            if (folderObj != null)
            {
                dynamic folder = folderObj;
                itemsObj = folder.Items();
                if (itemsObj != null)
                {
                    dynamic items = itemsObj;
                    int n = items.Count;
                    for (int i = 0; i < n; i++)
                    {
                        object? itObj = null;
                        try
                        {
                            itObj = items.Item(i);
                            if (itObj == null) continue;
                            dynamic it = itObj;
                            string name = it.Name, path = it.Path;
                            if (string.IsNullOrWhiteSpace(name) || path.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                            // AppsFolder kann eine undurchsichtige App-ID statt des Systempfads liefern.
                            // Nur tatsächliche Task-Manager-Verknüpfungen normalisieren.
                            string target = @"shell:AppsFolder\" + path;
                            if (name.Contains("Task", StringComparison.OrdinalIgnoreCase))
                            {
                                try
                                {
                                    string? exe = it.ExtendedProperty("System.Link.TargetParsingPath") as string;
                                    string? arguments = it.ExtendedProperty("System.Link.Arguments") as string;
                                    if (exe != null && ShellActions.IsTaskManager(Environment.ExpandEnvironmentVariables(exe),
                                            Environment.SystemDirectory, arguments))
                                        target = Environment.ExpandEnvironmentVariables(exe);
                                }
                                catch (COMException) { /* AppsFolder-Ziel beibehalten */ }
                            }
                            list.Add(new AppEntry(name, target));
                        }
                        finally
                        {
                            if (itObj != null) try { Marshal.FinalReleaseComObject(itObj); } catch { }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            list = ScanStartMenu();
        }
        finally
        {
            if (itemsObj != null) try { Marshal.FinalReleaseComObject(itemsObj); } catch { }
            if (folderObj != null) try { Marshal.FinalReleaseComObject(folderObj); } catch { }
            if (shellObj != null) try { Marshal.FinalReleaseComObject(shellObj); } catch { }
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

    /// <summary>Ermittelt Bild oder Video für den Sperrbildschirm (eigene Auswahl → aktueller Desktop-Hintergrund → Windows-Hintergrund).</summary>
    public static string? FindLockMediaPath()
    {
        var custom = Config.Current.WallpaperPath;
        if (!string.IsNullOrWhiteSpace(custom) && File.Exists(custom)) return custom;
        var active = WallpaperEngine.ActiveFile;
        if (!string.IsNullOrWhiteSpace(active) && File.Exists(active)) return active;
        if (Config.Current.LockUsesSavedWallpaper && !Config.Current.WallpaperRandomEnabled
            && Config.Current.WallpaperFile is { } saved && File.Exists(saved)
            && (WallpaperEngine.IsVideo(saved) || WallpaperEngine.IsImage(saved))) return saved;
        return FindWindowsWallpaperPath();
    }

    static string? FindPath()
    {
        var path = FindLockMediaPath();
        if (path == null) return null;
        if (WallpaperEngine.IsVideo(path))
        {
            var poster = WallpaperPoster.PathFor(path);
            return File.Exists(poster) ? poster : null;
        }
        return path;
    }

    static string? FindWindowsWallpaperPath()
    {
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

/// <summary>
/// Setzt den echten Windows-Sperrbildschirm (Win+L) über die offizielle WinRT-API (ohne Adminrechte).
/// Windows unterstützt auf dem System-Sperrbildschirm nur Standbilder – bei Videos wird automatisch ein Standbild erzeugt.
/// </summary>
public static class WindowsLockScreen
{
    static readonly string[] NativeLockExt = [".jpg", ".jpeg", ".png", ".bmp"];
    static string? _lastAppliedSource;

    public static string LastStatus { get; private set; } = "";
    public static event Action? StatusChanged;

    static void SetStatus(string text)
    {
        LastStatus = text;
        Application.Current?.Dispatcher.BeginInvoke(() => StatusChanged?.Invoke());
    }

    public static async Task<bool> ApplyAsync(string? mediaPath, bool force = false)
    {
        if (!Config.Current.SyncWindowsLockScreen && !force) return false;
        var source = !string.IsNullOrWhiteSpace(mediaPath) && File.Exists(mediaPath)
            ? mediaPath
            : WallpaperProvider.FindLockMediaPath();

        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
        {
            SetStatus("Kein Bild oder Video ausgewählt.");
            return false;
        }
        if (!force && string.Equals(_lastAppliedSource, source, StringComparison.OrdinalIgnoreCase))
            return true;

        try
        {
            bool isVideo = WallpaperEngine.IsVideo(source);
            string? imageFile = PrepareImageFile(source, isVideo);
            if (string.IsNullOrWhiteSpace(imageFile) || !File.Exists(imageFile))
            {
                SetStatus("Konnte kein Standbild für den Windows-Sperrbildschirm erzeugen.");
                return false;
            }

            var sf = await Windows.Storage.StorageFile.GetFileFromPathAsync(Path.GetFullPath(imageFile));
            await Windows.System.UserProfile.LockScreen.SetImageFileAsync(sf);
            _lastAppliedSource = source;
            SetStatus(isVideo
                ? $"✓ Windows-Sperrbildschirm gesetzt (Standbild aus Video: {Path.GetFileName(source)})"
                : $"✓ Windows-Sperrbildschirm gesetzt ({Path.GetFileName(source)})");
            return true;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            SetStatus($"Fehler beim Setzen des Windows-Sperrbildschirms: {ex.Message}");
            return false;
        }
    }

    static string? PrepareImageFile(string source, bool isVideo)
    {
        var ext = Path.GetExtension(source).ToLowerInvariant();
        if (!isVideo && NativeLockExt.Contains(ext))
            return source;

        var posterDir = Path.Combine(Config.WallpaperDir, ".poster");
        Directory.CreateDirectory(posterDir);

        if (isVideo)
        {
            var existingPoster = WallpaperPoster.PathFor(source);
            if (File.Exists(existingPoster)) return existingPoster;

            // Hochauflösendes Vorschaubild über die Windows-Shell extrahieren
            var thumb = IconLoader.Thumbnail(source, 1920) as BitmapSource;
            if (thumb == null) return null;
            return SaveAsJpeg(thumb, existingPoster);
        }

        // Andere Bildformate (z. B. .webp, .jfif) nach JPG konvertieren
        var fi = new FileInfo(source);
        var converted = Path.Combine(posterDir, $"lock-{Path.GetFileNameWithoutExtension(source)}-{fi.Length:x}-{fi.LastWriteTimeUtc.Ticks:x}.jpg");
        if (File.Exists(converted)) return converted;

        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri(source);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        bmp.Freeze();
        return SaveAsJpeg(bmp, converted);
    }

    static string SaveAsJpeg(BitmapSource src, string targetPath)
    {
        var enc = new JpegBitmapEncoder { QualityLevel = 92 };
        enc.Frames.Add(BitmapFrame.Create(src));
        using (var fs = File.Create(targetPath)) enc.Save(fs);
        return targetPath;
    }
}

/// <summary>
/// Steuert HKCU\...\Policies\System\DisableLockWorkstation, damit Win+L direkt von FancyEngine abgefangen wird
/// und den animierten 60-FPS-Video-Sperrbildschirm öffnet statt dem statischen Windows-Bildschirm.
/// Beim Deaktivieren oder Beenden von FancyEngine wird der Schlüssel automatisch sauber entfernt.
/// </summary>
public static class WinLockPolicy
{
    const string SubKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    const string ValueName = "DisableLockWorkstation";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(SubKey, false);
                return k?.GetValue(ValueName) is int v && v == 1;
            }
            catch { return false; }
        }
    }

    public static bool SetEnabled(bool enable, bool allowElevate = false)
    {
        try
        {
            if (enable)
            {
                using var k = Registry.CurrentUser.CreateSubKey(SubKey, writable: true);
                k?.SetValue(ValueName, 1, RegistryValueKind.DWord);
                return IsEnabled;
            }
            else
            {
                using var k = Registry.CurrentUser.OpenSubKey(SubKey, writable: true);
                k?.DeleteValue(ValueName, throwOnMissingValue: false);
                return !IsEnabled;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (!allowElevate) return false;
            return RunElevatedReg(enable);
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return false;
        }
    }

    public static void Restore()
    {
        if (IsEnabled) SetEnabled(false, allowElevate: false);
    }

    static bool RunElevatedReg(bool enable)
    {
        try
        {
            string args = enable
                ? $@"add ""HKCU\{SubKey}"" /v {ValueName} /t REG_DWORD /d 1 /f"
                : $@"delete ""HKCU\{SubKey}"" /v {ValueName} /f";
            var psi = new ProcessStartInfo("reg.exe", args)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(8000);
            return enable ? IsEnabled : !IsEnabled;
        }
        catch { return false; }
    }

    /// <summary>Prüft, ob ein Windows-Update auf einen Neustart / das Herunterfahren wartet.</summary>
    public static bool IsWindowsUpdatePending()
    {
        try
        {
            using var wu = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            if (wu != null) return true;
        }
        catch { }
        try
        {
            using var cbs = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            if (cbs != null) return true;
        }
        catch { }
        return false;
    }
}
