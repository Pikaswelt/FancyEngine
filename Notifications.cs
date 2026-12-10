using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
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
            SuppressWindowsBanners();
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
            _winSuppressed = true;
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    static void SuppressAppBanner(string aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid) || aumid.Length > 256 ||
            aumid.IndexOfAny(['\\', '/', '\0']) >= 0 || aumid.Contains(".."))
            return;
        lock (BannerSync)
        try
        {
            if (!_winSuppressed || _backup == null || _backup.AppBanners.ContainsKey(aumid)) return;
            using var settingsKey = Registry.CurrentUser.CreateSubKey(NotifSettingsPath);
            using var sub = settingsKey?.CreateSubKey(aumid);
            if (sub == null) return;
            _backup.AppBanners[aumid] = sub.GetValue(ShowBannerValue) is int sv ? sv : null;
            sub.SetValue(ShowBannerValue, 0, RegistryValueKind.DWord);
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
        if (s.NotificationsDoNotDisturb || App.Current.IsCovered) return true;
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
            foreach (var n in list.OrderBy(n => n.CreationTime))
            {
                if (!Timer.IsEnabled) return;
                ids.Add(n.Id);
                if (!Seen.Add(n.Id)) continue;
                var item = await Read(n);
                if (!Timer.IsEnabled) return;
                if (item == null) continue;
                if (item.Aumid.Length > 0) SuppressAppBanner(item.Aumid);
                Items.Insert(0, item);
                if (_primed && !Quiet()) ToastHost.Show(item);
            }
            _primed = true;

            // In Windows entfernt (weggeklickt, von der App zurückgezogen) -> hier auch
            for (int i = Items.Count - 1; i >= 0; i--)
                if (Items[i].Id != 0 && !ids.Contains(Items[i].Id)) Items.RemoveAt(i);
            while (Items.Count > 50) Items.RemoveAt(Items.Count - 1);
            Seen.IntersectWith(ids);
        }
        catch (Exception ex) { Config.Log(ex); }
        finally { _busy = false; }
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
            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = ms;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            img = bmp;
        }
        catch
        {
            // Klassische Desktop-Apps: Symbol über die Shell
            if (aumid.Length > 0) img = IconLoader.Load(@"shell:AppsFolder\" + aumid, 48);
        }
        if (aumid.Length > 0)
        {
            if (Logos.Count >= 256) Logos.Clear();
            Logos[aumid] = img;
        }
        return img;
    }

    static readonly Regex FullUrlRx = new(@"https?://[^\s<>""'\)\]]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex DomainLineRx = new(@"^(?:https?://)?([a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)+)(/[^\s]*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static bool IsBrowserApp(string app, string aumid)
    {
        var s = (app + " " + aumid).ToLowerInvariant();
        return s.Contains("chrome") || s.Contains("edge") || s.Contains("brave")
            || s.Contains("firefox") || s.Contains("opera") || s.Contains("vivaldi") || s.Contains("arc");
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
        if (s.Contains("discord")) return "Discord";
        if (s.Contains("spotify")) return "Spotify";
        if (s.Contains("telegram")) return "Telegram";
        if (s.Contains("whatsapp")) return "WhatsApp";
        if (s.Contains("steam")) return "steamwebhelper";
        if (s.Contains("slack")) return "slack";
        if (s.Contains("teams")) return "ms-teams";
        if (s.Contains("outlook")) return "olk";
        if (s.Contains("chrome") && !s.Contains("_crx_")) return "chrome";
        if (s.Contains("msedge") && !s.Contains("_crx_")) return "msedge";
        if (s.Contains("brave")) return "brave";
        if (s.Contains("firefox")) return "firefox";
        if (s.Contains("opera")) return "opera";
        if (s.Contains("vivaldi")) return "vivaldi";
        return null;
    }

    public static void Open(NoteItem item)
    {
        try
        {
            // 1) Direkter Link in der Benachrichtigung -> direkt im bestehenden Browser-Tab öffnen!
            if (!string.IsNullOrWhiteSpace(item.LinkUrl))
            {
                Launch.Start(item.LinkUrl);
                Dismiss(item);
                return;
            }
            // 2) Website-Domain aus Browser-Benachrichtigung (z. B. youtube.com / twitch.tv / gmail) -> direkt diese Seite öffnen!
            if (!string.IsNullOrWhiteSpace(item.SiteUrl) && IsBrowserApp(item.App, item.Aumid))
            {
                Launch.Start(item.SiteUrl);
                Dismiss(item);
                return;
            }
            // 3) Bereits laufende App in den Vordergrund holen statt ein leeres neues Fenster (z. B. leeres Chrome-Fenster) zu öffnen!
            var proc = GuessRunningProcess(item.App, item.Aumid);
            if (!string.IsNullOrEmpty(proc) && Launch.TryFocusRunningApp(proc))
            {
                Dismiss(item);
                return;
            }
            // 4) Fallback: App/PWA über AUMID starten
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
    const int Max = 4;

    public static void Show(NoteItem item)
    {
        while (Open.Count >= Max) Open[^1].Dismiss();
        var w = new ToastWindow(item);
        w.Closed += (_, _) => { Open.Remove(w); Layout(); };
        Open.Insert(0, w);
        w.Show();
        Layout();
    }

    public static void CloseAll()
    {
        foreach (var w in Open.ToList()) w.Close();
        Open.Clear();
    }

    static void Layout()
    {
        var wa = SystemParameters.WorkArea;
        double y = wa.Top + 14;
        foreach (var w in Open)
        {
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
    readonly NoteItem _item;
    readonly Border _card;
    readonly Border _progress = new() { Height = 2, CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 0, 16, 1) };
    readonly TranslateTransform _slide = new(380, 0);
    readonly DispatcherTimer _life = new();
    bool _closing, _placed;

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
            logo.Children.Add(new Border { CornerRadius = new CornerRadius(10), Background = new ImageBrush(item.Logo) { Stretch = Stretch.Uniform } });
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
                new TextBlock { Text = item.Body, FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)), TextWrapping = TextWrapping.Wrap, MaxHeight = 54, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0), Visibility = item.BodyVisibility },
            }
        };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(text, 1);
        row.Children.Add(logo);
        row.Children.Add(text);

        var close = new Button { Content = "", Style = (Style)Application.Current.FindResource("IconButton"), Width = 26, Height = 26, FontSize = 10, Foreground = InfoCard.Dim, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -6, -8, 0), Opacity = 0 };
        close.Click += (_, e) => { e.Handled = true; NotificationCenter.Dismiss(_item); Dismiss(); };

        _progress.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        _card = new Border
        {
            Margin = new Thickness(12), Padding = new Thickness(16, 14, 16, 15), CornerRadius = new CornerRadius(18),
            Background = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0xF0, 0x2A, 0x20, 0x3A), 0),
                new(Color.FromArgb(0xF2, 0x14, 0x10, 0x1F), 1),
            }, new Point(0, 0), new Point(1, 1)),
            BorderBrush = InfoCard.GlassEdge, BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = 0.5 },
            Cursor = Cursors.Hand,
            Child = new Grid { Children = { row, close } },
        };
        Content = new Grid { RenderTransform = _slide, Children = { _card, _progress } };
        _card.MouseEnter += (_, _) => { close.Opacity = 1; _life.Stop(); _progress.BeginAnimation(WidthProperty, null); };
        _card.MouseLeave += (_, _) => { close.Opacity = 0; StartLife(TimeSpan.FromSeconds(2.5)); };
        _card.MouseLeftButtonUp += (_, _) => { NotificationCenter.Open(_item); Dismiss(); };

        SourceInitialized += (_, _) => Native.AddExStyle(this, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
        Loaded += (_, _) =>
        {
            Opacity = 0;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(380, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
            StartLife(TimeSpan.FromSeconds(Math.Clamp(Config.Current.NotificationSeconds, 2, 30)));
        };
        _life.Tick += (_, _) => Dismiss();
        Closed += (_, _) => _life.Stop();
    }

    void StartLife(TimeSpan t)
    {
        _life.Stop();
        _life.Interval = t;
        _life.Start();
        _progress.BeginAnimation(WidthProperty, new DoubleAnimation(Width - 56, 0, t));
    }

    /// <summary>Gleitet sanft an die neue Stapelposition.</summary>
    public void MoveTo(double top)
    {
        if (!_placed)
        {
            Top = top;
            _placed = true;
            return;
        }
        BeginAnimation(TopProperty, new DoubleAnimation(top, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        _life.Stop();
        var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
        a.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, a);
        _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(120, TimeSpan.FromMilliseconds(200)));
    }
}
