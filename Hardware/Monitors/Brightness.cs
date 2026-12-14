using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace FancyEngine;

internal static class Brightness
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Physical
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name;
    }

    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint n, [Out] Physical[] items);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint n, [In] Physical[] items);
    [DllImport("dxva2.dll")] static extern bool GetMonitorBrightness(IntPtr handle, out uint min, out uint current, out uint max);
    [DllImport("dxva2.dll")] static extern bool SetMonitorBrightness(IntPtr handle, uint value);

    static readonly SemaphoreSlim io = new(1,1);
    internal static async Task<int?> Access(IntPtr window, int? percent = null)
    {
        var monitor = MonitorFromWindow(window, 2);
        await io.WaitAsync();
        try { return await Task.Run(() => AccessMonitor(monitor, percent)); }
        catch (Exception ex) { Config.Log(ex); return null; }
        finally { io.Release(); }
    }

    static int? AccessMonitor(IntPtr monitor, int? percent)
    {
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out var n) || n != 1) return null;
        var list = new Physical[n];
        if (!GetPhysicalMonitorsFromHMONITOR(monitor, n, list)) return null;
        try
        {
            var h = list[0].Handle;
            if (!GetMonitorBrightness(h, out var min, out var value, out var max) || max <= min) return null;
            if (!percent.HasValue) return (int)Math.Round((value - min) * 100.0 / (max - min));
            uint target = min + (uint)Math.Round((max - min) * Math.Clamp(percent.Value, 0, 100) / 100.0);
            return SetMonitorBrightness(h, target) ? percent : null;
        }
        finally { DestroyPhysicalMonitors(n, list); }
    }
}
