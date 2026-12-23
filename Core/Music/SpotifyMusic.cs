using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Foundation;
using Windows.Media;
using Windows.Media.Control;
using Media = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace FancyEngine;

/// <summary>
/// Lässt die installierte Spotify-App einen Link abspielen: geöffnet wird er über "spotify:", gesteuert über die
/// Windows-Mediensteuerung. Keine Anmeldung, keine Schlüssel, kein Zugriff auf die Musikdaten.
/// Was der Nutzer selbst in Spotify hört, bleibt unangetastet. Läuft nur auf dem Musik-Thread.
/// </summary>
internal sealed class SpotifyMusic
{
    enum Phase { Idle, Opening, Playing, Paused, Done }

    const int OpenTimeoutMs = 30_000; // Kaltstart von Spotify direkt nach der Anmeldung

    GlobalSystemMediaTransportControlsSessionManager? _manager;
    Phase _phase;
    SpotifyLink? _link;
    long _since;
    int _idleTicks;
    string? _title;
    MediaPlaybackAutoRepeatMode? _repeatBefore;
    bool _abandoned; // während des Öffnens abgebrochen: sobald Spotify doch loslegt, anhalten
    bool _wasVisible;
    IntPtr _foreground;

    /// <summary>Spotify läuft gerade in unserem Auftrag, sein Ton zählt also nicht als fremd.</summary>
    public bool Ours => _phase is Phase.Opening or Phase.Playing or Phase.Paused;
    /// <summary>Muss auch ohne Auftrag weiter beobachtet werden.</summary>
    public bool NeedsTick => _abandoned;
    public bool Finished => _phase == Phase.Done;
    public string? Error { get; private set; }
    public string Status { get; private set; } = "";

    public static bool Installed
    {
        get
        {
            try
            {
                using var key = Registry.ClassesRoot.OpenSubKey("spotify");
                return key?.GetValue("URL Protocol") != null;
            }
            catch { return false; }
        }
    }

    public static HashSet<uint> Pids()
    {
        var pids = new HashSet<uint>();
        foreach (var p in Process.GetProcessesByName("Spotify"))
            using (p) pids.Add((uint)p.Id);
        return pids;
    }

    public void Start(SpotifyLink link)
    {
        _abandoned = false;
        _link = link;
        _phase = Phase.Idle;
        _title = null;
        Error = null;
        Status = "";
    }

    public void Tick(bool play, bool loop)
    {
        var session = Session();
        var status = StatusOf(session);
        long now = Environment.TickCount64;

        if (_abandoned)
        {
            if (status == Media.Playing) { Pause(session); _abandoned = false; }
            else if (now - _since > OpenTimeoutMs) _abandoned = false;
            if (_link == null) return;
        }

        switch (_phase)
        {
            case Phase.Idle:
                if (!play) return;
                if (status == Media.Playing) { Status = "Spotify spielt schon etwas anderes – das bleibt so."; return; }
                if (!Installed) { Fail("Spotify ist nicht installiert. Für Spotify-Links wird die Spotify-App gebraucht."); return; }
                Open(now);
                return;

            case Phase.Opening:
                if (status == Media.Playing)
                {
                    _phase = Phase.Playing;
                    _since = now;
                    _idleTicks = 0;
                    Status = "Spotify spielt.";
                    if (loop) SetRepeat(session!);
                    TidyWindow();
                    if (!play) { Pause(session); _phase = Phase.Paused; }
                }
                else if (now - _since > OpenTimeoutMs)
                    Fail("Spotify hat den Link geöffnet, aber nicht abgespielt. Bist du in Spotify angemeldet? Bei Playlists und Alben hilft es oft, sie dort einmal selbst zu starten.");
                return;

            case Phase.Playing:
                if (session == null) { Finish("Spotify wurde geschlossen."); return; }
                if (!play) { Pause(session); _phase = Phase.Paused; Status = "Angehalten, weil etwas anderes Ton abspielt."; return; }
                // Beim Titelwechsel meldet Spotify kurz "angehalten" – erst zweimal hintereinander zählt
                _idleTicks = status == Media.Playing ? 0 : _idleTicks + 1;
                if (_idleTicks >= 3) { Finish("In Spotify angehalten."); return; }
                if (!loop && _link!.Kind == "track" && now - _since > 2000)
                {
                    var title = Title(session);
                    if (string.IsNullOrEmpty(title)) return;
                    _title ??= title;
                    if (title != _title) { Pause(session); Finish("Titel zu Ende."); }
                }
                return;

            case Phase.Paused:
                if (session == null) { Finish("Spotify wurde geschlossen."); return; }
                if (status == Media.Playing) { if (now - _since > 1500) Finish("Spotify wird von dir gesteuert."); return; }
                if (!play) return;
                if (Wait(session.TryPlayAsync())) { _phase = Phase.Playing; _since = now; _idleTicks = 0; Status = "Spotify spielt."; }
                return;
        }
    }

    public void Stop()
    {
        if (_phase == Phase.Playing)
        {
            var session = Session();
            if (StatusOf(session) == Media.Playing) Pause(session);
        }
        else if (_phase == Phase.Opening) _abandoned = true;
        RestoreRepeat();
        _phase = Phase.Idle;
        _link = null;
        Status = "";
    }

    void Open(long now)
    {
        _wasVisible = Windows().Count > 0;
        _foreground = Native.GetForegroundWindow();
        _phase = Phase.Opening;
        _since = now;
        Status = "Spotify wird geöffnet …";
        try { Process.Start(new ProcessStartInfo(_link!.Uri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Config.Log(ex); Fail("Spotify ließ sich nicht öffnen."); }
    }

    void Fail(string message) { Error = message; Finish(message); }

    void Finish(string message)
    {
        RestoreRepeat();
        _phase = Phase.Done;
        Status = message;
    }

    void Pause(GlobalSystemMediaTransportControlsSession? session)
    {
        _since = Environment.TickCount64;
        if (session != null) Wait(session.TryPauseAsync());
    }

    // ---------- Wiederholen: Einstellung des Nutzers merken und zurückgeben ----------
    void SetRepeat(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var info = session.GetPlaybackInfo();
            var want = _link!.Kind == "track" ? MediaPlaybackAutoRepeatMode.Track : MediaPlaybackAutoRepeatMode.List;
            if (!info.Controls.IsRepeatEnabled || info.AutoRepeatMode is not { } before || before == want) return;
            if (Wait(session.TryChangeAutoRepeatModeAsync(want))) _repeatBefore ??= before;
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    void RestoreRepeat()
    {
        if (_repeatBefore is not { } before) return;
        _repeatBefore = null;
        if (Session() is { } session) Wait(session.TryChangeAutoRepeatModeAsync(before));
    }

    // ---------- Fenster: Spotify drängt sich beim Öffnen nach vorn ----------
    static List<IntPtr> Windows()
    {
        var pids = Pids();
        var found = new List<IntPtr>();
        if (pids.Count == 0) return found;
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
            Native.GetWindowThreadProcessId(h, out var pid);
            if (pids.Contains(pid)) found.Add(h);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    void TidyWindow()
    {
        try
        {
            var windows = Windows();
            bool inFront = windows.Contains(Native.GetForegroundWindow());
            if (!_wasVisible) foreach (var h in windows) Native.ShowWindow(h, 7 /* SW_SHOWMINNOACTIVE */);
            if (inFront && !windows.Contains(_foreground)) Native.BringToForeground(_foreground);
        }
        catch (Exception ex) { Config.Log(ex); }
    }

    // ---------- Mediensteuerung ----------
    GlobalSystemMediaTransportControlsSession? Session()
    {
        try
        {
            if (_manager == null)
            {
                var request = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask();
                if (!request.Wait(3000)) return null;
                _manager = request.Result;
            }
            return _manager.GetSessions().FirstOrDefault(s => s.SourceAppUserModelId.Contains("Spotify", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) { Config.Log(ex); _manager = null; return null; }
    }

    static Media? StatusOf(GlobalSystemMediaTransportControlsSession? session)
    {
        try { return session?.GetPlaybackInfo()?.PlaybackStatus; }
        catch { return null; }
    }

    static string? Title(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var t = session.TryGetMediaPropertiesAsync().AsTask();
            return t.Wait(1000) ? t.Result?.Title : null;
        }
        catch { return null; }
    }

    static bool Wait(IAsyncOperation<bool> operation)
    {
        try
        {
            var t = operation.AsTask();
            return t.Wait(2000) && t.Result;
        }
        catch (Exception ex) { Config.Log(ex); return false; }
    }
}
