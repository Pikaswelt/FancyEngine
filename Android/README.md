# FancyEngine für Android

FancyEngine ist ein Launcher für Smartphones und Tablets ab Android 8. Du kannst ihn zuerst wie eine normale App öffnen. Das Android-System verwaltet weiterhin Sperrbildschirm, Benachrichtigungen, zuletzt verwendete Apps und Navigation.

## Einrichtung

1. Installiere die [signierte Android-APK](https://github.com/Pikaswelt/FancyEngine/releases?q=android-v) und öffne FancyEngine. Falls du die frühere Debug-APK nutzt, musst du sie zuerst deinstallieren. Dabei gehen die lokalen Profile verloren.
2. Tippe links im Dock auf die vier Quadrate. Halte ein Symbol gedrückt und wähle **Ins Dock legen** oder bei vier belegten Plätzen **Im Dock ersetzen …**.
3. Tippe rechts im Dock auf die Regler. Oben im Kontrollzentrum wechselst du zwischen **Alltag**, **Arbeit** und **Gaming**. Jedes Profil speichert vier Dock-Plätze, einen Hintergrund und ein Android-Widget.
4. Im **Kontrollzentrum** kannst du ein Bild, ein Video oder ein Widget auswählen, die Medienlautstärke regeln und Android-Einstellungen öffnen.
5. Über **Kontrollzentrum** und **Standard-Startbildschirm wählen** kannst du FancyEngine als Startbildschirm festlegen. Dort kannst du auch wieder zum bisherigen Launcher wechseln. Android bietet die Auswahl außerdem in den Einstellungen unter **Apps**, **Standard-Apps**, **Start-App** an. Die Bezeichnungen hängen vom Hersteller ab.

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
