using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace FancyEngine;

/// <summary>
/// Erweiterbare Design-Tokens für das gesamte FancyEngine OS.
/// Alle Felder sind serialisierbar, einzeln per UI &amp; MCP steuerbar und über <see cref="ExtraTokens"/> zukunftssicher erweiterbar.
/// </summary>
public sealed class DesignTokens
{
    // Typografie
    public string HeadingFont { get; set; } = "";
    public string MonoFont { get; set; } = "Cascadia Code";
    public string ClockFont { get; set; } = "";
    /// <summary>Globaler Schriftgrößen-Faktor (0.65 .. 2.0).</summary>
    public double FontScale { get; set; } = 1.0;
    /// <summary>thin, light, regular, medium, semibold, bold, black</summary>
    public string BodyWeight { get; set; } = "regular";
    /// <summary>thin, light, regular, medium, semibold, bold, black</summary>
    public string HeadingWeight { get; set; } = "semibold";
    /// <summary>Zusätzlicher Buchstabenabstand für Akzent-/Label-Texte (0 .. 4).</summary>
    public int LetterSpacing { get; set; } = 1;

    // Farben & Glas-Oberfläche
    public string AccentSecondary { get; set; } = "";
    public string SurfaceColor { get; set; } = "#13111E";
    /// <summary>Glas-Deckkraft der Karten (0.12 .. 1.0).</summary>
    public double SurfaceOpacity { get; set; } = 0.84;
    public string BorderColor { get; set; } = "#FFFFFF";
    public double BorderOpacity { get; set; } = 0.28;
    public double BorderThickness { get; set; } = 1.0;
    public string TextColor { get; set; } = "#F2F2F5";
    public string SubtleTextColor { get; set; } = "#9AA0AA";
    public string WindowBackground { get; set; } = "#0C0C12";

    // Formen, Abstände & Bewegung
    public double CornerRadius { get; set; } = 18;
    public double CardPaddingScale { get; set; } = 1.0;
    public double ShadowStrength { get; set; } = 1.0;
    public double UiScale { get; set; } = 1.0;
    public double AnimationSpeed { get; set; } = 1.0;

    /// <summary>Individuelle Stil-Overrides je Element/Widget (z. B. "clock", "media", "dock", "startmenu", "popups", "custom:id").</summary>
    public Dictionary<string, ElementStyleOverride> ElementOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Freie Key-Value-Tokens für zukünftige Module &amp; HTML-Widgets (werden automatisch als --fe-extra-* CSS-Variablen exportiert).</summary>
    public Dictionary<string, string> ExtraTokens { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public ElementStyleOverride? GetOverride(string key) =>
        ElementOverrides.TryGetValue(key, out var o) ? o : null;

    public ElementStyleOverride GetOrCreateOverride(string key)
    {
        if (!ElementOverrides.TryGetValue(key, out var o))
            ElementOverrides[key] = o = new ElementStyleOverride();
        return o;
    }

    public DesignTokens Clone() =>
        JsonSerializer.Deserialize<DesignTokens>(JsonSerializer.Serialize(this)) ?? new DesignTokens();
}

/// <summary>Pro-Widget / Pro-Element Stil-Override (null/leer = globalen Standard erben).</summary>
public sealed class ElementStyleOverride
{
    public string? Font { get; set; }
    public double? FontSizeScale { get; set; }
    public string? FontWeight { get; set; }
    public string? TextColor { get; set; }
    public string? SubtleTextColor { get; set; }
    public string? AccentColor { get; set; }
    public string? BackgroundColor { get; set; }
    public double? BackgroundOpacity { get; set; }
    public string? BorderColor { get; set; }
    public double? BorderThickness { get; set; }
    public double? CornerRadius { get; set; }
    public double? ShadowStrength { get; set; }
    public double? PaddingScale { get; set; }
    /// <summary>Optionales freies CSS für HTML/WebView2-Widgets und Pop-ups.</summary>
    public string? ExtraCss { get; set; }

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(Font) && FontSizeScale == null && string.IsNullOrWhiteSpace(FontWeight) &&
        string.IsNullOrWhiteSpace(TextColor) && string.IsNullOrWhiteSpace(SubtleTextColor) &&
        string.IsNullOrWhiteSpace(AccentColor) && string.IsNullOrWhiteSpace(BackgroundColor) &&
        BackgroundOpacity == null && string.IsNullOrWhiteSpace(BorderColor) && BorderThickness == null &&
        CornerRadius == null && ShadowStrength == null && PaddingScale == null && string.IsNullOrWhiteSpace(ExtraCss);
}

/// <summary>Exportier- &amp; teilbares FancyEngine-Theme-Paket (<c>.fancytheme</c>).</summary>
public sealed class FancyThemePack
{
    public int FormatVersion { get; set; } = 1;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Author { get; set; } = "User";
    public string Accent { get; set; } = "#38C6F4";
    public string Font { get; set; } = "Segoe UI";
    public string? LabelText { get; set; }
    public string? TitlebarColor { get; set; }
    public string? AppBackdrop { get; set; }
    public DesignTokens Design { get; set; } = new();
    /// <summary>Optional eingebettete Custom-Schriftarten (Dateiname -> Base64).</summary>
    public Dictionary<string, string>? EmbeddedFonts { get; set; }
    /// <summary>Optional mitgelieferte Custom-Widgets/Popups.</summary>
    public List<CustomPopupSpec>? BundledPopups { get; set; }
}

/// <summary>
/// Verwaltet Windows-Systemschriften, importierte <c>.ttf</c>/<c>.otf</c>-Schriften, Design-Anwendung und <c>.fancytheme</c>-Pakete.
/// </summary>
public static class DesignSystem
{
    static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };
    static readonly Dictionary<string, FontFamily> CustomFontCache = new(StringComparer.OrdinalIgnoreCase);
    static readonly object FontLock = new();

    public static string FontsDir => Path.Combine(Config.Dir, "Fonts");
    public static string ThemesDir => Path.Combine(Config.Dir, "Themes");

    public static readonly string[] SupportedFontExt = [".ttf", ".otf", ".ttc"];

    public static readonly (string Key, string Label)[] WeightChoices =
    [
        ("thin", "Dünn"),
        ("light", "Leicht"),
        ("regular", "Normal"),
        ("medium", "Mittel"),
        ("semibold", "Halbfett"),
        ("bold", "Fett"),
        ("black", "Extra Fett"),
    ];

    public static readonly (string Key, string Label)[] CustomizableElements =
    [
        ("clock", "Uhr & Datum"),
        ("calendar", "Kalender"),
        ("label", "Label oben links"),
        ("media", "Musik / Spotify"),
        ("weather", "Wetter"),
        ("system", "System-Monitor"),
        ("visualizer", "Audio-Welle"),
        ("countdown", "Countdown"),
        ("discord", "Discord-Widget"),
        ("dock", "Dock"),
        ("popups", "Pop-ups & Overlays"),
        ("startmenu", "Startmenü"),
        ("taskmgr", "Task-Manager"),
    ];

    public static FontWeight ParseWeight(string? name, FontWeight fallback) => (name ?? "").Trim().ToLowerInvariant() switch
    {
        "thin" => FontWeights.Thin,
        "extralight" => FontWeights.ExtraLight,
        "light" => FontWeights.Light,
        "regular" or "normal" => FontWeights.Normal,
        "medium" => FontWeights.Medium,
        "semibold" or "demibold" => FontWeights.SemiBold,
        "bold" => FontWeights.Bold,
        "extrabold" => FontWeights.ExtraBold,
        "black" or "heavy" => FontWeights.Black,
        _ => fallback
    };

    /// <summary>Importiert eine lokale .ttf/.otf-Schriftart dauerhaft in FancyEngine und liefert den nutzbaren Namen zurück.</summary>
    public static (bool Ok, string FontName, string Message) ImportFontFile(string sourcePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                return (false, "", "Schriftart-Datei nicht gefunden.");
            var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
            if (!SupportedFontExt.Contains(ext))
                return (false, "", "Nur .ttf, .otf oder .ttc Schriftarten werden unterstützt.");

            Directory.CreateDirectory(FontsDir);
            var fileName = Path.GetFileName(sourcePath);
            var target = Path.Combine(FontsDir, fileName);
            if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                File.Copy(sourcePath, target, overwrite: true);

            InvalidateFontCache();
            string detected = DetectFontFamilyName(target) ?? Path.GetFileNameWithoutExtension(target);
            return (true, detected, $"Schriftart „{detected}“ importiert.");
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return (false, "", ex.Message);
        }
    }

    public static void InvalidateFontCache()
    {
        lock (FontLock) CustomFontCache.Clear();
    }

    static string? DetectFontFamilyName(string filePath)
    {
        try
        {
            var dirUri = new Uri(Path.GetDirectoryName(filePath)! + Path.DirectorySeparatorChar);
            var families = Fonts.GetFontFamilies(dirUri, "./" + Path.GetFileName(filePath));
            var first = families.FirstOrDefault();
            if (first != null)
            {
                string src = first.Source ?? "";
                int hash = src.IndexOf('#');
                return hash >= 0 && hash + 1 < src.Length ? src[(hash + 1)..] : Path.GetFileNameWithoutExtension(filePath);
            }
        }
        catch { }
        return null;
    }

    /// <summary>Listet alle importierten Custom-Schriftarten (Name + Dateiname).</summary>
    public static List<(string Name, string FilePath)> ListCustomFonts()
    {
        var result = new List<(string, string)>();
        try
        {
            if (!Directory.Exists(FontsDir)) return result;
            foreach (var f in Directory.EnumerateFiles(FontsDir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                if (!SupportedFontExt.Contains(Path.GetExtension(f).ToLowerInvariant())) continue;
                string name = DetectFontFamilyName(f) ?? Path.GetFileNameWithoutExtension(f);
                result.Add((name, f));
            }
        }
        catch { }
        return result;
    }

    /// <summary>Listet alle verfügbaren Schriftarten (Custom-Fonts zuerst, dann alle installierten Windows-Systemschriften).</summary>
    public static List<string> ListAllFonts()
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (name, _) in ListCustomFonts())
            if (seen.Add(name)) list.Add(name);

        // Beliebte Standards direkt oben
        foreach (var fav in new[] { "Segoe UI", "Segoe UI Variable Display", "Bahnschrift", "Cascadia Code", "Cascadia Mono", "Consolas", "Inter", "JetBrains Mono", "Poppins", "Montserrat", "Georgia", "Century Gothic" })
            if (Fonts.SystemFontFamilies.Any(f => string.Equals(f.Source, fav, StringComparison.OrdinalIgnoreCase)) && seen.Add(fav))
                list.Add(fav);

        foreach (var fam in Fonts.SystemFontFamilies.OrderBy(f => f.Source, StringComparer.CurrentCultureIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(fam.Source) && seen.Add(fam.Source))
                list.Add(fam.Source);
        }
        return list;
    }

    /// <summary>Löst einen Schriftart-Namen (System-Font ODER importierte .ttf/.otf aus FontsDir) als WPF-FontFamily auf.</summary>
    public static FontFamily ResolveFont(string? fontName, string fallback = "Segoe UI")
    {
        string wanted = string.IsNullOrWhiteSpace(fontName) ? fallback : fontName.Trim();
        lock (FontLock)
        {
            if (CustomFontCache.TryGetValue(wanted, out var cached)) return cached;

            try
            {
                if (Directory.Exists(FontsDir))
                {
                    foreach (var f in Directory.EnumerateFiles(FontsDir))
                    {
                        if (!SupportedFontExt.Contains(Path.GetExtension(f).ToLowerInvariant())) continue;
                        string stem = Path.GetFileNameWithoutExtension(f);
                        string? detected = DetectFontFamilyName(f);
                        if (string.Equals(wanted, stem, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(wanted, Path.GetFileName(f), StringComparison.OrdinalIgnoreCase) ||
                            (!string.IsNullOrEmpty(detected) && string.Equals(wanted, detected, StringComparison.OrdinalIgnoreCase)))
                        {
                            var dirUri = new Uri(FontsDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
                            string familySpec = "./#" + (detected ?? stem);
                            var ff = new FontFamily(dirUri, familySpec);
                            CustomFontCache[wanted] = ff;
                            return ff;
                        }
                    }
                }
            }
            catch (Exception ex) { Config.Log(ex); }

            // Direkter Pfad zu einer .ttf/.otf Datei?
            if (File.Exists(wanted) && SupportedFontExt.Contains(Path.GetExtension(wanted).ToLowerInvariant()))
            {
                try
                {
                    string detected = DetectFontFamilyName(wanted) ?? Path.GetFileNameWithoutExtension(wanted);
                    var dirUri = new Uri(Path.GetDirectoryName(wanted)!.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
                    var ff = new FontFamily(dirUri, "./#" + detected);
                    CustomFontCache[wanted] = ff;
                    return ff;
                }
                catch { }
            }

            return new FontFamily(wanted + ", " + fallback);
        }
    }

    /// <summary>Erzeugt CSS-Variablen-Block für HTML/WebView2-Widgets und Pop-ups passend zum aktuellen Design-System.</summary>
    public static string BuildCssVariables(string? elementKey = null)
    {
        var s = Config.Current;
        var d = s.Design ?? new DesignTokens();
        var ov = !string.IsNullOrWhiteSpace(elementKey) ? d.GetOverride(elementKey) : null;

        string accent = !string.IsNullOrWhiteSpace(ov?.AccentColor) ? ov.AccentColor! : s.Accent;
        string accent2 = !string.IsNullOrWhiteSpace(d.AccentSecondary) ? d.AccentSecondary : accent;
        string font = !string.IsNullOrWhiteSpace(ov?.Font) ? ov.Font! : s.Font;
        string headingFont = !string.IsNullOrWhiteSpace(d.HeadingFont) ? d.HeadingFont : font;
        string monoFont = !string.IsNullOrWhiteSpace(d.MonoFont) ? d.MonoFont : "Cascadia Code, Consolas, monospace";
        double fontScale = Math.Clamp(d.FontScale * (ov?.FontSizeScale ?? 1.0), 0.5, 2.5);
        string text = !string.IsNullOrWhiteSpace(ov?.TextColor) ? ov.TextColor! : d.TextColor;
        string subtle = !string.IsNullOrWhiteSpace(ov?.SubtleTextColor) ? ov.SubtleTextColor! : d.SubtleTextColor;
        string bg = !string.IsNullOrWhiteSpace(ov?.BackgroundColor) ? ov.BackgroundColor! : d.SurfaceColor;
        double bgOp = Math.Clamp(ov?.BackgroundOpacity ?? d.SurfaceOpacity, 0.05, 1.0);
        string border = !string.IsNullOrWhiteSpace(ov?.BorderColor) ? ov.BorderColor! : d.BorderColor;
        double borderW = Math.Clamp(ov?.BorderThickness ?? d.BorderThickness, 0, 6);
        double radius = Math.Clamp(ov?.CornerRadius ?? d.CornerRadius, 0, 48);

        var sb = new StringBuilder();
        // Custom @font-face Regeln für importierte Schriftarten
        foreach (var (name, path) in ListCustomFonts())
        {
            try
            {
                var uri = new Uri(path).AbsoluteUri;
                sb.AppendLine($"@font-face {{ font-family: '{EscapeCss(name)}'; src: url('{uri}'); font-display: swap; }}");
            }
            catch { }
        }

        string bgRgba = ToCssRgba(bg, bgOp);
        string borderRgba = ToCssRgba(border, d.BorderOpacity);

        sb.AppendLine(":root {");
        sb.AppendLine($"  --fe-accent: {accent};");
        sb.AppendLine($"  --fe-accent-2: {accent2};");
        sb.AppendLine($"  --fe-font: '{EscapeCss(font)}', 'Segoe UI', system-ui, sans-serif;");
        sb.AppendLine($"  --fe-font-heading: '{EscapeCss(headingFont)}', 'Segoe UI', system-ui, sans-serif;");
        sb.AppendLine($"  --fe-font-mono: '{EscapeCss(monoFont)}', Consolas, monospace;");
        sb.AppendLine($"  --fe-font-scale: {fontScale.ToString(System.Globalization.CultureInfo.InvariantCulture)};");
        sb.AppendLine($"  --fe-ui-scale: {Math.Clamp(d.UiScale, 0.6, 2.0).ToString(System.Globalization.CultureInfo.InvariantCulture)};");
        sb.AppendLine($"  --fe-text: {text};");
        sb.AppendLine($"  --fe-subtle: {subtle};");
        sb.AppendLine($"  --fe-surface: {bgRgba};");
        sb.AppendLine($"  --fe-surface-solid: {bg};");
        sb.AppendLine($"  --fe-border: {borderRgba};");
        sb.AppendLine($"  --fe-border-width: {borderW.ToString(System.Globalization.CultureInfo.InvariantCulture)}px;");
        sb.AppendLine($"  --fe-radius: {radius.ToString(System.Globalization.CultureInfo.InvariantCulture)}px;");
        sb.AppendLine($"  --fe-anim-speed: {Math.Clamp(d.AnimationSpeed, 0.25, 3.0).ToString(System.Globalization.CultureInfo.InvariantCulture)};");
        foreach (var kv in d.ExtraTokens)
        {
            string safeKey = new string(kv.Key.Where(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '_').ToArray()).ToLowerInvariant();
            if (!string.IsNullOrEmpty(safeKey))
                sb.AppendLine($"  --fe-extra-{safeKey}: {kv.Value};");
        }
        sb.AppendLine("}");
        if (!string.IsNullOrWhiteSpace(ov?.ExtraCss))
            sb.AppendLine(ov.ExtraCss);
        return sb.ToString();
    }

    static string EscapeCss(string s) => s.Replace("\\", "\\\\").Replace("'", "\\'");

    static string ToCssRgba(string hex, double alpha)
    {
        if (!Theme.TryParse(hex, out var c)) c = Color.FromRgb(0x13, 0x11, 0x1E);
        return $"rgba({c.R},{c.G},{c.B},{Math.Clamp(alpha, 0, 1).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)})";
    }

    /// <summary>Wendet globale Design-Tokens + Pro-Element-Overrides rekursiv auf ein beliebiges WPF-Widget oder Fenster an.</summary>
    public static void ApplyToElementTree(FrameworkElement root, string elementKey)
    {
        var s = Config.Current;
        var d = s.Design ?? new DesignTokens();
        var ov = d.GetOverride(elementKey);

        var font = ResolveFont(!string.IsNullOrWhiteSpace(ov?.Font) ? ov.Font : (elementKey == "clock" && !string.IsNullOrWhiteSpace(d.ClockFont) ? d.ClockFont : s.Font));
        double fontScale = Math.Clamp(d.FontScale * (ov?.FontSizeScale ?? 1.0), 0.55, 2.2);
        FontWeight? forcedWeight = !string.IsNullOrWhiteSpace(ov?.FontWeight) ? ParseWeight(ov.FontWeight, FontWeights.Normal) : null;

        SolidColorBrush? textBrush = TryMakeBrush(ov?.TextColor ?? d.TextColor);
        SolidColorBrush? bgBrush = null;
        if (!string.IsNullOrWhiteSpace(ov?.BackgroundColor) && Theme.TryParse(ov.BackgroundColor, out var bgc))
        {
            byte a = (byte)Math.Round(Math.Clamp(ov.BackgroundOpacity ?? d.SurfaceOpacity, 0.05, 1.0) * 255);
            bgBrush = Theme.Frozen(new SolidColorBrush(Color.FromArgb(a, bgc.R, bgc.G, bgc.B)));
        }
        SolidColorBrush? borderBrush = TryMakeBrush(ov?.BorderColor);
        double? cornerRadius = ov?.CornerRadius ?? (Math.Abs(d.CornerRadius - 18) > 0.1 ? d.CornerRadius : null);
        double? borderThick = ov?.BorderThickness ?? (Math.Abs(d.BorderThickness - 1.0) > 0.05 ? d.BorderThickness : null);

        var iconFont = Application.Current?.Resources["IconFont"] as FontFamily;

        // Primäre Card-Border (erste sichtbare Karte im Widget)
        bool styledCard = false;
        void Walk(DependencyObject node)
        {
            if (node is Border b && !styledCard && b.Background != null && b.Background != Brushes.Transparent && b.CornerRadius.TopLeft >= 8)
            {
                styledCard = true;
                if (bgBrush != null) b.Background = bgBrush;
                if (borderBrush != null) b.BorderBrush = borderBrush;
                if (cornerRadius is double cr) b.CornerRadius = new CornerRadius(Math.Clamp(cr, 0, 40));
                if (borderThick is double bt) b.BorderThickness = new Thickness(Math.Clamp(bt, 0, 6));
                if (ov?.ShadowStrength is double sh)
                    b.Effect = sh <= 0.02 ? null : InfoCard.MakeShadow(20 * sh, 4 * sh, Math.Clamp(0.36 * sh, 0.05, 0.85));
            }
            else if (node is TextBlock tb)
            {
                bool isIcon = iconFont != null && tb.FontFamily != null &&
                    (tb.FontFamily.Source.Contains("Fluent Icons", StringComparison.OrdinalIgnoreCase) ||
                     tb.FontFamily.Source.Contains("MDL2", StringComparison.OrdinalIgnoreCase) ||
                     tb.FontFamily.Source.Contains("Symbol", StringComparison.OrdinalIgnoreCase));
                if (!isIcon)
                {
                    if (!string.IsNullOrWhiteSpace(ov?.Font) || !string.IsNullOrWhiteSpace(s.Font))
                        tb.FontFamily = font;
                    if (forcedWeight is FontWeight fw)
                        tb.FontWeight = fw;
                    if (tb.Tag is not double baseSize)
                    {
                        baseSize = tb.FontSize;
                        tb.Tag = baseSize;
                    }
                    if (baseSize > 0)
                        tb.FontSize = Math.Clamp(baseSize * fontScale, 6, 180);
                    if (textBrush != null && (ov?.TextColor != null || !string.Equals(d.TextColor, "#F2F2F5", StringComparison.OrdinalIgnoreCase)))
                    {
                        if (tb.Foreground is SolidColorBrush cur && cur.Color.A > 200)
                            tb.Foreground = textBrush;
                    }
                }
            }

            int count = VisualTreeHelper.GetChildrenCount(node);
            if (count > 0)
            {
                for (int i = 0; i < count; i++)
                    Walk(VisualTreeHelper.GetChild(node, i));
            }
            else if (node is Decorator dec && dec.Child != null)
            {
                Walk(dec.Child);
            }
            else if (node is Panel pnl)
            {
                foreach (UIElement ch in pnl.Children) Walk(ch);
            }
            else if (node is ContentControl cc && cc.Content is DependencyObject dobj)
            {
                Walk(dobj);
            }
        }

        Walk(root);
    }

    static SolidColorBrush? TryMakeBrush(string? hex) =>
        !string.IsNullOrWhiteSpace(hex) && Theme.TryParse(hex, out var c)
            ? Theme.Frozen(new SolidColorBrush(c))
            : null;

    // =========================================================================
    //  Eingebaute Profi-Themes + .fancytheme Import / Export
    // =========================================================================
    public static readonly FancyThemePack[] BuiltInThemes =
    [
        new()
        {
            Id = "obsidian-glass",
            Name = "Obsidian Glass",
            Description = "Tiefdunkles Rauchglas mit eisblauem Akzent und feinen Kanten",
            Author = "FancyEngine",
            Accent = "#38C6F4",
            Font = "Segoe UI",
            TitlebarColor = "#12131B",
            Design = new DesignTokens { AccentSecondary = "#7C5CFF", SurfaceColor = "#11121B", SurfaceOpacity = 0.84, CornerRadius = 18, BorderOpacity = 0.28, ShadowStrength = 1.0 }
        },
        new()
        {
            Id = "cyberpunk-neon",
            Name = "Cyberpunk Neon",
            Description = "Scharfe Kanten, Neon-Magenta & Cyan, Monospace-Vibe",
            Author = "FancyEngine",
            Accent = "#FF2E97",
            Font = "Bahnschrift",
            TitlebarColor = "#14091D",
            Design = new DesignTokens { HeadingFont = "Bahnschrift", MonoFont = "Cascadia Code", AccentSecondary = "#00F0FF", SurfaceColor = "#12081B", SurfaceOpacity = 0.88, CornerRadius = 8, BorderColor = "#00F0FF", BorderOpacity = 0.45, BorderThickness = 1.4, ShadowStrength = 1.25 }
        },
        new()
        {
            Id = "sakura-minimal",
            Name = "Sakura Minimal",
            Description = "Weiche runde Karten, sanftes Kirschblüten-Rosa & luftige Schrift",
            Author = "FancyEngine",
            Accent = "#FF7EB6",
            Font = "Segoe UI Variable Display",
            TitlebarColor = "#1A121C",
            Design = new DesignTokens { AccentSecondary = "#FFB3D9", SurfaceColor = "#1B121F", SurfaceOpacity = 0.78, CornerRadius = 26, BorderColor = "#FFD6E8", BorderOpacity = 0.30, TextColor = "#FFF5FA", ShadowStrength = 0.9 }
        },
        new()
        {
            Id = "arctic-frost",
            Name = "Arctic Frost",
            Description = "Klares Eisglas mit minimaler Deckkraft und präzisen Linien",
            Author = "FancyEngine",
            Accent = "#64D2FF",
            Font = "Segoe UI",
            TitlebarColor = "#0D1622",
            Design = new DesignTokens { AccentSecondary = "#A6F0FF", SurfaceColor = "#0D1A2B", SurfaceOpacity = 0.68, CornerRadius = 20, BorderColor = "#BCEEFF", BorderOpacity = 0.38, TextColor = "#F4FAFF", ShadowStrength = 0.85 }
        },
        new()
        {
            Id = "retro-terminal",
            Name = "Retro Terminal",
            Description = "Hacker-Matrix: Monospace überall, giftgrün auf Tiefschwarz",
            Author = "FancyEngine",
            Accent = "#30D158",
            Font = "Cascadia Code",
            TitlebarColor = "#08100A",
            Design = new DesignTokens { HeadingFont = "Cascadia Code", MonoFont = "Cascadia Code", ClockFont = "Cascadia Code", AccentSecondary = "#00FFA3", SurfaceColor = "#071009", SurfaceOpacity = 0.92, CornerRadius = 6, BorderColor = "#30D158", BorderOpacity = 0.50, BorderThickness = 1.2, TextColor = "#D8FFE2", SubtleTextColor = "#7CC992", ShadowStrength = 1.1 }
        },
        new()
        {
            Id = "liquid-gold",
            Name = "Liquid Gold",
            Description = "Edles Schwarz-Gold mit warmen Kontrasten und eleganter Serifen-Uhr",
            Author = "FancyEngine",
            Accent = "#FFB020",
            Font = "Segoe UI",
            TitlebarColor = "#16120B",
            Design = new DesignTokens { ClockFont = "Georgia", AccentSecondary = "#FFE082", SurfaceColor = "#17130C", SurfaceOpacity = 0.86, CornerRadius = 16, BorderColor = "#FFD166", BorderOpacity = 0.34, TextColor = "#FFF9EE", SubtleTextColor = "#C9B99B", ShadowStrength = 1.1 }
        },
    ];

    public static List<FancyThemePack> ListAllThemes()
    {
        var list = BuiltInThemes.ToList();
        try
        {
            if (Directory.Exists(ThemesDir))
            {
                foreach (var f in Directory.EnumerateFiles(ThemesDir, "*.fancytheme").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        var pack = JsonSerializer.Deserialize<FancyThemePack>(File.ReadAllText(f, Encoding.UTF8));
                        if (pack != null)
                        {
                            if (string.IsNullOrWhiteSpace(pack.Id)) pack.Id = Path.GetFileNameWithoutExtension(f);
                            if (string.IsNullOrWhiteSpace(pack.Name)) pack.Name = pack.Id;
                            list.RemoveAll(x => string.Equals(x.Id, pack.Id, StringComparison.OrdinalIgnoreCase));
                            list.Add(pack);
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }
        return list;
    }

    public static FancyThemePack CaptureCurrent(string name, string description = "", bool includeCustomFonts = true, bool includeCustomPopups = false)
    {
        var s = Config.Current;
        var pack = new FancyThemePack
        {
            Id = SanitizeId(name),
            Name = string.IsNullOrWhiteSpace(name) ? "Mein Theme" : name.Trim(),
            Description = description,
            Accent = s.Accent,
            Font = s.Font,
            LabelText = s.LabelText,
            TitlebarColor = s.TitlebarColor,
            AppBackdrop = s.AppBackdrop,
            Design = (s.Design ?? new DesignTokens()).Clone()
        };

        if (includeCustomFonts)
        {
            var fonts = new Dictionary<string, string>();
            foreach (var (_, path) in ListCustomFonts())
            {
                try
                {
                    var fi = new FileInfo(path);
                    if (fi.Length <= 8 * 1024 * 1024)
                        fonts[Path.GetFileName(path)] = Convert.ToBase64String(File.ReadAllBytes(path));
                }
                catch { }
            }
            if (fonts.Count > 0) pack.EmbeddedFonts = fonts;
        }

        if (includeCustomPopups)
            pack.BundledPopups = CustomPopupLibrary.LoadAll();

        return pack;
    }

    public static (bool Ok, string PathOrError) ExportThemeToFile(string filePath, string name, string description = "", bool includeFonts = true, bool includePopups = false)
    {
        try
        {
            var pack = CaptureCurrent(name, description, includeFonts, includePopups);
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            File.WriteAllText(filePath, JsonSerializer.Serialize(pack, PrettyJson), new UTF8Encoding(false));
            return (true, filePath);
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return (false, ex.Message);
        }
    }

    public static (bool Ok, FancyThemePack? Pack, string Message) SaveCurrentThemeToLibrary(string name, string description = "")
    {
        try
        {
            Directory.CreateDirectory(ThemesDir);
            var pack = CaptureCurrent(name, description, includeCustomFonts: false, includeCustomPopups: false);
            var path = Path.Combine(ThemesDir, pack.Id + ".fancytheme");
            File.WriteAllText(path, JsonSerializer.Serialize(pack, PrettyJson), new UTF8Encoding(false));
            return (true, pack, $"Theme „{pack.Name}“ gespeichert.");
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return (false, null, ex.Message);
        }
    }

    public static (bool Ok, FancyThemePack? Pack, string Message) ImportThemeFromFile(string filePath, bool applyImmediately = true)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return (false, null, "Theme-Datei nicht gefunden.");
            var pack = JsonSerializer.Deserialize<FancyThemePack>(File.ReadAllText(filePath, Encoding.UTF8));
            if (pack == null) return (false, null, "Ungültiges .fancytheme-Format.");
            if (string.IsNullOrWhiteSpace(pack.Id)) pack.Id = SanitizeId(Path.GetFileNameWithoutExtension(filePath));
            if (string.IsNullOrWhiteSpace(pack.Name)) pack.Name = pack.Id;

            // Eingebettete Schriften entpacken
            if (pack.EmbeddedFonts is { Count: > 0 })
            {
                Directory.CreateDirectory(FontsDir);
                foreach (var kv in pack.EmbeddedFonts)
                {
                    var safe = Path.GetFileName(kv.Key);
                    if (!SupportedFontExt.Contains(Path.GetExtension(safe).ToLowerInvariant())) continue;
                    File.WriteAllBytes(Path.Combine(FontsDir, safe), Convert.FromBase64String(kv.Value));
                }
                InvalidateFontCache();
            }

            // Mitgelieferte Pop-ups/Widgets importieren
            if (pack.BundledPopups is { Count: > 0 })
            {
                foreach (var p in pack.BundledPopups) CustomPopupLibrary.Save(p);
            }

            Directory.CreateDirectory(ThemesDir);
            File.WriteAllText(Path.Combine(ThemesDir, pack.Id + ".fancytheme"), JsonSerializer.Serialize(pack, PrettyJson), new UTF8Encoding(false));

            if (applyImmediately) ApplyThemePack(pack);
            return (true, pack, $"Theme „{pack.Name}“ importiert" + (applyImmediately ? " und aktiviert." : "."));
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return (false, null, ex.Message);
        }
    }

    public static void ApplyThemePack(FancyThemePack pack)
    {
        var s = Config.Current;
        if (!string.IsNullOrWhiteSpace(pack.Accent) && Theme.TryParse(pack.Accent, out _))
            s.Accent = pack.Accent;
        if (!string.IsNullOrWhiteSpace(pack.Font))
            s.Font = pack.Font;
        if (!string.IsNullOrWhiteSpace(pack.LabelText))
            s.LabelText = pack.LabelText;
        if (!string.IsNullOrWhiteSpace(pack.TitlebarColor) && Theme.TryParse(pack.TitlebarColor, out _))
            s.TitlebarColor = pack.TitlebarColor;
        if (pack.AppBackdrop != null)
            s.AppBackdrop = pack.AppBackdrop;
        s.Design = (pack.Design ?? new DesignTokens()).Clone();
        Theme.ApplyDesign(s);
        Config.Save();
        App.Current?.ApplySettings();
    }

    public static void ResetToDefaults()
    {
        var s = Config.Current;
        s.Accent = "#38C6F4";
        s.Font = "Segoe UI";
        s.Design = new DesignTokens();
        Theme.ApplyDesign(s);
        Config.Save();
        App.Current?.ApplySettings();
    }

    static string SanitizeId(string raw)
    {
        var chars = (raw ?? "").Trim().ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : '-')
            .ToArray();
        var s = new string(chars).Trim('-');
        while (s.Contains("--")) s = s.Replace("--", "-");
        return string.IsNullOrEmpty(s) ? "theme-" + Guid.NewGuid().ToString("N")[..6] : s;
    }
}
