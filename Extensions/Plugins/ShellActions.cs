using System;

namespace FancyEngine;

/// <summary>Interne Aktionen der FancyEngine-Oberfläche. Keine Änderung an externen Programmstarts.</summary>
internal static class ShellActions
{
    internal static bool IsTaskManager(string target, string systemFolder)
    {
        string name = target.Trim().Trim('"');
        return name.Equals("taskmgr", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("taskmgr.exe", StringComparison.OrdinalIgnoreCase) ||
               name.Equals(systemFolder.TrimEnd('\\') + @"\taskmgr.exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool UseCustomTaskManager(bool enabled, bool preview) => enabled || preview;
}
