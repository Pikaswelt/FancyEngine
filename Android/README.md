# FancyEngine für Android

FancyEngine ist ein Launcher für Smartphones und Tablets ab Android 8. Du kannst ihn zuerst wie eine normale App öffnen. Das Android-System verwaltet weiterhin Sperrbildschirm, Benachrichtigungen, zuletzt verwendete Apps und Navigation.

## Einrichtung

1. Installiere die [signierte Android-APK](https://github.com/Pikaswelt/FancyEngine/releases/tag/android-v0.1.0) und öffne FancyEngine. Falls du die frühere Debug-APK nutzt, musst du sie zuerst deinstallieren. Dabei gehen die lokalen Profile verloren.
2. Tippe links im Dock auf die vier Quadrate. Halte ein Symbol gedrückt und wähle **Ins Dock legen** oder bei vier belegten Plätzen **Im Dock ersetzen …**.
3. Tippe rechts im Dock auf die Regler. Oben im Kontrollzentrum wechselst du zwischen **Alltag**, **Arbeit** und **Gaming**. Jedes Profil speichert vier Dock-Plätze, einen Hintergrund und ein Android-Widget.
4. Im **Kontrollzentrum** kannst du ein Bild oder Widget auswählen, die Medienlautstärke regeln und Android-Einstellungen öffnen.
5. Über **Kontrollzentrum** und **Standard-Startbildschirm wählen** kannst du FancyEngine als Startbildschirm festlegen. Dort kannst du auch wieder zum bisherigen Launcher wechseln. Android bietet die Auswahl außerdem in den Einstellungen unter **Apps**, **Standard-Apps**, **Start-App** an. Die Bezeichnungen hängen vom Hersteller ab.

Die App speichert Einstellungen lokal. Für eigene Hintergrundbilder behält sie Leserechte am ausgewählten Dokument, solange ein Profil darauf verweist. Android kann zum Hinzufügen eines Widgets eine Bestätigung verlangen. Die App hat keine Internetberechtigung. Der App-Katalog zeigt die startbaren Apps des aktuellen Android-Benutzers.

## Bauen und prüfen

Du brauchst JDK 17, das Android SDK mit Plattform 35 und den Ordner `StarterWallpapers` neben `Android`. Öffne `Android` in Android Studio oder führe in diesem Verzeichnis folgende Befehle aus.

```sh
./gradlew :app:assembleDebug :app:testDebugUnitTest :app:lintDebug
adb install -r app/build/outputs/apk/debug/app-debug.apk
```

Der Debug-Build ist für lokale Tests signiert. Die Windows-Version lässt sich unabhängig bauen.
