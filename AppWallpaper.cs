using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FancyEngine;

/// <summary>
/// Führt Wallpaper-Engine-Anwendungs-Wallpaper (type="application", z. B. Unity/Godot/Unreal/.exe)
/// rahmenlos in der Desktop-Ebene aus – inklusive Vorschau-Fallback, sauberem Pausieren bei Vollbild
/// und garantiertem Prozess-Stopp beim Wechseln oder Beenden.
/// </summary>
public sealed class AppWallpaperWindow : Window, IVideoSurface
{
    const int GWL_STYLE = -16;
    const int WS_CAPTION = 0x00C00000;
    const int WS_THICKFRAME = 0x00040000;
    const int WS_MINIMIZEBOX = 0x00020000;
    const int WS_MAXIMIZEBOX = 0x00010000;
    const int WS_SYSMENU = 0x00080000;
    const int WS_POPUP = unchecked((int)0x80000000);
    const int WS_CHILD = 0x40000000;

    readonly Image _preview = new() { Stretch = Stretch.UniformToFill };
    readonly TextBlock _status = new()
    {
        FontSize = 13, Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 255, 255, 255)),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 0, 28)
    };

    Process? _childProc;
    IntPtr _childHwnd;
    CancellationTokenSource? _launchCts;
    string? _loadedManifest;
    bool _paused;

    public AppWallpaperWindow()
    {
        Title = "FancyEngine App Wallpaper";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = Brushes.Black;
        Left = Top = -32000;
        Width = Height = 10;

        Content = new Grid { Children = { _preview, _status } };

        SourceInitialized += (_, _) =>
        {
            Native.AddExStyle(this, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            Native.ClearOwner(this);
            Native.PlaceOn(this, Native.PrimaryScreenBounds(), topmost: false);
            DesktopLayer.LockZOrder(this, noActivate: true);
            DesktopLayer.Attach(this, bottom: true, embed: DesktopLayer.CanEmbed);
        };
        Loaded += (_, _) =>
        {
            if (!DesktopLayer.IsEmbedded)
                Native.PlaceOn(this, Native.PrimaryScreenBounds(), topmost: false);
            DesktopLayer.Restack();
        };
        DesktopLayer.CoveredChanged += OnCovered;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower;
        Closed += (_, _) =>
        {
            DesktopLayer.CoveredChanged -= OnCovered;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPower;
            DesktopLayer.Detach(this);
            StopChildProcess();
        };
    }

    public void Play(string manifestPath, bool muted, double volume)
    {
        if (string.Equals(_loadedManifest, manifestPath, StringComparison.OrdinalIgnoreCase) && _childProc is { HasExited: false })
        {
            SetAudio(muted, volume);
            return;
        }
        _loadedManifest = manifestPath;
        StopChildProcess();

        var m = WebWallpaperWindow.TryReadManifest(manifestPath);
        if (m == null) return;
        var dir = Path.GetDirectoryName(manifestPath) ?? "";

        // Sofort Vorschau-Bild anzeigen, damit es nie schwarz flackert
        var previewPath = WallpaperEngine.GetPreviewPath(manifestPath);
        if (!string.IsNullOrEmpty(previewPath) && File.Exists(previewPath))
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.UriSource = new Uri(Path.GetFullPath(previewPath), UriKind.Absolute);
                bi.EndInit();
                bi.Freeze();
                _preview.Source = bi;
            }
            catch { }
        }

        var exeRel = m.Executable ?? m.Entry;
        if (string.IsNullOrWhiteSpace(exeRel))
        {
            _status.Text = "";
            return;
        }
        var exePath = Path.IsPathRooted(exeRel) ? exeRel : Path.Combine(dir, exeRel.Replace('/', '\\').TrimStart('\\'));
        if (!File.Exists(exePath))
        {
            _status.Text = "";
            return;
        }

        _launchCts = new CancellationTokenSource();
        var ct = _launchCts.Token;
        _ = LaunchAndEmbedAsync(exePath, dir, m.Arguments ?? "", muted, volume, ct);
    }

    async Task LaunchAndEmbedAsync(string exePath, string workDir, string extraArgs, bool muted, double volume, CancellationToken ct)
    {
        try
        {
            var hostHwnd = Native.Handle(this);
            var scr = Native.PrimaryScreenBounds();

            var psi = new ProcessStartInfo(exePath)
            {
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? workDir,
                Arguments = string.IsNullOrWhiteSpace(extraArgs)
                    ? $"-parentHWND {hostHwnd.ToInt64()} -popupwindow"
                    : extraArgs,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Normal
            };

            var proc = Process.Start(psi);
            if (proc == null) return;
            _childProc = proc;
            WallpaperAudioDucking.RegisterOwnPid((uint)proc.Id);

            // Bis zu 15 Sekunden auf das Hauptfenster warten (auch Launcher/Splash-Apps)
            IntPtr found = IntPtr.Zero;
            for (int i = 0; i < 150 && !ct.IsCancellationRequested; i++)
            {
                if (proc.HasExited) return;
                found = FindMainWindowForProcess(proc.Id);
                if (found != IntPtr.Zero) break;
                await Task.Delay(100, ct);
            }

            if (ct.IsCancellationRequested || proc.HasExited || found == IntPtr.Zero) return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || proc.HasExited) return;
                _childHwnd = found;

                // Rahmen entfernen und sauber als Kindfenster in unser Desktop-Wallpaper-Fenster einbetten
                int style = Native.GetWindowLong(found, GWL_STYLE);
                style &= ~(WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU | WS_POPUP);
                style |= WS_CHILD;
                Native.SetWindowLong(found, GWL_STYLE, style);
                Native.SetParent(found, hostHwnd);
                Native.MoveWindow(found, 0, 0, scr.Width, scr.Height, true);
                Native.ShowWindow(found, 4 /* SW_SHOWNOACTIVATE */);
                _status.Text = "";
                SetAudio(muted, volume);
                UpdatePause();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Config.Log(ex);
        }
    }

    static IntPtr FindMainWindowForProcess(int pid)
    {
        IntPtr best = IntPtr.Zero;
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h)) return true;
            Native.GetWindowThreadProcessId(h, out var wpid);
            if ((int)wpid != pid) return true;
            if (Native.GetWindowRect(h, out var r) && (r.right - r.left) >= 64 && (r.bottom - r.top) >= 64)
            {
                best = h;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    public void SetAudio(bool muted, double volume)
    {
        if (_childProc is not { HasExited: false }) return;
        try
        {
            float target = muted ? 0f : (float)Math.Clamp(volume, 0, 1);
            foreach (var pid in Native.GetProcessTreePids((uint)_childProc.Id))
                VolumeEngine.SetApp((int)pid, target);
        }
        catch { }
    }

    static bool ShouldPause()
    {
        var s = Config.Current;
        return (DesktopLayer.Covered && s.WallpaperPauseWhenCovered) ||
               (s.WallpaperPauseOnBatterySaver && Native.BatterySaverOn());
    }

    void OnCovered(bool _) => UpdatePause();

    void OnPower(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.StatusChange)
            Dispatcher.BeginInvoke(UpdatePause);
    }

    void UpdatePause()
    {
        if (_childHwnd == IntPtr.Zero || !Native.IsWindow(_childHwnd)) return;
        bool pause = ShouldPause();
        if (pause == _paused) return;
        _paused = pause;
        Native.ShowWindow(_childHwnd, pause ? 0 /* SW_HIDE */ : 4 /* SW_SHOWNOACTIVATE */);
    }

    void StopChildProcess()
    {
        try { _launchCts?.Cancel(); _launchCts?.Dispose(); } catch { }
        _launchCts = null;
        _childHwnd = IntPtr.Zero;
        var p = _childProc;
        _childProc = null;
        if (p == null) return;
        try { WallpaperAudioDucking.UnregisterOwnPid((uint)p.Id); } catch { }
        try
        {
            if (!p.HasExited) p.Kill(entireProcessTree: true);
        }
        catch { }
        finally { p.Dispose(); }
    }
}
