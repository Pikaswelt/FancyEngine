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
/// Führt Wallpaper-Engine-Anwendungs- &amp; Game-Wallpaper (type="application", z. B. Unity/Godot/Unreal/DirectX/.exe)
/// rahmenlos in der Desktop-Ebene aus – inklusive Prozessbaum-Fenstererkennung, interaktiver Maus-Weiterleitung,
/// echter Prozess-Pause (NtSuspendProcess) bei Vollbild/Spielen und garantiertem Prozessbaum-Stopp.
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
    IntPtr _mouseHook;
    Native.LowLevelMouseProc? _mouseProc;
    CancellationTokenSource? _launchCts;
    string? _loadedManifest;
    bool _paused;
    System.Drawing.Rectangle _bounds;
    readonly bool _isPrimary;

    public AppWallpaperWindow(System.Drawing.Rectangle? targetBounds = null, bool isPrimary = true)
    {
        _bounds = targetBounds ?? Native.PrimaryScreenBounds();
        _isPrimary = isPrimary;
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
            Native.PlaceOn(this, _bounds, topmost: false);
            DesktopLayer.LockZOrder(this, noActivate: true);
            DesktopLayer.Attach(this, bottom: true, embed: DesktopLayer.CanEmbed, bounds: _bounds);
            InstallMouseHook();
        };
        Loaded += (_, _) =>
        {
            if (!DesktopLayer.IsWindowEmbedded(this))
                Native.PlaceOn(this, _bounds, topmost: false);
            DesktopLayer.Restack();
        };
        DesktopLayer.CoveredChanged += OnCovered;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPower;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Closed += (_, _) =>
        {
            UninstallMouseHook();
            DesktopLayer.CoveredChanged -= OnCovered;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPower;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            DesktopLayer.Detach(this);
            StopChildProcess();
        };
    }

    void InstallMouseHook()
    {
        if (_mouseHook != IntPtr.Zero) return;
        _mouseProc = OnLowLevelMouse;
        _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, Native.GetModuleHandle(null), 0);
    }

    void UninstallMouseHook()
    {
        if (_mouseHook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        _mouseProc = null;
    }

    public void UpdateBounds(System.Drawing.Rectangle bounds)
    {
        if (_bounds == bounds) return;
        _bounds = bounds;
        if (!IsLoaded) return;
        if (DesktopLayer.IsWindowEmbedded(this))
            DesktopLayer.UpdateEmbeddedBounds(this, _bounds);
        else
            Native.PlaceOn(this, _bounds, topmost: false);
        if (_childHwnd != IntPtr.Zero && Native.IsWindow(_childHwnd))
            Native.MoveWindow(_childHwnd, 0, 0, _bounds.Width, _bounds.Height, true);
    }

    IntPtr OnLowLevelMouse(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !_paused && _childHwnd != IntPtr.Zero && !DesktopLayer.IsBoundsCovered(_bounds) && Native.IsWindow(_childHwnd))
        {
            int msg = wParam.ToInt32();
            if (msg is Native.WM_MOUSEMOVE or Native.WM_LBUTTONDOWN or Native.WM_LBUTTONUP
                or Native.WM_RBUTTONDOWN or Native.WM_RBUTTONUP or Native.WM_MBUTTONDOWN or Native.WM_MBUTTONUP
                or Native.WM_MOUSEWHEEL)
            {
                try
                {
                    var info = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                    var hostHwnd = Native.Handle(this);
                    if (_bounds.Contains(info.pt.x, info.pt.y) && Native.IsPointOverDesktop(info.pt.x, info.pt.y, hostHwnd))
                    {
                        var pt = info.pt;
                        Native.ScreenToClient(_childHwnd, ref pt);
                        IntPtr lp = new(unchecked((int)(((pt.y & 0xFFFF) << 16) | (pt.x & 0xFFFF))));
                        IntPtr wp = msg == Native.WM_MOUSEWHEEL
                            ? new((int)(info.mouseData & 0xFFFF0000))
                            : (msg == Native.WM_LBUTTONDOWN ? new IntPtr(1) : IntPtr.Zero);
                        Native.PostMessage(_childHwnd, msg, wp, lp);
                    }
                }
                catch { }
            }
        }
        return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    void OnDisplayChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (DesktopLayer.IsWindowEmbedded(this))
                DesktopLayer.UpdateEmbeddedBounds(this, _bounds);
            else
                Native.PlaceOn(this, _bounds, topmost: false);
            if (_childHwnd != IntPtr.Zero && Native.IsWindow(_childHwnd))
                Native.MoveWindow(_childHwnd, 0, 0, _bounds.Width, _bounds.Height, true);
        });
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
        _preview.Source = null;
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
        string exePath;
        if (Path.IsPathRooted(exeRel))
        {
            exePath = Path.GetFullPath(exeRel);
        }
        else
        {
            var baseDir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            exePath = Path.GetFullPath(Path.Combine(dir, exeRel.Replace('/', '\\').TrimStart('\\')));
            if (!exePath.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
            {
                _status.Text = "";
                return;
            }
        }
        if (!string.Equals(Path.GetExtension(exePath), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exePath))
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
        Process? proc = null;
        bool embedded = false;
        try
        {
            if (ct.IsCancellationRequested) return;
            var hostHwnd = Native.Handle(this);
            var scr = _bounds;

            var psi = new ProcessStartInfo(exePath)
            {
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? workDir,
                Arguments = string.IsNullOrWhiteSpace(extraArgs)
                    ? $"-parentHWND {hostHwnd.ToInt64()} -popupwindow"
                    : extraArgs,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Normal
            };

            proc = Process.Start(psi);
            if (proc == null) return;
            if (ct.IsCancellationRequested) return;
            _childProc = proc;
            WallpaperAudioDucking.RegisterOwnPid((uint)proc.Id);

            // Bis zu 20 Sekunden auf das Hauptfenster im gesamten Prozessbaum warten (Unity/Unreal/Godot/Launcher!)
            IntPtr found = IntPtr.Zero;
            for (int i = 0; i < 200 && !ct.IsCancellationRequested; i++)
            {
                var treePids = Native.GetProcessTreePids((uint)proc.Id);
                if (proc.HasExited && treePids.Count <= 1) return;
                found = FindMainWindowForProcessTree(treePids);
                if (found != IntPtr.Zero) break;
                await Task.Delay(100, ct);
            }

            if (ct.IsCancellationRequested || found == IntPtr.Zero) return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || !Native.IsWindow(found)) return;
                _childHwnd = found;

                // Rahmen & Alt+Tab/Taskbar-Eintrag entfernen und sauber als Kindfenster in unsere Desktop-Ebene einbetten
                int style = Native.GetWindowLong(found, GWL_STYLE);
                style &= ~(WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU | WS_POPUP);
                style |= WS_CHILD;
                Native.SetWindowLong(found, GWL_STYLE, style);

                int exStyle = Native.GetWindowLong(found, Native.GWL_EXSTYLE);
                exStyle &= ~Native.WS_EX_APPWINDOW;
                exStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
                Native.SetWindowLong(found, Native.GWL_EXSTYLE, exStyle);

                Native.SetParent(found, hostHwnd);
                Native.MoveWindow(found, 0, 0, scr.Width, scr.Height, true);
                Native.ShowWindow(found, 4 /* SW_SHOWNOACTIVATE */);
                _status.Text = "";
                SetAudio(muted, volume);
                UpdatePause();
                embedded = true;
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Config.Log(ex);
        }
        finally
        {
            if (!embedded && proc != null)
            {
                try { WallpaperAudioDucking.UnregisterOwnPid((uint)proc.Id); } catch { }
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                if (ReferenceEquals(_childProc, proc))
                {
                    _childProc = null;
                    _childHwnd = IntPtr.Zero;
                    proc.Dispose();
                }
                else
                {
                    try { proc.Dispose(); } catch { }
                }
                try { _ = Dispatcher.BeginInvoke(() => _status.Text = ""); } catch { }
            }
        }
    }

    static IntPtr FindMainWindowForProcessTree(System.Collections.Generic.HashSet<uint> pids)
    {
        IntPtr best = IntPtr.Zero;
        long bestArea = 0;
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h)) return true;
            Native.GetWindowThreadProcessId(h, out var wpid);
            if (!pids.Contains(wpid)) return true;
            if (Native.GetWindowRect(h, out var r))
            {
                long w = r.right - r.left, ht = r.bottom - r.top;
                if (w >= 64 && ht >= 64 && w * ht > bestArea)
                {
                    bestArea = w * ht;
                    best = h;
                }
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

    bool ShouldPause()
    {
        var s = Config.Current;
        return PerformanceManager.PauseWallpaper || (DesktopLayer.IsBoundsCovered(_bounds) && s.WallpaperPauseWhenCovered) ||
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
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(UpdatePause);
            return;
        }
        if (_childHwnd == IntPtr.Zero || !Native.IsWindow(_childHwnd)) return;
        bool pause = ShouldPause();
        if (pause == _paused) return;
        _paused = pause;
        if (pause)
        {
            Native.PostMessage(_childHwnd, Native.WM_ACTIVATEAPP, IntPtr.Zero, IntPtr.Zero);
            Native.ShowWindow(_childHwnd, 0 /* SW_HIDE */);
            if (_childProc is { HasExited: false })
                Native.SetProcessTreeSuspended((uint)_childProc.Id, true);
        }
        else
        {
            if (_childProc is { HasExited: false })
                Native.SetProcessTreeSuspended((uint)_childProc.Id, false);
            Native.ShowWindow(_childHwnd, 4 /* SW_SHOWNOACTIVATE */);
            Native.PostMessage(_childHwnd, Native.WM_ACTIVATEAPP, new IntPtr(1), IntPtr.Zero);
        }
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
            if (_paused) { Native.SetProcessTreeSuspended((uint)p.Id, false); _paused = false; }
            if (!p.HasExited) p.Kill(entireProcessTree: true);
        }
        catch { }
        finally { p.Dispose(); }
    }
}
