using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FancyEngine;

/// <summary>Reine Datenmodelle, Sicherheitsprüfungen und Hilfsfunktionen für den FancyEngine Store.</summary>
public static class StoreCatalogRules
{
    public const string RepoSlug = "Pikaswelt/FancyEngine-Store";
    public const string RepoUrl = "https://github.com/Pikaswelt/FancyEngine-Store";
    public const string ContributeUrl = "https://github.com/Pikaswelt/FancyEngine-Store/blob/main/CONTRIBUTING.md";
    public const string RawBaseUrl = "https://raw.githubusercontent.com/Pikaswelt/FancyEngine-Store/main/";
    public const string CatalogUrl = RawBaseUrl + "catalog.json";

    /// <summary>Standardmäßig enthaltene Kern-Widgets (immer ohne Store verfügbar).</summary>
    public static readonly HashSet<string> DefaultWidgetKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "dock", "system", "calendar", "label", "clock", "visualizer", "weather"
    };

    /// <summary>Eingebaute, aber optionale Widgets, die erst im Store heruntergeladen werden müssen.</summary>
    public static readonly HashSet<string> StoreNativeWidgetKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "media", "countdown", "discord"
    };

    static readonly Regex ValidIdRegex = new("^[a-z0-9][a-z0-9-]{1,40}$", RegexOptions.Compiled);

    static readonly HashSet<string> BannedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".bat", ".cmd", ".ps1", ".msi", ".vbs", ".scr", ".com", ".pif", ".sh", ".jar"
    };

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static bool IsDefaultWidget(string? key) =>
        !string.IsNullOrWhiteSpace(key) && DefaultWidgetKeys.Contains(key);

    public static bool IsStoreNativeWidget(string? key) =>
        !string.IsNullOrWhiteSpace(key) && StoreNativeWidgetKeys.Contains(key);

    public static bool IsWebStoreWidgetKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && key.StartsWith("store:", StringComparison.OrdinalIgnoreCase);

    public static string? ExtractStoreId(string? key) =>
        IsWebStoreWidgetKey(key) ? key!["store:".Length..] : null;

    public static bool IsValidStoreId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && ValidIdRegex.IsMatch(id);

    public static bool IsSafeRelativePath(string? rel)
    {
        if (string.IsNullOrWhiteSpace(rel)) return false;
        var norm = rel.Replace('\\', '/').Trim();
        if (norm.StartsWith('/') || norm.Contains(':') || norm.Contains("..")) return false;
        var parts = norm.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p is "." or "..")) return false;
        var ext = Path.GetExtension(norm);
        if (!string.IsNullOrEmpty(ext) && BannedExtensions.Contains(ext)) return false;
        return true;
    }

    public static bool IsAllowedHttpsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    public static bool VerifySha256(byte[] data, string? expectedHex)
    {
        if (string.IsNullOrWhiteSpace(expectedHex)) return false;
        var actual = Convert.ToHexString(SHA256.HashData(data));
        return string.Equals(actual, expectedHex.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Wie oben, liest große Dateien aber stückweise.</summary>
    public static bool VerifySha256(Stream data, string? expectedHex)
    {
        if (string.IsNullOrWhiteSpace(expectedHex)) return false;
        var actual = Convert.ToHexString(SHA256.HashData(data));
        return string.Equals(actual, expectedHex.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static string WidgetKeyFor(StoreWidgetEntry entry)
    {
        if (string.Equals(entry.Kind, "native", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(entry.NativeKey))
            return entry.NativeKey;
        return "store:" + entry.Id;
    }

    public static double? ResolveCoordinate(double? absolute, double? percent, double origin, double span)
    {
        if (percent.HasValue)
            return Math.Round(origin + Math.Clamp(percent.Value, 0.0, 0.95) * span, 1);
        return absolute;
    }

    public static StoreCatalog? ParseCatalog(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        var cat = JsonSerializer.Deserialize<StoreCatalog>(json, JsonOpts);
        if (cat == null) return null;
        cat.Widgets ??= new();
        cat.Layouts ??= new();
        cat.Widgets = cat.Widgets.Where(w => IsValidStoreId(w.Id) && !string.IsNullOrWhiteSpace(w.Name)).ToList();
        cat.Layouts = cat.Layouts.Where(l => IsValidStoreId(l.Id) && !string.IsNullOrWhiteSpace(l.Name)).ToList();
        return cat;
    }

    public static StoreLayoutManifest? ParseLayoutManifest(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        return JsonSerializer.Deserialize<StoreLayoutManifest>(json, JsonOpts);
    }

    public static StoreCatalog BuiltinFallbackCatalog() => new()
    {
        SchemaVersion = 1,
        Repo = RepoSlug,
        Updated = "",
        Widgets =
        [
            new()
            {
                Id = "media", Name = "Spotify / Musik", Version = "1.0.0", Kind = "native", NativeKey = "media",
                Official = true, Author = "Pikaswelt", Glyph = "\uE8D6",
                Description = "Song, Cover, Künstler, Fortschrittsleiste und Steuerung direkt auf dem Desktop.",
                Tags = ["musik", "spotify", "offiziell"]
            },
            new()
            {
                Id = "countdown", Name = "Release-Countdown", Version = "1.0.0", Kind = "native", NativeKey = "countdown",
                Official = true, Author = "Pikaswelt", Glyph = "\uE916",
                Description = "Countdown bis zu einem Release-, Event- oder Urlaubs-Datum mit eigenem Bild.",
                Tags = ["countdown", "timer", "offiziell"]
            },
            new()
            {
                Id = "discord", Name = "Discord (Calls & Chats)", Version = "1.0.0", Kind = "native", NativeKey = "discord",
                Official = true, Author = "Pikaswelt", Glyph = "\uE8F2",
                Description = "Direkter Zugriff auf Discord-Calls, DMs und Kanäle mit dauerhaftem Login.",
                Tags = ["discord", "chat", "voice", "offiziell"]
            }
        ],
        Layouts = []
    };
}

public sealed class StoreCatalog
{
    public int SchemaVersion { get; set; } = 1;
    public string Updated { get; set; } = "";
    public string Repo { get; set; } = StoreCatalogRules.RepoSlug;
    public List<StoreWidgetEntry> Widgets { get; set; } = new();
    public List<StoreLayoutEntry> Layouts { get; set; } = new();
}

public sealed class StoreFileEntry
{
    public string Path { get; set; } = "";
    public string Relative { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
}

public sealed class StoreWidgetEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    public string Kind { get; set; } = "web";
    public string? NativeKey { get; set; }
    public string? Entry { get; set; }
    public double Width { get; set; } = 300;
    public double Height { get; set; } = 180;
    public bool Interactive { get; set; } = true;
    public bool Official { get; set; }
    public string Author { get; set; } = "Community";
    public string Description { get; set; } = "";
    public string Glyph { get; set; } = "\uE74C";
    public List<string> Tags { get; set; } = new();
    public string? Preview { get; set; }
    public string Manifest { get; set; } = "";
    public List<StoreFileEntry> Files { get; set; } = new();
}

public sealed class StoreLayoutEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    public bool Official { get; set; }
    public string Author { get; set; } = "Community";
    public string Description { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    public string? Preview { get; set; }
    public List<string> RequiredWidgets { get; set; } = new();
    public bool HasWallpaper { get; set; }
    public string Accent { get; set; } = "#38C6F4";
    public string Manifest { get; set; } = "";
    public List<StoreFileEntry> Files { get; set; } = new();
}

public sealed class StoreLayoutManifest
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    public string Author { get; set; } = "Community";
    public string Description { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    public string? Preview { get; set; }
    public StoreLayoutWallpaper? Wallpaper { get; set; }
    public List<string> RequiredWidgets { get; set; } = new();
    public StoreLayoutTheme? Theme { get; set; }
    public Dictionary<string, StoreLayoutWidgetPlacement> Widgets { get; set; } = new();
}

public sealed class StoreLayoutWallpaper
{
    public string? File { get; set; }
    public string? Url { get; set; }
}

public sealed class StoreLayoutTheme
{
    public string? Accent { get; set; }
    public string? Font { get; set; }
    public string? LabelText { get; set; }
    public string? TitlebarColor { get; set; }
    public bool? TaskbarHideOnDesktop { get; set; }
    public bool? Clock24h { get; set; }
    public bool? ClockShowSeconds { get; set; }
    public string? VisualizerStyle { get; set; }
    public double? VisualizerWidth { get; set; }
    public string? WidgetTextColor { get; set; }
    public string? WidgetBackgroundColor { get; set; }
    public double? WidgetBackgroundOpacity { get; set; }
    public bool? DockShowStart { get; set; }
    public bool? DockShowTools { get; set; }
}

public sealed class StoreLayoutWidgetPlacement
{
    public bool Enabled { get; set; } = true;
    public double? X { get; set; }
    public double? Y { get; set; }
    public double? XPercent { get; set; }
    public double? YPercent { get; set; }
    public double? Scale { get; set; }
    public double? Opacity { get; set; }
    public string? TextColor { get; set; }
    public string? BackgroundColor { get; set; }
}

public sealed class InstalledStoreWidget
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    public string Kind { get; set; } = "web";
    public string? NativeKey { get; set; }
    public string? Entry { get; set; }
    public double Width { get; set; } = 300;
    public double Height { get; set; } = 180;
    public bool Interactive { get; set; } = true;
    public string Author { get; set; } = "Community";
    public string Description { get; set; } = "";
    public string Glyph { get; set; } = "\uE74C";
}

public sealed class InstalledStoreLayout
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    public string Author { get; set; } = "Community";
    public string Description { get; set; } = "";
}
