using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace FancyEngine;

/// <summary>
/// Ein gemeinsamer Low-Level-Hook für Maus und Tastatur auf einem eigenen Thread. Windows wartet bei jeder Mausbewegung
/// auf die Antwort des Hooks: auf dem UI-Thread ruckelte der Mauszeiger im ganzen System, sobald die Oberfläche beschäftigt war.
/// Die Empfänger laufen auf dem Hook-Thread und müssen schnell sein; Fenster fassen sie nur per Dispatcher an.
/// (Windows-Taste und Sperrbildschirm haben mit <see cref="KeyboardHook"/> einen eigenen Hook.)
/// </summary>
internal static class InputHooks
{
    const uint WM_APP_SYNC = 0x8001, WM_APP_REHOOK = 0x8002;

    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public Native.POINT pt; }

    [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PeekMessage(out MSG msg, IntPtr hWnd, uint min, uint max, uint remove);
    [DllImport("user32.dll", SetLastError = true)] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr wParam, IntPtr lParam);

    static readonly HookChain<Native.MSLLHOOKSTRUCT> Mouse = new();
    static readonly HookChain<Native.KBDLLHOOKSTRUCT> Keys = new();
    static readonly object Sync = new();

    // Müssen am Leben bleiben, solange Windows sie aufrufen kann
    static readonly Native.LowLevelMouseProc MouseProc = OnMouse;
    static readonly Native.LowLevelKeyboardProc KeyProc = OnKey;
    static IntPtr _mouseHook, _keyHook; // nur vom Hook-Thread benutzt
    static uint _threadId;

    public static void AddMouse(HookChain<Native.MSLLHOOKSTRUCT>.Handler handler) { Mouse.Add(handler); Notify(); }
    public static void RemoveMouse(HookChain<Native.MSLLHOOKSTRUCT>.Handler handler) { Mouse.Remove(handler); Notify(); }
    public static void AddKeys(HookChain<Native.KBDLLHOOKSTRUCT>.Handler handler) { Keys.Add(handler); Notify(); }
    public static void RemoveKeys(HookChain<Native.KBDLLHOOKSTRUCT>.Handler handler) { Keys.Remove(handler); Notify(); }

    static void Notify()
    {
        lock (Sync)
        {
            if (_threadId == 0)
            {
                if (Mouse.IsEmpty && Keys.IsEmpty) return;
                StartThread();
            }
            PostThreadMessage(_threadId, WM_APP_SYNC, IntPtr.Zero, IntPtr.Zero);
        }
    }

    static void StartThread()
    {
        using var ready = new ManualResetEventSlim(false);
        new Thread(() =>
        {
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // legt die Nachrichtenschlange an
            _threadId = Native.GetCurrentThreadId();
            ready.Set();
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.hwnd != IntPtr.Zero) continue;
                if (msg.message == WM_APP_REHOOK) { Unhook(ref _mouseHook); Unhook(ref _keyHook); }
                if (msg.message is WM_APP_SYNC or WM_APP_REHOOK) Update();
            }
        })
        { Name = "FancyEngine-InputHooks", IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
        ready.Wait();

        // Nach Entsperren oder Standby kann Windows Hooks still entfernt haben
        SystemEvents.SessionSwitch += (_, e) =>
        {
            if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect) Rehook();
        };
        SystemEvents.PowerModeChanged += (_, e) => { if (e.Mode == PowerModes.Resume) Rehook(); };
    }

    static void Rehook() => PostThreadMessage(_threadId, WM_APP_REHOOK, IntPtr.Zero, IntPtr.Zero);

    static void Update()
    {
        if (Mouse.IsEmpty) Unhook(ref _mouseHook);
        else if (_mouseHook == IntPtr.Zero)
            _mouseHook = Check(Native.SetWindowsHookEx(Native.WH_MOUSE_LL, MouseProc, Native.GetModuleHandle(null), 0), "Maus");

        if (Keys.IsEmpty) Unhook(ref _keyHook);
        else if (_keyHook == IntPtr.Zero)
            _keyHook = Check(Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, KeyProc, Native.GetModuleHandle(null), 0), "Tastatur");
    }

    static IntPtr Check(IntPtr hook, string kind)
    {
        if (hook == IntPtr.Zero)
            Config.Log(new InvalidOperationException($"{kind}-Hook fehlgeschlagen: {Marshal.GetLastWin32Error()}"));
        return hook;
    }

    static void Unhook(ref IntPtr hook)
    {
        if (hook != IntPtr.Zero) Native.UnhookWindowsHookEx(hook);
        hook = IntPtr.Zero;
    }

    static IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam) =>
        code >= 0 && Mouse.Dispatch((int)wParam, Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam), Config.Log)
            ? new IntPtr(1)
            : Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);

    static IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam) =>
        code >= 0 && Keys.Dispatch((int)wParam, Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam), Config.Log)
            ? new IntPtr(1)
            : Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
}
