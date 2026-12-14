using System;

namespace FancyEngine;

/// <summary>Interne Aktionen der FancyEngine-Oberfläche. Keine Änderung an externen Programmstarts.</summary>
internal static class ShellActions
{
    internal static bool IsTaskManager(string target, string systemFolder, string? arguments = null)
    {
        // Die mitgelieferte Windows-Verknüpfung „Task Manager.lnk“ verwendet /7.
        // Andere Startparameter bleiben dem Originalprogramm vorbehalten.
        if (!string.IsNullOrWhiteSpace(arguments) && arguments.Trim() != "/7") return false;
        string name = target.Trim().Trim('"');
        const string prefix = @"shell:AppsFolder\";
        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            name = name[prefix.Length..];
        return name.Equals("taskmgr", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("taskmgr.exe", StringComparison.OrdinalIgnoreCase) ||
               name.Equals(systemFolder.TrimEnd('\\') + @"\taskmgr.exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool UseCustomTaskManager(bool enabled, bool preview) => enabled || preview;
}
