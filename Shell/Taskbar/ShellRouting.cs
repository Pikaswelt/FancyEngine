using System;

namespace FancyEngine;

/// <summary>Was zuletzt passiert ist, bevor Windows sein Startmenü oder seine Suche nach vorn geholt hat.</summary>
internal enum ShellCause
{
    /// <summary>Nichts gesehen – z. B. Windows-Taste, während ein Admin-Fenster den Fokus hatte (dort sieht kein Hook die Tasten).</summary>
    None,
    /// <summary>FancyEngine hat bereits mit seinem Startmenü reagiert.</summary>
    StartHandled,
    /// <summary>FancyEngine hat bereits mit seiner Suche reagiert.</summary>
    SearchHandled,
    /// <summary>Windows-Taste oder Kombination, die absichtlich bei Windows bleibt.</summary>
    NativeKey,
    /// <summary>Klick auf das Start-Symbol.</summary>
    StartClick,
    /// <summary>Klick auf das Suchfeld.</summary>
    SearchClick,
    /// <summary>Klick auf die Taskleiste, aber die gemerkten Positionen passen nicht (mehr).</summary>
    TaskbarClick
}

internal enum ShellReaction { Ignore, Dismiss, OpenStart, OpenSearch, Rescan }

/// <summary>
/// Entscheidet, welches FancyEngine-Menü ein natives Windows-Menü ersetzt. Unter Windows 11 gehört das Startmenü im
/// Vordergrund zu „SearchHost“ – der Prozessname allein sagt also nicht, ob Start oder Suche gemeint war.
/// Es zählt, was der Benutzer unmittelbar davor getan hat.
/// </summary>
internal static class ShellRouting
{
    /// <summary>So lange gilt eine Eingabe als Auslöser. Auf langsamen PCs öffnet Windows sein Menü spürbar verspätet.</summary>
    public const int CauseMs = 1500;

    public static bool IsStartHost(string process) =>
        process.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase);

    public static bool IsSearchHost(string process) =>
        process.Equals("SearchHost", StringComparison.OrdinalIgnoreCase) ||
        process.Equals("SearchApp", StringComparison.OrdinalIgnoreCase) ||
        process.Equals("SearchUI", StringComparison.OrdinalIgnoreCase);

    /// <param name="wantKeys">Beide Windows-Tasten öffnen das FancyEngine-Startmenü.</param>
    /// <param name="wantStartClick">Das Start-Symbol öffnet das FancyEngine-Startmenü.</param>
    /// <param name="wantSearch">Die FancyEngine-Suche ist eingeschaltet.</param>
    public static ShellReaction Decide(string process, ShellCause cause, bool wantKeys, bool wantStartClick, bool wantSearch)
    {
        bool start = IsStartHost(process);
        if (!start && !IsSearchHost(process)) return ShellReaction.Ignore;
        return cause switch
        {
            ShellCause.StartHandled or ShellCause.SearchHandled => ShellReaction.Dismiss,
            ShellCause.NativeKey => ShellReaction.Ignore,
            ShellCause.StartClick => wantStartClick ? ShellReaction.OpenStart : ShellReaction.Ignore,
            ShellCause.SearchClick => wantSearch ? ShellReaction.OpenSearch : ShellReaction.Ignore,
            ShellCause.TaskbarClick when start => wantStartClick ? ShellReaction.OpenStart : ShellReaction.Ignore,
            ShellCause.TaskbarClick => wantStartClick || wantSearch ? ShellReaction.Rescan : ShellReaction.Ignore,
            _ => wantKeys ? ShellReaction.OpenStart : ShellReaction.Ignore
        };
    }
}
