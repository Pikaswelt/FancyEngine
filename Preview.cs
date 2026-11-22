using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FancyEngine;

/// <summary>
/// Entwickler-Hilfe: "FancyEngine.exe --preview &lt;ordner&gt;" zeichnet Desktop-Widgets, Einstellungsseiten
/// und Start-Animation als PNG – nur die eigenen Fenster, nie den restlichen Bildschirm.
/// </summary>
internal static class Preview
{
    public static bool Active { get; private set; }

    public static async void Run(string dir, Func<WidgetWindow[]> widgets, SettingsWindow settings)
    {
        Active = true;
        Directory.CreateDirectory(dir);
        await Wait(2500);

        // Audio-Welle zweimal kurz hintereinander -> zeigt, ob sie sich bewegt
        foreach (var w in widgets())
        {
            if (w.Key != "visualizer" || VisualTreeHelper.GetChildrenCount(w) == 0 || VisualTreeHelper.GetChild(w, 0) is not FrameworkElement v) continue;
            Save(Snap(v, Brushes.Black), Path.Combine(dir, "wave-a.png"));
            await Wait(450);
            Save(Snap(v, Brushes.Black), Path.Combine(dir, "wave-b.png"));
        }

        // Desktop-Komposition aus allen Widgets
        var wa = SystemParameters.PrimaryScreenWidth;
        var ha = SystemParameters.PrimaryScreenHeight;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x18)), null, new Rect(0, 0, wa, ha));
            foreach (var w in widgets())
            {
                if (VisualTreeHelper.GetChildrenCount(w) == 0 || VisualTreeHelper.GetChild(w, 0) is not FrameworkElement fe || fe.ActualWidth <= 0) continue;
                var bmp = Snap(fe);
                dc.PushOpacity(w.Opacity);
                dc.DrawImage(bmp, new Rect(w.Left, w.Top, bmp.Width, bmp.Height));
                dc.Pop();
            }
        }
        Save(Render(dv, (int)wa, (int)ha), Path.Combine(dir, "desktop.png"));

        foreach (var page in new[] { "desktop", "apps", "dock", "volume", "look", "lock", "boot", "system" })
        {
            settings.ShowPage(page);
            await Wait(page == "dock" ? 1500 : 300);
            if (settings.Content is FrameworkElement root) Save(Snap(root, settings.Background), Path.Combine(dir, $"settings-{page}.png"));
        }
        settings.Close();

        // Sperrbildschirm: Uhr- und PIN-Ansicht
        var lw = new LockWindow();
        lw.Show();
        await Wait(1600);
        if (lw.Content is FrameworkElement l1) Save(Snap(l1, Brushes.Black), Path.Combine(dir, "lock-clock.png"));
        lw.PreviewPin();
        await Wait(900);
        if (lw.Content is FrameworkElement l2) Save(Snap(l2, Brushes.Black), Path.Combine(dir, "lock-pin.png"));
        lw.PreviewClose();

        var boot = new BootWindow();
        boot.Play();
        foreach (var t in new[] { 600, 1300, 2300 })
        {
            await Wait(t - (t == 600 ? 0 : t == 1300 ? 600 : 1300));
            if (boot.Content is FrameworkElement b) Save(Snap(b, Brushes.Black), Path.Combine(dir, $"boot-{t}.png"));
        }
        Application.Current.Shutdown();
    }

    static System.Threading.Tasks.Task Wait(int ms) => System.Threading.Tasks.Task.Delay(ms);

    static BitmapSource Snap(FrameworkElement fe, Brush? bg = null)
    {
        var size = new Size(fe.ActualWidth, fe.ActualHeight);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            if (bg != null) dc.DrawRectangle(bg, null, new Rect(size));
            dc.DrawRectangle(new VisualBrush(fe) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, Viewbox = new Rect(size), ViewboxUnits = BrushMappingMode.Absolute }, null, new Rect(size));
        }
        return Render(dv, (int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height));
    }

    static BitmapSource Render(Visual v, int w, int h)
    {
        var rtb = new RenderTargetBitmap(Math.Max(1, w), Math.Max(1, h), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(v);
        rtb.Freeze();
        return rtb;
    }

    static void Save(BitmapSource b, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(b));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}

