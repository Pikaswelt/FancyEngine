using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace FancyEngine;

/// <summary>Eine Windows-Benachrichtigung, wie FancyEngine sie anzeigt.</summary>
public sealed class NoteItem
{
    public uint Id { get; init; }
    public string App { get; init; } = "";
    public string Aumid { get; init; } = "";
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public string? LinkUrl { get; init; }
    public string? SiteUrl { get; init; }
    internal ToastLaunch? Launch { get; set; }
    public DateTime Time { get; init; }
    public ImageSource? Logo { get; set; }
    public string Letter => App.Length > 0 ? char.ToUpperInvariant(App[0]).ToString() : "•";
    public string TimeText => (DateTime.Now - Time).TotalMinutes < 1 ? "jetzt" : Time.Date == DateTime.Today ? Time.ToString("HH:mm") : Time.ToString("dd.MM. HH:mm");
    public Visibility BodyVisibility => string.IsNullOrWhiteSpace(Body) ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>
/// Liest die Windows-Benachrichtigungen mit (UserNotificationListener) und zeigt sie im FancyEngine-Look.
/// Die Windows-eigenen Banner schaltet man in den Windows-Einstellungen aus – die Mitteilungen landen
/// trotzdem in der Mitteilungszentrale und damit hier.
/// </summary>
public static class NotificationCenter
{
    static UserNotificationListener? _listener;
    static readonly DispatcherTimer Timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1500) };
    static readonly HashSet<uint> Seen = new();
    static readonly Dictionary<string, ImageSource?> Logos = new();
    static readonly ConcurrentDictionary<string, byte> SuppressedAumids = new(StringComparer.OrdinalIgnoreCase);
    static bool _events, _pending;
    static void NotificationArrived(UserNotificationListener sender, UserNotificationChangedEventArgs args)
    {
        Timer.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!Timer.IsEnabled) return;
            if (_busy) _pending = true;
            else _ = Poll();
        }), DispatcherPriority.Background);
    }

    static bool _primed, _busy, _starting, _hooked, _winSuppressed, _exitHooked;
    static WinNotifBackup? _backup;
    static readonly object BannerSync = new();

    const string NotifSettingsPath = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    const string GlobalToastsValue = "NOC_GLOBAL_SETTING_TOASTS_ENABLED";
    const string ShowBannerValue = "ShowBanner";
    static string BackupFilePath => Path.Combine(Config.Dir, "windows-notifications-backup.json");

    sealed class WinNotifBackup
    {
        public bool HadGlobal { get; set; }
        public int GlobalValue { get; set; }
        public Dictionary<string, int?> AppBanners { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Neueste zuerst.</summary>
    public static ObservableCollection<NoteItem> Items { get; } = new();
    public static string Status { get; private set; } = "Aus";
    public static bool Running => Timer.IsEnabled;
    public static event Action? StatusChanged;

    public static void Apply()
    {
        var d = Application.Current?.Dispatcher;
        if (d != null && !d.CheckAccess())
        {
            d.BeginInvoke(Apply);
            return;
        }
        if (Config.Current.NotificationsEnabled) _ = Start();
        else Stop();
    }

    static void SetStatus(string s)
    {
        Status = s;
        StatusChanged?.Invoke();
    }

    static async Task Start()
    {
        if (Timer.IsEnabled || _starting) return;
        _starting = true;
        try
        {
            _listener ??= UserNotificationListener.Current;
            var access = await _listener.RequestAccessAsync();
            if (access != UserNotificationListenerAccessStatus.Allowed)
            {
                RestoreWindowsBanners();
                SetStatus("Kein Zugriff – unter Windows → Datenschutz → Benachrichtigungen erlauben");
                return;
            }
            if (!_exitHooked)
            {
                _exitHooked = true;
                AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreWindowsBanners();
            }
            if (App.Exiting || !Config.Current.NotificationsEnabled) return;
            SuppressWindowsBanners();
            try
            {
                _listener.NotificationChanged += NotificationArrived;
                _events = true;
            }
            catch { _events = false; }
            Timer.Interval = TimeSpan.FromMilliseconds(_events ? 30000 : 1500);
            if (!_hooked)
            {
                // Das Ereignis "NotificationChanged" gibt es nur für Store-Apps -> sparsam abfragen
                Timer.Tick += async (_, _) => await Poll();
                _hooked = true;
            }
            Timer.Start();
            SetStatus("Aktiv");
            await Poll();
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            RestoreWindowsBanners();
            SetStatus("Auf diesem PC nicht verfügbar");
        }
        finally { _starting = false; }
    }

    public static void Stop()
    {
        var d = Application.Current?.Dispatcher;
        if (d != null && !d.CheckAccess())
        {
            d.BeginInvoke(Stop);
            RestoreWindowsBanners();
            return;
        }
        Timer.Stop();
        if (_events && _listener != null)
        {
            try { _listener.NotificationChanged -= NotificationArrived; } catch { }
        }
        _events = _pending = false;
        ToastHost.CloseAll();
        _primed = false;
        Seen.Clear();
        RestoreWindowsBanners();
        if (!Config.Current.NotificationsEnabled) SetStatus("Aus");
    }

    static void SuppressWindowsBanners()
    {
        lock (BannerSync)
        try
        {
            if (_backup == null && File.Exists(BackupFilePath))
            {
                try
                {
                    _backup = JsonSerializer.Deserialize<WinNotifBackup>(File.ReadAllText(BackupFilePath));
                }
                catch { _backup = null; }
            }

            bool isNewBackup = _backup == null;
            _backup ??= new WinNotifBackup();

            using var settingsKey = Registry.CurrentUser.CreateSubKey(NotifSettingsPath);
            if (settingsKey == null) return;

            if (isNewBackup)
            {
                var curGlobal = settingsKey.GetValue(GlobalToastsValue);
                if (curGlobal is int gi)
                {
                    _backup.HadGlobal = true;
                    _backup.GlobalValue = gi;
                }
                else
                {
                    _backup.HadGlobal = false;
                }
            }
            settingsKey.SetValue(GlobalToastsValue, 0, RegistryValueKind.DWord);

            foreach (var subName in settingsKey.GetSubKeyNames())
            {
                if (string.IsNullOrWhiteSpace(subName) ||
                    subName.Equals("Windows.ActionCenter.SmartOptOut", StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    using var sub = settingsKey.OpenSubKey(subName, writable: true);
                    if (sub == null) continue;
                    if (!_backup.AppBanners.ContainsKey(subName))
                        _backup.AppBanners[subName] = sub.GetValue(ShowBannerValue) is int sv ? sv : null;
                    sub.SetValue(ShowBannerValue, 0, RegistryValueKind.DWord);
                }
                catch { }
            }

            SaveBackup();
            BroadcastNotifChange();
            SuppressedAumids.Clear();
            foreach (var k in _backup.AppBanners.Keys) SuppressedAumids[k] = 0;
            _winSuppressed = true;
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static void QueueSuppressAppBanner(string aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid) || !_winSuppressed || SuppressedAumids.ContainsKey(aumid))
            return;
        _ = Task.Run(() => SuppressAppBanner(aumid));
    }

    static void SuppressAppBanner(string aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid) || aumid.Length > 256 ||
            aumid.IndexOfAny(['\\', '/', '\0']) >= 0 || aumid.Contains(".."))
            return;
        lock (BannerSync)
        try
        {
            if (!_winSuppressed || _backup == null || _backup.AppBanners.ContainsKey(aumid))
            {
                SuppressedAumids[aumid] = 0;
                return;
            }
            using var settingsKey = Registry.CurrentUser.CreateSubKey(NotifSettingsPath);
            using var sub = settingsKey?.CreateSubKey(aumid);
            if (sub == null) return;
            _backup.AppBanners[aumid] = sub.GetValue(ShowBannerValue) is int sv ? sv : null;
            sub.SetValue(ShowBannerValue, 0, RegistryValueKind.DWord);
            SuppressedAumids[aumid] = 0;
            SaveBackup();
            BroadcastNotifChange();
        }
        catch { }
    }

    static void RestoreWindowsBanners()
    {
        lock (BannerSync)
        try
        {
            if (_backup == null && File.Exists(BackupFilePath))
            {
                try
                {
                    _backup = JsonSerializer.Deserialize<WinNotifBackup>(File.ReadAllText(BackupFilePath));
                }
                catch { _backup = null; }
            }
            if (_backup == null)
            {
                _winSuppressed = false;
                return;
            }

            using var settingsKey = Registry.CurrentUser.OpenSubKey(NotifSettingsPath, writable: true);
            if (settingsKey != null)
            {
                if (_backup.HadGlobal)
                    settingsKey.SetValue(GlobalToastsValue, _backup.GlobalValue, RegistryValueKind.DWord);
                else
                    settingsKey.DeleteValue(GlobalToastsValue, throwOnMissingValue: false);

                foreach (var (subName, origVal) in _backup.AppBanners)
                {
                    try
                    {
                        using var sub = settingsKey.OpenSubKey(subName, writable: true);
                        if (sub == null) continue;
                        if (origVal.HasValue)
                            sub.SetValue(ShowBannerValue, origVal.Value, RegistryValueKind.DWord);
                        else
                            sub.DeleteValue(ShowBannerValue, throwOnMissingValue: false);
                    }
                    catch { }
                }
            }

            BroadcastNotifChange();
            try { if (File.Exists(BackupFilePath)) File.Delete(BackupFilePath); } catch { }
            _backup = null;
            SuppressedAumids.Clear();
            _winSuppressed = false;
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static void SaveBackup()
    {
        if (_backup == null) return;
        try
        {
            Directory.CreateDirectory(Config.Dir);
            var tmp = BackupFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_backup));
            File.Move(tmp, BackupFilePath, true);
        }
        catch { }
    }

    static void BroadcastNotifChange()
    {
        try
        {
            Native.SendNotifyMessage(Native.HWND_BROADCAST, Native.WM_SETTINGCHANGE, UIntPtr.Zero, "Policy");
            Native.SendNotifyMessage(Native.HWND_BROADCAST, Native.WM_SETTINGCHANGE, UIntPtr.Zero, NotifSettingsPath);
        }
        catch { }
    }

    /// <summary>Sollen gerade keine Banner erscheinen (Nicht stören, Spiel im Vollbild, gesperrt)?</summary>
    static bool Quiet()
    {
        var s = Config.Current;
        if (ProfileManager.Current.Quiet || s.NotificationsDoNotDisturb || App.Current.IsCovered) return true;
        return s.NotificationsQuietInFullscreen && DesktopLayer.ForegroundIsFullscreen();
    }

    static async Task Poll()
    {
        if (_busy || _listener == null) return;
        _busy = true;
        try
        {
            var list = await _listener.GetNotificationsAsync(NotificationKinds.Toast);
            if (!Timer.IsEnabled) return;
            var ids = new HashSet<uint>();
            var newItems = new List<NoteItem>();
            foreach (var n in list.OrderBy(n => n.CreationTime))
            {
                if (!Timer.IsEnabled) return;
                ids.Add(n.Id);
                if (!Seen.Add(n.Id)) continue;
                var item = await Read(n);
                if (!Timer.IsEnabled) return;
                if (item == null) continue;
                item.Launch = await Task.Run(() => ToastPayload.Find(item.Id, item.Aumid, item.Title));
                if (!Timer.IsEnabled) return;
                if (item.Aumid.Length > 0) QueueSuppressAppBanner(item.Aumid);
                Items.Insert(0, item);
                newItems.Add(item);
            }
            if (_primed && newItems.Count > 0 && !Quiet())
            {
                // Bei einer Benachrichtigungs-Flut nur die neuesten Max Banner einblenden, damit kein Fenster-Sturm entsteht
                int start = Math.Max(0, newItems.Count - ToastHost.Max);
                for (int i = start; i < newItems.Count; i++)
                    ToastHost.Show(newItems[i]);
            }
            _primed = true;

            // In Windows entfernt (weggeklickt, von der App zurückgezogen) -> hier auch
            for (int i = Items.Count - 1; i >= 0; i--)
                if (Items[i].Id != 0 && !ids.Contains(Items[i].Id)) Items.RemoveAt(i);
            while (Items.Count > 50) Items.RemoveAt(Items.Count - 1);
            Seen.IntersectWith(ids);
        }
        catch (Exception ex) { Config.Log(ex); }
        finally
        {
            _busy = false;
            if (_pending && Timer.IsEnabled)
            {
                _pending = false;
                _ = Poll();
            }
        }
    }

    static async Task<NoteItem?> Read(UserNotification n)
    {
        try
        {
            string app = "App", aumid = "";
            try
            {
                app = n.AppInfo.DisplayInfo.DisplayName;
                aumid = n.AppInfo.AppUserModelId;
            }
            catch { }

            var binding = n.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
            var texts = binding?.GetTextElements()?.Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList() ?? new List<string>();
            var title = texts.Count > 0 ? texts[0] : app;
            var body = string.Join("\n", texts.Skip(1));
            var (linkUrl, siteUrl) = ExtractUrls(app, aumid, texts);
            return new NoteItem
            {
                Id = n.Id,
                App = app,
                Aumid = aumid,
                Title = title,
                Body = body,
                LinkUrl = linkUrl,
                SiteUrl = siteUrl,
                Time = n.CreationTime.LocalDateTime,
                Logo = await Logo(n, aumid),
            };
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return null;
        }
    }

    static async Task<ImageSource?> Logo(UserNotification n, string aumid)
    {
        if (aumid.Length > 0 && Logos.TryGetValue(aumid, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            var r = n.AppInfo.DisplayInfo.GetLogo(new Windows.Foundation.Size(64, 64));
            using var ws = await r.OpenReadAsync();
            using var s = ws.AsStream();
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms);
            var bytes = ms.ToArray();
            img = await Task.Run<ImageSource?>(() =>
            {
                using var bms = new MemoryStream(bytes, writable: false);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = bms;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            });
        }
        catch
        {
            // Klassische Desktop-Apps: Symbol asynchron auf STA-Thread über die Shell laden (blockiert nie den UI-Thread)
            if (aumid.Length > 0) img = await LoadShellIconAsync(@"shell:AppsFolder\" + aumid, 48);
        }
        if (aumid.Length > 0)
        {
            if (Logos.Count >= 256) Logos.Clear();
            Logos[aumid] = img;
        }
        return img;
    }

    static Task<ImageSource?> LoadShellIconAsync(string target, int size)
    {
        var tcs = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { tcs.TrySetResult(IconLoader.Load(target, size)); }
            catch { tcs.TrySetResult(null); }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    static readonly Regex FullUrlRx = new(@"https?://[^\s<>""'\)\]]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex DomainLineRx = new(@"^(?:https?://)?([a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)+)(/[^\s]*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex ChromiumLaunchRx = new(@"^\d+\|.*\|https?://", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static bool IsBrowserApp(string app, string aumid)
    {
        var s = (app + " " + aumid).ToLowerInvariant();
        return s.Contains("chrome") || s.Contains("edge") || s.Contains("brave")
            || s.Contains("firefox") || s.Contains("opera") || s.Contains("vivaldi")
            || aumid.StartsWith("TheBrowserCompany.Arc", StringComparison.OrdinalIgnoreCase)
            || string.Equals(app.Trim(), "Arc", StringComparison.OrdinalIgnoreCase);
    }

    static bool IsChromiumToast(NoteItem item, string? launch)
    {
        var s = (item.Aumid + " " + item.App).ToLowerInvariant();
        if (s.Contains("chrome") || s.Contains("edge") || s.Contains("brave")
            || s.Contains("vivaldi") || s.Contains("opera"))
            return true;
        return !string.IsNullOrWhiteSpace(launch) && ChromiumLaunchRx.IsMatch(launch);
    }

    static string? FindChromiumExe(NoteItem item)
    {
        var s = (item.Aumid + " " + item.App).ToLowerInvariant();
        string proc, exeName;
        string[] fallbacks;

        if (s.Contains("msedge") || s.Contains("edge"))
        {
            proc = "msedge";
            exeName = "msedge.exe";
            fallbacks = new[]
            {
                @"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe",
                @"%ProgramFiles%\Microsoft\Edge\Application\msedge.exe",
                @"%LocalAppData%\Microsoft\Edge\Application\msedge.exe",
            };
        }
        else if (s.Contains("brave"))
        {
            proc = "brave";
            exeName = "brave.exe";
            fallbacks = new[]
            {
                @"%ProgramFiles%\BraveSoftware\Brave-Browser\Application\brave.exe",
                @"%ProgramFiles(x86)%\BraveSoftware\Brave-Browser\Application\brave.exe",
                @"%LocalAppData%\BraveSoftware\Brave-Browser\Application\brave.exe",
            };
        }
        else if (s.Contains("vivaldi"))
        {
            proc = "vivaldi";
            exeName = "vivaldi.exe";
            fallbacks = new[]
            {
                @"%LocalAppData%\Vivaldi\Application\vivaldi.exe",
                @"%ProgramFiles%\Vivaldi\Application\vivaldi.exe",
            };
        }
        else if (s.Contains("opera"))
        {
            proc = "opera";
            exeName = "opera.exe";
            fallbacks = new[]
            {
                @"%LocalAppData%\Programs\Opera\opera.exe",
                @"%LocalAppData%\Programs\Opera GX\opera.exe",
                @"%ProgramFiles%\Opera\opera.exe",
            };
        }
        else
        {
            proc = "chrome";
            exeName = "chrome.exe";
            fallbacks = new[]
            {
                @"%ProgramFiles%\Google\Chrome\Application\chrome.exe",
                @"%ProgramFiles(x86)%\Google\Chrome\Application\chrome.exe",
                @"%LocalAppData%\Google\Chrome\Application\chrome.exe",
            };
        }

        // 1) Laufender Prozess
        try
        {
            foreach (var p in Process.GetProcessesByName(proc))
            {
                using (p)
                {
                    try
                    {
                        var path = p.MainModule?.FileName;
                        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                            return path;
                    }
                    catch { }
                }
            }
        }
        catch { }

        // 2) App Paths in HKCU, dann HKLM
        var regSub = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeName;
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var k = root.OpenSubKey(regSub);
                var val = k?.GetValue(null) as string;
                if (!string.IsNullOrWhiteSpace(val))
                {
                    var cleaned = Environment.ExpandEnvironmentVariables(val.Trim().Trim('"'));
                    if (File.Exists(cleaned))
                        return cleaned;
                }
            }
            catch { }
        }

        // 3) Standard-Installationspfade
        foreach (var raw in fallbacks)
        {
            var expanded = Environment.ExpandEnvironmentVariables(raw);
            if (File.Exists(expanded))
                return expanded;
        }

        return null;
    }

    static bool ActivateChromium(NoteItem item, string launch)
    {
        var exe = FindChromiumExe(item);
        if (exe == null) return false;

        try
        {
            Native.AllowSetForegroundWindow(Native.ASFW_ANY);
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            psi.ArgumentList.Add("--notification-launch-id=" + launch);
            Process.Start(psi)?.Dispose();

            Items.Remove(item);
            if (item.Id != 0)
                _ = DelayedRemoveNotificationAsync(item.Id);
            return true;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return false;
        }
    }

    static async Task DelayedRemoveNotificationAsync(uint id)
    {
        try
        {
            await Task.Delay(4000);
            _listener?.RemoveNotification(id);
        }
        catch { }
    }

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationActivationManager
    {
        int ActivateApplication(
            [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments,
            uint options,
            out uint processId);
    }

    [ComImport, Guid("53E31837-6600-4A81-9395-75CFFE746F94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface INotificationActivationCallback
    {
        void Activate(
            [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string invokedArgs,
            IntPtr data,
            uint count);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem2
    {
        // IShellItem
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IntPtr ppsi);
        void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IntPtr psi, uint hint, out int piOrder);
        // IShellItem2
        void GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
        void GetPropertyStoreWithCreateObject(int flags, [MarshalAs(UnmanagedType.IUnknown)] object punkCreateObject, ref Guid riid, out IntPtr ppv);
        void GetPropertyStoreForKeys(IntPtr rgKeys, uint cKeys, int flags, ref Guid riid, out IntPtr ppv);
        void GetPropertyDescriptionList(ref PROPERTYKEY keyType, ref Guid riid, out IntPtr ppv);
        void Update(IntPtr pbc);
        void GetProperty(ref PROPERTYKEY key, out object ppropvar);
        void GetCLSID(ref PROPERTYKEY key, out Guid pclsid);
        void GetFileTime(ref PROPERTYKEY key, out long pft);
        void GetInt32(ref PROPERTYKEY key, out int pi);
        void GetString(ref PROPERTYKEY key, [MarshalAs(UnmanagedType.LPWStr)] out string ppsz);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid, out IShellItem2 ppv);

    [DllImport("ole32.dll")]
    static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? ppv);

    [DllImport("ole32.dll")]
    static extern int CoAllowSetForegroundWindow([MarshalAs(UnmanagedType.IUnknown)] object pUnk, IntPtr lpvReserved);

    static readonly Guid IID_IShellItem2 = new("7e9fb0d3-919f-4307-ab2e-9b1860310c93");
    static readonly Guid IID_INotificationActivationCallback = new("53E31837-6600-4A81-9395-75CFFE746F94");
    static readonly Guid CLSID_ApplicationActivationManager = new("45ba127d-10a8-46ea-8ab7-56ea9078943c");
    static readonly Guid IID_IApplicationActivationManager = new("2e941141-7f97-4756-ba1d-9decde894a3d");
    static PROPERTYKEY PKEY_AppUserModel_ID = new()
    {
        fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
        pid = 5,
    };
    static PROPERTYKEY PKEY_AppUserModel_ToastActivatorCLSID = new()
    {
        fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
        pid = 26,
    };

    static readonly object ShortcutClsidLock = new();
    static Dictionary<string, Guid>? _shortcutClsids;
    static long _shortcutClsidsTick;

    static Guid FindToastActivatorClsid(string aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return Guid.Empty;

        // 1) Registry HKCU und HKLM (z. B. Spotify, PowerToys, Thunderbird, Windows Defender, Outlook, SystemToasts)
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (var candidate in new[] { aumid, aumid.Replace('\\', '/'), aumid.Replace('/', '\\') })
            {
                try
                {
                    using var k = root.OpenSubKey(@"Software\Classes\AppUserModelId\" + candidate);
                    if (k?.GetValue("CustomActivator") is string s && Guid.TryParse(s.Trim(), out var g) && g != Guid.Empty)
                        return g;
                }
                catch { }
            }
        }

        // 2) Virtueller AppsFolder-Eintrag
        IShellItem2? item2 = null;
        try
        {
            var iid = IID_IShellItem2;
            SHCreateItemFromParsingName(@"shell:AppsFolder\" + aumid, IntPtr.Zero, ref iid, out item2);
            var key = PKEY_AppUserModel_ToastActivatorCLSID;
            item2.GetCLSID(ref key, out var clsid);
            if (clsid != Guid.Empty) return clsid;
        }
        catch { }
        finally
        {
            if (item2 != null && Marshal.IsComObject(item2))
                Marshal.ReleaseComObject(item2);
        }

        // 3) Startmenü-.lnk-Verknüpfungen (Discord, Antigravity, Chrome, Electron-/Squirrel-Apps speichern ihren CLSID dort!)
        return FindShortcutToastActivatorClsid(aumid);
    }

    static Guid FindShortcutToastActivatorClsid(string aumid)
    {
        lock (ShortcutClsidLock)
        {
            long now = Environment.TickCount64;
            if (_shortcutClsids == null || now - _shortcutClsidsTick > 120_000)
            {
                _shortcutClsids = ScanStartMenuToastActivators();
                _shortcutClsidsTick = now;
            }
            if (_shortcutClsids.TryGetValue(aumid, out var clsid) && clsid != Guid.Empty)
                return clsid;
        }
        return Guid.Empty;
    }

    static Dictionary<string, Guid> ScanStartMenuToastActivators()
    {
        var map = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        };
        var iid = IID_IShellItem2;
        var kId = PKEY_AppUserModel_ID;
        var kClsid = PKEY_AppUserModel_ToastActivatorCLSID;

        foreach (var dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories); }
            catch { continue; }

            foreach (var lnk in files)
            {
                IShellItem2? item = null;
                try
                {
                    SHCreateItemFromParsingName(lnk, IntPtr.Zero, ref iid, out item);
                    item.GetString(ref kId, out var id);
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    item.GetCLSID(ref kClsid, out var clsid);
                    if (clsid != Guid.Empty)
                        map[id.Trim()] = clsid;
                }
                catch { }
                finally
                {
                    if (item != null && Marshal.IsComObject(item))
                        Marshal.ReleaseComObject(item);
                }
            }
        }
        return map;
    }

    static async Task<bool> TryActivateImmersiveAppAsync(string aumid, string? launch)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return false;

        var task = Task.Run(() =>
        {
            object? obj = null;
            try
            {
                Native.AllowSetForegroundWindow(Native.ASFW_ANY);
                var clsid = CLSID_ApplicationActivationManager;
                var iid = IID_IApplicationActivationManager;
                const uint CLSCTX_LOCAL_SERVER = 4;
                int hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_LOCAL_SERVER, ref iid, out obj);
                if (hr != 0 || obj is not IApplicationActivationManager aam)
                    return false;

                try { CoAllowSetForegroundWindow(obj, IntPtr.Zero); } catch { }
                int actHr = aam.ActivateApplication(aumid, launch ?? "", 0 /* AO_NONE */, out _);
                return actHr == 0;
            }
            catch (Exception ex)
            {
                Config.Log(ex);
                return false;
            }
            finally
            {
                if (obj != null && Marshal.IsComObject(obj))
                    Marshal.ReleaseComObject(obj);
            }
        });

        try
        {
            var finished = await Task.WhenAny(task, Task.Delay(3000));
            return finished == task && await task;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return false;
        }
    }

    static async Task<bool> TryActivateViaComAsync(string aumid, string? launch)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return false;

        var task = Task.Run(() =>
        {
            var clsid = FindToastActivatorClsid(aumid);
            if (clsid == Guid.Empty) return false;

            object? obj = null;
            try
            {
                Native.AllowSetForegroundWindow(Native.ASFW_ANY);
                var iid = IID_INotificationActivationCallback;
                const uint CLSCTX_LOCAL_SERVER = 4;
                int hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_LOCAL_SERVER, ref iid, out obj);
                if (hr != 0 || obj is not INotificationActivationCallback cb)
                    return false;

                // Vordergrund-Recht direkt an den COM-LocalServer (Discord/Antigravity/Chrome/Spotify) übergeben!
                try { CoAllowSetForegroundWindow(obj, IntPtr.Zero); } catch { }
                cb.Activate(aumid, launch ?? "", IntPtr.Zero, 0);
                return true;
            }
            catch (Exception ex)
            {
                Config.Log(ex);
                return false;
            }
            finally
            {
                if (obj != null && Marshal.IsComObject(obj))
                    Marshal.ReleaseComObject(obj);
            }
        });

        try
        {
            var finished = await Task.WhenAny(task, Task.Delay(3000));
            return finished == task && await task;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return false;
        }
    }

    static (string? LinkUrl, string? SiteUrl) ExtractUrls(string app, string aumid, List<string> texts)
    {
        string? link = null;
        string? site = null;
        foreach (var line in texts)
        {
            if (link == null)
            {
                var m = FullUrlRx.Match(line);
                if (m.Success) link = m.Value.TrimEnd('.', ',', ';', '!', '?');
            }
            var trimmed = line.Trim();
            // Chrome/Edge-Benachrichtigungen tragen die Website-Domain oft als eigene Zeile (z. B. "youtube.com" oder "via youtube.com")
            if (trimmed.StartsWith("via ", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[4..].Trim();
            else if (trimmed.StartsWith("von ", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[4..].Trim();
            if (trimmed.Length is >= 4 and <= 180 && !trimmed.Contains(' '))
            {
                var dm = DomainLineRx.Match(trimmed);
                if (dm.Success)
                {
                    var host = dm.Groups[1].Value;
                    var path = dm.Groups[2].Value;
                    // Dateinamen wie "image.png" oder "setup.exe" nicht als Website fehlinterpretieren
                    var tld = host[(host.LastIndexOf('.') + 1)..].ToLowerInvariant();
                    if (tld is not ("png" or "jpg" or "jpeg" or "gif" or "webp" or "mp4" or "mp3" or "pdf" or "zip" or "exe" or "dll" or "txt" or "lnk" or "doc" or "docx"))
                        site = "https://" + host + path;
                }
            }
        }
        return (link, site);
    }

    static string? GuessRunningProcess(string app, string aumid)
    {
        var s = (aumid + " " + app).ToLowerInvariant();
        if (s.Contains("discordcanary")) return "DiscordCanary";
        if (s.Contains("discordptb")) return "DiscordPTB";
        if (s.Contains("discord")) return "Discord";
        if (s.Contains("antigravity")) return "Antigravity";
        if (s.Contains("powertoys")) return "PowerToys";
        if (s.Contains("spotify")) return "Spotify";
        if (s.Contains("telegram")) return "Telegram";
        if (s.Contains("whatsapp")) return "WhatsApp";
        if (s.Contains("steam")) return "steamwebhelper";
        if (s.Contains("slack")) return "slack";
        if (s.Contains("teams")) return "ms-teams";
        if (s.Contains("outlook")) return "olk";
        if (s.Contains("vscode") || s.Contains("visual studio code")) return "Code";
        if (s.Contains("chrome") && !s.Contains("_crx_")) return "chrome";
        if (s.Contains("msedge") && !s.Contains("_crx_")) return "msedge";
        if (s.Contains("brave")) return "brave";
        if (s.Contains("firefox")) return "firefox";
        if (s.Contains("opera")) return "opera";
        if (s.Contains("vivaldi")) return "vivaldi";

        // Generisch für electron.app.<Name> und com.squirrel.<Pkg>.<Exe>
        if (aumid.StartsWith("electron.app.", StringComparison.OrdinalIgnoreCase))
        {
            var name = aumid["electron.app.".Length..].Trim();
            if (name.Length > 0) return name;
        }
        if (aumid.StartsWith("com.squirrel.", StringComparison.OrdinalIgnoreCase))
        {
            var parts = aumid["com.squirrel.".Length..].Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0) return parts[^1];
        }
        if (!string.IsNullOrWhiteSpace(app) && app.IndexOfAny(['\\', '/', ':']) < 0)
        {
            try
            {
                var clean = app.Trim();
                using var first = Process.GetProcessesByName(clean).FirstOrDefault();
                if (first != null) return clean;
            }
            catch { }
        }
        return null;
    }

    static bool IsForegroundProcess(string procName)
    {
        try
        {
            var fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            Native.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0) return false;
            using var p = Process.GetProcessById((int)pid);
            return string.Equals(p.ProcessName, procName, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    static bool LooksLikeProtocolUri(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var v = value.Trim();
        int colon = v.IndexOf(':');
        if (colon < 2 || colon > 32) return false;
        if (v.Contains('|') || v.Contains('\n') || v.Contains('\r')) return false;
        for (int i = 0; i < colon; i++)
        {
            char c = v[i];
            if (!(char.IsLetterOrDigit(c) || c is '+' or '-' or '.'))
                return false;
        }
        return !v.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
    }

    public static void Open(NoteItem item) => _ = OpenAsync(item, null);

    internal static void OpenAction(NoteItem item, ToastAction action) => _ = OpenAsync(item, action);

    static async Task OpenAsync(NoteItem item, ToastAction? action)
    {
        try
        {
            Native.AllowSetForegroundWindow(Native.ASFW_ANY);

            // 0) Echtes Toast-Payload-Ziel aus der Windows-DB lesen, BEVOR RemoveNotification es löscht
            var tl = item.Launch ?? await Task.Run(() => ToastPayload.Find(item.Id, item.Aumid, item.Title));
            var launchArgs = action != null ? action.Arguments : tl?.Launch;
            var activationType = action != null ? action.ActivationType : (tl?.ActivationType ?? "foreground");
            bool isImmersive = string.Equals(tl?.HandlerType, "app:immersive", StringComparison.OrdinalIgnoreCase)
                               || item.Aumid.Contains('!');

            // 1) Protocol-Aktivierung (z. B. ms-screensketch:..., powertoys://..., https://...)
            if (!string.IsNullOrWhiteSpace(launchArgs)
                && (string.Equals(activationType, "protocol", StringComparison.OrdinalIgnoreCase)
                    || LooksLikeProtocolUri(launchArgs)))
            {
                Launch.Start(launchArgs);
                Dismiss(item);
                return;
            }

            // 2) Chromium-Browser: --notification-launch-id an den Browser übergeben -> Service Worker öffnet/fokussiert richtigen Tab
            if (IsChromiumToast(item, launchArgs) && !string.IsNullOrWhiteSpace(launchArgs))
            {
                if (ActivateChromium(item, launchArgs))
                    return;
            }

            // 3) UWP-/Store-/Windows-System-Apps (z. B. Einstellungen page=..., WhatsApp Store, Snipping Tool)
            if (isImmersive && !string.IsNullOrWhiteSpace(item.Aumid))
            {
                if (await TryActivateImmersiveAppAsync(item.Aumid, launchArgs))
                {
                    Items.Remove(item);
                    if (item.Id != 0) _ = DelayedRemoveNotificationAsync(item.Id);
                    return;
                }
            }

            // 4) Allgemeiner COM-Toast-Activator (Discord, Antigravity, Chrome helper, Electron, Spotify, Defender, Win32-Apps)
            if (!string.IsNullOrWhiteSpace(item.Aumid) && await TryActivateViaComAsync(item.Aumid, launchArgs))
            {
                // Manche Electron-Apps (z. B. Discord/Antigravity ohne launch-Args) ignorieren leere invokedArgs im COM-Handler ->
                // falls die App nach 200 ms nicht selbst in den Vordergrund kam, sauber fokussieren!
                if (string.IsNullOrWhiteSpace(launchArgs))
                {
                    var procName = GuessRunningProcess(item.App, item.Aumid);
                    if (!string.IsNullOrEmpty(procName))
                    {
                        await Task.Delay(200);
                        if (!IsForegroundProcess(procName))
                            Launch.TryFocusRunningApp(procName);
                    }
                }
                Items.Remove(item);
                if (item.Id != 0) _ = DelayedRemoveNotificationAsync(item.Id);
                return;
            }

            // 5) Bisherige Text-/Prozess-Fallbacks
            if (!string.IsNullOrWhiteSpace(item.LinkUrl))
            {
                Launch.Start(item.LinkUrl);
                Dismiss(item);
                return;
            }
            if (!string.IsNullOrWhiteSpace(item.SiteUrl) && IsBrowserApp(item.App, item.Aumid))
            {
                Launch.Start(item.SiteUrl);
                Dismiss(item);
                return;
            }
            var proc = GuessRunningProcess(item.App, item.Aumid);
            if (!string.IsNullOrEmpty(proc) && Launch.TryFocusRunningApp(proc))
            {
                Dismiss(item);
                return;
            }
            if (item.Aumid.Length > 0) Launch.Start(@"shell:AppsFolder\" + item.Aumid);
        }
        catch (Exception ex) { Config.Log(ex); }
        Dismiss(item);
    }

    public static void Dismiss(NoteItem item)
    {
        Items.Remove(item);
        try { if (item.Id != 0) _listener?.RemoveNotification(item.Id); } catch (Exception ex) { Config.Log(ex); }
    }

    public static void ClearAll()
    {
        Items.Clear();
        try { _listener?.ClearNotifications(); } catch (Exception ex) { Config.Log(ex); }
    }

    /// <summary>Zum Ausprobieren in den Einstellungen.</summary>
    public static void ShowTest() => ToastHost.Show(new NoteItem
    {
        App = "FancyEngine",
        Title = "So sehen deine Benachrichtigungen jetzt aus",
        Body = "Klick öffnet die App, ✕ schließt. Fährst du mit der Maus darüber, bleibt die Meldung stehen.",
        Time = DateTime.Now,
    });
}

/// <summary>Stapelt die Banner oben rechts, neueste oben.</summary>
internal static class ToastHost
{
    static readonly List<ToastWindow> Open = new();
    static readonly HashSet<ToastWindow> Closing = new();
    internal const int Max = 4;

    public static void Show(NoteItem item)
    {
        if (App.Exiting) return;
        var d = Application.Current?.Dispatcher;
        if (d == null || d.HasShutdownStarted) return;
        if (!d.CheckAccess())
        {
            d.BeginInvoke(() => Show(item));
            return;
        }

        // Älteste Banner SOFORT aus Open entfernen, bevor Dismiss() die Ausblend-Animation startet –
        // sonst bleibt Open.Count >= Max und die while-Schleife hängt den UI-Thread endlos auf!
        while (Open.Count >= Max)
        {
            var oldest = Open[^1];
            Open.RemoveAt(Open.Count - 1);
            Closing.Add(oldest);
            oldest.Dismiss();
        }

        ToastWindow w;
        try { w = new ToastWindow(item); }
        catch (Exception ex) { Config.Log(ex); return; }

        w.Closed += (_, _) =>
        {
            Closing.Remove(w);
            if (Open.Remove(w)) Layout();
        };
        Open.Insert(0, w);
        try { w.Show(); }
        catch (Exception ex)
        {
            Open.Remove(w);
            Config.Log(ex);
            return;
        }
        Layout();
    }

    public static void CloseAll()
    {
        var d = Application.Current?.Dispatcher;
        if (d != null && !d.CheckAccess())
        {
            d.BeginInvoke(CloseAll);
            return;
        }
        var all = Open.Concat(Closing).ToList();
        Open.Clear();
        Closing.Clear();
        foreach (var w in all)
        {
            try { w.ForceClose(); } catch { }
        }
    }

    static void Layout()
    {
        var wa = SystemParameters.WorkArea;
        double y = wa.Top + 14;
        foreach (var w in Open.ToList())
        {
            if (w.IsClosingOrClosed) continue;
            if (w.ActualHeight <= 0) w.UpdateLayout();
            w.Left = wa.Right - w.Width - 14;
            w.MoveTo(y);
            y += Math.Max(w.ActualHeight, 90) - 4;
        }
    }
}

/// <summary>Ein einzelnes Banner im Glas-Look: gleitet von rechts herein, verschwindet nach ein paar Sekunden.</summary>
internal sealed class ToastWindow : Window
{
    static readonly Brush BodyBrush = CreateFrozenBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF));
    static readonly Brush ActionBgBrush = CreateFrozenBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
    static readonly Brush CardBgBrush = CreateFrozenCardBg();
    static readonly DropShadowEffect CardShadow = CreateFrozenShadow();
    static readonly CubicEase EaseOut = CreateFrozenEase();

    static SolidColorBrush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    static LinearGradientBrush CreateFrozenCardBg()
    {
        var b = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0xF0, 0x2A, 0x20, 0x3A), 0),
            new(Color.FromArgb(0xF2, 0x14, 0x10, 0x1F), 1),
        }, new Point(0, 0), new Point(1, 1));
        b.Freeze();
        return b;
    }

    static DropShadowEffect CreateFrozenShadow()
    {
        var e = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Direction = 270, Opacity = 0.45, RenderingBias = RenderingBias.Performance };
        e.Freeze();
        return e;
    }

    static CubicEase CreateFrozenEase()
    {
        var e = new CubicEase { EasingMode = EasingMode.EaseOut };
        e.Freeze();
        return e;
    }

    readonly NoteItem _item;
    readonly Border _card;
    readonly ScaleTransform _progressScale = new(1, 1);
    readonly Border _progress;
    readonly TranslateTransform _slide = new(380, 0);
    readonly DispatcherTimer _life = new();
    bool _closing, _closed, _placed, _pressedOnCard, _acted;

    public bool IsClosingOrClosed => _closing || _closed;

    static bool IsInsideButton(DependencyObject? d)
    {
        for (var p = d; p != null; )
        {
            if (p is System.Windows.Controls.Primitives.ButtonBase) return true;
            p = p is Visual or Visual3D
                ? VisualTreeHelper.GetParent(p)
                : LogicalTreeHelper.GetParent(p);
        }
        return false;
    }

    public ToastWindow(NoteItem item)
    {
        _item = item;
        Title = "FancyEngine Mitteilung";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = 384;
        SizeToContent = SizeToContent.Height;
        Left = Top = -32000;

        // ---- Logo ----
        var logo = new Grid { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 14, 0) };
        var letter = new Border { CornerRadius = new CornerRadius(12), Child = new TextBlock { Text = item.Letter, Foreground = Brushes.White, FontSize = 17, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        letter.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        logo.Children.Add(letter);
        if (item.Logo != null)
        {
            letter.Visibility = Visibility.Collapsed;
            var imgBrush = new ImageBrush(item.Logo) { Stretch = Stretch.Uniform };
            if (imgBrush.CanFreeze) imgBrush.Freeze();
            logo.Children.Add(new Border { CornerRadius = new CornerRadius(10), Background = imgBrush });
        }

        // ---- Text ----
        var head = new Grid();
        head.Children.Add(new TextBlock { Text = Txt.Spaced(item.App.ToUpperInvariant()), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = InfoCard.Dim, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 70, 0) });
        head.Children.Add(new TextBlock { Text = item.TimeText, FontSize = 10.5, Foreground = InfoCard.Dim, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 26, 0) });
        var text = new StackPanel
        {
            Children =
            {
                head,
                new TextBlock { Text = item.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) },
                new TextBlock { Text = item.Body, FontSize = 12.5, Foreground = BodyBrush, TextWrapping = TextWrapping.Wrap, MaxHeight = 54, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0), Visibility = item.BodyVisibility },
            }
        };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(text, 1);
        row.Children.Add(logo);
        row.Children.Add(text);

        var iconStyle = Application.Current?.TryFindResource("IconButton") as Style;
        var flatStyle = Application.Current?.TryFindResource("FlatButton") as Style;

        var close = new Button { Content = "", Style = iconStyle, Width = 26, Height = 26, FontSize = 10, Foreground = InfoCard.Dim, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -6, -8, 0), Opacity = 0 };
        close.Click += (_, e) => { e.Handled = true; _acted = true; NotificationCenter.Dismiss(_item); Dismiss(); };

        var cardBody = new StackPanel();
        cardBody.Children.Add(new Grid { Children = { row, close } });

        // Echte Windows-Toast-Action-Buttons (z. B. "Weitere Informationen", "Antworten", "Öffnen") 1:1 anzeigen
        var actions = item.Launch?.Actions;
        if (actions != null && actions.Count > 0)
        {
            var btnRow = new System.Windows.Controls.Primitives.UniformGrid { Columns = Math.Min(actions.Count, 3), Margin = new Thickness(0, 10, 0, 0) };
            for (int i = 0; i < Math.Min(actions.Count, 3); i++)
            {
                var act = actions[i];
                var btn = new Button
                {
                    Content = act.Content,
                    Style = flatStyle,
                    FontSize = 11.5,
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(i == 0 ? 0 : 6, 0, 0, 0),
                    Background = ActionBgBrush,
                    Foreground = Brushes.White,
                    Cursor = Cursors.Hand,
                };
                btn.Click += (_, e) =>
                {
                    e.Handled = true;
                    if (_acted) return;
                    _acted = true;
                    NotificationCenter.OpenAction(_item, act);
                    Dismiss();
                };
                btnRow.Children.Add(btn);
            }
            cardBody.Children.Add(btnRow);
        }

        // ScaleTransform statt Width-Animation -> kein 60-FPS-Layout-Pass + kein DropShadow-Neuzeichnen auf Layered-Window
        _progress = new Border
        {
            Height = 2,
            Width = 384 - 56,
            CornerRadius = new CornerRadius(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(28, 0, 28, 13),
            RenderTransformOrigin = new Point(0, 0.5),
            RenderTransform = _progressScale,
            IsHitTestVisible = false,
        };
        _progress.SetResourceReference(Border.BackgroundProperty, "AccentBrush");

        _card = new Border
        {
            Margin = new Thickness(12), Padding = new Thickness(16, 14, 16, 15), CornerRadius = new CornerRadius(18),
            Background = CardBgBrush,
            BorderBrush = InfoCard.GlassEdge, BorderThickness = new Thickness(1),
            Effect = CardShadow,
            CacheMode = new BitmapCache(),
            Cursor = Cursors.Hand,
            Child = cardBody,
        };
        Content = new Grid { RenderTransform = _slide, Children = { _card, _progress } };
        _card.MouseEnter += (_, _) => { close.Opacity = 1; _life.Stop(); _progressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null); };
        _card.MouseLeave += (_, _) => { _pressedOnCard = false; close.Opacity = 0; if (!_closing && !_closed) StartLife(TimeSpan.FromSeconds(2.5)); };
        _card.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _pressedOnCard = !IsInsideButton(e.OriginalSource as DependencyObject);
        };
        _card.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!_pressedOnCard || _acted || IsInsideButton(e.OriginalSource as DependencyObject)) return;
            _pressedOnCard = false;
            _acted = true;
            e.Handled = true;
            NotificationCenter.Open(_item);
            Dismiss();
        };

        SourceInitialized += (_, _) => Native.AddExStyle(this, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
        Loaded += (_, _) =>
        {
            if (_closing || _closed) return;
            Opacity = 0;
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(380, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = EaseOut });
            StartLife(TimeSpan.FromSeconds(Math.Clamp(Config.Current.NotificationSeconds, 2, 30)));
        };
        _life.Tick += (_, _) => Dismiss();
        Closed += (_, _) =>
        {
            _closed = true;
            _life.Stop();
            _progressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        };
    }

    void StartLife(TimeSpan t)
    {
        if (_closing || _closed) return;
        _life.Stop();
        _life.Interval = t;
        _life.Start();
        var anim = new DoubleAnimation(1, 0, t);
        Timeline.SetDesiredFrameRate(anim, 24);
        _progressScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
    }

    /// <summary>Gleitet sanft an die neue Stapelposition.</summary>
    public void MoveTo(double top)
    {
        if (_closing || _closed) return;
        if (!_placed)
        {
            Top = top;
            _placed = true;
            return;
        }
        BeginAnimation(TopProperty, new DoubleAnimation(top, TimeSpan.FromMilliseconds(220)) { EasingFunction = EaseOut });
    }

    public void Dismiss()
    {
        if (_closing || _closed) return;
        _closing = true;
        _life.Stop();
        _progressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        BeginAnimation(TopProperty, null);
        var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
        a.Completed += (_, _) =>
        {
            if (!_closed)
            {
                try { Close(); } catch { }
            }
        };
        BeginAnimation(OpacityProperty, a);
        _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(120, TimeSpan.FromMilliseconds(200)));
    }

    public void ForceClose()
    {
        if (_closed) return;
        _closing = true;
        _life.Stop();
        _progressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        BeginAnimation(OpacityProperty, null);
        BeginAnimation(TopProperty, null);
        _slide.BeginAnimation(TranslateTransform.XProperty, null);
        try { Close(); } catch { }
    }
}
