using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace FancyEngine;

/// <summary>
/// Globaler Tastatur-Hook für Sperrbildschirm, Windows-Taste (beide / links / rechts)
/// UND eine frei konfigurierbare Extra-Menü-Taste (z. B. Kontextmenü-/Apps-Taste oder beliebige Taste/Kombi).
/// Läuft auf einem eigenen, leichtgewichtigen Win32-Nachrichten-Thread (nicht auf dem WPF-UI-Thread),
/// sodass Windows den Low-Level-Hook niemals wegen kurzer UI-/Video-/GC-Spitzen stumm entfernt.
/// Kombinationen wie Win+E, Win+D, Win+R, Win+L oder Win+Shift+S bleiben zu 100 % erhalten.
/// </summary>
internal sealed class KeyboardHook : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    const uint WM_QUIT = 0x0012, WM_TIMER = 0x0113;
    /// <summary>Windows entfernt Hooks nach zu langsamen Antworten still und ohne Meldung – darum regelmäßig erneuern.</summary>
    const uint RENEW_MS = 15000;
    const uint WM_APP_REHOOK = 0x8001;
    const uint LLKHF_INJECTED = 0x10, LLKHF_ALTDOWN = 0x20;
    const uint VK_TAB = 0x09, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_ESCAPE = 0x1B, VK_F4 = 0x73;
    const uint VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_APPS = 0x5D;
    const uint MASK_KEY = 0xE8; // unbelegte Taste – verhindert, dass das Windows-Startmenü aufgeht

    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public Native.POINT pt; }

    [DllImport("user32.dll")] static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG lpMsg);
    [DllImport("user32.dll", SetLastError = true)] static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr id, uint ms, IntPtr proc);
    [DllImport("user32.dll")] static extern bool KillTimer(IntPtr hWnd, UIntPtr id);
    [DllImport("user32.dll")] static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint min, uint max, uint removeMsg);

    readonly Native.LowLevelKeyboardProc _proc;
    readonly object _sync = new();
    Thread? _thread;
    uint _threadId;
    IntPtr _hook;
    bool _disposed;
    bool _eventsHooked;

    bool _winDown, _otherWhileWin;
    uint _activeWinVk;
    long _winDownTick;
    bool _extraDown;
    bool _taskMgrDown, _searchDown;
    bool _comboHandled; // Win+S/Win+L kam von uns – das folgende Loslassen von Win gehört dazu

    public bool BlockSystemKeys { get; set; }
    /// <summary>"off", "both", "left", "right"</summary>
    public string WinKeyMode { get; set; } = "off";
    public bool InterceptWinL { get; set; }
    public bool InterceptWinS { get; set; }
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
    public event Action? WinSTapped;
    /// <summary>Windows-Taste oder Win-Kombination geht unverändert an Windows. Kommt vom Hook-Thread.</summary>
    public event Action? NativeWinUsed;

    public KeyboardHook()
    {
        _proc = Callback;
        HookSystemEvents();
    }

    void HookSystemEvents()
    {
        if (_eventsHooked) return;
        _eventsHooked = true;
        try
        {
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
        catch { }
    }

    void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
            Rehook();
    }

    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            Rehook();
    }

    bool NeedsHook()
    {
        bool winActive = !string.Equals(WinKeyMode, "off", StringComparison.OrdinalIgnoreCase);
        bool extraActive = ExtraMenuKeyEnabled && ExtraMenuKeyVk != 0;
        return BlockSystemKeys || winActive || extraActive || InterceptTaskManagerShortcut || InterceptWinL || InterceptWinS;
    }

    public void Update()
    {
        lock (_sync)
        {
            if (_disposed) return;
            // Eine Einstellungsaktualisierung zwischen Win-Down und Win-Up
            // darf den laufenden Tastendruck nicht verwerfen.
            if (NeedsHook())
            {
                if (_thread == null || !_thread.IsAlive)
                {
                    ResetState();
                    StartHookThread();
                }
                return;
            }
            StopHookThread();
            ResetState();
        }
    }

    public void Rehook()
    {
        lock (_sync)
        {
            if (_disposed || !NeedsHook()) return;
            if (_thread == null || !_thread.IsAlive)
                StartHookThread();
            else if (_threadId != 0)
                PostThreadMessage(_threadId, WM_APP_REHOOK, IntPtr.Zero, IntPtr.Zero);
        }
    }

    void ResetState()
    {
        _winDown = false;
        _otherWhileWin = false;
        _activeWinVk = 0;
        _winDownTick = 0;
        _extraDown = false;
        _taskMgrDown = _searchDown = false;
    }

    void StartHookThread()
    {
        var ready = new ManualResetEventSlim(false);
        var t = new Thread(() =>
        {
            _threadId = Native.GetCurrentThreadId();
            // Message-Queue für diesen Thread initialisieren, bevor PostThreadMessage genutzt wird
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
            InstallHookOnThread();
            var renew = SetTimer(IntPtr.Zero, UIntPtr.Zero, RENEW_MS, IntPtr.Zero);
            ready.Set();

            try
            {
                while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
                {
                    if (msg.hwnd == IntPtr.Zero && msg.message == WM_APP_REHOOK)
                    {
                        ResetState();
                        InstallHookOnThread();
                        continue;
                    }
                    if (msg.hwnd == IntPtr.Zero && msg.message == WM_TIMER)
                    {
                        RenewHook();
                        continue;
                    }
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            catch (Exception ex) { Config.Log(ex); }
            finally
            {
                KillTimer(IntPtr.Zero, renew);
                UninstallHookOnThread();
                _threadId = 0;
            }
        })
        {
            Name = "FancyEngine-KeyboardHook",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };
        _thread = t;
        t.Start();
        ready.Wait(1500);
        ready.Dispose();
    }

    void StopHookThread()
    {
        var tid = _threadId;
        var t = _thread;
        _thread = null;
        if (tid != 0)
            PostThreadMessage(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        if (t != null && t.IsAlive && t != Thread.CurrentThread)
            t.Join(500);
    }

    void InstallHookOnThread()
    {
        UninstallHookOnThread();
        _hook = Native.SetWindowsHookEx(WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            Config.Log(new InvalidOperationException($"SetWindowsHookEx(WH_KEYBOARD_LL) fehlgeschlagen: {Marshal.GetLastWin32Error()}"));
    }

    /// <summary>Erst den neuen Hook setzen, dann den alten lösen – dazwischen geht keine Taste verloren.</summary>
    void RenewHook()
    {
        if (_winDown && !IsDown(VK_LWIN) && !IsDown(VK_RWIN)) _winDown = _otherWhileWin = false;
        if (_winDown || _extraDown || _taskMgrDown || _searchDown) return; // laufenden Tastendruck nicht stören
        var fresh = Native.SetWindowsHookEx(WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
        if (fresh == IntPtr.Zero) return;
        var old = _hook;
        _hook = fresh;
        if (old != IntPtr.Zero) Native.UnhookWindowsHookEx(old);
    }

    void UninstallHookOnThread()
    {
        if (_hook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && lParam != IntPtr.Zero)
        {
            try
            {
                var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
                int msg = unchecked((int)wParam.ToInt64());
                if ((k.flags & LLKHF_INJECTED) == 0)
                {
                    if (Swallow(k, msg)) return new IntPtr(1);
                    bool win = k.vkCode is VK_LWIN or VK_RWIN;
                    bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
                    if (win && down) _comboHandled = false;
                    if (win ? !down && !_comboHandled : down && (IsDown(VK_LWIN) || IsDown(VK_RWIN))) NativeWinUsed?.Invoke();
                }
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
        long now = Environment.TickCount64;

        // Schutz gegen hängendes _winDown nach verpasstem KeyUp (z. B. UAC / Admin-Fenster)
        if (_winDown && now - _winDownTick > 4000 && !IsDown(VK_LWIN) && !IsDown(VK_RWIN))
        {
            _winDown = false;
            _otherWhileWin = false;
        }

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
                _otherWhileWin = _comboHandled = true;
                WinLTapped?.Invoke();
            }
            return true;
        }

        // Win+S einmal pro Tastendruck, auch wenn Win vor S losgelassen wird.
        // Shift+Win+S bleibt bei Windows.
        if (k.vkCode == 0x53)
        {
            if (_searchDown)
            {
                if (up) _searchDown = false;
                return true;
            }
            if (down && InterceptWinS && (_winDown || IsDown(VK_LWIN) || IsDown(VK_RWIN))
                && !IsDown(VK_SHIFT) && !IsDown(VK_CONTROL) && !IsDown(VK_MENU))
            {
                _searchDown = _otherWhileWin = _comboHandled = true;
                // Das echte S erreicht die Shell nicht. Win darf beim Loslassen
                // daher nicht zusätzlich das native Startmenü öffnen.
                MaskWinTap();
                WinSTapped?.Invoke();
                return true;
            }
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
                    if (!_winDown || _activeWinVk != k.vkCode)
                    {
                        _winDown = true;
                        _otherWhileWin = false;
                        _activeWinVk = k.vkCode;
                        _winDownTick = now;
                    }
                    return false;
                }
                if (up)
                {
                    bool tap = _winDown && !_otherWhileWin && _activeWinVk == k.vkCode;
                    _winDown = false;
                    _otherWhileWin = false;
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
        else if ((InterceptWinL || InterceptWinS) && isAnyWin)
        {
            if (down) { _winDown = true; _otherWhileWin = false; _activeWinVk = k.vkCode; _winDownTick = now; }
            else if (up) { _winDown = false; _otherWhileWin = false; }
        }

        return false;
    }

    static void MaskWinTap()
    {
        var inputs = new[] { Key(MASK_KEY, false), Key(MASK_KEY, true) };
        Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.INPUT>());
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
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            if (_eventsHooked)
            {
                _eventsHooked = false;
                try
                {
                    SystemEvents.SessionSwitch -= OnSessionSwitch;
                    SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                }
                catch { }
            }
            StopHookThread();
        }
    }
}
