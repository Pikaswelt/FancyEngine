using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace FancyEngine;

public partial class SettingsWindow
{
    FrameworkElement WindowOverview()
    {
        var page = Page("Offene Fenster", "Wechsle direkt zu einer App oder ordne zwei Fenster nebeneinander an. Fenstertitel bleiben nur in dieser Ansicht.");
        var monitors = MonitorHelper.GetMonitors();
        var rows = new List<UIElement>();
        var status = UsageText("", 13);
        page.Children.Add(Buttons(Btn("Aktualisieren", () => RefreshPage("windows-live")),
            Btn("Kontrollzentrum", App.Current.ToggleControlCenter),
            Btn("Task-Manager", () => App.Current.OpenTaskManager())));
        page.Children.Add(status);
        var windows = new List<(IntPtr Handle, uint Pid, string Title)>();
        Native.EnumWindows((h, _) =>
        {
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (pid == Environment.ProcessId || !Native.IsWindowVisible(h) ||
                (Native.GetWindowLong(h, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0 ||
                Native.DwmGetWindowAttribute(h, 14, out var cloaked, 4) == 0 && cloaked != 0 ||
                DesktopLayer.ClassName(h) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            var text = new StringBuilder(240);
            if (Native.GetWindowText(h, text, text.Capacity) > 0) windows.Add((h, pid, text.ToString()));
            return true;
        }, IntPtr.Zero);
        page.Children.Add(Section($"{windows.Count} Fenster"));
        foreach (var (h, pid, title) in windows)
        {
            bool Exists()
            {
                Native.GetWindowThreadProcessId(h, out uint current);
                if (current == pid && Native.IsWindow(h)) return true;
                status.Text = "Das Fenster wurde geschlossen. Bitte aktualisieren.";
                return false;
            }
            void Place(MonitorInfo monitor, int side)
            {
                if (!Exists()) return;
                if (Native.IsIconic(h) || Native.IsZoomed(h)) Native.ShowWindow(h, Native.SW_RESTORE);
                var rect = monitor.WorkingArea;
                int width = side == 0 ? rect.Width : rect.Width / 2;
                int x = side == 1 ? rect.Right - width : rect.Left;
                bool ok = Native.SetWindowPos(h, IntPtr.Zero, x, rect.Top, width, rect.Height,
                    Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS);
                if (ok) Native.BringToForeground(h);
                else status.Text = "Das Fenster konnte nicht verschoben werden.";
            }
            var flyout = new ContextMenu();
            foreach (var monitor in monitors)
            {
                var group = new MenuItem { Header = monitor.ShortName };
                foreach (var (direction, label) in new[] { (-1, "Linke Hälfte"), (1, "Rechte Hälfte"), (0, "Arbeitsfläche ausfüllen") })
                {
                    var item = new MenuItem { Header = label };
                    item.Click += (_, _) => Place(monitor, direction);
                    group.Items.Add(item);
                }
                flyout.Items.Add(group);
            }
            var arrange = Btn("Anordnen ▾", () => flyout.IsOpen = true);
            arrange.ContextMenu = flyout;
            flyout.PlacementTarget = arrange;
            var caption = UsageText(title, 14);
            caption.ToolTip = title;
            rows.Add(Row("", Native.IsIconic(h) ? "Minimiert" : Native.IsZoomed(h) ? "Maximiert" : "Geöffnet",
                Buttons(arrange, Btn("Öffnen", () => { if (Exists()) Native.BringToForeground(h); })), null, caption));
        }
        if (rows.Count == 0) rows.Add(Row("Keine weiteren Fenster", "Geöffnete Apps erscheinen hier.", null));
        page.Children.Add(Card(rows.ToArray()));
        return page;
    }
}
