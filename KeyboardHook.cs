using System;
using System.Runtime.InteropServices;

namespace FancyEngine;

/// <summary>
/// Globaler Tastatur-Hook. Ist nur aktiv, solange er gebraucht wird
/// (Sperrbildschirm offen oder "Windows-Taste öffnet FancyEngine-Start" an).
/// </summary>
internal sealed class KeyboardHook : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
    const uint LLKHF_INJECTED = 0x10, LLKHF_ALTDOWN = 0x20;
    const uint VK_TAB = 0x09, VK_ESCAPE = 0x1B, VK_F4 = 0x73, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_CONTROL = 0x11;
    const uint MASK_KEY = 0xE8; // unbelegte Taste – verhindert, dass das Windows-Startmenü aufgeht

    readonly Native.LowLevelKeyboardProc _proc;
    IntPtr _hook;
    bool _winDown, _otherWhileWin;

    public bool BlockSystemKeys { get; set; }
    public bool WinOpensLauncher { get; set; }
    public event Action? WinKeyTapped;

    public KeyboardHook() => _proc = Callback;

    public void Update()
    {
        bool need = BlockSystemKeys || WinOpensLauncher;
        if (need && _hook == IntPtr.Zero)
            _hook = Native.SetWindowsHookEx(WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
        else if (!need && _hook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        _winDown = false;
    }

    IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            if ((k.flags & LLKHF_INJECTED) == 0 && Swallow(k, (int)wParam)) return new IntPtr(1);
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    bool Swallow(in Native.KBDLLHOOKSTRUCT k, int msg)
    {
        bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
        bool isWin = k.vkCode is VK_LWIN or VK_RWIN;

        if (BlockSystemKeys)
        {
            // Win, Alt+Tab, Alt+Esc, Alt+F4, Strg+Esc, Strg+Umschalt+Esc blockieren
            if (isWin) return true;
            bool alt = (k.flags & LLKHF_ALTDOWN) != 0;
            if (alt && (k.vkCode is VK_TAB or VK_ESCAPE or VK_F4)) return true;
            bool ctrl = (Native.GetAsyncKeyState((int)VK_CONTROL) & 0x8000) != 0;
            return ctrl && k.vkCode == VK_ESCAPE;
        }

        if (!WinOpensLauncher) return false;

        if (isWin)
        {
            if (down)
            {
                if (!_winDown) { _winDown = true; _otherWhileWin = false; }
                return false;
            }
            bool tap = _winDown && !_otherWhileWin;
            _winDown = false;
            if (!tap) return false; // Win+E, Win+D usw. bleiben normal
            SendMaskedRelease(k.vkCode);
            WinKeyTapped?.Invoke();
            return true;
        }

        if (_winDown && down) _otherWhileWin = true;
        return false;
    }

    static void SendMaskedRelease(uint winVk)
    {
        var inputs = new[] { Key(MASK_KEY, false), Key(MASK_KEY, true), Key(winVk, true, extended: true) };
        Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.INPUT>());
    }

    static Native.INPUT Key(uint vk, bool up, bool extended = false) => new()
    {
        type = 1,
        U = new Native.InputUnion
        {
            ki = new Native.KEYBDINPUT { wVk = (ushort)vk, dwFlags = (up ? 2u : 0u) | (extended ? 1u : 0u) }
        }
    };

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) Native.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }
}
