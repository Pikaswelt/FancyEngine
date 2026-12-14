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
    FrameworkElement VolumePage()
    {
        var p = Page("Lautstärke & Audio", "Steuere Geräte- und App-Lautstärken, Mikrofon-Pegel sowie den systemweiten Audio-Booster (0 % – 600 %) und Bass-Boost.");
        var s = Config.Current;

        // ---- Großer Maximum-Knopf ----
        var maxAll = Btn("Alles auf Maximum", () =>
        {
            VolumeEngine.MaxAllOutputs();
            VolumeEngine.MaxAllMics(boost: true);
            if (VolumeEngine.ApoConfigDir() != null)
            {
                s.SoundBoostEnabled = true;
                if (s.SoundBoostPercent < 200) s.SoundBoostPercent = 250;
                s.BoostLoudness = true;
                s.VolumeKeepMax = true;
                Changed();
                VolumeEngine.ApplyBoost();
            }
            VolumeEngine.PlayTestTone();
            RefreshPage("volume");
        }, accent: true);
        maxAll.Padding = new Thickness(22, 12, 22, 12);
        maxAll.FontSize = 14.5;
        p.Children.Add(Card(
            Row("Maximale Lautstärke", "Stellt Headset/Lautsprecher, alle Apps (Browser, Spotify, Spiele …) auf 100 % und aktiviert direkt den System-Sound-Booster (250 %).", maxAll, "")));

        p.Children.Add(BoostCard());

        // ---- Ausgabe ----
        p.Children.Add(Section("Kopfhörer & Lautsprecher"));
        var outRows = new List<UIElement>
        {
            Row("Gesamtlautstärke", VolumeEngine.OutputName(), LiveSlider(VolumeEngine.GetOutput(), VolumeEngine.SetOutput), "")
        };
        var apps = VolumeEngine.GetApps();
        if (apps.Count == 0)
            outRows.Add(Row("Apps", "Gerade spielt keine App Ton ab.", null));
        foreach (var a in apps)
        {
            int pid = a.Pid;
            outRows.Add(Row(a.Name, a.Muted ? "Stumm" : null, LiveSlider(a.Volume, v => VolumeEngine.SetApp(pid, v))));
        }
        outRows.Add(Row("", null, Buttons(
            Btn("Alle Apps auf 100 %", () => { VolumeEngine.MaxAllOutputs(); RefreshPage("volume"); }),
            Btn("Aktualisieren", () => RefreshPage("volume")))));
        p.Children.Add(Card(outRows.ToArray()));

        // ---- Mikrofon ----
        p.Children.Add(Section("Mikrofon"));
        var micRows = new List<UIElement>
        {
            Row("Mikrofon-Pegel", VolumeEngine.MicName(), LiveSlider(VolumeEngine.GetMic(), VolumeEngine.SetMic), "")
        };
        foreach (var b in VolumeEngine.GetMicBoost())
        {
            if (b.MaxDb - b.MinDb < 0.5f) continue;
            string name = b.Name;
            var sl = new Slider { Minimum = b.MinDb, Maximum = b.MaxDb, Value = Math.Clamp(b.Db, b.MinDb, b.MaxDb), Width = 220 };
            var lbl = new TextBlock { Text = $"{b.Db:+0;-0;0} dB", Width = 58, TextAlignment = TextAlignment.Right, Foreground = Subtle, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            sl.ValueChanged += (_, e) => { lbl.Text = $"{e.NewValue:+0;-0;0} dB"; VolumeEngine.SetMicBoost(name, (float)e.NewValue); };
            micRows.Add(Row(name, $"Verstärkung {b.MinDb:0} bis {b.MaxDb:+0} dB", new StackPanel { Orientation = Orientation.Horizontal, Children = { sl, lbl } }));
        }
        micRows.Add(Row("", "Volle Verstärkung macht dich sehr laut – je nach Mikrofon rauscht es dann etwas mehr.", Buttons(
            Btn("Mikrofon auf Maximum", () => { VolumeEngine.MaxAllMics(boost: true); RefreshPage("volume"); }, accent: true))));
        p.Children.Add(Card(micRows.ToArray()));

        // ---- Automatik ----
        p.Children.Add(Section("Automatisch"));
        p.Children.Add(Card(
            Row("Ton immer auf Maximum halten", "Setzt Headset und jede App (z. B. Browser/YouTube) alle paar Sekunden wieder auf 100 % – auch nach Neustart.",
                Toggle(s.VolumeKeepMax, v => s.VolumeKeepMax = v), ""),
            Row("Mikrofon immer auf Maximum halten", "Falls Discord, Spiele oder Windows den Pegel wieder herunterregeln.",
                Toggle(s.VolumeKeepMicMax, v => s.VolumeKeepMicMax = v), null),
            Row("Dabei auch Mikrofon-Verstärkung maximal", null,
                Toggle(s.VolumeKeepMicBoost, v => s.VolumeKeepMicBoost = v), null),
            Row("Bei Anrufen nichts leiser machen", "Windows senkt sonst andere Töne um 80 %, sobald Discord & Co. ein Gespräch erkennen.",
                LiveToggle(VolumeEngine.DuckingOff, v => VolumeEngine.DuckingOff = v), null)));

        p.Children.Add(Card(
            Row("Windows-Sound-Verbesserungen", "Optional für noch gleichmäßigere Lautstärke: Gerät → Eigenschaften → Verbesserungen → „Lautstärkeausgleich“.",
                Btn("Windows-Sound öffnen", () =>
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mmsys.cpl") { UseShellExecute = true })?.Dispose(); }
                    catch (Exception ex) { Config.Log(ex); }
                }), "")));
        return p;
    }

    /// <summary>Systemweiter Sound-Ultimate-Booster (0 % – 600 % zusätzlich zur Windows-Lautstärke, inkl. Bass-Boost).</summary>
    FrameworkElement BoostCard()
    {
        var s = Config.Current;
        var wrap = new StackPanel();
        wrap.Children.Add(Section("System-Audio-Booster (0 % – 600 %, Equalizer APO)"));

        if (VolumeEngine.ApoConfigDir() == null)
        {
            wrap.Children.Add(Card(
                Row("Equalizer APO fehlt", "Für echten System-Sound-Boost über 100 % (und unter 100 %) braucht Windows Equalizer APO: installieren, dein Ausgabegerät anhaken, PC neu starten.",
                    Btn("Download-Seite öffnen", () =>
                    {
                        try { Process.Start(new ProcessStartInfo("https://sourceforge.net/projects/equalizerapo/") { UseShellExecute = true })?.Dispose(); }
                        catch (Exception ex) { Config.Log(ex); }
                    }, accent: true), ""),
                Row("Schon installiert?", null, Btn("Erneut prüfen", () => RefreshPage("volume")))));
            return wrap;
        }

        var msg = new TextBlock { FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        debounce.Tick += (_, _) =>
        {
            debounce.Stop();
            msg.Text = VolumeEngine.ApplyBoost() ?? "";
        };
        wrap.Unloaded += (_, _) => debounce.Stop();

        static string PercentLabel(double pct)
        {
            if (pct <= 0.5) return "0 % (Stumm)";
            double db = VolumeEngine.PercentToDb(pct);
            if (Math.Abs(db) < 0.05) return "100 % (0 dB)";
            return $"{pct:0} % ({(db > 0 ? "+" : "")}{db:0.0} dB)";
        }

        var pctSlider = new Slider
        {
            Minimum = 0, Maximum = VolumeEngine.SoundBoostMaxPercent,
            Value = Math.Clamp(s.SoundBoostPercent, 0, VolumeEngine.SoundBoostMaxPercent),
            Width = 220, TickFrequency = 5, IsSnapToTickEnabled = true
        };
        var pctLbl = new TextBlock
        {
            Text = PercentLabel(pctSlider.Value), Width = 126, TextAlignment = TextAlignment.Right,
            Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center
        };
        pctSlider.ValueChanged += (_, e) =>
        {
            pctLbl.Text = PercentLabel(e.NewValue);
            s.SoundBoostPercent = e.NewValue;
            if (!s.SoundBoostEnabled && Math.Abs(e.NewValue - 100) > 1) s.SoundBoostEnabled = true;
            Changed();
            debounce.Stop();
            debounce.Start();
        };
        var pctBox = new StackPanel { Orientation = Orientation.Horizontal, Children = { pctSlider, pctLbl } };

        void SetPercent(double pct)
        {
            s.SoundBoostEnabled = true;
            s.SoundBoostPercent = pct;
            pctSlider.Value = pct;
            Changed();
            msg.Text = VolumeEngine.ApplyBoost() ?? "";
            if (pct > 0) VolumeEngine.PlayTestTone();
            RefreshPage("volume");
        }

        var presets = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
        foreach (var (label, pct) in new (string, double)[]
                 { ("0 %", 0), ("50 %", 50), ("100 %", 100), ("150 %", 150), ("200 %", 200), ("300 %", 300), ("450 %", 450), ("600 %", 600) })
        {
            bool active = s.SoundBoostEnabled && Math.Abs(s.SoundBoostPercent - pct) < 3;
            var b = Btn(label, () => SetPercent(pct), accent: active);
            b.Padding = new Thickness(11, 6, 11, 6);
            b.FontSize = 12;
            b.Margin = new Thickness(0, 0, 6, 6);
            presets.Children.Add(b);
        }
        var testBtn = Btn("Testton", VolumeEngine.PlayTestTone);
        testBtn.Padding = new Thickness(11, 6, 11, 6);
        testBtn.FontSize = 12;
        testBtn.Margin = new Thickness(0, 0, 0, 6);
        presets.Children.Add(testBtn);

        var bassSlider = new Slider { Minimum = 0, Maximum = 12, Value = Math.Clamp(s.SoundBassBoostDb, 0, 12), Width = 200, TickFrequency = 0.5, IsSnapToTickEnabled = true };
        var bassLbl = new TextBlock { Text = s.SoundBassBoostDb < 0.1 ? "Aus" : $"+{s.SoundBassBoostDb:0.0} dB", Width = 70, TextAlignment = TextAlignment.Right, Foreground = Subtle, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        bassSlider.ValueChanged += (_, e) =>
        {
            bassLbl.Text = e.NewValue < 0.1 ? "Aus" : $"+{e.NewValue:0.0} dB";
            s.SoundBassBoostDb = e.NewValue;
            if (!s.SoundBoostEnabled && e.NewValue > 0.1) s.SoundBoostEnabled = true;
            Changed();
            debounce.Stop();
            debounce.Start();
        };
        var bassBox = new StackPanel { Orientation = Orientation.Horizontal, Children = { bassSlider, bassLbl } };

        var micSlider = new Slider { Minimum = 0, Maximum = VolumeEngine.BoostMaxDb, Value = Math.Clamp(s.BoostMicDb, 0, VolumeEngine.BoostMaxDb), Width = 200, TickFrequency = 1, IsSnapToTickEnabled = true };
        var micLbl = new TextBlock { Text = s.BoostMicDb < 0.5 ? "0 dB" : $"+{s.BoostMicDb:0} dB", Width = 70, TextAlignment = TextAlignment.Right, Foreground = Subtle, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        micSlider.ValueChanged += (_, e) =>
        {
            micLbl.Text = e.NewValue < 0.5 ? "0 dB" : $"+{e.NewValue:0} dB";
            s.BoostMicDb = (float)e.NewValue;
            Changed();
            debounce.Stop();
            debounce.Start();
        };
        var micBox = new StackPanel { Orientation = Orientation.Horizontal, Children = { micSlider, micLbl } };

        var stage = VolumeEngine.DetectApoStage(NAudio.CoreAudioApi.DataFlow.Render);
        bool apoActive = stage != null;
        var statusBrush = new SolidColorBrush(apoActive ? Color.FromRgb(0x30, 0xD1, 0x58) : Color.FromRgb(0xFF, 0xB0, 0x20));
        var statusText = new TextBlock
        {
            Text = apoActive
                ? $"✓ Aktiv auf „{VolumeEngine.OutputName()}“ (Stage: {stage}) – wirkt sofort für alle Apps, Spiele & Browser"
                : $"⚠ Equalizer APO ist für „{VolumeEngine.OutputName()}“ noch nicht angehakt – rechts aktivieren & PC neu starten",
            FontSize = 12, Foreground = statusBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0)
        };

        var presetsRow = new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 8),
            Children =
            {
                new TextBlock { Text = "Schnellwahl", FontSize = 13, Foreground = Subtle, Margin = new Thickness(2, 0, 0, 8) },
                presets
            }
        };

        var rows = new List<UIElement>
        {
            Row("System-Audio-Booster aktivieren",
                "Systemweiter Lautstärke-Booster über Equalizer APO (0 % bis 600 % zusätzlich zur Windows-Lautstärke)",
                Toggle(s.SoundBoostEnabled, v => { s.SoundBoostEnabled = v; VolumeEngine.ApplyBoost(); RefreshPage("volume"); }), "\uE767", statusText),
            Row("Zusatz-Lautstärke (0 % – 600 %)", "100 % = Original · unter 100 % = leiser · über 100 % = Boost bis 600 % (+15,6 dB)", pctBox, ""),
            presetsRow,
            Row("Bass-Boost", "Tiefbass-Anhebung bei 90 Hz (0 bis +12 dB)", bassBox, "\uEC4F"),
            Row("YouTube / Stimmen-Klarheit", "Hebt Stimmen und Mitten zusätzlich an, damit leise Videos ähnlich laut klingen wie Spotify",
                Toggle(s.BoostLoudness, v => { s.BoostLoudness = v; if (v) s.SoundBoostEnabled = true; debounce.Stop(); debounce.Start(); }), ""),
            Row("Mikrofon-Booster", $"{VolumeEngine.MicName()} · andere hören dich lauter", micBox, ""),
        };

        if (!apoActive)
            rows.Insert(1, Row("Gerät für Booster aktivieren", "Öffnet den Equalizer-APO Device Selector – dort dein aktuelles Ausgabegerät anhaken.",
                Btn("Device Selector öffnen", VolumeEngine.OpenApoConfigurator, accent: true), ""));

        // Gleich beim Öffnen prüfen, ob FancyEngine die Datei schreiben darf
        var first = VolumeEngine.ApplyBoost();
        if (first != null && first.StartsWith("Kein Schreibzugriff"))
            rows.Insert(0, Row("Einmal freischalten", "FancyEngine darf die Booster-Einstellung noch nicht speichern. Windows fragt einmal nach Admin-Rechten.",
                Btn("Freischalten", () => { VolumeEngine.GrantApoAccess(); RefreshPage("volume"); }, accent: true), ""));
        else if (!string.IsNullOrEmpty(first))
        {
            msg.Text = first;
            rows.Add(Row("", null, null, content: msg));
        }

        wrap.Children.Add(Card(rows.ToArray()));
        return wrap;
    }

    /// <summary>Regler 0–100 %, der sofort die echte Lautstärke setzt (nicht in der Konfiguration).</summary>
    static FrameworkElement LiveSlider(float value, Action<float> set)
    {
        var s = new Slider { Minimum = 0, Maximum = 100, Value = Math.Round(Math.Clamp(value, 0, 1) * 100), Width = 220, TickFrequency = 1, IsSnapToTickEnabled = true };
        var lbl = new TextBlock { Text = $"{s.Value:0} %", Width = 58, TextAlignment = TextAlignment.Right, Foreground = Subtle, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        s.ValueChanged += (_, e) => { lbl.Text = $"{e.NewValue:0} %"; set((float)(e.NewValue / 100)); };
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { s, lbl } };
    }

    static CheckBox LiveToggle(bool value, Action<bool> set)
    {
        var c = new CheckBox { IsChecked = value, Margin = new Thickness(0) };
        c.Checked += (_, _) => set(true);
        c.Unchecked += (_, _) => set(false);
        return c;
    }
}
