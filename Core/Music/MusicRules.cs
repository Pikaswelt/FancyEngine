using System;
using System.Text.RegularExpressions;

namespace FancyEngine;

/// <summary>Wo gerade Musik laufen kann. Es ist immer genau ein Bereich aktiv.</summary>
public enum MusicArea { None, Desktop, Boot, Lock, Modes }

/// <summary>Musik für einen Bereich: eigene Datei oder Spotify-Link.</summary>
public sealed class MusicSlot
{
    public bool Enabled { get; set; }
    /// <summary>Pfad zu einer Musikdatei oder Spotify-Link (Titel, Album, Playlist).</summary>
    public string Source { get; set; } = "";
    /// <summary>0..1, gilt nur für Dateien – Spotify hat seinen eigenen Regler.</summary>
    public double Volume { get; set; } = 0.5;
    public bool Loop { get; set; } = true;
}

public sealed class MusicOptions
{
    public MusicSlot Desktop { get; set; } = new();
    public MusicSlot Boot { get; set; } = new();
    public MusicSlot Lock { get; set; } = new();
    public MusicSlot Modes { get; set; } = new();
    /// <summary>Wenn eine andere App Ton abspielt oder ein Spiel im Vollbild läuft: pause, duck (leiser) oder ignore.</summary>
    public string OtherAudio { get; set; } = "pause";

    public MusicSlot? Slot(MusicArea area) => area switch
    {
        MusicArea.Desktop => Desktop,
        MusicArea.Boot => Boot,
        MusicArea.Lock => Lock,
        MusicArea.Modes => Modes,
        _ => null
    };

    public void Normalize()
    {
        Desktop ??= new();
        Boot ??= new();
        Lock ??= new();
        Modes ??= new();
        foreach (var slot in new[] { Desktop, Boot, Lock, Modes })
        {
            slot.Source ??= "";
            slot.Volume = double.IsFinite(slot.Volume) ? Math.Clamp(slot.Volume, 0, 1) : 0.5;
        }
        if (OtherAudio is not ("pause" or "duck" or "ignore")) OtherAudio = "pause";
    }
}

/// <summary>Ein geprüfter Spotify-Link. Geöffnet wird nur die daraus gebaute Adresse, nie der eingegebene Text.</summary>
public sealed record SpotifyLink(string Kind, string Id)
{
    static readonly Regex Web = new(@"^(?:https?://)?(?:open|play)\.spotify\.com/(?:intl-[a-z-]+/)?(?:embed/)?(?:user/[^/?#]+/)?(track|album|playlist)/([A-Za-z0-9]{22})(?:[/?#].*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex App = new(@"^spotify:(?:user:[^:]+:)?(track|album|playlist):([A-Za-z0-9]{22})(?:[:?].*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public string Uri => $"spotify:{Kind}:{Id}";
    public string Name => Kind switch { "track" => "Titel", "album" => "Album", _ => "Playlist" };

    public static SpotifyLink? Parse(string? text)
    {
        var t = (text ?? "").Trim();
        var m = Web.Match(t);
        if (!m.Success) m = App.Match(t);
        return m.Success ? new(m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value) : null;
    }

    /// <summary>Sieht nach Spotify aus, auch wenn sich nichts Abspielbares daraus lesen lässt (Künstlerseite, Kurzlink …).</summary>
    public static bool LooksLike(string? text) =>
        text != null && (text.TrimStart().StartsWith("spotify:", StringComparison.OrdinalIgnoreCase) ||
                         text.Contains("spotify.com/", StringComparison.OrdinalIgnoreCase) ||
                         text.Contains("spotify.link/", StringComparison.OrdinalIgnoreCase));
}

public enum MusicAction { Play, Duck, Pause }

public static class MusicRules
{
    public const double DuckFactor = 0.2;

    /// <summary>Was oben liegt, bestimmt die Musik: Sperre vor Intro vor Startmodus vor Desktop.</summary>
    public static MusicArea Area(bool locked, bool booting, bool modesOpen, bool desktopReady) =>
        locked ? MusicArea.Lock
        : booting ? MusicArea.Boot
        : modesOpen ? MusicArea.Modes
        : desktopReady ? MusicArea.Desktop
        : MusicArea.None;

    /// <summary>Spotify lässt sich von außen nicht leiser stellen und wird darum in beiden Fällen angehalten.</summary>
    public static MusicAction Decide(string otherAudio, bool busy, bool spotify) =>
        !busy || otherAudio == "ignore" ? MusicAction.Play
        : otherAudio == "duck" && !spotify ? MusicAction.Duck
        : MusicAction.Pause;

    /// <summary>Regler zu Verstärkung: quadratisch, damit der leise Bereich fein einstellbar ist.</summary>
    public static float Gain(double volume, MusicAction action) =>
        (float)(Math.Clamp(volume, 0, 1) * Math.Clamp(volume, 0, 1) * (action == MusicAction.Duck ? DuckFactor : 1));
}

/// <summary>
/// Beruhigt die Erkennung von fremdem Ton: Ein kurzer Hinweiston hält die Musik nicht an,
/// und zwischen zwei Songs einer anderen App springt sie nicht gleich wieder an.
/// </summary>
public sealed class OtherAudioGate
{
    public const int OnAfterMs = 900, OffAfterMs = 2500;
    bool _known, _active;
    long _since = -1;

    public bool Report(bool busy, long now)
    {
        if (!_known) { _known = true; _active = busy; return _active; }
        if (busy == _active) { _since = -1; return _active; }
        if (_since < 0) _since = now;
        if (now - _since >= (busy ? OnAfterMs : OffAfterMs)) { _active = busy; _since = -1; }
        return _active;
    }

    public void Reset() { _known = _active = false; _since = -1; }
}

/// <summary>Weicher Lautstärkeverlauf, Bild für Bild (Audio-Frame) gerechnet.</summary>
public sealed class GainRamp
{
    float _value, _target, _step;

    public float Value => _value;
    public bool Settled => _value == _target;

    public void To(float target, int frames)
    {
        _target = target;
        if (frames <= 0) _value = target;
        _step = frames <= 0 ? 0 : Math.Abs(target - _value) / frames;
    }

    public float Next()
    {
        if (_value == _target) return _value;
        if (_step <= 0 || Math.Abs(_target - _value) <= _step) return _value = _target;
        return _value += _value < _target ? _step : -_step;
    }
}
