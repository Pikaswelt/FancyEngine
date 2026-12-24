using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FancyEngine;

public sealed class StartModeOptions
{
    public bool Enabled { get; set; }
    public string User { get; set; } = "";
    public string Subtitle { get; set; } = "Wie geht’s dir? Was steht heute an?";
    public Dictionary<string, ModeLayer> Layout { get; set; } = new();
    /// <summary>Grundriss, auf den sich die Verschiebungen in <see cref="Layout"/> beziehen (0 = bis 0.6.31, 2 = 0.6.32).</summary>
    public int LayoutVersion { get; set; }
    /// <summary>So erscheinen alle Objekte ohne eigene Animation, siehe <see cref="ModeMotion"/>.</summary>
    public string Entrance { get; set; } = "up";
    /// <summary>Hintergrund zoomt langsam hin und her.</summary>
    public bool HeroMotion { get; set; } = true;
    /// <summary>Hintergrundvideos spielen ihren Ton. Eigene Musik für die Startmodi geht vor.</summary>
    public bool Sound { get; set; } = true;
    /// <summary>0..1</summary>
    public double Volume { get; set; } = 0.6;
    public int Selected { get; set; }
    public List<StartMode> Modes { get; set; } = Defaults();

    static List<StartMode> Defaults() =>
    [
        new() { Name = "Vibe Coding" },
        new() { Name = "Gaming", Artwork = 1, Color = "#13091C", Accent = "#FF63BA" },
        new() { Name = "Fokus", Artwork = 2, Color = "#091716", Accent = "#83F7CF" }
    ];

    public void Normalize()
    {
        Layout ??= new();
        foreach (var key in Layout.Where(p => p.Value == null).Select(p => p.Key).ToArray()) Layout.Remove(key);
        Modes?.RemoveAll(m => m == null);
        if (Modes == null || Modes.Count == 0) Modes = Defaults();
        Selected = Math.Clamp(Selected, 0, Modes.Count - 1);
        var ids = new HashSet<string>();
        foreach (var m in Modes)
        {
            if (string.IsNullOrWhiteSpace(m.LayerId) || !ids.Add(m.LayerId)) ids.Add(m.LayerId = Guid.NewGuid().ToString("N"));
            m.Artwork = Math.Clamp(m.Artwork, 0, 3);
            m.Targets ??= [];
            m.Targets.RemoveAll(t => t == null);
            m.Image ??= "";
            m.CardImage ??= "";
        }
        if (!ModeMotion.All.Contains(Entrance)) Entrance = "up";
        Volume = double.IsFinite(Volume) ? Math.Clamp(Volume, 0, 1) : 0.6;
        if (LayoutVersion < 3) MoveToNewGrid(LayoutVersion < 2);
        LayoutVersion = 3;
    }

    /// <summary>Verschobene Objekte bleiben an ihrem Platz, obwohl der Grundriss aufgeräumt wurde.</summary>
    void MoveToNewGrid(bool first)
    {
        void Shift(string key, double oldX, double oldY, (double X, double Y) now)
        {
            if (!Layout.TryGetValue(key, out var layer) || layer.X == 0 && layer.Y == 0) return;
            layer.X += oldX - now.X;
            layer.Y += oldY - now.Y;
        }
        (string, double, double)[] old = first
            ? [("logo", 44, 28), ("brand", 119, 27), ("settings", 1328, 28), ("greeting", 56, 138), ("subtitle", 56, 236),
               ("enabled", 44, 817), ("skip", 1050, 804), ("go", 1281, 804), ("empty", 58, 380)]
            : [("logo", 64, 44), ("brand", 134, 51), ("settings", 1388, 44), ("greeting", 62, 232), ("subtitle", 66, 328),
               ("enabled", 66, 818), ("skip", 1136, 802), ("go", 1316, 802), ("empty", 66, 414)];
        foreach (var (key, x, y) in old) Shift(key, x, y, ModeGrid.Base[key]);
        for (int i = 0; i < Modes.Count; i++)
        {
            Shift("card-" + Modes[i].LayerId, first ? 44 + i % 3 * 510 : 64 + i % 3 * 497, first ? 551 : 588, ModeGrid.Card(i));
            int slot = 0;
            foreach (var t in Modes[i].Targets.Where(t => !string.IsNullOrWhiteSpace(t.Target)))
            {
                Shift("app-" + t.LayerId, first ? 58 + slot % 5 * 172 : 64 + slot % 8 * 140, first ? 376 : 444, ModeGrid.App(slot));
                slot++;
            }
        }
    }
}

/// <summary>Grundriss des Startbildschirms (1600 × 900).</summary>
public static class ModeGrid
{
    public const int Cards = 5, Apps = 12;
    public const double CardWidth = 196, CardHeight = 108, AppSize = 44;
    public static readonly IReadOnlyDictionary<string, (double X, double Y)> Base = new Dictionary<string, (double, double)>
    {
        ["background"] = (0, 0), ["logo"] = (64, 48), ["brand"] = (106, 49), ["sound"] = (1452, 42), ["settings"] = (1496, 42),
        ["greeting"] = (62, 566), ["subtitle"] = (64, 622), ["empty"] = (64, 682),
        ["enabled"] = (1341, 756), ["skip"] = (1296, 804), ["go"] = (1424, 804)
    };
    public static (double X, double Y) Card(int index) => (64 + index % Cards * (CardWidth + 14), 736);
    public static (double X, double Y) App(int slot) => (64 + slot % Apps * (AppSize + 8), 672);
}

/// <summary>Animationen der Objekte auf dem Startbildschirm.</summary>
public static class ModeMotion
{
    public const string None = "none";
    public static readonly string[] All = [None, "fade", "up", "side", "zoom", "float", "pulse"];
    public static string Label(string key) => key switch
    {
        "fade" => "Einblenden", "up" => "Hochgleiten", "side" => "Von links", "zoom" => "Zoom",
        "float" => "Schweben", "pulse" => "Pulsieren", _ => "Keine"
    };
    public static bool IsLoop(string key) => key is "float" or "pulse";
    /// <summary>Eigene Animation des Objekts, sonst die für alle.</summary>
    public static string Resolve(string? own, string all) => own != null && All.Contains(own) ? own : All.Contains(all) ? all : None;
}

public sealed class StartMode
{
    public string LayerId { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Neuer Modus";
    public int Artwork { get; set; }
    /// <summary>Eigenes Bild oder Video für den Hintergrund (und die Karte, solange sie kein eigenes hat).</summary>
    public string Image { get; set; } = "";
    /// <summary>Eigenes Bild oder Video nur für die Karte.</summary>
    public string CardImage { get; set; } = "";
    public string Color { get; set; } = "#080D1C";
    public string Accent { get; set; } = "#18EFF5";
    public List<ModeTarget> Targets { get; set; } = [];
}

public sealed class ModeTarget
{
    public string LayerId { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Target { get; set; } = "";
    public string Arguments { get; set; } = "";

    public (string File, string Args) Command()
    {
        var path = Environment.ExpandEnvironmentVariables(Target.Trim().Trim('"'));
        var args = Arguments?.Trim() ?? "";
        if (!File.Exists(path)) return (path, args);
        var file = $"\"{Path.GetFullPath(path)}\"";
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".ps1" => (Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), $"-NoProfile -File {file} {args}"),
            ".py" => ("python.exe", $"{file} {args}"),
            _ => (path, args)
        };
    }
}

public sealed class ModeLayer
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Scale { get; set; } = 1;
    public double Opacity { get; set; } = 1;
    public bool Hidden { get; set; }
    public string? Text { get; set; }
    public string? Color { get; set; }
    public string? Picture { get; set; }
    public int Z { get; set; }
    /// <summary>null = wie für alle eingestellt</summary>
    public string? Animation { get; set; }
    /// <summary>Nichts verändert – muss nicht gespeichert werden.</summary>
    internal bool IsDefault => X == 0 && Y == 0 && Scale == 1 && Opacity == 1 && !Hidden && Z == 0 &&
        Text == null && Color == null && Picture == null && Animation == null;
    public ModeLayer Copy() => (ModeLayer)MemberwiseClone();
}
