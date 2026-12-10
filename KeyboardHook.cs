using System;
using System.Runtime.InteropServices;

namespace FancyEngine;

/// <summary>
/// Globaler Tastatur-Hook für Sperrbildschirm, Windows-Taste (beide / links / rechts)
/// UND eine frei konfigurierbare Extra-Menü-Taste (z. B. Kontextmenü-/Apps-Taste oder beliebige Taste/Kombi).
/// Kombinationen wie Win+E, Win+D, Win+R, Win+L oder Win+Shift+S bleiben zu 100 % erhalten.
/// </summary>
internal sealed class KeyboardHook : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    const uint LLKHF_INJECTED = 0x10, LLKHF_ALTDOWN = 0x20;
    const uint VK_TAB = 0x09, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_ESCAPE = 0x1B, VK_F4 = 0x73;
    const uint VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_APPS = 0x5D;
    const uint MASK_KEY = 0xE8; // unbelegte Taste – verhindert, dass das Windows-Startmenü aufgeht

    readonly Native.LowLevelKeyboardProc _proc;
    IntPtr _hook;
    bool _winDown, _otherWhileWin;
    uint _activeWinVk;
    bool _extraDown;
    bool _taskMgrDown;

    public bool BlockSystemKeys { get; set; }
    /// <summary>"off", "both", "left", "right"</summary>
    public string WinKeyMode { get; set; } = "off";
    public bool InterceptWinL { get; set; }
    public bool ExtraMenuKeyEnabled { get; set; }
    public uint ExtraMenuKeyVk { get; set; } = VK_APPS;
    public bool ExtraMenuKeyCtrl { get; set; }
    public bool ExtraMenuKeyAlt { get; set; }
    public bool ExtraMenuKeyShift { get; set; }
    /// <summary>Fängt Strg+Shift+Esc ab und öffnet den FancyEngine Task-Manager.</summary>
    public bool InterceptTaskManagerShortcut { get; set; }

    public event Action? WinKeyTapped;
    public event Action? TaskManagerRequested;
    public event Action? WinLTapped;

    public KeyboardHook() => _proc = Callback;

    public void Update()
    {
        bool winActive = !string.Equals(WinKeyMode, "off", StringComparison.OrdinalIgnoreCase);
        bool extraActive = ExtraMenuKeyEnabled && ExtraMenuKeyVk != 0;
        bool need = BlockSystemKeys || winActive || extraActive || InterceptTaskManagerShortcut || InterceptWinL;

        if (need && _hook == IntPtr.Zero)
        {
            _hook = Native.SetWindowsHookEx(WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero)
                Config.Log(new InvalidOperationException($"SetWindowsHookEx(WH_KEYBOARD_LL) fehlgeschlagen: {Marshal.GetLastWin32Error()}"));
        }
        else if (!need && _hook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        _winDown = false;
        _extraDown = false;
        _taskMgrDown = false;
    }

    IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && lParam != IntPtr.Zero)
        {
            try
            {
                var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
                int msg = unchecked((int)wParam.ToInt64());
                if ((k.flags & LLKHF_INJECTED) == 0 && Swallow(k, msg)) return new IntPtr(1);
            }
            catch (Exception ex) { Config.Log(ex); }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    static bool IsDown(uint vk) => (Native.GetAsyncKeyState((int)vk) & 0x8000) != 0;

    bool MatchesWinMode(uint vk) => WinKeyMode.ToLowerInvariant() switch
    {
        "both" => vk is VK_LWIN or VK_RWIN,
        "left" => vk == VK_LWIN,
        "right" => vk == VK_RWIN,
        _ => false
    };

    bool Swallow(in Native.KBDLLHOOKSTRUCT k, int msg)
    {
        bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
        bool up = msg is WM_KEYUP or WM_SYSKEYUP;
        bool isAnyWin = k.vkCode is VK_LWIN or VK_RWIN;

        if (BlockSystemKeys)
        {
            if (isAnyWin) return true;
            bool alt = (k.flags & LLKHF_ALTDOWN) != 0;
            if (alt && (k.vkCode is VK_TAB or VK_ESCAPE or VK_F4)) return true;
            return IsDown(VK_CONTROL) && k.vkCode == VK_ESCAPE;
        }

        // 0) Strg+Shift+Esc -> FancyEngine Task-Manager (nur wenn aktiviert)
        if (InterceptTaskManagerShortcut && k.vkCode == VK_ESCAPE)
        {
            bool ctrl = IsDown(VK_CONTROL);
            bool shift = IsDown(VK_SHIFT);
            bool alt = (k.flags & LLKHF_ALTDOWN) != 0 || IsDown(VK_MENU);
            if (down && ctrl && shift && !alt)
            {
                if (!_taskMgrDown)
                {
                    _taskMgrDown = true;
                    TaskManagerRequested?.Invoke();
                }
                return true;
            }
            if (up && _taskMgrDown)
            {
                _taskMgrDown = false;
                return true;
            }
        }

        // 0b) Win + L abfangen -> FancyEngine Video-Sperrbildschirm (wenn DisableLockWorkstation aktiv ist)
        if (InterceptWinL && k.vkCode == 0x4C /* VK_L */ && (_winDown || IsDown(VK_LWIN) || IsDown(VK_RWIN)))
        {
            if (down)
            {
                _otherWhileWin = true;
                WinLTapped?.Invoke();
            }
            return true;
        }

        // 1) Extra Menü-Taste / Custom Hotkey (z. B. Menü-Taste VK_APPS, Alt+Space, Strg+Space, F13 …)
        if (ExtraMenuKeyEnabled && ExtraMenuKeyVk != 0 && k.vkCode == ExtraMenuKeyVk)
        {
            bool ctrl = IsDown(VK_CONTROL);
            bool alt = (k.flags & LLKHF_ALTDOWN) != 0 || IsDown(VK_MENU);
            bool shift = IsDown(VK_SHIFT);
            bool modsMatch = ctrl == ExtraMenuKeyCtrl && alt == ExtraMenuKeyAlt && shift == ExtraMenuKeyShift;

            if (down && modsMatch)
            {
                if (!_extraDown)
                {
                    _extraDown = true;
                    WinKeyTapped?.Invoke();
                }
                return true; // schlucken, damit kein Windows-Kontextmenü/Systemmenü aufgeht
            }
            if (up && _extraDown)
            {
                _extraDown = false;
                return true;
            }
        }

        // 2) Windows-Taste abfangen (links, rechts oder beide – Win+X Kombis bleiben normal!)
        if (!string.Equals(WinKeyMode, "off", StringComparison.OrdinalIgnoreCase))
        {
            if (MatchesWinMode(k.vkCode))
            {
                if (down)
                {
                    if (!_winDown || _activeWinVk != k.vkCode) { _winDown = true; _otherWhileWin = false; _activeWinVk = k.vkCode; }
                    return false;
                }
                if (up)
                {
                    bool tap = _winDown && !_otherWhileWin && _activeWinVk == k.vkCode;
                    _winDown = false;
                    if (!tap) return false; // Win+E, Win+D, Win+R, Win+Shift+S bleiben normal
                    SendMaskedRelease(k.vkCode);
                    WinKeyTapped?.Invoke();
                    return true;
                }
            }
            else if (_winDown && down)
            {
                _otherWhileWin = true;
            }
        }
        else if (InterceptWinL && isAnyWin)
        {
            if (down) { _winDown = true; _otherWhileWin = false; _activeWinVk = k.vkCode; }
            else if (up) { _winDown = false; }
        }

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
