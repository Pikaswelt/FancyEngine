using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FancyEngine;

public partial class SettingsWindow
{
    StoreCatalog? _storeCatalog;
    bool _storeLoading;
    string _storeFilter = "all";
    string _storeSearch = "";
    string? _storeBusyId;
    string _storeStatusText = "";
    string _exportName = "";
    string _exportAuthor = Environment.UserName;
    string _exportDesc = "";
    bool _exportIncludeWallpaper = true;
    CancellationTokenSource? _storeCts;

    FrameworkElement StorePage()
    {
        var p = Page("Store",
            "Lade zusätzliche Widgets (z. B. Spotify, Countdown, Discord oder Community-Widgets) und komplette Layouts direkt von GitHub herunter. Eigene Pakete kannst du per Pull Request einreichen.");

        // Katalog beim ersten Öffnen automatisch live laden (ohne Re-Entrancy während StorePage() noch baut)
        if (_storeCatalog == null && !_storeLoading)
        {
            _storeLoading = true;
            Dispatcher.BeginInvoke(() => _ = LoadStoreCatalogAsync(forceRefresh: false, skipInitialRefresh: true));
        }

        // ---- Kopfzeile: Status, Aktualisieren, GitHub PR ----
        string catalogInfo;
        if (_storeLoading)
            catalogInfo = "Lade aktuellen Store-Katalog von GitHub …";
        else if (_storeCatalog != null)
        {
            string mode = StoreManager.IsFromCache ? "Zwischenspeicher / Offline" : "Live von GitHub";
            catalogInfo = $"{_storeCatalog.Widgets.Count} Widgets · {_storeCatalog.Layouts.Count} Layouts ({mode})";
            if (!string.IsNullOrWhiteSpace(StoreManager.LastError))
                catalogInfo += " – " + StoreManager.LastError;
        }
        else
            catalogInfo = "Bereit zum Laden von Pikaswelt/FancyEngine-Store";

        var topRows = new List<UIElement>
        {
            Row("FancyEngine Store (GitHub)", catalogInfo,
                Buttons(
                    Btn(_storeLoading ? "Lädt …" : "Aktualisieren", () => { if (!_storeLoading) _ = LoadStoreCatalogAsync(forceRefresh: true); }, accent: true),
                    Btn("Per PR einreichen ↗", () => OpenUrl(StoreCatalogRules.ContributeUrl))),
                "\uE719")
        };

        if (!string.IsNullOrWhiteSpace(_storeStatusText))
        {
            topRows.Add(Row("Status", _storeStatusText, null, "\uE946"));
        }

        if (HomescreenPresets.HasSnapshot)
        {
            topRows.Add(Row("Layout-Sicherung vorhanden",
                "Vor jedem Store-Layout wird dein bisheriger Desktop automatisch gesichert.",
                Btn("Vorherigen Stand wiederherstellen", () =>
                {
                    if (HomescreenPresets.RestoreSnapshot())
                    {
                        _storeStatusText = "Vorheriges Desktop-Layout wiederhergestellt.";
                        RefreshPage("store");
                    }
                }), "\uE777"));
        }

        p.Children.Add(Card(topRows.ToArray()));

        var listHost = new StackPanel();

        void RenderStoreItems()
        {
            listHost.Children.Clear();
            var catalog = _storeCatalog ?? StoreCatalogRules.BuiltinFallbackCatalog();
            var q = (_storeSearch ?? "").Trim();

            bool Matches(string name, string desc, string author, IEnumerable<string>? tags)
            {
                if (q.Length == 0) return true;
                return name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                    || desc.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                    || author.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                    || (tags != null && tags.Any(t => t.Contains(q, StringComparison.CurrentCultureIgnoreCase)));
            }

            // ---- Widgets ----
            if (_storeFilter is "all" or "widgets" or "installed")
            {
                var widgets = catalog.Widgets
                    .Where(w => Matches(w.Name, w.Description, w.Author, w.Tags))
                    .Where(w => _storeFilter != "installed" || StoreManager.IsWidgetInstalled(w.Id))
                    .ToList();

                listHost.Children.Add(Section($"Widgets ({widgets.Count})"));
                if (widgets.Count == 0)
                {
                    listHost.Children.Add(Card(Row("Keine Widgets gefunden",
                        _storeFilter == "installed"
                            ? "Noch keine zusätzlichen Store-Widgets installiert. Standardmäßig sind Dock, System-Monitor, Kalender, Text-Banner, Uhr & Datum, Audio-Visualizer und Wetter aktivierbar."
                            : "Kein Widget passt zum aktuellen Filter.",
                        null)));
                }
                else
                {
                    foreach (var w in widgets)
                        listHost.Children.Add(BuildStoreWidgetCard(w));
                }
            }

            // ---- Layouts ----
            if (_storeFilter is "all" or "layouts" or "installed")
            {
                var layouts = catalog.Layouts
                    .Where(l => Matches(l.Name, l.Description, l.Author, l.Tags))
                    .Where(l => _storeFilter != "installed" || StoreManager.GetInstalledLayout(l.Id) != null)
                    .ToList();

                listHost.Children.Add(Section($"Layouts ({layouts.Count})"));
                if (layouts.Count == 0)
                {
                    listHost.Children.Add(Card(Row("Keine Layouts gefunden",
                        _storeLoading
                            ? "Layouts werden gerade aus dem Store geladen …"
                            : (_storeFilter == "installed" ? "Noch kein Store-Layout installiert." : "Kein Layout passt zum aktuellen Filter."),
                        null)));
                }
                else
                {
                    foreach (var l in layouts)
                        listHost.Children.Add(BuildStoreLayoutCard(l, catalog));
                }
            }
        }

        // ---- Filter & Suche (reine UI-Filter ohne Config.Save/ApplySettings) ----
        var filterBar = new DockPanel { Margin = new Thickness(0, 8, 0, 8) };
        var filterWrap = new WrapPanel();
        var filterButtons = new List<(string Key, Button Btn)>();
        void SyncFilterStyles()
        {
            foreach (var (k, b) in filterButtons)
                b.Style = (Style)Application.Current.FindResource(k == _storeFilter ? "AccentButton" : "FlatButton");
        }
        foreach (var (fk, fl) in new (string, string)[] { ("all", "Alle"), ("widgets", "Widgets"), ("layouts", "Layouts"), ("installed", "Installiert") })
        {
            var captured = fk;
            var fb = Btn(fl, () =>
            {
                _storeFilter = captured;
                SyncFilterStyles();
                RenderStoreItems();
            }, accent: fk == _storeFilter);
            fb.Padding = new Thickness(14, 6, 14, 6);
            fb.Margin = new Thickness(0, 2, 4, 2);
            filterButtons.Add((fk, fb));
            filterWrap.Children.Add(fb);
        }
        DockPanel.SetDock(filterWrap, Dock.Left);
        filterBar.Children.Add(filterWrap);

        var searchBox = new TextBox
        {
            Text = _storeSearch,
            Width = 220,
            HorizontalAlignment = HorizontalAlignment.Right,
            ToolTip = "Nach Name, Autor oder Stichwort filtern"
        };
        searchBox.TextChanged += (_, _) =>
        {
            _storeSearch = searchBox.Text ?? "";
            RenderStoreItems();
        };
        DockPanel.SetDock(searchBox, Dock.Right);
        filterBar.Children.Add(searchBox);
        p.Children.Add(Card(filterBar));

        RenderStoreItems();
        p.Children.Add(listHost);

        // ---- Eigenes Layout für PR exportieren (Formularfelder ohne Config.Save/ApplySettings) ----
        TextBox FormInput(string value, Action<string> set, double width = 260)
        {
            var tb = new TextBox { Text = value, Width = width };
            tb.TextChanged += (_, _) => set(tb.Text);
            return tb;
        }
        CheckBox FormToggle(bool value, Action<bool> set)
        {
            var cb = new CheckBox { IsChecked = value, Margin = new Thickness(0) };
            cb.Checked += (_, _) => set(true);
            cb.Unchecked += (_, _) => set(false);
            return cb;
        }

        p.Children.Add(Section("Eigenes Layout teilen (Pull Request)"));
        p.Children.Add(Card(
            Row("Layout-Name", "Wird im Store angezeigt und als Ordnername verwendet",
                FormInput(_exportName, v => _exportName = v, 240)),
            Row("Autor / GitHub-Name", null,
                FormInput(_exportAuthor, v => _exportAuthor = v, 240)),
            Row("Kurzbeschreibung", null,
                FormInput(_exportDesc, v => _exportDesc = v, 300)),
            Row("Aktuelles Hintergrundbild beilegen", "Kopiert dein aktuelles Bild/Video mit in den Layout-Ordner (falls lokal oder HTTPS)",
                FormToggle(_exportIncludeWallpaper, v => _exportIncludeWallpaper = v)),
            Row("PR-Paket erzeugen",
                "Exportiert Widgets, Positionen (%), Farben, Schrift und optional das Wallpaper als fertigen Ordner für layouts/<id>/ im Store-Repo.",
                Buttons(
                    Btn("Layout exportieren …", ExportLayoutForStore, accent: true),
                    Btn("Store-Repo öffnen ↗", () => OpenUrl(StoreCatalogRules.RepoUrl))),
                "\uEDE1")));

        return p;
    }

    Border BuildStoreWidgetCard(StoreWidgetEntry entry)
    {
        var inst = StoreManager.GetInstalledWidget(entry.Id);
        bool installed = StoreManager.IsWidgetInstalled(entry.Id);
        bool hasUpdate = installed && inst != null && !string.Equals(inst.Version, entry.Version, StringComparison.OrdinalIgnoreCase);
        bool busy = _storeBusyId == "w:" + entry.Id;

        var badgeRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 2) };
        badgeRow.Children.Add(StorePill(entry.Official ? "OFFIZIELL" : "COMMUNITY",
            entry.Official ? Color.FromArgb(0x36, 0x38, 0xC6, 0xF4) : Color.FromArgb(0x36, 0xBF, 0x5A, 0xF2)));
        badgeRow.Children.Add(StorePill(string.Equals(entry.Kind, "native", StringComparison.OrdinalIgnoreCase) ? "NATIV" : "WEB-WIDGET",
            Color.FromArgb(0x22, 255, 255, 255)));
        if (installed)
            badgeRow.Children.Add(StorePill(hasUpdate ? $"UPDATE → v{entry.Version}" : "INSTALLIERT",
                Color.FromArgb(0x38, 0x30, 0xD1, 0x58)));
        badgeRow.Children.Add(StorePill($"v{entry.Version} · {entry.Author}", Color.FromArgb(0x18, 255, 255, 255)));

        UIElement actions;
        if (busy)
        {
            actions = Btn("Installiert …", () => { }, accent: true);
        }
        else if (!installed)
        {
            actions = Btn("Herunterladen", () => _ = InstallWidgetFromStoreAsync(entry), accent: true);
        }
        else
        {
            var btns = new List<Button>();
            if (hasUpdate)
                btns.Add(Btn("Aktualisieren", () => _ = InstallWidgetFromStoreAsync(entry), accent: true));
            btns.Add(Btn("Konfigurieren", () => ShowPage("desktop"), accent: !hasUpdate));
            btns.Add(Btn("Deinstallieren", () =>
            {
                StoreManager.UninstallWidget(entry.Id);
                _storeStatusText = $"Widget „{entry.Name}“ wurde deinstalliert.";
                RefreshPage("store");
            }));
            actions = Buttons(btns.ToArray());
        }

        var glyph = string.IsNullOrWhiteSpace(entry.Glyph) ? "\uE74C" : entry.Glyph;
        return Card(Row(entry.Name, entry.Description, actions, glyph, badgeRow));
    }

    Border BuildStoreLayoutCard(StoreLayoutEntry entry, StoreCatalog catalog)
    {
        var inst = StoreManager.GetInstalledLayout(entry.Id);
        bool installed = inst != null;
        bool active = string.Equals(Config.Current.ActivePreset, "store:" + entry.Id, StringComparison.OrdinalIgnoreCase);
        bool busy = _storeBusyId == "l:" + entry.Id;

        var metaPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 2) };

        var badgeRow = new WrapPanel();
        badgeRow.Children.Add(StorePill(entry.Official ? "OFFIZIELL" : "COMMUNITY",
            entry.Official ? Color.FromArgb(0x36, 0x38, 0xC6, 0xF4) : Color.FromArgb(0x36, 0xBF, 0x5A, 0xF2)));
        if (entry.HasWallpaper)
            badgeRow.Children.Add(StorePill("MIT WALLPAPER", Color.FromArgb(0x34, 0xFF, 0xB0, 0x20)));
        if (active)
            badgeRow.Children.Add(StorePill("AKTIV", Color.FromArgb(0x40, 0x30, 0xD1, 0x58)));
        else if (installed)
            badgeRow.Children.Add(StorePill("INSTALLIERT", Color.FromArgb(0x28, 0x30, 0xD1, 0x58)));
        badgeRow.Children.Add(StorePill($"v{entry.Version} · {entry.Author}", Color.FromArgb(0x18, 255, 255, 255)));
        metaPanel.Children.Add(badgeRow);

        if (entry.RequiredWidgets != null && entry.RequiredWidgets.Count > 0)
        {
            var names = entry.RequiredWidgets.Select(id =>
                catalog.Widgets.FirstOrDefault(w => string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase))?.Name ?? id);
            metaPanel.Children.Add(new TextBlock
            {
                Text = "Enthält Store-Widgets (werden automatisch geladen): " + string.Join(", ", names),
                FontSize = 11.5,
                Foreground = Subtle,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 5, 0, 0)
            });
        }

        // Vorschaubild (asynchron gecacht)
        var previewBorder = new Border
        {
            Width = 112,
            Height = 64,
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 14, 0),
            BorderThickness = new Thickness(1),
            BorderBrush = Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255))),
            Background = Theme.TryParse(entry.Accent, out var ac)
                ? Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x40, ac.R, ac.G, ac.B)))
                : Theme.Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0x38, 0xC6, 0xF4))),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center
        };
        var previewImg = new Image { Stretch = Stretch.UniformToFill };
        previewBorder.Child = previewImg;
        if (!string.IsNullOrWhiteSpace(entry.Preview))
            _ = LoadPreviewThumbAsync(entry.Preview, previewImg);

        UIElement actions;
        if (busy)
        {
            actions = Btn("Wird geladen …", () => { }, accent: true);
        }
        else if (!installed)
        {
            actions = Btn("Herunterladen & Anwenden", () => _ = InstallLayoutFromStoreAsync(entry, catalog), accent: true);
        }
        else
        {
            bool hasUpdate = inst != null && !string.Equals(inst.Version, entry.Version, StringComparison.OrdinalIgnoreCase);
            bool hasLocal = File.Exists(Path.Combine(StoreManager.LayoutInstallDir(entry.Id), "layout.json"));
            var btns = new List<Button>();
            if (hasUpdate || !hasLocal)
            {
                btns.Add(Btn(hasUpdate ? $"Aktualisieren (v{entry.Version})" : "Herunterladen & Anwenden",
                    () => _ = InstallLayoutFromStoreAsync(entry, catalog), accent: true));
            }
            if (hasLocal)
            {
                btns.Add(Btn(active ? "Neu anwenden" : "Anwenden", () =>
                {
                    if (StoreManager.ReapplyInstalledLayout(entry.Id))
                        _storeStatusText = $"✓ Layout „{entry.Name}“ lokal angewendet.";
                    else
                        _storeStatusText = $"Layout „{entry.Name}“ konnte nicht lokal geladen werden.";
                    RefreshPage("store");
                }, accent: !active && !hasUpdate));
            }
            btns.Add(Btn("Deinstallieren", () =>
            {
                StoreManager.UninstallLayout(entry.Id);
                _storeStatusText = $"Layout „{entry.Name}“ entfernt.";
                RefreshPage("store");
            }));
            actions = Buttons(btns.ToArray());
        }

        var g = new Grid { MinHeight = 76, Margin = new Thickness(0, 8, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        g.Children.Add(previewBorder);

        var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        center.Children.Add(new TextBlock { Text = entry.Name, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        center.Children.Add(new TextBlock { Text = entry.Description, FontSize = 12, Foreground = Subtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        center.Children.Add(metaPanel);
        Grid.SetColumn(center, 1);
        g.Children.Add(center);

        if (actions is FrameworkElement afe)
        {
            afe.VerticalAlignment = VerticalAlignment.Center;
            afe.Margin = new Thickness(16, 0, 0, 0);
            Grid.SetColumn(afe, 2);
            g.Children.Add(afe);
        }
        return Card(g);
    }

    static Border StorePill(string text, Color bg) => new()
    {
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(7, 2, 7, 2),
        Margin = new Thickness(0, 0, 6, 4),
        Background = Theme.Frozen(new SolidColorBrush(bg)),
        Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }
    };

    async Task LoadStoreCatalogAsync(bool forceRefresh, bool skipInitialRefresh = false)
    {
        try { _storeCts?.Cancel(); } catch { }
        _storeCts = new CancellationTokenSource();
        var ct = _storeCts.Token;

        _storeLoading = true;
        if (!skipInitialRefresh && _page == "store") RefreshPage("store");
        try
        {
            _storeCatalog = await StoreManager.GetCatalogAsync(forceRefresh, ct);
        }
        finally
        {
            _storeLoading = false;
            if (IsLoaded && _page == "store") RefreshPage("store");
        }
    }

    async Task LoadPreviewThumbAsync(string previewPath, Image target)
    {
        try
        {
            var local = await StoreManager.EnsurePreviewCachedAsync(previewPath);
            if (local == null || !File.Exists(local) || !IsLoaded) return;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = 240;
            bi.UriSource = new Uri(Path.GetFullPath(local), UriKind.Absolute);
            bi.EndInit();
            bi.Freeze();
            target.Source = bi;
        }
        catch { }
    }

    async Task InstallWidgetFromStoreAsync(StoreWidgetEntry entry)
    {
        if (_storeBusyId != null) return;
        _storeBusyId = "w:" + entry.Id;
        _storeStatusText = $"Lade Widget „{entry.Name}“ herunter …";
        RefreshPage("store");
        try
        {
            await StoreManager.InstallWidgetAsync(entry, autoEnable: true, msg =>
            {
                Dispatcher.BeginInvoke(() => _storeStatusText = msg);
            });
            _storeStatusText = $"✓ Widget „{entry.Name}“ installiert und aktiviert – jetzt unter „Desktop & Widgets“ konfigurierbar.";
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            _storeStatusText = $"Fehler beim Laden von „{entry.Name}“: {ex.Message}";
        }
        finally
        {
            _storeBusyId = null;
            if (IsLoaded && _page == "store") RefreshPage("store");
        }
    }

    async Task InstallLayoutFromStoreAsync(StoreLayoutEntry entry, StoreCatalog catalog)
    {
        if (_storeBusyId != null) return;
        _storeBusyId = "l:" + entry.Id;
        _storeStatusText = $"Lade Layout „{entry.Name}“ herunter …";
        RefreshPage("store");
        try
        {
            await StoreManager.InstallAndApplyLayoutAsync(entry, catalog, msg =>
            {
                Dispatcher.BeginInvoke(() => _storeStatusText = msg);
            });
            _storeStatusText = $"✓ Layout „{entry.Name}“ angewendet! Dein vorheriger Stand wurde automatisch gesichert.";
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            _storeStatusText = $"Fehler beim Laden von Layout „{entry.Name}“: {ex.Message}";
        }
        finally
        {
            _storeBusyId = null;
            if (IsLoaded && _page == "store") RefreshPage("store");
        }
    }

    void ExportLayoutForStore()
    {
        try
        {
            var baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FancyEngine-Store-Export");
            var name = string.IsNullOrWhiteSpace(_exportName) ? "Mein Layout" : _exportName.Trim();
            var outDir = StoreManager.ExportCurrentLayout(baseDir, name, name, _exportAuthor, _exportDesc, _exportIncludeWallpaper);
            _storeStatusText = $"✓ Layout exportiert nach: {outDir} – einfach als layouts/<id>/ per Pull Request einreichen!";
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{outDir}\"") { UseShellExecute = true }); } catch { }
            RefreshPage("store");
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            _storeStatusText = $"Export fehlgeschlagen: {ex.Message}";
            RefreshPage("store");
        }
    }

    static void OpenUrl(string url)
    {
        if (!StoreCatalogRules.IsAllowedHttpsUrl(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
