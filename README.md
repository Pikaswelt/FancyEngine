# FancyEngine

Ein persönlicher Desktop für Windows. Wechsle zwischen Spielen und Arbeit, ordne deine Fenster an und sieh nach, wie viel Zeit du in deinen Apps verbringst.

![Alpenlicht mit Uhr, Datum und einem Dock vor einer Alpenstraße bei Sonnenuntergang](docs/images/alpenlicht.jpg)

*Designvorschau von Alpenlicht. Die Apps im Dock hängen von deinen angehefteten Programmen ab.*

## Dein erster Desktop

**Alpenlicht** zeigt beim ersten Start nur Uhr, Datum und Dock. Das mitgelieferte Alpenbild liegt auf der FancyEngine-Ebene. Dein Windows-Hintergrund bleibt erhalten. Bei einer vorhandenen Einrichtung bleiben deine gespeicherten Widgets und Positionen bestehen. Du findest das neue Layout unter **Vorlagen**. Das Alpenbild mit dem Porsche ist KI-generiert.

- **Offene Fenster** zeigt deine geöffneten Apps. Aktiviere ein Fenster oder platziere es links, rechts oder über die gesamte Arbeitsfläche eines Monitors.
- **Kontrollzentrum** öffnet sich mit `Strg+Alt+K`. Wechsle das Profil, regle die Lautstärke und steuere deine Musik.
- **Dock** öffnet über die Systemwerkzeuge die Suche, die Fensterübersicht, die Nutzungszeit und das Kontrollzentrum.

## Wie lange hast du gespielt?

![Nutzungszeit mit Wochenbalken, Spielzeit, Laufzeit und der Liste aktiver Apps](docs/images/nutzung.jpg)

*Designvorschau mit Beispieldaten. Die Erfassung beginnt beim ersten Start dieser Version.*

Unter **Nutzungszeit** kannst du zwischen heute, sieben Tagen, 30 Tagen und Gesamtwerten wechseln. Die Ansicht zeigt die aktive Zeit pro Programm, den Spielanteil und die Laufzeit von FancyEngine. Die Spielerkennung nutzt Vollbild als Hinweis. Bei einem Spiel im Fenster kannst du die Kategorie selbst ändern.

Die App-Zeit gilt nur für das Vordergrundfenster. Sie pausiert bei gesperrtem Bildschirm und nach fünf Minuten ohne erkannte Eingabe. Bei reiner Controller-Nutzung kann die Zeit deshalb zu niedrig ausfallen. FancyEngine zählt seine Laufzeit auch im Leerlauf, aber ohne Standby.

Die Statistik ist standardmäßig aktiv. FancyEngine verwendet Fensterwechsel und prüft alle 30 Sekunden den Leerlauf. Es speichert Prozessnamen, Kategorien und Zeitwerte in `usage.json` im Einstellungsordner. Fenstertitel und Dateipfade landen nicht in der Statistik. Die Tageswerte bleiben 30 Tage erhalten, die Gesamtsummen bis zum Löschen. Du kannst die Erfassung ausschalten und den Verlauf unter **Nutzungszeit** löschen.

## Desktop-Widgets

| Widget | Beschreibung |
|---|---|
| **Label** | Kleiner Schriftzug oben links (z. B. `KANSO / SAKURA NIGHT`) |
| **Uhr** | Wochentag, Uhrzeit und Datum |
| **Kalender** | Monatsübersicht, der heutige Tag in der Akzentfarbe |
| **Audio-Welle** | Reagiert live auf den Sound deines PCs (WASAPI-Loopback) |
| **Dock** | Deine Apps. Beim ersten Start werden die Taskleisten-Apps übernommen |
| **Desktop-Apps** | Einzelne Apps als Symbol-Widgets, statt der normalen Windows-Desktopsymbole |
| **Release-Countdown** | Countdown mit eigenem Wallpaper (z. B. Silver Palace): Tage, Stunden, Minuten, Sekunden |

### Fest im Desktop verankert (ab 0.3)

Auf Windows 11 24H2+ werden Widgets und Video-Hintergrund echte Kindfenster des Windows-Desktops (Progman) –
genau wie die Desktopsymbole. Kein Overlay, nie über anderen Fenstern, Win+D zeigt sie sofort.
Abschaltbar unter Einstellungen → Desktop → **Fest im Desktop verankern** (dann gilt der bisherige Modus).

### Startmenü & Benachrichtigungen (ab 0.3)

- **Startmenü im Vollbild**: Acryl-Glas über dem Desktop, angeheftete Apps, alle Apps als Kacheln, Suche mit Pfeiltasten,
  Schnellzugriff (Nicht stören, Anordnen, Hintergrund) und Mitteilungen.
- **Eigene Benachrichtigungen**: FancyEngine liest die Windows-Mitteilungen mit und zeigt sie als Glas-Banner oben rechts.
  Die Windows-Banner schaltest du selbst unter Einstellungen → System → Benachrichtigungen aus („Banner anzeigen“) –
  die Mitteilungszentrale bleibt an, damit FancyEngine sie sieht.

### Widgets anordnen

Jedes Widget lässt sich **ein- und ausschalten, verschieben, in der Größe ändern und transparenter machen**.
Dazu Einstellungen → **Widgets anordnen** (oder Tray-Menü). Dann gilt:

- **Ziehen** verschiebt das Widget.
- **Ecke ziehen** oder **Mausrad** ändert die Größe.

### Desktop-Apps

FancyEngine blendet die normalen Windows-Desktopsymbole aus. Das ist derselbe Schalter wie *Rechtsklick → Ansicht → Desktopsymbole anzeigen*; beim Beenden kommen sie wieder.
Unter Einstellungen → **Desktop-Apps** legst du nur die Apps auf den Desktop, die du willst:

- einzeln aus deinen bisherigen Desktopsymbolen,
- alle auf einmal,
- jede andere installierte App,
- oder eine beliebige Datei.

Jede App ist ein eigenes Widget, das du frei platzieren kannst.

### Lautstärke (ab 0.4)

Einstellungen → **Lautstärke**: Headset/Lautsprecher, jede App einzeln und das Mikrofon samt Mikrofon-Verstärkung (Boost).
- **Alles auf Maximum**: alle Ausgabegeräte, alle Apps und alle Mikrofone auf 100 %, Boost auf Maximum, Stummschaltung aus.
- **Automatisch**: Ton und/oder Mikrofon dauerhaft auf Maximum halten; Windows-Absenkung bei Anrufen abschalten.

## Außerdem

- **Einstellungen** mit Seitenleiste: Desktop, Dock, Aussehen (Akzentfarbe, Schrift), Sperrbildschirm, Start-Animation, System. Jede Änderung gilt sofort.
- **Start-Animation**: Eine Leuchtlinie wächst zur Welle, dein Name baut sich Buchstabe für Buchstabe auf. Optional läuft stattdessen ein eigenes Video – das wird außerhalb des Bildschirms geöffnet und erst gezeigt, wenn das erste Bild steht. Danach wird es wieder freigegeben. Ist ein Hintergrundbild gesetzt (bei Neuinstallationen immer), dient die Animation auch als Ladebildschirm: Sie bleibt mit Fortschrittsbalken stehen, bis der Desktop fertig ist.
- **Musik je Bereich**: Desktop, Ladebildschirm, Sperrbildschirm und Startmodus-Auswahl können je eine eigene Musikdatei (mp3, wav, m4a, flac …) oder einen Spotify-Link (Titel, Album, Playlist) abspielen, unabhängig von Bild oder Video. Spielt eine andere App Ton, pausiert die Musik oder wird leiser. Spotify-Links öffnet die installierte Spotify-App; FancyEngine lädt nichts herunter und braucht keine Zugangsdaten. Standardmäßig ist alles aus.
- **Sperrbildschirm mit PIN**: Uhr, weichgezeichneter Hintergrund und Ziffernblock. Gesperrt wird beim Start, nach Inaktivität und nach dem Standby.
- **Startmenü** mit Suche über alle Apps (`Strg+Alt+Leertaste`), optional auch über die Windows-Taste.

| Tastenkürzel | Aktion |
|---|---|
| `Strg+Alt+L` | Sperren |
| `Strg+Alt+Leertaste` | Startmenü |
| `Strg+Alt+K` | Kontrollzentrum, alternativ über das Tray-Menü |
| `Strg+Umschalt+Esc` | FancyEngine-Task-Manager bei aktiviertem Modul und Tastenkürzel |

## Profile und Kontrollzentrum

Unter **Einstellungen · Profile & Kontrolle** stehen Gaming, Arbeiten, Kino und Energie sparen zur Auswahl. Die Automatik ist beim ersten Start aus. Die erste passende Regel bestimmt das Profil. Du kannst Vollbildspiele, aktive Programme, den Akkustand ohne Netzstrom, Zeiträume über Mitternacht und verbundene Audioausgänge als Auslöser verwenden.

Ein manuell gewähltes Profil hat Vorrang. **Standard** setzt die Profileffekte aus. **Freigeben** gibt die Auswahl an die Automatik zurück. Beim Beenden verwirft FancyEngine die manuelle Auswahl. Profile und Regeln bleiben gespeichert.

- Hintergründe, Widgets, Dock, Fenstereffekte und Banner lassen sich pro Profil pausieren. Die Desktop-Symbole bleiben erreichbar.
- Die Audioausgabe betrifft die Multimedia-Rolle. Der Gerätewechsel ist von der Windows-Unterstützung abhängig. Manuell geänderte Lautstärken bleiben beim Wechsel erhalten.
- Fenster werden über Prozessnamen zugeordnet. Die ursprüngliche Position wird beim Verlassen des Profils für noch vorhandene, normal angezeigte Fenster wiederhergestellt. Gestartete Programme bleiben offen.
- Das Kontrollzentrum bietet verstellbare Kachelgrößen, Reihenfolge und Sichtbarkeit. Die Helligkeitssteuerung benötigt einen kompatiblen Monitor. Bei fehlender Unterstützung öffnet die Beschriftung die Anzeigeeinstellungen. WLAN, Bluetooth und Aufzeichnung öffnen ihre Windows-Einstellungen.
- Die Task-Manager-Auswahl gilt für die Aufrufe in FancyEngine. Unter **Einstellungen · Task-Manager** kannst du beide Fenster einzeln öffnen. Die systemweite Windows-Integration bleibt eine gesonderte Einstellung.

## Standard oder Performance (Beta, ab 0.6.34)

FancyEngine gibt es in zwei Modi. Die Auswahl erscheint einmal nach dem Update und danach jederzeit per Rechtsklick auf das Symbol neben der Uhr. Beide Modi nutzen dieselben Einstellungen.

| | Standard | Performance |
|---|---|---|
| Umfang | alles | Widgets, Dock, Desktop-Icons, Video- und Bild-Hintergrund, Startmodi mit Editor, Start-Intro |
| Einstellungen | vollständig | eigenes, kompaktes Fenster für alles, was dieser Modus kann |
| Taskleiste, Startmenü, RGB, Sperrbildschirm, Fenstereffekte, Benachrichtigungen | ja | nein |
| Discord- und Store-Widgets, Web-, Szenen- und YouTube-Hintergründe | ja | nein |
| Arbeitsspeicher (Beispiel, ein PC mit Video-Hintergrund) | rund 900 MB | rund 200 MB |

Performance ist ein eigenes, natives Programm (`Performance/FancyEngine2.exe`, nur x64). Von Hand gestartet wird immer `FancyEngine.exe`; sie reicht den Start weiter. Beim Anmelden startet Windows den Performance-Modus ab dem zweiten Mal direkt. Nach Updates sucht er selbst: 20 Sekunden nach dem Start und danach alle 2 Minuten. Startet Performance auf einem PC nicht, läuft FancyEngine im Standard-Modus weiter.

## Performance

- Startmenü und Suche teilen sich einen Index. Exakte Treffer, Präfixe und Wortanfänge haben Vorrang.
- PC- und Tastatur-RGB teilen für bis zu 32 ms das letzte verkleinerte Bildschirmbild. Deaktivierte RGB-Worker warten auf ein Signal.
- Die Taskleiste prüft den Rand je nach Mausbewegung und Randnähe alle 16 bis 100 ms. Benachrichtigungen nutzen Ereignisse mit einer regelmäßigen Kontrollabfrage und einem Fallback bei fehlender Unterstützung.
- Im Akkubetrieb oder bei reduzierten Effekten kann der Szenenrenderer die Auflösung je Achse auf 75 % und die Bildrate auf 30 FPS begrenzen. Bereits importierte Szenen benötigen dafür eine aktuelle Konvertierung.
- Automatische Updateprüfungen beginnen 20 Sekunden nach dem Start und wiederholen sich alle 2 Minuten.

## Bauen & Starten

FancyEngine verwendet C# und WPF unter Windows. Voraussetzung ist das [.NET 9 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet run -c Release
```

Als einzelne EXE veröffentlichen:

```bash
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:PublishReadyToRun=true -o publish
```

Startoptionen:

- `--no-boot`: Start ohne Animation.
- `--intro`: Spielt die Start-Animation in der bereits laufenden FancyEngine ab – ohne neue Instanz und ohne Wartezeit (z. B. als Verknüpfung auf dem Desktop).
- `--preview <ordner>`: Zeichnet Widgets, Einstellungsseiten und Start-Animation als PNG (zum Entwickeln).

## Sicherheit

Der Sperrbildschirm ist ein **Komfort-Schutz** und ersetzt nicht die Windows-Anmeldung, denn `Strg+Alt+Entf` lässt sich bewusst nicht blockieren.

**PIN vergessen?** `Strg+Alt+Entf` → Task-Manager → FancyEngine beenden und anschließend `%APPDATA%\FancyEngine\settings.json` löschen.

## Struktur

| Bereich | Aufgaben |
|---|---|
| `App.xaml.cs` | Start, Tray, Hotkeys und Lebenszyklus |
| `Core/` | Konfiguration, Ereignisse, Profile, Leistung und Animationen |
| `Shell/` | Startmenü, Suche, Kontrollzentrum, Taskleiste, Fenster, Task-Manager und Einstellungsseiten |
| `Desktop/` | Desktop-Ebene, Widgets, Designs und Wallpaper mit eigenem Szenenrenderer |
| `Hardware/` | Audio, RGB, Monitore und Helligkeit |
| `Extensions/` | Automatisierungsregeln, interne Shell-Aktionen und KI-Anbindung |

## Prüfungen

```bash
dotnet run --project tests/CoreChecks.csproj -c Release
node tests/SceneChecks.mjs
dotnet build FancyEngine.csproj -c Release -p:EnableWindowsTargeting=true
```

Auf Windows zusätzlich die Zeiterfassung beim Fensterwechsel und nach dem Entsperren prüfen. Danach das Öffnen, Minimieren und erneute Öffnen des Task-Managers prüfen. Beim Wechsel zwischen Profil und Standard die Fensterpositionen, die Audioausgabe und das Fortsetzen der Hintergründe kontrollieren. Für Leistungsvergleiche dieselbe Windows-Installation, Monitorbelegung und Szene verwenden.
