using System;
using System.Collections.Generic;
using System.Linq;

namespace FancyEngine;

public enum StartAction { Standard, Performance, Picker, TaskManager, Update, Nothing }
public enum SoloTask { None, Picker, TaskManager, UpdateCheck }

/// <summary>Regeln für den Moduswechsel, ohne Windows – damit sie sich prüfen lassen.</summary>
public static class EngineModeRules
{
    public const string Standard = "standard";
    public const string Performance = "performance";

    /// <summary>Richtwerte, bis auf diesem PC gemessen wurde.</summary>
    public static int TypicalMb(string mode) => mode == Performance ? 200 : 900;

    public static StartAction Decide(string? mode, bool available, bool running, TimeSpan runningFor, IReadOnlyCollection<string> args)
    {
        if (!available || args.Contains("--preview")) return StartAction.Standard;
        if (args.Contains("--modes")) return running ? StartAction.Picker : StartAction.Standard;
        if (!string.Equals(mode, Performance, StringComparison.OrdinalIgnoreCase)) return StartAction.Standard;
        if (args.Contains("--taskmgr")) return StartAction.TaskManager;
        if (args.Contains("--update")) return StartAction.Update; // FancyEngine 2 hat ein neues Release gefunden
        if (!running) return StartAction.Performance;
        // Doppelter Autostart-Eintrag: beim Anmelden soll keine Auswahl aufgehen
        return runningFor < TimeSpan.FromSeconds(30) ? StartAction.Nothing : StartAction.Picker;
    }

    /// <summary>Warum der Wechsel zu FancyEngine 2 nicht geht; null = er geht. <paramref name="exitCode"/> null = keine Antwort.</summary>
    public static string? Blocker(bool available, int? exitCode) =>
        !available ? "FancyEngine V2 fehlt in dieser Installation. Eine Neuinstallation stellt sie wieder her."
        : exitCode is null ? "FancyEngine V2 antwortet nicht."
        : exitCode != 0 ? $"FancyEngine V2 startet auf diesem PC nicht (Code {exitCode})."
        : null;

    /// <summary>Speicherwert für die Anzeige und woher er stammt.</summary>
    public static (int Mb, string Source) Memory(string mode, string current, int liveMb, IReadOnlyDictionary<string, int>? saved)
    {
        if (mode == current && liveMb > 0) return (liveMb, "gerade gemessen");
        if (saved != null && saved.TryGetValue(mode, out int mb) && mb > 0) return (mb, "zuletzt gemessen");
        return (TypicalMb(mode), "typischer Wert");
    }

    public static string Difference(int selected, int other)
    {
        int d = other - selected;
        return Math.Abs(d) < 10 ? "etwa gleich viel" : d > 0 ? $"{d:N0} MB weniger" : $"{-d:N0} MB mehr";
    }
}
