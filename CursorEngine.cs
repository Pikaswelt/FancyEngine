using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SD = System.Drawing;
using SD2D = System.Drawing.Drawing2D;
using SDI = System.Drawing.Imaging;

namespace FancyEngine;

/// <summary>
/// Systemweiter Custom-Mauszeiger (eingebaute Vektor-Stile oder eigene .cur/.ani/.png/.ico-Dateien).
/// Verwendet Win32 SetSystemCursor im Arbeitsspeicher und stellt beim Deaktivieren/Beenden
/// per SPI_SETCURSORS automatisch die ursprünglichen Windows-Mauszeiger wieder her.
/// </summary>
public static class CursorEngine
{
    public static readonly (string Key, string Name, string Description)[] Presets =
    [
        ("neon-arrow",      "Neon-Pfeil",   "Moderner Zeiger mit Akzent-Leuchten und klarem Rand"),
        ("cyber-blade",     "Cyber-Klinge", "Scharfe Gaming-Klinge im zweifarbigen Neon-Look"),
        ("minimal-dot",     "Minimal-Ring", "Schlichter Ring mit leuchtendem Zentrum"),
        ("precision-cross", "Fadenkreuz",   "Präzisions-Fadenkreuz für Desktop & Games"),
        ("sakura",          "Sakura-Glow",  "Zarter Zeiger mit weichem Blüten-Schimmer"),
        ("custom",          "Eigene Datei", "Beliebige .cur-, .ani-, .png- oder .ico-Datei"),
    ];

    static readonly object SyncLock = new();
    static bool _applied;
    static bool _exitHooked;
    static string? _lastSig;

    public static void Apply()
    {
        var s = Config.Current;
        string effColor = ResolveColorHex(s);
        string sig = $"{s.CustomCursorEnabled}|{s.CustomCursorStyle}|{s.CustomCursorPath}|{s.CustomCursorHandPath}|" +
                     $"{s.CustomCursorApplyToHand}|{s.CustomCursorApplyToText}|{s.CustomCursorSize}|{effColor}|{s.CustomCursorHotspot}";

        lock (SyncLock)
        {
            if (!s.CustomCursorEnabled)
            {
                if (_applied) RestoreLocked();
                _lastSig = sig;
                return;
            }

            if (_applied && sig == _lastSig) return;

            if (!_exitHooked)
            {
                _exitHooked = true;
                AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
            }

            try
            {
                // Vor dem Neusetzen sauber auf Windows-Standard zurücksetzen, damit abgewählte Rollen (z. B. Hand/Text) zurückkehren
                if (_applied)
                {
                    Native.SystemParametersInfoRaw(Native.SPI_SETCURSORS, 0, IntPtr.Zero, 0);
                    _applied = false;
                }

                int size = Math.Clamp(s.CustomCursorSize, 24, 96);
                string style = (s.CustomCursorStyle ?? "neon-arrow").ToLowerInvariant();
                SD.Color accent = ToDrawingColor(effColor);

                IntPtr normalCur = CreateCursorForRole(s, style, size, accent, hand: false);
                if (normalCur == IntPtr.Zero)
                {
                    RestoreLocked();
                    return;
                }

                try
                {
                    SetRoleCursor(normalCur, Native.OCR_NORMAL);

                    if (s.CustomCursorApplyToHand)
                    {
                        IntPtr handCur = CreateCursorForRole(s, style, size, accent, hand: true);
                        if (handCur != IntPtr.Zero)
                        {
                            try { SetRoleCursor(handCur, Native.OCR_HAND); }
                            finally { Native.DestroyCursor(handCur); }
                        }
                        else
                        {
                            SetRoleCursor(normalCur, Native.OCR_HAND);
                        }
                    }

                    if (s.CustomCursorApplyToText)
                    {
                        IntPtr textCur = CreateIBeamCursor(size, accent);
                        if (textCur != IntPtr.Zero)
                        {
                            try { SetRoleCursor(textCur, Native.OCR_IBEAM); }
                            finally { Native.DestroyCursor(textCur); }
                        }
                    }

                    _applied = true;
                    _lastSig = sig;
                }
                finally
                {
                    Native.DestroyCursor(normalCur);
                }
            }
            catch (Exception ex)
            {
                _applied = false;
                _lastSig = null;
                Config.Log(ex);
            }
        }
    }

    public static void Shutdown()
    {
        lock (SyncLock)
        {
            if (_applied) RestoreLocked();
        }
    }

    public static void Restore()
    {
        lock (SyncLock) RestoreLocked();
    }

    static void RestoreLocked()
    {
        try
        {
            Native.SystemParametersInfoRaw(Native.SPI_SETCURSORS, 0, IntPtr.Zero, Native.SPIF_SENDCHANGE);
        }
        catch (Exception ex) { Config.Log(ex); }
        _applied = false;
        _lastSig = null;
    }

    public static ImageSource? RenderPreview(ShellSettings s, bool hand = false, int previewSize = 56)
    {
        try
        {
            string style = (s.CustomCursorStyle ?? "neon-arrow").ToLowerInvariant();
            int size = Math.Clamp(previewSize, 24, 96);
            SD.Color accent = ToDrawingColor(ResolveColorHex(s));

            if (style == "custom")
            {
                string? path = hand && !string.IsNullOrWhiteSpace(s.CustomCursorHandPath)
                    ? s.CustomCursorHandPath
                    : s.CustomCursorPath;

                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    return null;

                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext is ".cur" or ".ani")
                {
                    IntPtr h = LoadNativeCursorFile(path, size);
                    if (h == IntPtr.Zero) return null;
                    try
                    {
                        var src = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        return src;
                    }
                    finally { Native.DestroyCursor(h); }
                }

                var imgBytes = LoadImageAsPbgra(path, size);
                if (imgBytes == null) return null;
                var bmpSrc = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, imgBytes, size * 4);
                bmpSrc.Freeze();
                return bmpSrc;
            }

            var (bytes, _, _) = RenderPresetPbgra(style, size, accent, hand);
            var bs = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, bytes, size * 4);
            bs.Freeze();
            return bs;
        }
        catch
        {
            return null;
        }
    }

    static string ResolveColorHex(ShellSettings s) =>
        !string.IsNullOrWhiteSpace(s.CustomCursorColor) && Theme.TryParse(s.CustomCursorColor, out _)
            ? s.CustomCursorColor.Trim()
            : s.Accent;

    static SD.Color ToDrawingColor(string hex)
    {
        var c = Theme.TryParse(hex, out var wpf) ? wpf : Theme.Accent;
        return SD.Color.FromArgb(255, c.R, c.G, c.B);
    }

    static void SetRoleCursor(IntPtr templateCursor, uint ocrId)
    {
        // SetSystemCursor übernimmt und zerstört das übergebene Handle -> immer eine Kopie übergeben
        IntPtr copy = Native.CopyIcon(templateCursor);
        if (copy != IntPtr.Zero && !Native.SetSystemCursor(copy, ocrId))
            Native.DestroyCursor(copy);
    }

    static IntPtr CreateCursorForRole(ShellSettings s, string style, int size, SD.Color accent, bool hand)
    {
        if (style == "custom")
        {
            string? path = hand
                ? (!string.IsNullOrWhiteSpace(s.CustomCursorHandPath) ? s.CustomCursorHandPath : s.CustomCursorPath)
                : s.CustomCursorPath;

            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext is ".cur" or ".ani")
                {
                    IntPtr h = LoadNativeCursorFile(path, size);
                    if (h != IntPtr.Zero) return h;
                }
                else
                {
                    var imgBytes = LoadImageAsPbgra(path, size);
                    if (imgBytes != null)
                    {
                        var (hx, hy) = ResolveHotspot(s.CustomCursorHotspot, size);
                        return CreateCursorFromPbgra(imgBytes, size, size, hx, hy);
                    }
                }
            }

            if (hand) return IntPtr.Zero;
            // Fallback auf eingebauten Stil, falls noch keine eigene Datei gewählt wurde
            style = "neon-arrow";
        }

        var (pixels, hotX, hotY) = RenderPresetPbgra(style, size, accent, hand);
        return CreateCursorFromPbgra(pixels, size, size, hotX, hotY);
    }

    static IntPtr LoadNativeCursorFile(string path, int size)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".cur")
        {
            IntPtr sized = Native.LoadImage(IntPtr.Zero, path, Native.IMAGE_CURSOR, size, size, Native.LR_LOADFROMFILE);
            if (sized != IntPtr.Zero) return sized;
        }
        return Native.LoadCursorFromFile(path);
    }

    static (int X, int Y) ResolveHotspot(string? hotspot, int size) => (hotspot ?? "topleft").ToLowerInvariant() switch
    {
        "center" => (size / 2, size / 2),
        "topcenter" => (size / 2, Math.Max(1, size / 12)),
        _ => (Math.Max(1, size / 14), Math.Max(1, size / 14)),
    };

    static byte[]? LoadImageAsPbgra(string path, int size)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return null;

            // Bei .ico die höchstauflösende Variante wählen
            BitmapSource frame = decoder.Frames[0];
            foreach (var f in decoder.Frames)
            {
                if (f.PixelWidth > frame.PixelWidth) frame = f;
            }

            double scale = Math.Min((double)size / Math.Max(1, frame.PixelWidth), (double)size / Math.Max(1, frame.PixelHeight));
            BitmapSource scaled = Math.Abs(scale - 1.0) > 0.01
                ? new TransformedBitmap(frame, new ScaleTransform(scale, scale))
                : frame;

            var pbgra = scaled.Format == PixelFormats.Pbgra32
                ? scaled
                : new FormatConvertedBitmap(scaled, PixelFormats.Pbgra32, null, 0);

            int w = pbgra.PixelWidth;
            int h = pbgra.PixelHeight;
            var srcPixels = new byte[w * h * 4];
            pbgra.CopyPixels(srcPixels, w * 4, 0);

            if (w == size && h == size) return srcPixels;

            // Auf quadratische Größe (size x size) zentrieren/ausrichten
            var dst = new byte[size * size * 4];
            int copyW = Math.Min(w, size);
            int copyH = Math.Min(h, size);
            int offX = (size - copyW) / 2;
            int offY = (size - copyH) / 2;
            for (int y = 0; y < copyH; y++)
                Buffer.BlockCopy(srcPixels, y * w * 4, dst, ((offY + y) * size + offX) * 4, copyW * 4);
            return dst;
        }
        catch
        {
            return null;
        }
    }

    static IntPtr CreateCursorFromPbgra(byte[] pixels, int width, int height, int hotX, int hotY)
    {
        var bmi = new Native.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // Top-Down DIB passend zu Pbgra32
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0,
        };

        IntPtr hColor = Native.CreateDIBSection(IntPtr.Zero, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (hColor == IntPtr.Zero || bits == IntPtr.Zero)
        {
            if (hColor != IntPtr.Zero) Native.DeleteObject(hColor);
            return IntPtr.Zero;
        }

        // 1-bpp AND-Maske: 1 für volltransparente Pixel (Alpha == 0), 0 für sichtbare -> schützt auch Legacy/RDP-Pfade vor schwarzen Rändern
        int maskStride = ((width + 15) / 16) * 2;
        var maskBytes = new byte[maskStride * height];
        for (int y = 0; y < height; y++)
        {
            int rowOff = y * width * 4;
            int maskRow = y * maskStride;
            for (int x = 0; x < width; x++)
            {
                int pxIdx = rowOff + x * 4 + 3;
                if (pxIdx < pixels.Length && pixels[pxIdx] == 0)
                    maskBytes[maskRow + (x >> 3)] |= (byte)(0x80 >> (x & 7));
            }
        }
        var maskPin = GCHandle.Alloc(maskBytes, GCHandleType.Pinned);
        IntPtr hMask = IntPtr.Zero;
        try
        {
            Marshal.Copy(pixels, 0, bits, Math.Min(pixels.Length, width * height * 4));
            hMask = Native.CreateBitmap(width, height, 1, 1, maskPin.AddrOfPinnedObject());
            if (hMask == IntPtr.Zero) return IntPtr.Zero;

            var ii = new Native.ICONINFO
            {
                fIcon = false,
                xHotspot = Math.Clamp(hotX, 0, Math.Max(0, width - 1)),
                yHotspot = Math.Clamp(hotY, 0, Math.Max(0, height - 1)),
                hbmMask = hMask,
                hbmColor = hColor,
            };
            return Native.CreateIconIndirect(ref ii);
        }
        finally
        {
            maskPin.Free();
            if (hMask != IntPtr.Zero) Native.DeleteObject(hMask);
            Native.DeleteObject(hColor);
        }
    }

    static (byte[] Pixels, int HotX, int HotY) RenderPresetPbgra(string style, int size, SD.Color accent, bool hand)
    {
        using var bmp = new SD.Bitmap(size, size, SDI.PixelFormat.Format32bppPArgb);
        using var g = SD.Graphics.FromImage(bmp);
        g.SmoothingMode = SD2D.SmoothingMode.AntiAlias;
        g.PixelOffsetMode = SD2D.PixelOffsetMode.HighQuality;
        g.Clear(SD.Color.Transparent);

        float s = size;
        int hotX = (int)Math.Round(s * 0.14f);
        int hotY = (int)Math.Round(s * 0.10f);

        var glowCol = SD.Color.FromArgb(95, accent.R, accent.G, accent.B);
        var darkEdge = SD.Color.FromArgb(235, 14, 14, 22);
        var lightFill = SD.Color.FromArgb(250, 248, 250, 255);

        switch (style)
        {
            case "cyber-blade":
            {
                hotX = (int)Math.Round(s * 0.12f);
                hotY = (int)Math.Round(s * 0.10f);
                var tip = new SD.PointF(s * 0.12f, s * 0.10f);
                var pts = hand
                    ? new[]
                    {
                        tip,
                        new SD.PointF(s * 0.84f, s * 0.36f),
                        new SD.PointF(s * 0.56f, s * 0.52f),
                        new SD.PointF(s * 0.44f, s * 0.86f),
                    }
                    : new[]
                    {
                        tip,
                        new SD.PointF(s * 0.80f, s * 0.42f),
                        new SD.PointF(s * 0.48f, s * 0.50f),
                        new SD.PointF(s * 0.36f, s * 0.88f),
                    };

                DrawGlowPoly(g, pts, glowCol, s * 0.12f);
                using var fill1 = new SD.SolidBrush(SD.Color.FromArgb(245, 22, 22, 34));
                using var fill2 = new SD.SolidBrush(accent);
                g.FillPolygon(fill1, pts);

                // Zweite Klingenhälfte im Akzent-Look
                var wing = new[] { pts[0], pts[1], pts[2] };
                g.FillPolygon(fill2, wing);

                using var edge = new SD.Pen(SD.Color.FromArgb(245, 255, 255, 255), Math.Max(1.3f, s * 0.045f))
                {
                    LineJoin = SD2D.LineJoin.Miter
                };
                g.DrawPolygon(edge, pts);
                break;
            }

            case "minimal-dot":
            {
                hotX = size / 2;
                hotY = size / 2;
                float cx = s * 0.5f, cy = s * 0.5f;
                float rOuter = hand ? s * 0.34f : s * 0.28f;
                float rDot = hand ? s * 0.13f : s * 0.10f;

                using (var halo = new SD.Pen(glowCol, Math.Max(3f, s * 0.12f)))
                    g.DrawEllipse(halo, cx - rOuter, cy - rOuter, rOuter * 2, rOuter * 2);
                using (var outerDark = new SD.Pen(darkEdge, Math.Max(2.2f, s * 0.09f)))
                    g.DrawEllipse(outerDark, cx - rOuter, cy - rOuter, rOuter * 2, rOuter * 2);
                using (var ring = new SD.Pen(lightFill, Math.Max(1.4f, s * 0.055f)))
                    g.DrawEllipse(ring, cx - rOuter, cy - rOuter, rOuter * 2, rOuter * 2);

                using (var dotDark = new SD.SolidBrush(darkEdge))
                    g.FillEllipse(dotDark, cx - rDot - 1.2f, cy - rDot - 1.2f, (rDot + 1.2f) * 2, (rDot + 1.2f) * 2);
                using (var dot = new SD.SolidBrush(accent))
                    g.FillEllipse(dot, cx - rDot, cy - rDot, rDot * 2, rDot * 2);
                break;
            }

            case "precision-cross":
            {
                hotX = size / 2;
                hotY = size / 2;
                float c = s * 0.5f;
                float inner = s * 0.11f;
                float outer = hand ? s * 0.40f : s * 0.36f;
                float wDark = Math.Max(2.8f, s * 0.10f);
                float wCol = Math.Max(1.4f, s * 0.055f);

                void DrawArms(SD.Pen pen)
                {
                    if (hand)
                    {
                        float dIn = inner * 0.85f, dOut = outer * 0.82f;
                        g.DrawLine(pen, c - dOut, c - dOut, c - dIn, c - dIn);
                        g.DrawLine(pen, c + dIn, c - dIn, c + dOut, c - dOut);
                        g.DrawLine(pen, c - dOut, c + dOut, c - dIn, c + dIn);
                        g.DrawLine(pen, c + dIn, c + dIn, c + dOut, c + dOut);
                    }
                    else
                    {
                        g.DrawLine(pen, c, c - outer, c, c - inner);
                        g.DrawLine(pen, c, c + inner, c, c + outer);
                        g.DrawLine(pen, c - outer, c, c - inner, c);
                        g.DrawLine(pen, c + inner, c, c + outer, c);
                    }
                }

                using (var pGlow = new SD.Pen(glowCol, wDark + s * 0.06f) { StartCap = SD2D.LineCap.Round, EndCap = SD2D.LineCap.Round })
                    DrawArms(pGlow);
                using (var pDark = new SD.Pen(darkEdge, wDark) { StartCap = SD2D.LineCap.Round, EndCap = SD2D.LineCap.Round })
                    DrawArms(pDark);
                using (var pCol = new SD.Pen(accent, wCol) { StartCap = SD2D.LineCap.Round, EndCap = SD2D.LineCap.Round })
                    DrawArms(pCol);

                float dotR = Math.Max(1.5f, s * 0.055f);
                using var dotBrush = new SD.SolidBrush(SD.Color.White);
                g.FillEllipse(dotBrush, c - dotR, c - dotR, dotR * 2, dotR * 2);
                break;
            }

            case "sakura":
            {
                hotX = (int)Math.Round(s * 0.14f);
                hotY = (int)Math.Round(s * 0.10f);
                var pts = new[]
                {
                    new SD.PointF(s * 0.14f, s * 0.10f),
                    new SD.PointF(s * 0.14f, s * 0.82f),
                    new SD.PointF(s * 0.34f, s * 0.65f),
                    new SD.PointF(s * 0.49f, s * 0.90f),
                    new SD.PointF(s * 0.60f, s * 0.84f),
                    new SD.PointF(s * 0.45f, s * 0.59f),
                    new SD.PointF(s * 0.72f, s * 0.57f),
                };

                var pinkGlow = SD.Color.FromArgb(105, 255, 111, 174);
                DrawGlowPoly(g, pts, pinkGlow, s * 0.13f);
                using (var darkPen = new SD.Pen(SD.Color.FromArgb(225, 42, 16, 36), Math.Max(2.2f, s * 0.085f)) { LineJoin = SD2D.LineJoin.Round })
                    g.DrawPolygon(darkPen, pts);
                using (var grad = new SD2D.LinearGradientBrush(
                           new SD.PointF(0, 0), new SD.PointF(s, s),
                           SD.Color.FromArgb(255, 255, 240, 248),
                           SD.Color.FromArgb(255, Math.Max(accent.R, (byte)220), Math.Min(accent.G, (byte)150), Math.Max(accent.B, (byte)195))))
                    g.FillPolygon(grad, pts);

                if (hand)
                {
                    float bx = s * 0.74f, by = s * 0.28f, br = s * 0.13f;
                    using var bFill = new SD.SolidBrush(SD.Color.FromArgb(240, 255, 111, 174));
                    using var bEdge = new SD.Pen(SD.Color.White, Math.Max(1.2f, s * 0.04f));
                    g.FillEllipse(bFill, bx - br, by - br, br * 2, br * 2);
                    g.DrawEllipse(bEdge, bx - br, by - br, br * 2, br * 2);
                }
                break;
            }

            default: // "neon-arrow"
            {
                hotX = (int)Math.Round(s * 0.14f);
                hotY = (int)Math.Round(s * 0.10f);
                var pts = new[]
                {
                    new SD.PointF(s * 0.14f, s * 0.10f),
                    new SD.PointF(s * 0.14f, s * 0.84f),
                    new SD.PointF(s * 0.34f, s * 0.66f),
                    new SD.PointF(s * 0.49f, s * 0.91f),
                    new SD.PointF(s * 0.61f, s * 0.85f),
                    new SD.PointF(s * 0.46f, s * 0.60f),
                    new SD.PointF(s * 0.73f, s * 0.58f),
                };

                DrawGlowPoly(g, pts, glowCol, s * 0.13f);
                using (var darkPen = new SD.Pen(darkEdge, Math.Max(2.2f, s * 0.085f)) { LineJoin = SD2D.LineJoin.Round })
                    g.DrawPolygon(darkPen, pts);
                using (var body = new SD.SolidBrush(SD.Color.FromArgb(248, 24, 24, 34)))
                    g.FillPolygon(body, pts);
                using (var neonPen = new SD.Pen(accent, Math.Max(1.5f, s * 0.055f)) { LineJoin = SD2D.LineJoin.Round })
                    g.DrawPolygon(neonPen, pts);

                if (hand)
                {
                    float rx = s * 0.72f, ry = s * 0.25f, rr = s * 0.14f;
                    using var halo = new SD.SolidBrush(glowCol);
                    using var ring = new SD.Pen(accent, Math.Max(1.5f, s * 0.05f));
                    using var core = new SD.SolidBrush(lightFill);
                    g.FillEllipse(halo, rx - rr * 1.3f, ry - rr * 1.3f, rr * 2.6f, rr * 2.6f);
                    g.DrawEllipse(ring, rx - rr, ry - rr, rr * 2, rr * 2);
                    g.FillEllipse(core, rx - rr * 0.35f, ry - rr * 0.35f, rr * 0.7f, rr * 0.7f);
                }
                break;
            }
        }

        return (ExtractPbgraBytes(bmp), hotX, hotY);
    }

    static IntPtr CreateIBeamCursor(int size, SD.Color accent)
    {
        using var bmp = new SD.Bitmap(size, size, SDI.PixelFormat.Format32bppPArgb);
        using var g = SD.Graphics.FromImage(bmp);
        g.SmoothingMode = SD2D.SmoothingMode.AntiAlias;
        g.Clear(SD.Color.Transparent);

        float cx = size * 0.5f;
        float top = size * 0.14f, bot = size * 0.86f;
        float cap = size * 0.16f;

        void Stroke(SD.Pen p)
        {
            g.DrawLine(p, cx, top, cx, bot);
            g.DrawLine(p, cx - cap, top, cx + cap, top);
            g.DrawLine(p, cx - cap, bot, cx + cap, bot);
        }

        using (var glow = new SD.Pen(SD.Color.FromArgb(95, accent.R, accent.G, accent.B), Math.Max(4f, size * 0.14f)) { StartCap = SD2D.LineCap.Round, EndCap = SD2D.LineCap.Round })
            Stroke(glow);
        using (var dark = new SD.Pen(SD.Color.FromArgb(230, 14, 14, 22), Math.Max(2.6f, size * 0.09f)) { StartCap = SD2D.LineCap.Round, EndCap = SD2D.LineCap.Round })
            Stroke(dark);
        using (var fg = new SD.Pen(accent, Math.Max(1.4f, size * 0.05f)) { StartCap = SD2D.LineCap.Round, EndCap = SD2D.LineCap.Round })
            Stroke(fg);

        return CreateCursorFromPbgra(ExtractPbgraBytes(bmp), size, size, size / 2, size / 2);
    }

    static void DrawGlowPoly(SD.Graphics g, SD.PointF[] pts, SD.Color glowCol, float width)
    {
        using var glowPen = new SD.Pen(glowCol, Math.Max(3f, width)) { LineJoin = SD2D.LineJoin.Round };
        g.DrawPolygon(glowPen, pts);
    }

    static byte[] ExtractPbgraBytes(SD.Bitmap bmp)
    {
        var rect = new SD.Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, SDI.ImageLockMode.ReadOnly, SDI.PixelFormat.Format32bppPArgb);
        try
        {
            int len = bmp.Width * bmp.Height * 4;
            var bytes = new byte[len];
            int srcStride = data.Stride;
            int rowBytes = bmp.Width * 4;
            for (int y = 0; y < bmp.Height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * srcStride), bytes, y * rowBytes, rowBytes);
            return bytes;
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }
}
