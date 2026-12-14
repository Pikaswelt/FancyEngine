using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace FancyEngine;

/// <summary>Abfrage nur bei geöffnetem Kontrollzentrum. GPU = Auslastung der aktivsten Engine.</summary>
internal sealed class SystemSample : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Memory
    {
        public uint Size, Load;
        public ulong Total, Available, Page, AvailablePage, Virtual, AvailableVirtual, Extended;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct CounterItem { public IntPtr Name; public uint Status; public double Value; }

    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory memory);
    [DllImport("pdh.dll")] static extern uint PdhOpenQueryW(IntPtr source, UIntPtr data, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr query, string path, UIntPtr data, out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bytes, out uint count, IntPtr data);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);

    IntPtr query, gpu;
    long total, idle;
    bool started;

    internal string Read()
    {
        string cpu = "–", ram = "–", video = "–";
        if (GetSystemTimes(out var i, out var kernel, out var user))
        {
            long all = kernel + user;
            if (total > 0 && all > total) cpu = Math.Clamp(100.0 - 100.0 * (i - idle) / (all - total), 0, 100).ToString("0") + " %";
            total = all;
            idle = i;
        }
        var mem = new Memory { Size = (uint)Marshal.SizeOf<Memory>() };
        if (GlobalMemoryStatusEx(ref mem)) ram = mem.Load + " %";
        if (ReadGpu() is double load) video = $"{load:0} %";
        return $"CPU   {cpu}       GPU   {video}       RAM   {ram}";
    }

    internal double? ReadGpu()
    {
        try
        {
            if (!started)
            {
                started = true;
                if (PdhOpenQueryW(IntPtr.Zero, 0, out query) == 0)
                    PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", 0, out gpu);
            }
            return Gpu();
        }
        catch (Exception ex) { Config.Log(ex); Dispose(); return null; }
    }

    double? Gpu()
    {
        if (gpu == IntPtr.Zero || PdhCollectQueryData(query) != 0) return null;
        uint bytes = 0;
        PdhGetFormattedCounterArrayW(gpu, 0x200, ref bytes, out _, IntPtr.Zero);
        if (bytes is 0 or > 16777216) return null;
        var data = Marshal.AllocHGlobal((int)bytes);
        try
        {
            if (PdhGetFormattedCounterArrayW(gpu, 0x200, ref bytes, out var count, data) != 0) return null;
            var sums = new Dictionary<string, double>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<CounterItem>(data + i * Marshal.SizeOf<CounterItem>());
                if (item.Status > 1 || !double.IsFinite(item.Value)) continue;
                string name = Marshal.PtrToStringUni(item.Name) ?? "";
                int offset = name.IndexOf("luid_", StringComparison.Ordinal);
                if (offset >= 0) name = name[offset..];
                sums[name] = sums.GetValueOrDefault(name) + item.Value;
            }
            return sums.Count == 0 ? null : Math.Clamp(sums.Values.Max(), 0, 100);
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    public void Dispose()
    {
        if (query != IntPtr.Zero) PdhCloseQuery(query);
        gpu = query = IntPtr.Zero;
    }
}
