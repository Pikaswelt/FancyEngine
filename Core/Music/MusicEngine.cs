using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Threading;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace FancyEngine;

/// <summary>
/// Musik für Desktop, Ladebildschirm, Sperrbildschirm und Startmodus-Auswahl – ein Titel zur Zeit.
/// Der UI-Thread sagt nur, was laufen soll (<see cref="Update"/>); öffnen, blenden und prüfen macht ein eigener
/// Thread, den es erst gibt, wenn jemand Musik eingeschaltet hat.
/// </summary>
internal static class MusicEngine
{
    /// <summary>Unveränderlicher Auftrag an den Musik-Thread.</summary>
    sealed record Want(MusicArea Area, string Source, SpotifyLink? Link, double Volume, bool Loop, string OtherAudio, bool Test, int Run);

    const int TickMs = 500, FadeInMs = 900, FadeOutMs = 450;

    static readonly AutoResetEvent Wake = new(false);
    static Thread? _thread;
    static volatile Want? _want;
    static volatile bool _quit, _suspended;
    static volatile string? _failed; // Quelle, die sich nicht abspielen ließ: dann behält das Video seinen Ton

    // Nur UI-Thread
    static MusicSlot? _test;
    static DispatcherTimer? _testEnd;
    static MusicArea _preview;
    static bool _away, _silencing;
    static int _run;

    public static string Status { get; private set; } = "";
    /// <summary>Kommt auf dem UI-Thread.</summary>
    public static event Action? StatusChanged;
    public static MusicSlot? Testing => _test;

    // =====================================================================
    //  UI-Thread
    // =====================================================================

    static MusicArea Area => _preview != MusicArea.None ? _preview : App.Current.CurrentMusicArea;

    static bool Playable(MusicSlot? slot) =>
        slot is { Enabled: true } && slot.Source.Trim() is { Length: > 0 } source && (SpotifyLink.Parse(source) != null || File.Exists(source));

    /// <summary>In diesem Bereich gibt die Musik den Ton an – ein Video dort bleibt stumm.</summary>
    public static bool Owns(MusicArea area)
    {
        var slot = Config.Current.Music.Slot(area);
        return Playable(slot) && _failed != slot!.Source.Trim();
    }

    /// <summary>Der Ton des Hintergrundvideos muss gerade der Musik weichen.</summary>
    public static bool SilencesWallpaper => _test != null || Owns(Area) || Area == MusicArea.Modes && App.Current.ModesPlaySound;

    /// <summary>Nach jedem Wechsel (Sperre, Intro, Startmodus, Einstellungen) aufrufen; kostet ohne Musik nichts.</summary>
    public static void Update()
    {
        if (_quit || Preview.Active) return;
        var options = Config.Current.Music;
        var area = Area;
        var slot = _test ?? options.Slot(area);
        Want? want = null;
        if (!_away && (_test != null ? _test.Source.Trim().Length > 0 : Playable(slot)))
            want = new Want(area, slot!.Source.Trim(), SpotifyLink.Parse(slot.Source), slot.Volume, slot.Loop, options.OtherAudio, _test != null, _run);

        if (want != null || _thread != null)
        {
            _want = want;
            EnsureThread();
            Wake.Set();
        }

        bool silencing = SilencesWallpaper;
        if (silencing == _silencing) return;
        _silencing = silencing;
        WallpaperEngine.UpdateAudio();
    }

    /// <summary>Hörprobe aus den Einstellungen: spielt sofort, auch wenn gerade anderer Ton läuft. Nochmal = Stopp.</summary>
    public static void ToggleTest(MusicSlot slot)
    {
        bool stop = _test == slot;
        StopTest(update: false);
        if (!stop)
        {
            _test = slot;
            _failed = null;
            _run++; // auch nach einem Fehler neu versuchen
            _testEnd ??= new DispatcherTimer();
            _testEnd.Interval = TimeSpan.FromSeconds(SpotifyLink.Parse(slot.Source) != null ? 40 : 20);
            _testEnd.Tick -= EndTest;
            _testEnd.Tick += EndTest;
            _testEnd.Start();
        }
        Update();
        StatusChanged?.Invoke();
    }

    static void EndTest(object? sender, EventArgs e) => StopTest();

    public static void StopTest(bool update = true)
    {
        if (_test == null) return;
        _testEnd?.Stop();
        _test = null;
        if (!update) return;
        Update();
        StatusChanged?.Invoke();
    }

    /// <summary>Andere Quelle eingestellt: Fehler von vorher gelten nicht mehr.</summary>
    public static void SourceChanged()
    {
        _failed = null;
        _run++;
    }

    /// <summary>Vorschau eines Bereichs (z. B. Sperrbildschirm), der gerade nicht wirklich aktiv ist.</summary>
    public static void SetPreview(MusicArea area)
    {
        _preview = area;
        Update();
    }

    static void EnsureThread()
    {
        if (_thread != null) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "FancyEngine Musik" };
        _thread.Start();
        SystemEvents.PowerModeChanged += OnPower;
        SystemEvents.SessionSwitch += OnSession;
    }

    static void OnPower(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) { _suspended = true; Wake.Set(); }
        // Erst nach "Nach dem Standby sperren" weiterspielen, sonst blitzt die Desktop-Musik kurz auf
        else if (e.Mode == PowerModes.Resume)
            App.Current?.Dispatcher.BeginInvoke(() => { _suspended = false; Wake.Set(); }, DispatcherPriority.Background);
    }

    // Windows-eigene Sperre oder Benutzerwechsel
    static void OnSession(object? sender, SessionSwitchEventArgs e)
    {
        bool? away = e.Reason switch
        {
            SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect => true,
            SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect => false,
            _ => null
        };
        if (away is { } value) App.Current?.Dispatcher.BeginInvoke(() => { _away = value; Update(); });
    }

    public static void Shutdown()
    {
        _quit = true;
        _testEnd?.Stop();
        if (_thread == null) return;
        SystemEvents.PowerModeChanged -= OnPower;
        SystemEvents.SessionSwitch -= OnSession;
        Wake.Set();
        _thread.Join(1500); // ausblenden bzw. Spotify anhalten
    }

    // =====================================================================
    //  Musik-Thread
    // =====================================================================

    static MMDeviceEnumerator? _devices;
    static FileMusic? _file;
    static string? _filePath;
    static readonly SpotifyMusic Spotify = new();
    static SpotifyLink? _spotifyLink;
    static readonly OtherAudioGate Gate = new();
    /// <summary>Wo eine Datei stehen geblieben ist, je Bereich.</summary>
    static readonly Dictionary<MusicArea, (string Source, TimeSpan At)> Resume = new();
    static Want? _last;
    static bool _done; // Titel zu Ende oder Fehler: bis zum nächsten Wechsel ist Ruhe

    static void Run()
    {
        while (!_quit)
        {
            try
            {
                Wake.WaitOne(_want != null && !_suspended && !_done || Spotify.NeedsTick ? TickMs : Timeout.Infinite);
                if (!_quit) Step(_suspended ? null : _want);
            }
            catch (Exception ex)
            {
                Config.Log(ex);
                CloseFile(0);
                Thread.Sleep(1000); // z. B. Audiogerät weg: nicht im Kreis drehen
            }
        }
        try { Step(null); } catch (Exception ex) { Config.Log(ex); }
        try { _devices?.Dispose(); } catch { }
    }

    static void Step(Want? want)
    {
        bool entered = want != null && (_last == null || want.Area != _last.Area || want.Test != _last.Test);
        if (entered || want != null && (want.Run != _last!.Run || want.Source != _last.Source || want.Loop && !_last.Loop))
        {
            _done = false;
            Gate.Reset();
        }

        // Was nicht mehr gewünscht ist, zuerst ausblenden – nie zwei Titel gleichzeitig
        if (_file != null && (want == null || want.Link != null || want.Source != _filePath)) CloseFile(want == null && _quit ? 200 : FadeOutMs);
        if (_spotifyLink != null && _spotifyLink != want?.Link)
        {
            Spotify.Stop();
            _spotifyLink = null;
        }
        // Intro, Sperre und Startmodus beginnen jedes Mal von vorn, der Desktop spielt dort weiter, wo er war
        if (entered && _file == null && (want!.Area != MusicArea.Desktop || want.Test)) Resume.Remove(want.Area);
        _last = want;

        if (want == null)
        {
            if (Spotify.NeedsTick) Spotify.Tick(false, false);
            Report("");
            return;
        }
        if (_done) return;

        if (want.Link != null) StepSpotify(want);
        else StepFile(want);
    }

    static void StepSpotify(Want want)
    {
        if (_spotifyLink == null)
        {
            _spotifyLink = want.Link;
            Spotify.Start(want.Link!);
        }
        using (var device = Device())
        {
            var action = Action(want, device, spotify: true);
            Spotify.Tick(action == MusicAction.Play, want.Loop);
            Report(action == MusicAction.Pause && !Spotify.Ours && !Spotify.Finished ? "Wartet, weil etwas anderes Ton abspielt." : Spotify.Status);
        }
        if (!Spotify.Finished) return;
        _done = true;
        if (Spotify.Error != null) Fail(want.Source);
    }

    static void StepFile(Want want)
    {
        using var device = Device();
        if (device == null)
        {
            CloseFile(0);
            Report("Kein Audiogerät gefunden.");
            return;
        }

        var action = Action(want, device, spotify: false);
        if (action == MusicAction.Pause)
        {
            CloseFile(FadeOutMs);
            Report("Wartet, weil etwas anderes Ton abspielt.");
            return;
        }

        if (_file is { Ended: true })
        {
            CloseFile(0, forget: true);
            _done = true;
            Report("Titel zu Ende.");
            return;
        }
        // Ausgabe weg oder Standardgerät gewechselt (Kopfhörer angesteckt): an derselben Stelle weiter
        if (_file != null && (_file.Stopped || _file.DeviceId != device.ID)) CloseFile(_file.Stopped ? 0 : 100);

        bool fresh = _file == null;
        if (_file == null)
        {
            if (!File.Exists(want.Source)) { _done = true; Fail(want.Source); Report("Datei nicht gefunden."); return; }
            Resume.TryGetValue(want.Area, out var at);
            try { _file = new FileMusic(want.Source, device, at.Source == want.Source ? at.At : TimeSpan.Zero, want.Loop); }
            catch (Exception ex)
            {
                Config.Log(ex);
                _done = true;
                Fail(want.Source);
                Report("Diese Datei lässt sich nicht abspielen.");
                return;
            }
            _filePath = want.Source;
        }
        _file.Set(MusicRules.Gain(want.Volume, action), want.Loop, fresh ? FadeInMs : 250);
        if (fresh) _file.Play();
        Report(action == MusicAction.Duck ? "Spielt leiser, weil etwas anderes Ton abspielt." : "Spielt.");
    }

    static void CloseFile(int fadeMs, bool forget = false)
    {
        if (_file == null) return;
        if (fadeMs > 0) _file.FadeOut(fadeMs);
        if (_last != null)
        {
            if (forget) Resume.Remove(_last.Area);
            else Resume[_last.Area] = (_filePath!, _file.Position);
        }
        if (_file.Error != null) Config.Log(_file.Error);
        _file.Dispose();
        _file = null;
        _filePath = null;
    }

    static MMDevice? Device()
    {
        _devices ??= new MMDeviceEnumerator();
        try { return _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); }
        catch (System.Runtime.InteropServices.COMException) { return null; }
    }

    static MusicAction Action(Want want, MMDevice? device, bool spotify)
    {
        if (want.Test || want.OtherAudio == "ignore") return MusicAction.Play;
        bool busy = want.Area == MusicArea.Desktop && DesktopLayer.FullscreenAppInFront() ||
                    device != null && WallpaperAudioDucking.ScanSessions(device, OwnPids());
        return MusicRules.Decide(want.OtherAudio, Gate.Report(busy, Environment.TickCount64), spotify);
    }

    static HashSet<uint> OwnPids()
    {
        var own = WallpaperAudioDucking.OwnPidsWithoutLaunchedApps();
        if (Spotify.Ours) own.UnionWith(SpotifyMusic.Pids());
        return own;
    }

    /// <summary>Lässt sich nicht abspielen: das Hintergrundvideo darf dann wieder Ton haben.</summary>
    static void Fail(string source)
    {
        _failed = source;
        App.Current?.Dispatcher.BeginInvoke(Update);
    }

    static void Report(string status)
    {
        if (Status == status) return;
        Status = status;
        if (!_quit) App.Current?.Dispatcher.BeginInvoke(() => StatusChanged?.Invoke());
    }
}
