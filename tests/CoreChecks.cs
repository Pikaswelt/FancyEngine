using System.Runtime.InteropServices;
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
// Moduswahl
var minute = TimeSpan.FromMinutes(1);
StartAction Start(string? mode, bool running, TimeSpan since, params string[] args) => EngineModeRules.Decide(mode, true, running, since, args);
Check(Start(null, false, default) == StartAction.Standard && Start("standard", false, default) == StartAction.Standard, "Standard bleibt Standard");
Check(Start("performance", false, default) == StartAction.Performance, "Performance startet FancyEngine 2");
Check(EngineModeRules.Decide("performance", false, false, default, []) == StartAction.Standard, "Ohne FancyEngine 2 immer Standard");
Check(Start("performance", true, TimeSpan.FromSeconds(3)) == StartAction.Nothing, "Doppelter Autostart bleibt still");
Check(Start("performance", true, minute) == StartAction.Picker, "Erneutes Öffnen zeigt die Auswahl");
Check(Start("performance", true, minute, "--taskmgr") == StartAction.TaskManager, "Task-Manager ohne zweiten Desktop");
Check(Start("performance", true, minute, "--update") == StartAction.Update && Start("standard", false, default, "--update") == StartAction.Standard, "Update-Fenster nur aus dem Performance-Modus");
Check(Start("performance", true, minute, "--modes") == StartAction.Picker, "Vergleich aus dem Performance-Modus");
Check(EngineModeRules.Blocker(true, 0) == null, "Wechsel nur nach erfolgreicher Probe");
Check(EngineModeRules.Blocker(false, 0) != null && EngineModeRules.Blocker(true, 1) != null && EngineModeRules.Blocker(true, null) != null, "V2 fehlt, scheitert oder hängt: V1 bleibt");
Check(EngineModeRules.Memory("standard", "performance", 200, new Dictionary<string, int> { ["standard"] = 850 }) == (850, "zuletzt gemessen"), "Gemerkter Speicher");
Check(EngineModeRules.Memory("performance", "performance", 203, null) == (203, "gerade gemessen"), "Gemessener Speicher");
Check(EngineModeRules.Memory("performance", "standard", 900, null) == (200, "typischer Wert"), "Richtwert");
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

using (var data = new MemoryStream("abc"u8.ToArray()))
    Check(StoreCatalogRules.VerifySha256(data, "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD"), "SHA-256 aus Stream");

// Update-Prüfsumme
var hash = new string('a', 64);
string Release(string digest) => $$"""{"assets":[{"name":"Setup.exe","digest":"sha256:{{new string('b', 64)}}"},{"name":"FancyEngine-win-x64.zip","digest":{{digest}}}]}""";
Check(UpdateChecksum.FromRelease(Release($"\"sha256:{hash}\""), "FancyEngine-win-x64.zip") == hash, "Prüfsumme des richtigen Assets");
Check(UpdateChecksum.PackageName(Architecture.X64) == "FancyEngine-win-x64.zip" && UpdateChecksum.PackageName(Architecture.Arm64) == "FancyEngine-win-arm64.zip", "Paket passend zur Bauart");
Check(UpdateChecksum.IsForeignPackage("FancyEngine-win-arm64.zip", Architecture.X64) && !UpdateChecksum.IsForeignPackage("FancyEngine-win-x64.zip", Architecture.Arm64), "Kein ARM64-Paket auf x64");
Check(UpdateChecksum.FromRelease(Release("null"), "FancyEngine-win-x64.zip") == null, "Release ohne Prüfsumme");
Check(UpdateChecksum.FromRelease(Release($"\"sha512:{hash}\""), "FancyEngine-win-x64.zip") == null, "Fremdes Verfahren");
Check(UpdateChecksum.FromRelease("<html>", "x.zip") == null && UpdateChecksum.FromRelease("[]", "x.zip") == null, "Unerwartete API-Antwort");
Check(UpdateChecksum.FromFile($"{hash.ToUpper()}  FancyEngine-win-x64.zip\r\n", "FancyEngine-win-x64.zip") == hash, "sha256sum-Datei");
Check(UpdateChecksum.FromFile($"{hash} *FancyEngine-win-x64.zip", "FancyEngine-win-x64.zip") == hash && UpdateChecksum.FromFile(hash, "x.zip") == hash, "Binärmarke und nackter Hash");
Check(UpdateChecksum.FromFile($"{hash}  anderes.zip", "FancyEngine-win-x64.zip") == null && UpdateChecksum.FromFile("Not Found", "x.zip") == null, "Falsche Datei");

// Ladebalken
var load = new LoadProgress(4);
Check(load.Value == 0, "Ladebalken beginnt leer");
load.Step(); load.Step();
Check(load.Value == 0.5, "Halb geladen");
for (int i = 0; i < 9; i++) load.Step();
Check(load.Value == 0.95, "Erst voll, wenn wirklich fertig");
load.Complete();
Check(load.Value == 1, "Fertig geladen");
Check(LoadProgress.Glide(0.6, 0.4, 1) == 0.6 && LoadProgress.Glide(0, 1, 0.1) is > 0.3 and < 0.7 && LoadProgress.Glide(0, 1, 5) > 0.999, "Balken gleitet nur vorwärts");

// Hook-Kette
var chain = new HookChain<int>();
var calls = new List<string>();
var errors = 0;
bool First(int message, in int info) { calls.Add("a"); return false; }
bool Second(int message, in int info) { calls.Add("b"); return info == 7; }
bool Broken(int message, in int info) => throw new InvalidOperationException();
bool Send(int info) { calls.Clear(); return chain.Dispatch(1, info, _ => errors++); }
Check(chain.IsEmpty && !Send(7), "Leere Kette schluckt nichts");
chain.Add(First); chain.Add(Second); chain.Add(Second);
Check(!Send(1) && calls.SequenceEqual(["b", "a"]), "Zuletzt angemeldet kommt zuerst, doppelt zählt einmal");
Check(Send(7) && calls.SequenceEqual(["b"]), "Wer schluckt, beendet die Kette");
chain.Add(Broken);
Check(!Send(1) && errors == 1 && calls.Count == 2, "Fehler hält die Kette nicht auf");
chain.Remove(Broken); chain.Remove(Second);
Check(!Send(7) && calls.SequenceEqual(["a"]), "Abgemeldet");

// Musik
const string id = "6rqhFgbbKwnb9MLmUQDhG6";
Check(SpotifyLink.Parse($" https://open.spotify.com/intl-de/track/{id}?si=abc ")?.Uri == $"spotify:track:{id}", "Web-Link mit Sprache und Zusatz");
Check(SpotifyLink.Parse($"open.spotify.com/playlist/{id}")?.Kind == "playlist" && SpotifyLink.Parse($"spotify:album:{id}")?.Name == "Album", "Playlist und Album");
Check(SpotifyLink.Parse($"spotify:user:chris:playlist:{id}")?.Uri == $"spotify:playlist:{id}", "Alte Playlist-Adresse");
Check(new[] { "", null, "C:\\Musik\\a.mp3", $"https://evil.example/open.spotify.com/track/{id}", $"https://open.spotify.com/artist/{id}", "spotify:track:kurz", $"spotify:track:{id}x", $"spotify:track:{id} --flag", $"file:///spotify:track:{id}" }
    .All(t => SpotifyLink.Parse(t) == null), "Alles andere wird nicht geöffnet");
Check(SpotifyLink.LooksLike("https://spotify.link/abc") && !SpotifyLink.LooksLike("C:\\Spotify\\a.mp3"), "Kurzlink wird erkannt, aber nicht als Datei verwechselt");
Check(MusicRules.Area(true, true, true, true) == MusicArea.Lock && MusicRules.Area(false, true, true, true) == MusicArea.Boot &&
      MusicRules.Area(false, false, true, true) == MusicArea.Modes && MusicRules.Area(false, false, false, true) == MusicArea.Desktop &&
      MusicRules.Area(false, false, false, false) == MusicArea.None, "Was oben liegt, bestimmt die Musik");
Check(MusicRules.Decide("duck", true, false) == MusicAction.Duck && MusicRules.Decide("duck", true, true) == MusicAction.Pause &&
      MusicRules.Decide("pause", true, false) == MusicAction.Pause && MusicRules.Decide("ignore", true, true) == MusicAction.Play &&
      MusicRules.Decide("pause", false, false) == MusicAction.Play, "Umgang mit fremdem Ton");
Check(MusicRules.Gain(2, MusicAction.Play) == 1 && MusicRules.Gain(0.5, MusicAction.Play) == 0.25f && MusicRules.Gain(0.5, MusicAction.Duck) < 0.1f, "Lautstärke");
var gate = new OtherAudioGate();
Check(gate.Report(true, 0), "Läuft beim Start schon Ton, gleich warten");
Check(gate.Report(false, 100) && gate.Report(false, 2000) && !gate.Report(false, 2700), "Erst nach einer Pause weiterspielen");
Check(!gate.Report(true, 3000) && !gate.Report(false, 3400) && !gate.Report(true, 3500), "Kurzer Hinweiston zählt nicht");
Check(gate.Report(true, 4500), "Anhaltender Ton zählt");
var ramp = new GainRamp();
ramp.To(1, 4);
Check(ramp.Next() == 0.25f && !ramp.Settled, "Blende beginnt leise");
for (int i = 0; i < 3; i++) ramp.Next();
Check(ramp.Settled && ramp.Value == 1, "Blende kommt an");
ramp.To(0, 0);
Check(ramp.Settled && ramp.Value == 0, "Sofort stumm");
var music = JsonSerializer.Deserialize<MusicOptions>("""{"Boot":null,"Lock":{"Source":null,"Volume":9},"OtherAudio":"x"}""")!;
music.Normalize();
Check(music.Lock.Volume == 1 && music.OtherAudio == "pause" && new[] { MusicArea.Desktop, MusicArea.Boot, MusicArea.Lock, MusicArea.Modes }
    .All(a => music.Slot(a) is { Enabled: false, Source: "" }) && music.Slot(MusicArea.None) == null, "Kaputte Werte werden repariert, alles aus");

// Windows 11 meldet das Startmenü als „SearchHost“: der Auslöser entscheidet, nicht der Prozessname
ShellReaction Route(string process, ShellCause cause, bool keys = true, bool click = true, bool search = true) =>
    ShellRouting.Decide(process, cause, keys, click, search);
const string startHost = "StartMenuExperienceHost", searchHost = "SearchHost";
Check(Route(searchHost, ShellCause.NativeKey, keys: false, click: false) == ShellReaction.Ignore, "Neuinstallation: Windows-Taste öffnet nur das Windows-Startmenü");
Check(Route(searchHost, ShellCause.None, keys: false, click: false) == ShellReaction.Ignore, "Ohne Auslöser nie die Suche öffnen");
Check(Route(searchHost, ShellCause.StartHandled) == ShellReaction.Dismiss && Route(startHost, ShellCause.StartHandled) == ShellReaction.Dismiss, "Eigenes Startmenü ist schon offen");
Check(Route(searchHost, ShellCause.SearchHandled) == ShellReaction.Dismiss, "Eigene Suche ist schon offen");
Check(Route(searchHost, ShellCause.None) == ShellReaction.OpenStart && Route(startHost, ShellCause.None) == ShellReaction.OpenStart, "Windows-Taste im Admin-Fenster");
Check(Route(searchHost, ShellCause.NativeKey) == ShellReaction.Ignore, "Win-Kombinationen bleiben bei Windows");
Check(Route(searchHost, ShellCause.SearchClick) == ShellReaction.OpenSearch && Route(searchHost, ShellCause.SearchClick, search: false) == ShellReaction.Ignore, "Klick ins Suchfeld");
Check(Route(searchHost, ShellCause.StartClick, click: false) == ShellReaction.Ignore && Route(searchHost, ShellCause.StartClick) == ShellReaction.OpenStart, "Klick auf Start");
Check(Route(searchHost, ShellCause.TaskbarClick) == ShellReaction.Rescan && Route(startHost, ShellCause.TaskbarClick) == ShellReaction.OpenStart, "Verschobene Taskleiste");
Check(Route("explorer", ShellCause.StartHandled) == ShellReaction.Ignore, "Andere Programme");

// Startbildschirm: alte Layouts behalten ihre Positionen im neuen Grundriss
var oldModes = JsonSerializer.Deserialize<StartModeOptions>("""{"Layout":{"greeting":{"X":100,"Y":50},"skip":{"X":0,"Y":0,"Opacity":0.5},"card-b":{"X":10,"Y":0}},"Modes":[{"LayerId":"a"},{"LayerId":"b"},{"LayerId":"b","Image":null}]}""")!;
oldModes.Normalize();
var greeting = oldModes.Layout["greeting"];
Check(ModeGrid.Base["greeting"].X + greeting.X == 156 && ModeGrid.Base["greeting"].Y + greeting.Y == 188, "Verschobenes bleibt stehen");
Check(oldModes.Layout["skip"] is { X: 0, Y: 0 }, "Unverschobenes folgt dem neuen Grundriss");
Check(ModeGrid.Card(1).X + oldModes.Layout["card-b"].X == 44 + 510 + 10, "Karten ebenso");
Check(oldModes.Modes[2].LayerId != "b" && oldModes.Modes[2].Image == "", "Doppelte Kennungen und fehlende Bilder");
oldModes = JsonSerializer.Deserialize<StartModeOptions>(JsonSerializer.Serialize(oldModes))!;
double before = oldModes.Layout["greeting"].X;
oldModes.Normalize();
Check(oldModes.Layout["greeting"].X == before, "Nur einmal umrechnen");
var midModes = new StartModeOptions { LayoutVersion = 2, Layout = new() { ["go"] = new() { X = -100, Y = 5 } } };
midModes.Normalize();
Check(ModeGrid.Base["go"].X + midModes.Layout["go"].X == 1216 && ModeGrid.Base["go"].Y + midModes.Layout["go"].Y == 807, "Auch Layouts aus 0.6.32 bleiben stehen");
Check(oldModes is { Sound: true, Volume: 0.6 }, "Hintergrundvideos haben auch nach dem Update Ton");
oldModes.Volume = 7;
oldModes.Normalize();
Check(oldModes.Volume == 1, "Lautstärke bleibt im Rahmen");
Check(ModeMotion.Resolve(null, "up") == "up" && ModeMotion.Resolve("float", "up") == "float" && ModeMotion.Resolve("junk", "junk") == "none", "Animation: eigene vor allgemeiner");

Console.WriteLine($"{count} Prüfungen erfolgreich.");
