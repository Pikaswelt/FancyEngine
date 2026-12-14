using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FancyEngine;

public partial class SettingsWindow
{
    // =====================================================================
    //  Wallpaper Engine 1-Klick-Import
    // =====================================================================
    FrameworkElement? BuildWallpaperPropertiesCard(string? activeManifest)
    {
        if (string.IsNullOrWhiteSpace(activeManifest) ||
            !System.IO.Path.GetFileName(activeManifest).Equals(SceneWallpaper.ManifestFileName, StringComparison.OrdinalIgnoreCase))
            return null;

        var dir = System.IO.Path.GetDirectoryName(activeManifest);
        if (string.IsNullOrEmpty(dir)) return null;
        var projPath = System.IO.Path.Combine(dir, "project.json");
        if (!System.IO.File.Exists(projPath)) return null;

        try
        {
            var opts = new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true };
            using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(projPath), opts);
            if (!doc.RootElement.TryGetProperty("general", out var gen) ||
                !gen.TryGetProperty("properties", out var props) ||
                props.ValueKind != System.Text.Json.JsonValueKind.Object)
                return null;

            var overrides = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            var manifest = WebWallpaperWindow.TryReadManifest(activeManifest);
            if (!string.IsNullOrWhiteSpace(manifest?.UserPropertiesJson))
            {
                try
                {
                    using var odoc = System.Text.Json.JsonDocument.Parse(manifest.UserPropertiesJson, opts);
                    if (odoc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
                    {
                        foreach (var ov in odoc.RootElement.EnumerateObject())
                        {
                            var v = ov.Value.ValueKind == System.Text.Json.JsonValueKind.Object && ov.Value.TryGetProperty("value", out var iv)
                                ? iv : ov.Value;
                            overrides[ov.Name] = v.ValueKind switch
                            {
                                System.Text.Json.JsonValueKind.True => true,
                                System.Text.Json.JsonValueKind.False => false,
                                System.Text.Json.JsonValueKind.Number when v.TryGetDouble(out var d) => d,
                                System.Text.Json.JsonValueKind.String => v.GetString(),
                                _ => v.GetRawText()
                            };
                        }
                    }
                }
                catch { }
            }

            void PushLive()
            {
                var json = System.Text.Json.JsonSerializer.Serialize(overrides);
                WallpaperEngine.UpdateUserProperties(activeManifest, json);
            }

            var rows = new List<UIElement>();
            foreach (var prop in props.EnumerateObject())
            {
                if (prop.Value.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                var key = prop.Name;
                var type = prop.Value.TryGetProperty("type", out var tEl) && tEl.ValueKind == System.Text.Json.JsonValueKind.String
                    ? (tEl.GetString() ?? "").ToLowerInvariant() : "";
                if (type is "text" && !prop.Value.TryGetProperty("value", out _)) continue; // Nur Überschrift ohne Wert
                var label = prop.Value.TryGetProperty("text", out var lEl) && lEl.ValueKind == System.Text.Json.JsonValueKind.String
                    ? (lEl.GetString() ?? key) : key;
                label = System.Text.RegularExpressions.Regex.Replace(label, "<[^>]+>", "").Trim();
                if (string.IsNullOrEmpty(label)) label = key;

                prop.Value.TryGetProperty("value", out var defVal);

                if (type == "bool")
                {
                    bool cur = overrides.TryGetValue(key, out var ov) && ov is bool b
                        ? b : (defVal.ValueKind == System.Text.Json.JsonValueKind.True);
                    rows.Add(Row(label, null, Toggle(cur, v => { overrides[key] = v; PushLive(); })));
                }
                else if (type == "slider")
                {
                    double min = prop.Value.TryGetProperty("min", out var mn) && mn.TryGetDouble(out var mnv) ? mnv : 0;
                    double max = prop.Value.TryGetProperty("max", out var mx) && mx.TryGetDouble(out var mxv) ? mxv : 100;
                    if (max <= min) max = min + 1;
                    double cur = overrides.TryGetValue(key, out var ov) && ov is double d
                        ? d : (defVal.ValueKind == System.Text.Json.JsonValueKind.Number && defVal.TryGetDouble(out var dv) ? dv : min);
                    double step = prop.Value.TryGetProperty("step", out var st) && st.TryGetDouble(out var stv) && stv > 0 ? stv : 0;
                    rows.Add(Row(label, null, SliderBox(min, max, cur, v => step >= 1 ? $"{v:0}" : $"{v:0.##}", v => { overrides[key] = v; PushLive(); }, snap: step)));
                }
                else if (type == "combo" && prop.Value.TryGetProperty("options", out var optArr) && optArr.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    var items = new List<(string Val, string Lbl)>();
                    foreach (var o in optArr.EnumerateArray())
                    {
                        if (o.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                        var ovVal = o.TryGetProperty("value", out var ove) ? (ove.ValueKind == System.Text.Json.JsonValueKind.String ? ove.GetString() ?? "" : ove.GetRawText()) : "";
                        var ovLbl = o.TryGetProperty("label", out var ole) && ole.ValueKind == System.Text.Json.JsonValueKind.String ? (ole.GetString() ?? ovVal) : ovVal;
                        items.Add((ovVal, ovLbl));
                    }
                    if (items.Count > 0)
                    {
                        string cur = overrides.TryGetValue(key, out var ov) ? Convert.ToString(ov, System.Globalization.CultureInfo.InvariantCulture) ?? ""
                            : (defVal.ValueKind == System.Text.Json.JsonValueKind.String ? defVal.GetString() ?? "" : defVal.ToString());
                        var cb = new ComboBox { Width = 220 };
                        foreach (var it in items) cb.Items.Add(new ComboBoxItem { Content = it.Lbl, Tag = it.Val });
                        int selIdx = items.FindIndex(x => string.Equals(x.Val, cur, StringComparison.OrdinalIgnoreCase));
                        cb.SelectedIndex = selIdx >= 0 ? selIdx : 0;
                        cb.SelectionChanged += (_, _) =>
                        {
                            if (cb.SelectedItem is ComboBoxItem cbi && cbi.Tag is string sv)
                            {
                                overrides[key] = sv;
                                PushLive();
                            }
                        };
                        rows.Add(Row(label, null, cb));
                    }
                }
                else if (type == "color")
                {
                    string raw = overrides.TryGetValue(key, out var ov) ? Convert.ToString(ov, System.Globalization.CultureInfo.InvariantCulture) ?? "1 1 1"
                        : (defVal.ValueKind == System.Text.Json.JsonValueKind.String ? defVal.GetString() ?? "1 1 1" : "1 1 1");
                    string hex = WeColorToHex(raw);
                    var swatch = new Border
                    {
                        Width = 24, Height = 24, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 8, 0),
                        Background = new SolidColorBrush(ParseColorOrDefault(hex)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)), BorderThickness = new Thickness(1)
                    };
                    var tb = new TextBox { Text = hex, Width = 110 };
                    tb.TextChanged += (_, _) =>
                    {
                        var h = tb.Text.Trim();
                        if (h.StartsWith('#') && h.Length == 7 && TryHexToWeColor(h, out var weCol, out var wpfCol))
                        {
                            swatch.Background = new SolidColorBrush(wpfCol);
                            overrides[key] = weCol;
                            PushLive();
                        }
                    };
                    var ctrl = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { swatch, tb } };
                    rows.Add(Row(label, "Hex-Farbe (z. B. #38C6F4)", ctrl));
                }
                else if (type is "textinput" or "file" or "directory")
                {
                    string cur = overrides.TryGetValue(key, out var ov) ? Convert.ToString(ov) ?? ""
                        : (defVal.ValueKind == System.Text.Json.JsonValueKind.String ? defVal.GetString() ?? "" : "");
                    rows.Add(Row(label, null, Input(cur, v => { overrides[key] = v; PushLive(); }, 220)));
                }
                if (rows.Count >= 24) break;
            }

            if (rows.Count == 0) return null;
            var resetBtn = Btn("Standardwerte", () =>
            {
                overrides.Clear();
                WallpaperEngine.UpdateUserProperties(activeManifest, "{}");
                RefreshPage("wallpaper");
            });
            rows.Add(Row("Eigenschaften zurücksetzen", "Stellt die Standardwerte dieses Wallpapers wieder her", resetBtn, "\uE777"));
            return Card(rows.ToArray());
        }
        catch { return null; }
    }

    static string WeColorToHex(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "#FFFFFF";
        if (raw.StartsWith('#') && raw.Length == 7) return raw.ToUpperInvariant();
        var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3 &&
            double.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var r) &&
            double.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var g) &&
            double.TryParse(parts[2], System.Globalization.CultureInfo.InvariantCulture, out var b))
        {
            if (r <= 1.0 && g <= 1.0 && b <= 1.0) { r *= 255; g *= 255; b *= 255; }
            return $"#{(int)Math.Clamp(Math.Round(r), 0, 255):X2}{(int)Math.Clamp(Math.Round(g), 0, 255):X2}{(int)Math.Clamp(Math.Round(b), 0, 255):X2}";
        }
        return "#FFFFFF";
    }

    static Color ParseColorOrDefault(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return Colors.White; }
    }

    static bool TryHexToWeColor(string hex, out string weColor, out Color wpfColor)
    {
        weColor = "1 1 1";
        wpfColor = Colors.White;
        try
        {
            wpfColor = (Color)ColorConverter.ConvertFromString(hex);
            weColor = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.###} {1:0.###} {2:0.###}",
                wpfColor.R / 255.0, wpfColor.G / 255.0, wpfColor.B / 255.0);
            return true;
        }
        catch { return false; }
    }

    string? _weCustomFolder;
    WallpaperEngineScanResult? _weScan;
    bool _weScanning;
    System.Threading.CancellationTokenSource? _weCts;
    bool _weSkipExisting = true;
    readonly bool _weIncludeScenePreviews = true;
    bool _weApplySettings = true;
    string? _weLastSummary;
    bool _weLastSummaryIsError;
    string _weFilterKind = "all";
    string _weSearchQuery = "";
    bool _weShowAllTiles;

    async void TriggerWeScanAsync()
    {
        if (_weScanning) return;
        _weScanning = true;
        try
        {
            var res = await System.Threading.Tasks.Task.Run(() => WallpaperEngineImporter.Scan(_weCustomFolder));
            _weScan = res;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
        }
        finally
        {
            _weScanning = false;
            if (IsLoaded && _page == "weimport") RefreshPage("weimport");
        }
    }

    FrameworkElement WallpaperEngineImportPage()
    {
        var p = Page("Wallpaper Engine", "Universeller 1-Klick-Konverter: überträgt & konvertiert ALLE deine Wallpaper-Engine-Projekte (Videos, WebM, MKV/MOV/AVI, GIFs, Bilder, Web, Szenen .pkg/entpackt, Presets & Apps) direkt lauffähig nach FancyEngine.");
        if (_weScan == null)
            TriggerWeScanAsync();
        var scan = _weScan ?? new WallpaperEngineScanResult();

        var weStatus = new TextBlock
        {
            FontSize = 12.5,
            Foreground = _weLastSummaryIsError
                ? new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B))
                : new SolidColorBrush(Color.FromRgb(0x63, 0xE6, 0x8C)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 8, 0, 0),
            Text = _weLastSummary ?? "",
            Visibility = string.IsNullOrWhiteSpace(_weLastSummary) ? Visibility.Collapsed : Visibility.Visible
        };

        var weBarFill = new Border { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        weBarFill.SetResourceReference(Border.BackgroundProperty, "AccentBarBrush");
        var weBarWrap = new Grid
        {
            Height = 6,
            Margin = new Thickness(0, 10, 0, 2),
            Visibility = Visibility.Collapsed,
            Children =
            {
                new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255)) },
                weBarFill
            }
        };

        Button? transferBtn = null;
        Button? cancelBtn = null;

        int transferCount = scan.Items.Count(it =>
            (it.IsDirectlySupported || (_weIncludeScenePreviews && it.HasPreviewFallback)) &&
            (!_weSkipExisting || !it.AlreadyImported));

        async void StartTransfer(IReadOnlyList<WallpaperEngineItem>? explicitTargets, bool applySettings, bool? skipExistingOverride = null)
        {
            if (_weCts != null) return;
            _weCts = new System.Threading.CancellationTokenSource();
            if (transferBtn != null)
            {
                transferBtn.IsEnabled = false;
                transferBtn.Content = "Wird synchronisiert …";
            }
            ShowWeSyncProgress("Wird synchronisiert …", "Durchsuche Steam-Bibliotheken & Wallpaper Engine …");

            var prog = new Progress<(double Percent, string Status)>(u => UpdateWeSyncProgress(u.Percent, u.Status));

            var opts = new WallpaperEngineImportOptions
            {
                SkipExisting = skipExistingOverride ?? _weSkipExisting,
                IncludeScenePreviews = _weIncludeScenePreviews,
                ApplySettingsAndActive = applySettings
            };

            WallpaperEngineImportResult? finalResult = null;
            bool nothingFound = false;

            try
            {
                var liveScan = explicitTargets == null
                    ? await System.Threading.Tasks.Task.Run(() => WallpaperEngineImporter.Scan(_weCustomFolder), _weCts.Token)
                    : scan;
                var targets = explicitTargets ?? liveScan.Items;

                if (targets.Count == 0 && !(applySettings && liveScan.ConfigSnapshot?.HasAnySetting == true))
                {
                    await System.Threading.Tasks.Task.Delay(450, _weCts.Token);
                    nothingFound = true;
                    finalResult = new WallpaperEngineImportResult
                    {
                        Summary = "Es wurden keine Wallpaper-Engine-Dateien zum Synchronisieren gefunden."
                    };
                    if (liveScan.ScannedFolders.Count == 0)
                    {
                        finalResult.Errors.Add("Wallpaper Engine wurde in keiner Steam-Bibliothek gefunden (erwarteter Pfad: …\\steamapps\\workshop\\content\\431960).");
                        finalResult.Errors.Add("Lösung: Klicke auf „Ordner wählen …“ und wähle deinen Wallpaper-Engine- oder Workshop-Ordner manuell aus, oder füge unten direkt Workshop-Links ein.");
                    }
                    else
                    {
                        finalResult.Errors.Add("Wallpaper-Engine-Ordner wurden gefunden, enthalten aber noch keine heruntergeladenen Wallpaper.");
                    }
                }
                else
                {
                    finalResult = await WallpaperEngineImporter.ImportItemsAsync(targets, liveScan.ConfigSnapshot, opts, prog, _weCts.Token);
                    if (finalResult.ImportedCount == 0 && finalResult.SkippedExistingCount == 0 && !finalResult.SettingsApplied && !finalResult.Cancelled)
                    {
                        nothingFound = true;
                        if (finalResult.SkippedUnsupportedCount > 0 && finalResult.Errors.Count == 0)
                            finalResult.Errors.Add($"{finalResult.SkippedUnsupportedCount} Einträge sind proprietäre .pkg-Szenen oder Web-Wallpaper (keine Videos). Aktiviere „Vorschaubilder von Szenen / Web übernehmen“, um zumindest deren Vorschaubilder zu importieren.");
                    }
                    if (finalResult.SettingsApplied || finalResult.ImportedCount > 0)
                    {
                        WallpaperEngine.Apply();
                        WallpaperEngine.UpdateAudio();
                    }
                }

                _weLastSummary = finalResult.Summary;
                _weLastSummaryIsError = finalResult.Cancelled || nothingFound || (finalResult.ImportedCount == 0 && finalResult.FailedCount > 0);
            }
            catch (OperationCanceledException)
            {
                finalResult = new WallpaperEngineImportResult { Cancelled = true, Summary = "Synchronisierung wurde abgebrochen." };
                _weLastSummary = finalResult.Summary;
                _weLastSummaryIsError = true;
            }
            catch (Exception ex)
            {
                Config.Log(ex);
                finalResult = new WallpaperEngineImportResult
                {
                    FailedCount = 1,
                    Summary = "Bei der Synchronisierung ist ein unerwarteter Fehler aufgetreten."
                };
                finalResult.Errors.Add(ex.Message);
                _weLastSummary = finalResult.Summary;
                _weLastSummaryIsError = true;
            }
            finally
            {
                _weCts?.Dispose();
                _weCts = null;
                if (IsLoaded)
                {
                    try { _weScan = await System.Threading.Tasks.Task.Run(() => WallpaperEngineImporter.Scan(_weCustomFolder)); }
                    catch (Exception ex) { Config.Log(ex); }
                    if (IsLoaded)
                    {
                        RefreshPage("weimport");
                        if (finalResult != null)
                            ShowWeSyncResult(finalResult, nothingFound);
                    }
                }
            }
        }

        string btnLabel = transferCount > 0
            ? $"Alles mit 1 Klick übertragen ({transferCount})"
            : "Alles mit 1 Klick übertragen";
        transferBtn = Btn(btnLabel, () => StartTransfer(null, _weApplySettings), accent: true);
        transferBtn.IsEnabled = _weCts == null;

        cancelBtn = Btn("Abbrechen", () => _weCts?.Cancel());
        cancelBtn.Visibility = Visibility.Collapsed;

        var rescanBtn = Btn("Neu suchen", () =>
        {
            _weLastSummary = null;
            _weScan = null;
            RefreshPage("weimport");
        });

        var reconvertAllBtn = Btn("Alle neu konvertieren", () => StartTransfer(null, _weApplySettings, skipExistingOverride: false));
        reconvertAllBtn.IsEnabled = _weCts == null;

        var pickFolderBtn = Btn("Ordner wählen …", () =>
        {
            var init = _weCustomFolder ?? scan.ScannedFolders.FirstOrDefault() ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var d = new OpenFolderDialog
            {
                Title = "Wallpaper-Engine- oder Steam-Workshop-Ordner (431960) wählen",
                InitialDirectory = System.IO.Directory.Exists(init) ? init : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };
            if (d.ShowDialog(this) != true) return;
            _weCustomFolder = d.FolderName;
            _weLastSummary = null;
            _weScan = null;
            RefreshPage("weimport");
        });

        var openGalleryBtn = Btn("Zur Galerie", () => ShowPage("wallpaper"));

        // ---- Status-Text ----
        string detectSummary;
        if (_weScanning && _weScan == null)
        {
            detectSummary = "Durchsuche Steam-Bibliotheken & Wallpaper Engine …";
        }
        else if (scan.Items.Count > 0)
        {
            var stats = new List<string>();
            if (scan.VideoCount > 0) stats.Add($"{scan.VideoCount} Videos/GIF");
            if (scan.ImageCount > 0) stats.Add($"{scan.ImageCount} Bilder");
            if (scan.WebCount > 0) stats.Add($"{scan.WebCount} Web");
            if (scan.SceneCount > 0) stats.Add($"{scan.SceneCount} Szenen/Presets");
            if (scan.AppCount > 0) stats.Add($"{scan.AppCount} Apps");
            if (scan.AlreadyImportedCount > 0) stats.Add($"{scan.AlreadyImportedCount} bereits in FancyEngine");
            if (scan.ConfigSnapshot?.HasAnySetting == true) stats.Add("Einstellungen erkannt");
            detectSummary = string.Join(" · ", stats);
        }
        else if (scan.ScannedFolders.Count > 0)
        {
            detectSummary = "Wallpaper-Engine-Ordner gefunden, aber noch keine heruntergeladenen Wallpaper darin entdeckt.";
        }
        else
        {
            detectSummary = "Wallpaper Engine wurde in den Standard-Steam-Bibliotheken nicht automatisch gefunden. Wähle den Workshop-Ordner (…\\steamapps\\workshop\\content\\431960) manuell aus.";
        }

        var folderHint = scan.ScannedFolders.Count > 0
            ? "Gefundene Quellen: " + string.Join("  |  ", scan.ScannedFolders)
            : "Tipp: Standardpfad ist meist C:\\Program Files (x86)\\Steam\\steamapps\\workshop\\content\\431960";

        var heroExtra = new StackPanel
        {
            Margin = new Thickness(0, 6, 0, 2),
            Children =
            {
                new TextBlock
                {
                    Text = folderHint,
                    FontSize = 11.5,
                    Foreground = Subtle,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 10)
                },
                Buttons(transferBtn, reconvertAllBtn, cancelBtn, rescanBtn, pickFolderBtn, openGalleryBtn),
                weBarWrap,
                weStatus
            }
        };

        p.Children.Add(Card(
            Row("1-Klick-Übertragung aus Wallpaper Engine", detectSummary, null, "\uE896", heroExtra)));

        // ---- Workshop-Links, IDs & URLs direkt einfügen ----
        var linkInput = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 76,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(10, 8, 10, 8),
            ToolTip = "Steam-Workshop-Links, Workshop-IDs, YouTube-Links oder direkte Video-/Bild-URLs (eine oder mehrere Zeilen)"
        };
        var linkHint = new TextBlock
        {
            Text = "Steam-Workshop-Links, IDs, YouTube-Links oder Bild-/Video-URLs einfügen (eine oder mehrere Zeilen) …",
            Foreground = Subtle,
            FontSize = 12.5,
            IsHitTestVisible = false,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 9, 12, 0)
        };
        linkInput.TextChanged += (_, _) =>
            linkHint.Visibility = string.IsNullOrEmpty(linkInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        var linkBox = new Grid { Margin = new Thickness(0, 8, 0, 10), Children = { linkInput, linkHint } };

        var pasteLinksBtn = Btn("Aus Zwischenablage einfügen", () =>
        {
            try
            {
                var clip = Clipboard.GetText();
                if (!string.IsNullOrWhiteSpace(clip))
                    linkInput.Text = string.IsNullOrWhiteSpace(linkInput.Text) ? clip.Trim() : linkInput.Text.TrimEnd() + "\n" + clip.Trim();
            }
            catch { }
        });

        Button? importLinksBtn = null;
        importLinksBtn = Btn("Links laden & zu Hintergründen hinzufügen", async () =>
        {
            if (_weCts != null) return;
            var raw = linkInput.Text.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                weStatus.Visibility = Visibility.Visible;
                weStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
                weStatus.Text = "Bitte zuerst mindestens einen Workshop-Link, eine ID oder eine URL einfügen.";
                return;
            }

            _weCts = new System.Threading.CancellationTokenSource();
            importLinksBtn!.IsEnabled = false;
            importLinksBtn.Content = "Wird synchronisiert …";
            ShowWeSyncProgress("Wird synchronisiert …", "Prüfe Workshop-Links & URLs …");

            var prog = new Progress<(double Percent, string Status)>(u => UpdateWeSyncProgress(u.Percent, u.Status));
            WallpaperEngineImportResult? finalResult = null;

            try
            {
                finalResult = await WallpaperEngineImporter.ImportLinksAsync(raw, _weCustomFolder, prog, _weCts.Token);
                _weLastSummary = finalResult.Summary;
                _weLastSummaryIsError = finalResult.Cancelled || (finalResult.ImportedCount == 0 && finalResult.FailedCount > 0);
                if (finalResult.ImportedCount > 0) linkInput.Text = "";
            }
            catch (OperationCanceledException)
            {
                finalResult = new WallpaperEngineImportResult { Cancelled = true, Summary = "Synchronisierung wurde abgebrochen." };
                _weLastSummary = finalResult.Summary;
                _weLastSummaryIsError = true;
            }
            catch (Exception ex)
            {
                Config.Log(ex);
                finalResult = new WallpaperEngineImportResult { FailedCount = 1, Summary = "Fehler beim Laden der Links." };
                finalResult.Errors.Add(ex.Message);
                _weLastSummary = finalResult.Summary;
                _weLastSummaryIsError = true;
            }
            finally
            {
                _weCts?.Dispose();
                _weCts = null;
                if (IsLoaded)
                {
                    try { _weScan = await System.Threading.Tasks.Task.Run(() => WallpaperEngineImporter.Scan(_weCustomFolder)); }
                    catch (Exception ex) { Config.Log(ex); }
                    if (IsLoaded)
                    {
                        RefreshPage("weimport");
                        if (finalResult != null)
                            ShowWeSyncResult(finalResult, nothingFound: finalResult.ImportedCount == 0 && finalResult.SkippedExistingCount == 0);
                    }
                }
            }
        }, accent: true);

        var linksExtra = new StackPanel
        {
            Children =
            {
                linkBox,
                Buttons(pasteLinksBtn, importLinksBtn)
            }
        };

        p.Children.Add(Card(
            Row("Workshop-Links & URLs direkt zu Hintergründen hinzufügen",
                "Erkennt Steam-Workshop-Links (steamcommunity.com/sharedfiles/filedetails/?id=…), Workshop-IDs, YouTube-Links und direkte Video-/Bild-URLs",
                null, "\uE71B", linksExtra)));

        // ---- Optionen ----
        p.Children.Add(Section("Übertragungs-Optionen"));
        p.Children.Add(Card(
            Row("Aktives Wallpaper & Einstellungen übernehmen",
                scan.ConfigSnapshot?.HasAnySetting == true
                    ? "Übernimmt Ton, Lautstärke, Pausieren bei Vollbild/Akku und dein aktuell aktives Wallpaper aus config.json"
                    : "Übernimmt Ton, Lautstärke und Pause-Verhalten, sobald eine Wallpaper-Engine config.json gefunden wird",
                Toggle(_weApplySettings, v => { _weApplySettings = v; RefreshPage("weimport"); }), "\uE713"),
            Row("Bereits vorhandene überspringen",
                "Überspringt Wallpaper, die schon in deiner FancyEngine-Bibliothek liegen (vermeidet Duplikate)",
                Toggle(_weSkipExisting, v => { _weSkipExisting = v; RefreshPage("weimport"); }), "\uE8FB")));

        // ---- Gefundene Wallpaper (mit Suche & Typ-Filter) ----
        if (scan.Items.Count > 0)
        {
            var filtered = scan.Items.Where(it =>
            {
                if (!string.IsNullOrWhiteSpace(_weSearchQuery) &&
                    !it.Title.Contains(_weSearchQuery, StringComparison.CurrentCultureIgnoreCase) &&
                    !it.Id.Contains(_weSearchQuery, StringComparison.OrdinalIgnoreCase))
                    return false;
                return _weFilterKind switch
                {
                    "video" => it.Kind is WallpaperEngineItemKind.Video or WallpaperEngineItemKind.WebmVideo or WallpaperEngineItemKind.AnimatedImage,
                    "scene" => it.Kind is WallpaperEngineItemKind.Scene or WallpaperEngineItemKind.Preset,
                    "web" => it.Kind == WallpaperEngineItemKind.Web,
                    "image" => it.Kind == WallpaperEngineItemKind.Image,
                    "app" => it.Kind == WallpaperEngineItemKind.Application,
                    _ => true
                };
            }).ToList();

            p.Children.Add(Section($"Gefundene Wallpaper ({filtered.Count} von {scan.Items.Count})"));

            var filterBar = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
            var searchBox = new TextBox { Text = _weSearchQuery, Width = 260, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = "Nach Titel oder Workshop-ID filtern …" };
            searchBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { _weSearchQuery = searchBox.Text.Trim(); RefreshPage("weimport"); } };
            var searchGo = Btn("Filtern", () => { _weSearchQuery = searchBox.Text.Trim(); RefreshPage("weimport"); });
            searchGo.Padding = new Thickness(12, 6, 12, 6);
            var typeSeg = Segmented(
                [("all", "Alle"), ("video", "Video/GIF"), ("scene", "Szenen"), ("web", "Web"), ("image", "Bild"), ("app", "App")],
                _weFilterKind, v => { _weFilterKind = v; }, "weimport");
            var topControls = new WrapPanel { Margin = new Thickness(0, 0, 0, 8), Children = { Buttons(searchBox, searchGo) } };
            filterBar.Children.Add(topControls);
            filterBar.Children.Add(typeSeg);

            var gallery = new WrapPanel { Margin = new Thickness(0, 6, 0, 10) };

            int limit = _weShowAllTiles ? filtered.Count : 60;
            foreach (var item in filtered.Take(limit))
            {
                gallery.Children.Add(WallpaperEngineTile(item, () =>
                {
                    if (!item.IsDirectlySupported && !item.HasPreviewFallback) return;
                    if (item.AlreadyImported && !string.IsNullOrEmpty(item.ExistingTargetPath) && WallpaperEngine.EntryExists(item.ExistingTargetPath))
                    {
                        Config.Current.WallpaperFile = item.ExistingTargetPath;
                        Config.Current.WallpaperRandomEnabled = false;
                        Config.Current.WallpaperEnabled = true;
                        SaveNow();
                        WallpaperEngine.Apply();
                        _weLastSummary = $"Aktiviert: {item.Title}";
                        _weLastSummaryIsError = false;
                        RefreshPage("weimport");
                    }
                    else
                    {
                        StartTransfer([item], applySettings: false);
                    }
                }));
            }

            var listItems = new List<UIElement> { filterBar, gallery };
            if (!_weShowAllTiles && filtered.Count > limit)
            {
                var showAllBtn = Btn($"Alle {filtered.Count} Einträge anzeigen", () => { _weShowAllTiles = true; RefreshPage("weimport"); });
                listItems.Add(Row($"Es werden {limit} von {filtered.Count} Einträgen angezeigt.",
                    $"„Alles mit 1 Klick übertragen“ konvertiert trotzdem alle {scan.SupportedCount} Wallpaper.", showAllBtn));
            }
            p.Children.Add(Card(listItems.ToArray()));
        }

        return p;
    }

    FrameworkElement WallpaperEngineTile(WallpaperEngineItem item, Action onClick)
    {
        var thumbSrc = !string.IsNullOrEmpty(item.PreviewPath) && System.IO.File.Exists(item.PreviewPath)
            ? item.PreviewPath
            : (System.IO.File.Exists(item.MediaPath) ? item.MediaPath : null);
        var thumb = thumbSrc != null ? IconLoader.Thumbnail(thumbSrc, 220) : null;

        var preview = new Grid
        {
            Height = 96,
            ClipToBounds = true,
            Background = thumb != null
                ? new ImageBrush(thumb) { Stretch = Stretch.UniformToFill }
                : new SolidColorBrush(Color.FromArgb(0x20, 255, 255, 255))
        };

        var badgeBg = item.Kind switch
        {
            WallpaperEngineItemKind.Video => Color.FromArgb(0xCC, 0x0A, 0x84, 0xFF),
            WallpaperEngineItemKind.WebmVideo => Color.FromArgb(0xCC, 0x7C, 0x5C, 0xFF),
            WallpaperEngineItemKind.AnimatedImage => Color.FromArgb(0xCC, 0xE8, 0x43, 0x93),
            WallpaperEngineItemKind.Image => Color.FromArgb(0xCC, 0x00, 0xA8, 0x8F),
            WallpaperEngineItemKind.Web => Color.FromArgb(0xCC, 0x00, 0xB4, 0xD8),
            WallpaperEngineItemKind.Scene => Color.FromArgb(0xCC, 0xA2, 0x59, 0xFF),
            WallpaperEngineItemKind.Preset => Color.FromArgb(0xCC, 0xFF, 0x95, 0x00),
            WallpaperEngineItemKind.Application => Color.FromArgb(0xCC, 0xFF, 0x55, 0x55),
            _ => Color.FromArgb(0xCC, 0x55, 0x55, 0x65)
        };

        preview.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(badgeBg),
            Child = new TextBlock { Text = item.KindLabel.ToUpperInvariant(), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
        });

        if (item.AlreadyImported)
        {
            preview.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(6),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x1E, 0x9E, 0x49)),
                Child = new TextBlock { Text = "✓ ÜBERTRAGEN", FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
            });
        }

        var subText = string.IsNullOrEmpty(item.SizeLabel)
            ? item.SourceLabel
            : $"{item.SourceLabel} · {item.SizeLabel}";

        var footer = new StackPanel
        {
            Margin = new Thickness(8, 7, 8, 8),
            Children =
            {
                new TextBlock { Text = item.Title, FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = subText, FontSize = 10.5, Foreground = Subtle, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) }
            }
        };

        var card = new Border
        {
            Width = 172,
            Margin = new Thickness(0, 0, 10, 10),
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Cursor = item.IsDirectlySupported || item.HasPreviewFallback ? Cursors.Hand : Cursors.Arrow,
            Opacity = item.IsDirectlySupported || _weIncludeScenePreviews ? 1.0 : 0.62,
            Background = new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            BorderBrush = item.AlreadyImported
                ? new SolidColorBrush(Color.FromArgb(0x70, 0x30, 0xD1, 0x58))
                : new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)),
            ToolTip = item.AlreadyImported
                ? $"{item.Title}\nBereits übertragen – klicken zum Aktivieren"
                : (item.IsDirectlySupported ? $"{item.Title}\nKlicken zum einzelnen Übertragen" : $"{item.Title}\nSzene/Web-Wallpaper (kein Video)"),
            Child = new StackPanel { Children = { preview, footer } }
        };

        card.MouseLeftButtonUp += (_, _) => onClick();
        return card;
    }
}
