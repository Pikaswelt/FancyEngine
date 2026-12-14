using FancyEngine;
using System.Text.Json;

int count = 0;
void Check(bool ok, string description)
{
    if (!ok) throw new Exception(description);
    count++;
}

var options = new ProfileOptions();
var desktop = new ProfileContext("Code", false, -1, new TimeOnly(12, 0), "Lautsprecher");
string Select(ProfileContext context, string? manual = null) => ProfileRules.Select(options, manual, context);
Check(Select(desktop) == "", "Automatik standardmäßig deaktiviert");
options.Automatic = true;
Check(Select(desktop) == "work", "Editor aktiv");
Check(Select(desktop with { Foreground = "vlc" }) == "cinema", "Kino");
Check(Select(desktop with { Foreground = "vlcHelper" }) == "", "Nur vollständiger Prozessname");
Check(Select(desktop with { Battery = 29 }) == "eco", "Akku hat Vorrang");
Check(Select(desktop with { Battery = 30 }) == "work", "Schwellwert exklusiv");
Check(Select(desktop with { Battery = 255 }) == "work", "Unbekannter Akku");
Check(Select(desktop with { Battery = 20, Game = true }) == "game", "Regelpriorität");
Check(Select(desktop, "cinema") == "cinema", "Manueller Vorrang");
Check(Select(desktop, "") == "", "Manueller Standard");
Check(Select(desktop, "other") == "", "Unbekanntes Profil");
options.Rules.Insert(0, new() { Trigger = "time", Value = "22:00-07:00", Profile = "eco" });
Check(Select(desktop with { Time = new(22,0) }) == "eco", "Beginn");
Check(Select(desktop with { Time = new(1,30) }) == "eco", "Über Mitternacht");
Check(Select(desktop with { Time = new(7,0) }) == "work", "Ende");
options.Rules[0].Value = "22:00-";
Check(Select(desktop) == "work", "Ungültige Zeit");
options.Rules[0] = new() { Trigger = "audio", Value = "HEADSET", Profile = "game" };
Check(Select(desktop with { Audio = "USB Headset" }) == "game", "Headset verbunden");
options.Rules[0].Enabled = false;
Check(Select(desktop with { Audio = "USB Headset" }) == "work", "Deaktivierte Regel");
Check(ProfileRules.Names(" Discord.exe ;discord, Code.EXE").SequenceEqual(["Discord","Code"]), "Prozessliste");
options.Hidden.Add("stats");
options.Profiles["game"].Volume = 43;
var saved = JsonSerializer.Deserialize<ProfileOptions>(JsonSerializer.Serialize(options))!;
saved.Normalize();
Check(saved.Hidden.Contains("stats") && saved.Profiles["game"].Volume == 43, "Speicherung");
var legacy = JsonSerializer.Deserialize<ProfileOptions>("""{"Profiles":null,"Rules":[null,{"Profile":"junk"}]}""")!;
legacy.Normalize();
Check(legacy.Profiles.Count == 4 && legacy.Rules.Count == 0, "Fehlende Daten");
var index = new SearchIndex<string>(["My Code", "Decode", "Code", "Code Studio", "Über"], x => x);
Check(index.Find(" code ").SequenceEqual(["Code","Code Studio","My Code","Decode"]), "Ranking");
Check(index.Find("U\u0308ber").Single() == "Über", "Unicode");
Check(!index.Find(" ").Any() && !index.Find("unknown").Any(), "Leere Suche");
const string system = @"C:\Windows\System32";
Check(ShellActions.IsTaskManager("TASKMGR.EXE", system), "Kurzbefehl");
Check(ShellActions.IsTaskManager(@"C:\WINDOWS\system32\taskmgr.exe", system, "/7"), "Windows-Startmenülink mit /7");
Check(ShellActions.IsTaskManager("taskmgr.exe", system, "  /7  "), "Dock mit /7 und Leerzeichen");
Check(ShellActions.IsTaskManager(@"shell:AppsFolder\C:\Windows\System32\Taskmgr.exe", system), "AppsFolder mit Systempfad");
Check(!ShellActions.IsTaskManager(@"shell:AppsFolder\Vendor.Taskmgr", system), "Fremde App-ID");
Check(!ShellActions.IsTaskManager(@"C:\Tools\taskmgr.exe", system, "/7"), "Fremde EXE mit /7");
Check(!ShellActions.IsTaskManager("taskmgr.exe", system, "/7 /other"), "Andere Argumente erhalten");
Check(ShellActions.IsTaskManager(@"""C:\Windows\system32\taskmgr.exe""", system), "Systempfad");
Check(!ShellActions.IsTaskManager(@"C:\Tools\taskmgr.exe", system), "Andere EXE");
Check(!ShellActions.IsTaskManager("https://example.net/taskmgr.exe", system), "Webadresse");
Check(ShellActions.UseCustomTaskManager(true, false), "Aktiviert");
Check(!ShellActions.UseCustomTaskManager(false, false), "Deaktiviert");
Check(ShellActions.UseCustomTaskManager(false, true), "Vorschau");
// Statistik
var ledger = new UsageLedger();
var now = new DateTime(2026,12,14,0,0,10);
var today = DateOnly.FromDateTime(now);
ledger.Record(now, 30000, "game", 30000, true, false);
Check(ledger.Summary(today,1).Apps["game"] == 10000, "Mitternacht heute");
Check(ledger.Summary(today.AddDays(-1),1).Apps["game"] == 20000, "Mitternacht gestern");
Check(ledger.Summary(today,7).EngineMs == 30000 && ledger.IsGame("game"), "Woche und Spiel");
ledger.Record(now, 15000, "editor", 5000, false, false);
Check(ledger.Summary(today,1).Apps.Count == 1, "Leerlauf über Mitternacht");
ledger.Record(now, 15000, "browser", 3000, false, true);
Check(ledger.Summary(today,1).Apps["browser"] == 3000, "Rückkehr nach Leerlauf");
ledger.Record(now, 60000, null, 60000, false, false);
Check(ledger.Total.EngineMs == 120000 && ledger.Total.Apps.Values.Sum() == 38000, "Laufzeit getrennt");
Check(UsageLedger.ActiveMs(30000,310000,false) == 20000, "Laufende Leerlaufgrenze");
Check(UsageLedger.ActiveMs(30000,350000,true) == 0, "Leerlauf");
Check(UsageLedger.ActiveMs(30000,11000,true) == 11000, "Rückkehr");
Check(UsageLedger.ActiveMs(30000,40,false) == 30000, "Aktive App");
ledger.Categories["game"] = false;
var reload = JsonSerializer.Deserialize<UsageLedger>(JsonSerializer.Serialize(ledger))!;
Check(!reload.IsGame("game") && reload.Total.Apps["game"] == 30000, "Kategorie bleibt erhalten");
reload.Prune(today.AddDays(29));
Check(reload.Daily.Count == 1 && reload.Total.EngineMs == 120000, "30 Tage mit Gesamtsumme");
Check(UsageLedger.Duration(360360000) == "100 h 06 min", "Mehr als 24 Stunden");

// Store & Standard-Widgets
string[] expectedDefaults = ["dock", "system", "calendar", "label", "clock", "visualizer", "weather"];
Check(StoreCatalogRules.DefaultWidgetKeys.Count == 7 && expectedDefaults.All(StoreCatalogRules.IsDefaultWidget), "Genau 7 Standard-Widgets");
foreach (var opt in new[] { "media", "countdown", "discord" })
{
    Check(!StoreCatalogRules.IsDefaultWidget(opt), $"Optionales Widget {opt} nicht Standard");
    Check(StoreCatalogRules.IsStoreNativeWidget(opt), $"Optionales Widget {opt} ist Store-Nativ");
}
Check(StoreCatalogRules.IsValidStoreId("pomodoro") && StoreCatalogRules.IsValidStoreId("cyber-neon-studio"), "Gültige Store-IDs");
Check(!StoreCatalogRules.IsValidStoreId("../evil") && !StoreCatalogRules.IsValidStoreId("Bad_ID") && !StoreCatalogRules.IsValidStoreId("a"), "Ungültige Store-IDs ablehnen");
Check(StoreCatalogRules.IsSafeRelativePath("index.html") && StoreCatalogRules.IsSafeRelativePath("assets/bg.png"), "Sichere Pfade");
Check(!StoreCatalogRules.IsSafeRelativePath("../secret.txt") && !StoreCatalogRules.IsSafeRelativePath("run.exe") && !StoreCatalogRules.IsSafeRelativePath("hack.ps1") && !StoreCatalogRules.IsSafeRelativePath("/etc/passwd"), "Unsichere Pfade & Binaries ablehnen");
Check(StoreCatalogRules.VerifySha256("abc"u8.ToArray(), "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"), "SHA-256 gültig");
Check(!StoreCatalogRules.VerifySha256("abc"u8.ToArray(), "0000"), "SHA-256 ungültig");
Check(StoreCatalogRules.ResolveCoordinate(null, 0.5, 100, 1000) == 600, "Prozent-Koordinate");
Check(StoreCatalogRules.ResolveCoordinate(250, null, 100, 1000) == 250, "Absolute Koordinate");
Check(StoreCatalogRules.ResolveCoordinate(null, null, 100, 1000) == null, "Standard-Position");
var fallbackCat = StoreCatalogRules.BuiltinFallbackCatalog();
Check(fallbackCat.Widgets.Count == 3 && fallbackCat.Widgets.All(w => StoreCatalogRules.WidgetKeyFor(w) == w.NativeKey), "Fallback-Katalog");
var parsedCat = StoreCatalogRules.ParseCatalog("""{"schemaVersion":1,"widgets":[{"id":"demo-w","name":"Demo","kind":"web","entry":"index.html"}],"layouts":[{"id":"demo-l","name":"Demo Layout"}]}""");
Check(parsedCat != null && parsedCat.Widgets.Count == 1 && StoreCatalogRules.WidgetKeyFor(parsedCat.Widgets[0]) == "store:demo-w" && parsedCat.Layouts.Count == 1, "Katalog-Parser");

Console.WriteLine($"{count} Prüfungen erfolgreich.");
