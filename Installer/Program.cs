using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace FancyEngineSetup;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        var app = new Application();
        app.Run(new SetupWindow());
    }
}

sealed class SetupWindow : Window
{
    static readonly string VersionText = typeof(SetupWindow).Assembly.GetName().Version is { } v
        ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}"
        : "0.6.34";
    readonly string _installDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FancyEngine");

    readonly CheckBox _cbDesktop = new() { Content = "Desktop-Verknüpfung erstellen", IsChecked = true, Foreground = Brushes.White, FontSize = 13, Margin = new Thickness(0, 0, 0, 8) };
    readonly CheckBox _cbAutostart = new() { Content = "Mit Windows starten (Autostart)", IsChecked = true, Foreground = Brushes.White, FontSize = 13, Margin = new Thickness(0, 0, 0, 8) };
    readonly CheckBox _cbLaunch = new() { Content = "FancyEngine nach der Installation direkt starten", IsChecked = true, Foreground = Brushes.White, FontSize = 13 };

    readonly Border _barFill = new()
    {
        Height = 7, CornerRadius = new CornerRadius(3.5), HorizontalAlignment = HorizontalAlignment.Left, Width = 0,
        Background = new LinearGradientBrush(Color.FromRgb(0x38, 0xC6, 0xF4), Color.FromRgb(0xBF, 0x5A, 0xF2), 0)
    };
    readonly Grid _barWrap;
    readonly TextBlock _status = new() { FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 255, 255, 255)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    readonly Button _installBtn;
    readonly Button _closeBtn;
    bool _installing;
    bool _done;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

    public SetupWindow()
    {
        Title = $"FancyEngine v{VersionText} Setup";
        Width = 580;
        Height = 430;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(0x0C, 0x0C, 0x12));
        UseLayoutRounding = true;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1, round = 2;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        };

        var root = new Grid();

        // Hintergrundbild + dunkles Glas-Scrim
        try
        {
            var bg = new Image
            {
                Source = new BitmapImage(new Uri("pack://application:,,,/backdrop.png")),
                Stretch = Stretch.UniformToFill,
                Opacity = 0.34,
                IsHitTestVisible = false
            };
            RenderOptions.SetBitmapScalingMode(bg, BitmapScalingMode.HighQuality);
            root.Children.Add(bg);
        }
        catch { }

        root.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(0xCC, 0x0A, 0x0A, 0x12), 0),
                    new(Color.FromArgb(0xD8, 0x0C, 0x0C, 0x16), 0.55),
                    new(Color.FromArgb(0xF0, 0x09, 0x09, 0x0F), 1)
                }, new Point(0, 0), new Point(0, 1))
        });

        var layout = new Grid { Margin = new Thickness(28, 22, 28, 24) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header (ziehbar)
        var header = new Grid { Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 18) };
        header.MouseLeftButtonDown += (_, e) => { if (e.ChangedButton == MouseButton.Left) DragMove(); };

        var logo = new Border
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Child = new Image
            {
                Source = new BitmapImage(new Uri("pack://application:,,,/app.ico")),
                Width = 34, Height = 34,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                logo,
                new StackPanel
                {
                    Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = $"FancyEngine v{VersionText} Installer", FontSize = 21, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
                        new TextBlock { Text = "Desktop Experience · Home-Tab · Wallpaper Engine 1-Klick-Sync", FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255)) }
                    }
                }
            }
        };

        var xBtn = MakeButton("✕", false);
        xBtn.Width = 34; xBtn.Height = 32; xBtn.Padding = new Thickness(0);
        xBtn.HorizontalAlignment = HorizontalAlignment.Right;
        xBtn.VerticalAlignment = VerticalAlignment.Top;
        xBtn.Click += (_, _) => { if (!_installing) Close(); };

        header.Children.Add(titleRow);
        header.Children.Add(xBtn);
        Grid.SetRow(header, 0);
        layout.Children.Add(header);

        // Hauptkarte
        bool alreadyInstalled = File.Exists(Path.Combine(_installDir, "FancyEngine.exe"));
        _barWrap = new Grid
        {
            Height = 7, Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed,
            Children =
            {
                new Border { Height = 7, CornerRadius = new CornerRadius(3.5), Background = new SolidColorBrush(Color.FromArgb(0x2A, 255, 255, 255)) },
                _barFill
            }
        };

        var card = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(20, 16, 20, 16),
            Background = new SolidColorBrush(Color.FromArgb(0x99, 0x12, 0x13, 0x1E)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "Installationsordner", FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255)) },
                    new TextBlock { Text = _installDir, FontSize = 12.5, Foreground = Brushes.White, Margin = new Thickness(0, 2, 0, 14), TextTrimming = TextTrimming.CharacterEllipsis },
                    _cbDesktop,
                    _cbAutostart,
                    _cbLaunch,
                    _barWrap,
                    _status
                }
            }
        };
        _status.Text = alreadyInstalled
            ? $"Bestehende Installation erkannt – wird sauber auf v{VersionText} aktualisiert (Einstellungen bleiben erhalten)."
            : "Bereit zur Installation – keine Adminrechte erforderlich.";

        Grid.SetRow(card, 1);
        layout.Children.Add(card);

        // Footer
        _closeBtn = MakeButton("Abbrechen", false);
        _closeBtn.Margin = new Thickness(0, 0, 10, 0);
        _closeBtn.Click += (_, _) => { if (!_installing) Close(); };

        _installBtn = MakeButton(alreadyInstalled ? $"Auf v{VersionText} aktualisieren" : "Jetzt installieren", true);
        _installBtn.Click += async (_, _) =>
        {
            if (_done) { Close(); return; }
            await RunInstallAsync();
        };

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
            Children = { _closeBtn, _installBtn }
        };
        Grid.SetRow(footer, 2);
        layout.Children.Add(footer);

        root.Children.Add(layout);
        Content = root;
        Closing += (_, e) => { if (_installing) e.Cancel = true; };
    }

    static Button MakeButton(string text, bool accent)
    {
        return new Button
        {
            Content = text,
            Padding = new Thickness(18, 10, 18, 10),
            FontSize = 13,
            FontWeight = accent ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = Brushes.White,
            Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(accent ? Color.FromArgb(0x88, 0x38, 0xC6, 0xF4) : Color.FromArgb(0x30, 255, 255, 255)),
            Background = accent
                ? new LinearGradientBrush(Color.FromRgb(0x1E, 0x9E, 0xE6), Color.FromRgb(0x7C, 0x5C, 0xFF), 0)
                : new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255))
        };
    }

    void SetProgress(double pct, string text)
    {
        Dispatcher.Invoke(() =>
        {
            _status.Text = text;
            double maxW = _barWrap.ActualWidth > 40 ? _barWrap.ActualWidth : 480;
            _barFill.Width = Math.Clamp(pct / 100.0, 0, 1) * maxW;
        });
    }

    async Task RunInstallAsync()
    {
        if (_installing) return;
        _installing = true;
        _installBtn.IsEnabled = false;
        _closeBtn.IsEnabled = false;
        _cbDesktop.IsEnabled = _cbAutostart.IsEnabled = _cbLaunch.IsEnabled = false;
        _barWrap.Visibility = Visibility.Visible;

        bool makeDesktop = _cbDesktop.IsChecked == true;
        bool enableAuto = _cbAutostart.IsChecked == true;
        bool launchAfter = _cbLaunch.IsChecked == true;

        try
        {
            await Task.Run(() =>
            {
                SetProgress(10, "Beende laufende FancyEngine-Instanzen …");
                try
                {
                    using var ev = EventWaitHandle.OpenExisting(@"Local\FancyEngine.Quit");
                    ev.Set();
                    Thread.Sleep(1400);
                }
                catch { }
                var performance = Path.Combine(_installDir, "Performance", "FancyEngine2.exe");
                if (File.Exists(performance))
                {
                    try { using var q = Process.Start(new ProcessStartInfo(performance, "--quit") { UseShellExecute = false }); q?.WaitForExit(2000); } catch { }
                    foreach (var p in Process.GetProcessesByName("FancyEngine2"))
                        using (p)
                            try { if (!p.WaitForExit(3000)) p.Kill(); } catch { }
                }
                foreach (var p in Process.GetProcessesByName("FancyEngine"))
                {
                    using (p)
                    {
                        try { if (!p.WaitForExit(1500)) p.Kill(); } catch { }
                    }
                }
                Thread.Sleep(300);

                SetProgress(22, "Bereite Zielordner vor …");
                Directory.CreateDirectory(_installDir);
                CleanupOldLockedFiles(_installDir);
                var oldStarters = Path.Combine(_installDir, "StarterWallpapers");
                if (Directory.Exists(oldStarters))
                {
                    try { Directory.Delete(oldStarters, true); } catch { }
                }

                SetProgress(30, $"Entpacke FancyEngine v{VersionText} …");
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("FancyEngineSetup.payload.zip")
                    ?? throw new InvalidOperationException("Eingebettetes Installationspaket fehlt.");
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

                // Alte Self-Contained-.NET-Reste (z. B. hostfxr.dll, coreclr.dll) entfernen,
                // sonst sucht der neue framework-dependent AppHost nach einer lokalen Runtime statt der globalen!
                CleanupStaleFiles(_installDir, archive);

                int total = Math.Max(1, archive.Entries.Count);
                int idx = 0;
                string fullInstallRoot = Path.GetFullPath(_installDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                         + Path.DirectorySeparatorChar;
                foreach (var entry in archive.Entries)
                {
                    idx++;
                    var dest = Path.GetFullPath(Path.Combine(_installDir, entry.FullName));
                    if (!dest.StartsWith(fullInstallRoot, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        Directory.CreateDirectory(dest);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    ExtractEntrySafely(entry, dest);
                    SetProgress(30 + (double)idx / total * 55.0, $"Kopiere {entry.Name} …");
                }

                var exePath = Path.Combine(_installDir, "FancyEngine.exe");

                SetProgress(90, "Erstelle Verknüpfungen & Registrierung …");
                var startMenuLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "FancyEngine.lnk");
                CreateShortcut(startMenuLink, exePath, "FancyEngine Desktop Experience");
                if (makeDesktop)
                {
                    var desktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "FancyEngine.lnk");
                    CreateShortcut(desktopLink, exePath, "FancyEngine Desktop Experience");
                }

                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\FancyEngine"))
                {
                    k.SetValue("DisplayName", "FancyEngine");
                    k.SetValue("DisplayIcon", exePath);
                    k.SetValue("DisplayVersion", VersionText);
                    k.SetValue("Publisher", "FancyEngine");
                    k.SetValue("InstallLocation", _installDir);
                    k.SetValue("UninstallString", $"\"{exePath}\" --uninstall");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }

                if (enableAuto)
                {
                    using var rk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                    rk.SetValue("FancyEngine", $"\"{exePath}\"");
                }

                SetProgress(100, $"✓ FancyEngine v{VersionText} wurde erfolgreich installiert!");

                if (launchAfter && File.Exists(exePath))
                {
                    Process.Start(new ProcessStartInfo(exePath)
                    {
                        WorkingDirectory = _installDir,
                        UseShellExecute = true
                    })?.Dispose();
                }
            });

            _done = true;
            _status.Foreground = new SolidColorBrush(Color.FromRgb(0x63, 0xE6, 0x8C));
            _installBtn.Content = "Fertigstellen";
            _installBtn.IsEnabled = true;
            _closeBtn.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            _status.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
            _status.Text = "Fehler bei der Installation: " + ex.Message;
            _installBtn.IsEnabled = true;
            _closeBtn.IsEnabled = true;
        }
        finally
        {
            _installing = false;
        }
    }

    static void CleanupOldLockedFiles(string dir)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.old.*", SearchOption.AllDirectories))
            {
                try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }

    static void CleanupStaleFiles(string installDir, ZipArchive archive)
    {
        try
        {
            var expected = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "TaskbarTap.dll"
            };
            foreach (var e in archive.Entries)
            {
                if (!string.IsNullOrEmpty(e.Name))
                    expected.Add(e.FullName.Replace('/', '\\'));
            }

            foreach (var file in Directory.EnumerateFiles(installDir, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                if (!expected.Contains(name))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
        catch { }
    }

    static void ExtractEntrySafely(ZipArchiveEntry entry, string dest)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                entry.ExtractToFile(dest, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < 2)
                {
                    Thread.Sleep(250);
                    continue;
                }

                // Geladene DLLs (z. B. TaskbarTap.dll in explorer.exe) lassen sich in Windows umbenennen,
                // auch wenn sie nicht direkt überschrieben werden dürfen.
                if (File.Exists(dest))
                {
                    var moved = $"{dest}.old.{Environment.TickCount64}";
                    try
                    {
                        File.Move(dest, moved, overwrite: true);
                        entry.ExtractToFile(dest, overwrite: true);
                        return;
                    }
                    catch
                    {
                        // Falls identische Größe oder Explorer die DLL komplett blockiert: bei TaskbarTap.dll nicht abbrechen
                        if (string.Equals(entry.Name, "TaskbarTap.dll", StringComparison.OrdinalIgnoreCase))
                            return;
                    }
                }
                throw;
            }
        }
    }

    static void CreateShortcut(string linkPath, string targetExe, string desc)
    {
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return;
            dynamic shell = Activator.CreateInstance(t)!;
            dynamic sc = shell.CreateShortcut(linkPath);
            sc.TargetPath = targetExe;
            sc.WorkingDirectory = Path.GetDirectoryName(targetExe);
            sc.IconLocation = targetExe + ",0";
            sc.Description = desc;
            sc.Save();
        }
        catch { }
    }
}
