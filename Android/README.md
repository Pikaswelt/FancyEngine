# FancyEngine für Android

FancyEngine ist ein Launcher für Smartphones und Tablets ab Android 8. Du kannst ihn zuerst wie eine normale App öffnen. Das Android-System verwaltet weiterhin Sperrbildschirm, Benachrichtigungen, zuletzt verwendete Apps und Navigation.

## Einrichtung

1. Installiere die [signierte Android-APK](https://github.com/Pikaswelt/FancyEngine/releases?q=android-v) und öffne FancyEngine. Falls du die frühere Debug-APK nutzt, musst du sie zuerst deinstallieren. Dabei gehen die lokalen Profile verloren.
2. Tippe links im Dock auf die vier Quadrate. Halte ein Symbol gedrückt und wähle **Auf Startbildschirm**. Die vier Plätze im Dock lassen sich unabhängig davon belegen.
3. Tippe rechts im Dock auf die Regler. Oben im Kontrollzentrum wechselst du zwischen **Alltag**, **Arbeit** und **Gaming**. Jedes Profil speichert vier Dock-Plätze, einen Hintergrund und die Reihenfolge deiner Apps und Widgets.
4. Im **Kontrollzentrum** kannst du ein Bild, ein Video oder ein Widget auswählen, die Medienlautstärke regeln und Android-Einstellungen öffnen.
5. Über **Kontrollzentrum** und **Als Standard-Launcher festlegen** kannst du FancyEngine als Startbildschirm festlegen. Dort kannst du auch wieder zum bisherigen Launcher wechseln. Android bietet die Auswahl außerdem in den Einstellungen unter **Apps**, **Standard-Apps**, **Start-App** an. Die Bezeichnungen hängen vom Hersteller ab.

## Widgets ab 0.2.0

Öffne im Kontrollzentrum **Widgets**. Jede Karte zeigt eine Vorschau, zum Hinzufügen tippst du sie an.

- **FancyEngine:** Uhr und Datum, Audiowelle, Mediensteuerung, Kalender, Countdown und Akku.
- **Apps:** Widgets deiner installierten Apps, nach App sortiert und mit Suche. Die Vorschau stammt von der jeweiligen App.
- **Eigene:** Widgets, die du selbst gestaltest.

Halte ein Element auf dem Startbildschirm gedrückt oder öffne **Anordnen**. Ziehe es an die gewünschte Stelle. Der Griff rechts ändert die Breite, der Griff unten die Höhe und der Punkt an der Ecke beides. Das gilt für FancyEngine-Widgets, eigene Widgets, Widgets anderer Apps und App-Symbole. Die Leiste unten bietet Hinzufügen, Bearbeiten, Deckkraft, Zurücksetzen, Entfernen und **Fertig**. Positionen und Größen gelten pro Profil und Bildschirmausrichtung. Bisherige Widgets bleiben beim Update erhalten.

### Eigene Widgets

Wähle unter **Eigene** den Punkt **Neues Widget erstellen** und beginne mit einer Vorlage oder eigenem Text. `{zeit}`, `{datum}`, `{tag}`, `{akku}` und `{profil}` zeigen aktuelle Werte. `{tage:24.12.2027}` zählt die Tage bis zu einem Datum. Du kannst Schriftgröße, Farben, Deckkraft, Ecken, Ausrichtung und ein Hintergrundbild einstellen. Beim Antippen öffnet das Widget auf Wunsch eine App oder eine Webseite.

## Gesten ab 0.2.0

Auf dem Startbildschirm öffnet Wischen nach oben alle Apps und Wischen nach unten die Benachrichtigungen. Seitliches Wischen wechselt das Profil, Doppeltippen öffnet das Kontrollzentrum. Unter **Kontrollzentrum**, **Gesten** kannst du jede Geste anders belegen.

Manche Hersteller schalten die Android-Gestensteuerung bei fremden Launchern ab. Dann kannst du dort **Zurück, Home und letzte Apps wischen** einschalten: vom linken oder rechten Rand für Zurück, von unten für Home, dabei kurz halten für die letzten Apps. Android verlangt dafür die Bedienungshilfe **FancyEngine Gesten**. Sie liest keine Bildschirminhalte. Auch Sperren, Schnelleinstellungen und letzte Apps als Geste brauchen sie. Ist der Schalter bei Android gesperrt, öffne die App-Info von FancyEngine und erlaube über die drei Punkte eingeschränkte Einstellungen.

## Audiowelle und Mediensteuerung

Tippe auf die Audiowelle, um zwischen fließenden Kurven und Zacken zu wechseln, die Ruhebewegung abzuschalten oder Empfindlichkeit und Punktzahl einzustellen. Die Ruhebewegung ist eine Animation wie auf dem PC. Für Musik nutzt die Welle die lokale Audioausgabe. Android verlangt dafür die Mikrofonberechtigung. FancyEngine speichert oder überträgt keine Audiodaten. Geschützte Inhalte und Wiedergabe auf anderen Geräten können ohne Signal bleiben.

Die Mediensteuerung mit Wiedergabetasten und Lautstärke ist ein separates Widget.

## Video als Hintergrund

Öffne im Kontrollzentrum **Hintergrund** und wähle **Video ohne Ton …**. Wähle eine lokale Videodatei, zum Beispiel eine MP4 mit H.264. FancyEngine füllt den Bildschirm ohne Verzerrung aus und schneidet dafür bei Bedarf die Ränder ab. Das Video läuft stumm in einer Schleife. Hinter der App-Liste und dem Kontrollzentrum pausiert es. Wenn eine andere App den Startbildschirm verdeckt, gibt FancyEngine den Decoder frei. Beim Zurückkehren startet das Video von vorn.

Die App speichert Einstellungen lokal. Für eigene Bilder und Videos behält sie Leserechte am ausgewählten Dokument, solange ein Profil darauf verweist. Android kann zum Hinzufügen eines Widgets eine Bestätigung verlangen. Der App-Katalog zeigt die startbaren Apps des aktuellen Android-Benutzers.

## Android-Updates ab 0.1.1

FancyEngine prüft beim Öffnen und während der Nutzung ungefähr alle zwölf Stunden die öffentlichen GitHub-Releases. Die App lädt neue stabile Android-Versionen automatisch herunter, auch über Mobilfunk. Sie prüft SHA-256, Paketnamen, Version und Signatur. Android fragt vor der Installation nach deiner Bestätigung. Erlaube bei Bedarf die Installation aus dieser Quelle. Im **Kontrollzentrum** kannst du die automatische Prüfung ausschalten oder **Jetzt nach Updates suchen** wählen.

Die GitHub-Version 0.1.0 enthält noch keinen Updater. Installiere die signierte Version 0.1.1 einmal manuell über die bestehende GitHub-Version. Für spätere Updates müssen Tag und Datei dem Muster `android-vX.Y.Z` und `FancyEngine-Android-X.Y.Z.apk` folgen. Erhöhe bei jedem Release auch den Android-Versionscode und verwende denselben Signaturschlüssel.

## Bauen und prüfen

Du brauchst JDK 17, das Android SDK mit Plattform 35 und den Ordner `StarterWallpapers` neben `Android`. Öffne `Android` in Android Studio oder führe in diesem Verzeichnis folgende Befehle aus.

```sh
./gradlew :app:assembleDebug :app:testDebugUnitTest :app:lintDebug
adb install -r app/build/outputs/apk/debug/app-debug.apk
```

Der Debug-Build ist für lokale Tests signiert. Die Windows-Version lässt sich unabhängig bauen.
