using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;

namespace FancyEngine;

/// <summary>Vorgefertigtes Homescreen-Layout (Widgets, Positionen, Akzentfarbe, Schrift, Taskleiste).</summary>
public sealed class HomescreenPreset
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Accent { get; init; }
    public required string Font { get; init; }
    public required string LabelText { get; init; }
    public required string TitlebarColor { get; init; }
    public bool TaskbarHideOnDesktop { get; init; } = true;
    public bool Clock24h { get; init; } = true;
    public bool ClockShowSeconds { get; init; }
    public string VisualizerStyle { get; init; } = "flow";
    public double VisualizerWidth { get; init; } = 320;
    public required string[] EnabledWidgets { get; init; }
    public required Action<ShellSettings, Rect> ApplyLayout { get; init; }
}

public static class HomescreenPresets
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static string SnapshotPath => Path.Combine(Config.Dir, "layout-backup.json");

    public static bool HasSnapshot => File.Exists(SnapshotPath);

    static readonly string[] AllWidgetKeys =
        ["label", "clock", "calendar", "visualizer", "media", "weather", "system", "countdown", "discord", "dock"];

    public const string Alpine = "alpine";
    internal static void SetupAlpine(ShellSettings s)
    {
        s.ActivePreset = Alpine;
        s.Accent = All[0].Accent;
        s.Font = All[0].Font;
        s.ClockShowSeconds = false;
        foreach (var key in AllWidgetKeys) s.Widget(key).Enabled = false;
        All[0].ApplyLayout(s, Rect.Empty);
        if (string.IsNullOrEmpty(s.WallpaperFile) && !s.WallpaperRandomEnabled)
            s.WallpaperFile = AppBackdrops.ResolvePath(AppBackdrops.DefaultFileName);
    }

    public static readonly HomescreenPreset[] All =
    [
        new()
        {
            Id = Alpine, Name = "Alpenlicht",
            Description = "Uhr und Datum über dem Wald, ein kompaktes Dock am unteren Rand. Ein eigenes Hintergrundbild bleibt erhalten.",
            Accent = "#FFB877", Font = "Segoe UI Variable Display", LabelText = "", TitlebarColor = "#211E21",
            EnabledWidgets = ["clock", "dock"],
            ApplyLayout = (s, wa) =>
            {
                s.DockShowStart = s.DockShowTools = true;
                Set(s, "clock", true, null, null, 1, 1);
                Set(s, "dock", true, null, null, 1, 1);
                s.Widget("clock").MonitorId = s.Widget("dock").MonitorId = null;
            }
        },
        new()
        {
            Id = "sakura-minimal",
            Name = "Sakura Minimal",
            Description = "Ruhig & aufgeräumt: schlanke Uhr, dezentes Label, weiche Audio-Welle und Dock. Viel Platz fürs Wallpaper.",
            Accent = "#38C6F4",
            Font = "Segoe UI Variable Display",
            LabelText = "KANSO / SAKURA NIGHT",
            TitlebarColor = "#111C24",
            TaskbarHideOnDesktop = true,
            Clock24h = true,
            ClockShowSeconds = false,
            VisualizerStyle = "flow",
            VisualizerWidth = 340,
            EnabledWidgets = ["label", "clock", "visualizer", "dock"],
            ApplyLayout = (s, wa) =>
            {
                Set(s, "label", true, wa.Left + 36, wa.Top + 28, 1.0, 0.92);
                Set(s, "clock", true, null, null, 1.05, 1.0);
                Set(s, "visualizer", true, null, null, 1.15, 0.95);
                Set(s, "dock", true, null, null, 1.0, 1.0);
            }
        },
        new()
        {
            Id = "cyber-neon",
            Name = "Cyber Neon (Gaming)",
            Description = "Futuristisches Gaming-Setup mit Sekunden-Uhr, System-Monitor, Zacken-Visualizer, Musik & Release-Countdown.",
            Accent = "#BF5AF2",
            Font = "Bahnschrift",
            LabelText = "NEON // OVERDRIVE",
            TitlebarColor = "#1A1726",
            TaskbarHideOnDesktop = true,
            Clock24h = true,
            ClockShowSeconds = true,
            VisualizerStyle = "zigzag",
            VisualizerWidth = 420,
            EnabledWidgets = ["label", "clock", "visualizer", "media", "system", "countdown", "dock"],
            ApplyLayout = (s, wa) =>
            {
                Set(s, "label", true, wa.Left + 32, wa.Top + 26, 1.05, 1.0);
                Set(s, "system", true, wa.Left + 32, wa.Top + 88, 1.0, 0.95);
                Set(s, "media", true, wa.Left + 32, wa.Bottom - 220, 1.0, 0.96);
                Set(s, "clock", true, null, null, 1.05, 1.0);
                Set(s, "countdown", true, wa.Right - 340, wa.Bottom - 220, 1.0, 0.98);
                Set(s, "visualizer", true, null, null, 1.35, 1.0);
                Set(s, "dock", true, null, null, 1.0, 1.0);
            }
        },
        new()
        {
            Id = "productivity-pro",
            Name = "Productivity Pro",
            Description = "Übersichtlicher Arbeitsplatz mit Kalender, System-Infos, Dock und dauerhaft sichtbarer Taskleiste.",
            Accent = "#0A84FF",
            Font = "Segoe UI",
            LabelText = "FOCUS // WORKSPACE",
            TitlebarColor = "#17171D",
            TaskbarHideOnDesktop = false,
            Clock24h = true,
            ClockShowSeconds = false,
            VisualizerStyle = "flow",
            VisualizerWidth = 300,
            EnabledWidgets = ["label", "clock", "calendar", "system", "dock"],
            ApplyLayout = (s, wa) =>
            {
                Set(s, "label", true, wa.Left + 32, wa.Top + 26, 0.95, 0.9);
                Set(s, "calendar", true, wa.Left + 32, wa.Top + 84, 1.15, 0.98);
                Set(s, "system", true, wa.Left + 32, wa.Bottom - 170, 0.95, 0.95);
                Set(s, "clock", true, null, null, 0.95, 1.0);
                Set(s, "dock", true, null, null, 0.95, 1.0);
                if (!string.IsNullOrWhiteSpace(s.WeatherPlace))
                    Set(s, "weather", true, wa.Right - 310, wa.Top + 210, 1.0, 0.96);
            }
        },
        new()
        {
            Id = "music-lounge",
            Name = "Music Lounge",
            Description = "Fokus auf Musik & Atmosphäre: großes Spotify/Media-Widget, breite fließende Audio-Welle und klare Uhr.",
            Accent = "#30D158",
            Font = "Segoe UI Variable Display",
            LabelText = "NOW PLAYING // LOUNGE",
            TitlebarColor = "#121A16",
            TaskbarHideOnDesktop = true,
            Clock24h = true,
            ClockShowSeconds = false,
            VisualizerStyle = "flow",
            VisualizerWidth = 560,
            EnabledWidgets = ["label", "clock", "media", "visualizer", "dock"],
            ApplyLayout = (s, wa) =>
            {
                Set(s, "label", true, wa.Left + 36, wa.Top + 28, 1.0, 0.85);
                Set(s, "clock", true, null, null, 1.1, 1.0);
                Set(s, "media", true, wa.Left + 36, wa.Bottom - 230, 1.15, 0.98);
                Set(s, "visualizer", true, null, null, 1.4, 1.0);
                Set(s, "dock", true, null, null, 1.0, 0.96);
            }
        },
        new()
        {
            Id = "anime-showcase",
            Name = "Anime Showcase",
            Description = "Maximale Fläche für dein animiertes Wallpaper: nur dezente Uhr, kleines Label und ausgeblendete Taskleiste.",
            Accent = "#FF6FAE",
            Font = "Century Gothic",
            LabelText = "SAKURA // DREAM",
            TitlebarColor = "#1A141C",
            TaskbarHideOnDesktop = true,
            Clock24h = true,
            ClockShowSeconds = false,
            VisualizerStyle = "flow",
            VisualizerWidth = 300,
            EnabledWidgets = ["label", "clock"],
            ApplyLayout = (s, wa) =>
            {
                Set(s, "label", true, wa.Left + 36, wa.Top + 28, 0.95, 0.85);
                Set(s, "clock", true, null, null, 0.95, 0.95);
            }
        },
        new()
        {
            Id = "command-center",
            Name = "Command Center",
            Description = "Alles auf einen Blick: Kalender, System, Musik, Countdown, Audio-Welle und Dock sauber verteilt.",
            Accent = "#00C2A8",
            Font = "Cascadia Code",
            LabelText = "COMMAND // CENTER",
            TitlebarColor = "#111C24",
            TaskbarHideOnDesktop = true,
            Clock24h = true,
            ClockShowSeconds = true,
            VisualizerStyle = "flow",
            VisualizerWidth = 380,
            EnabledWidgets = ["label", "clock", "calendar", "system", "media", "countdown", "visualizer", "dock"],
            ApplyLayout = (s, wa) =>
            {
                Set(s, "label", true, wa.Left + 28, wa.Top + 24, 0.95, 0.95);
                Set(s, "calendar", true, wa.Left + 28, wa.Top + 76, 1.05, 0.96);
                Set(s, "system", true, wa.Left + 28, wa.Bottom - 165, 0.95, 0.95);
                Set(s, "clock", true, null, null, 0.95, 1.0);
                Set(s, "media", true, wa.Right - 340, wa.Top + 215, 0.95, 0.96);
                Set(s, "countdown", true, wa.Right - 340, wa.Bottom - 210, 0.95, 0.96);
                Set(s, "visualizer", true, null, null, 1.2, 0.95);
                Set(s, "dock", true, null, null, 0.95, 1.0);
            }
        }
    ];

    static void Set(ShellSettings s, string key, bool enabled, double? x, double? y, double scale, double opacity)
    {
        var w = s.Widget(key);
        w.Enabled = enabled && StoreManager.IsWidgetAvailable(key);
        w.X = x;
        w.Y = y;
        w.Scale = scale;
        w.Opacity = opacity;
    }

    sealed class LayoutSnapshot
    {
        public string Accent { get; set; } = "#38C6F4";
        public string Font { get; set; } = "Segoe UI";
        public string LabelText { get; set; } = "";
        public string TitlebarColor { get; set; } = "#17171D";
        public bool TaskbarHideOnDesktop { get; set; } = true;
        public bool Clock24h { get; set; } = true;
        public bool ClockShowSeconds { get; set; }
        public string VisualizerStyle { get; set; } = "flow";
        public double VisualizerWidth { get; set; } = 300;
        public string? WidgetTextColor { get; set; }
        public string? WidgetBackgroundColor { get; set; }
        public double WidgetBackgroundOpacity { get; set; } = 0.85;
        public string? ActivePreset { get; set; }
        public bool? DockStart { get; set; }
        public bool? DockTools { get; set; }
        public string? PreviousWallpaper { get; set; }
        public Dictionary<string, WidgetConfig> Widgets { get; set; } = new();
    }

    public static void SaveSnapshot()
    {
        try
        {
            var s = Config.Current;
            var snap = new LayoutSnapshot
            {
                Accent = s.Accent,
                Font = s.Font,
                LabelText = s.LabelText,
                TitlebarColor = s.TitlebarColor,
                TaskbarHideOnDesktop = s.TaskbarHideOnDesktop,
                Clock24h = s.Clock24h,
                ClockShowSeconds = s.ClockShowSeconds,
                VisualizerStyle = s.VisualizerStyle,
                VisualizerWidth = s.VisualizerWidth,
                WidgetTextColor = s.WidgetTextColor,
                WidgetBackgroundColor = s.WidgetBackgroundColor,
                WidgetBackgroundOpacity = s.WidgetBackgroundOpacity,
                ActivePreset = s.ActivePreset,
                DockStart = s.DockShowStart, DockTools = s.DockShowTools, PreviousWallpaper = s.WallpaperFile,
                Widgets = s.Widgets
                    .Where(kv => !kv.Key.StartsWith("icon:"))
                    .ToDictionary(kv => kv.Key, kv => new WidgetConfig
                    {
                        Enabled = kv.Value.Enabled,
                        X = kv.Value.X,
                        Y = kv.Value.Y,
                        Scale = kv.Value.Scale,
                        Opacity = kv.Value.Opacity,
                        MonitorId = kv.Value.MonitorId,
                        TextColor = kv.Value.TextColor,
                        BackgroundColor = kv.Value.BackgroundColor
                    })
            };
            Directory.CreateDirectory(Config.Dir);
            var tmp = SnapshotPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snap, Json));
            File.Move(tmp, SnapshotPath, overwrite: true);
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    public static bool RestoreSnapshot()
    {
        if (!File.Exists(SnapshotPath)) return false;
        try
        {
            var snap = JsonSerializer.Deserialize<LayoutSnapshot>(File.ReadAllText(SnapshotPath), Json);
            if (snap == null) return false;
            var s = Config.Current;
            s.Accent = snap.Accent;
            s.Font = snap.Font;
            s.LabelText = snap.LabelText;
            s.TitlebarColor = snap.TitlebarColor;
            s.TaskbarHideOnDesktop = snap.TaskbarHideOnDesktop;
            s.Clock24h = snap.Clock24h;
            s.ClockShowSeconds = snap.ClockShowSeconds;
            s.VisualizerStyle = snap.VisualizerStyle;
            s.VisualizerWidth = snap.VisualizerWidth;
            s.WidgetTextColor = snap.WidgetTextColor;
            s.WidgetBackgroundColor = snap.WidgetBackgroundColor;
            s.WidgetBackgroundOpacity = snap.WidgetBackgroundOpacity;
            bool wasStorePreset = s.ActivePreset?.StartsWith("store:", StringComparison.OrdinalIgnoreCase) == true;
            s.ActivePreset = snap.ActivePreset;
            s.DockShowStart = snap.DockStart ?? s.DockShowStart;
            s.DockShowTools = snap.DockTools ?? s.DockShowTools;
            if (wasStorePreset || (snap.DockTools.HasValue && s.WallpaperFile == AppBackdrops.ResolvePath(AppBackdrops.DefaultFileName)))
            {
                s.WallpaperFile = snap.PreviousWallpaper;
                s.SyncPrimaryMonitorFromLegacy();
            }
            foreach (var key in s.Widgets.Keys.Where(k => !k.StartsWith("icon:", StringComparison.Ordinal)).ToList())
                s.Widgets[key].Enabled = false;
            foreach (var (key, wc) in snap.Widgets)
            {
                if (!key.StartsWith("icon:", StringComparison.Ordinal))
                    s.Widgets[key] = wc;
            }
            Theme.Apply(s.Accent);
            Config.Save();
            App.Current.ApplySettings();
            return true;
        }
        catch (Exception ex) { Config.Log(ex); return false; }
    }

    public static void Apply(HomescreenPreset preset)
    {
        // Vor dem ersten Preset-Wechsel automatisch das eigene Layout sichern
        if (string.IsNullOrEmpty(Config.Current.ActivePreset) || !HasSnapshot)
            SaveSnapshot();

        var s = Config.Current;
        s.Accent = preset.Accent;
        s.Font = preset.Font;
        s.LabelText = preset.LabelText;
        s.TitlebarColor = preset.TitlebarColor;
        s.TaskbarHideOnDesktop = preset.TaskbarHideOnDesktop;
        s.Clock24h = preset.Clock24h;
        s.ClockShowSeconds = preset.ClockShowSeconds;
        s.VisualizerStyle = preset.VisualizerStyle;
        s.VisualizerWidth = preset.VisualizerWidth;
        s.ActivePreset = preset.Id;

        foreach (var key in AllWidgetKeys.Concat(s.Widgets.Keys.Where(StoreCatalogRules.IsWebStoreWidgetKey)).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            s.Widget(key).Enabled = false;

        if (preset.Id == Alpine) SetupAlpine(s);
        else preset.ApplyLayout(s, SystemParameters.WorkArea);

        Theme.Apply(s.Accent);
        Config.Save();
        App.Current.ApplySettings();
    }
}
