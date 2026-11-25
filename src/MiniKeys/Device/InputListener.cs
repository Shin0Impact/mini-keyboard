using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using MiniKeys.Core;
using static MiniKeys.Native.Win32;

namespace MiniKeys.Device;

public readonly record struct InputEvent(int InputId, bool Down);

/// <summary>A raw key/mouse event seen while the macro recorder is active.</summary>
public readonly record struct RecordedInput(bool IsMouse, int Code, bool Down, int X, int Y, long Ticks);

/// <summary>
/// Collects presses from the mini keyboard:
///  * keys 1..12 arrive as F13..F24 through a low level keyboard hook (and are swallowed so nothing leaks),
///  * knobs arrive as reserved consumer usages read straight from the device's HID collection.
/// Events are delivered on a single worker thread, in order.
/// </summary>
public sealed class InputListener : IDisposable
{
    const int VK_F13 = 0x7C, VK_F24 = 0x87;

    readonly BlockingCollection<InputEvent> _queue = new();
    readonly bool[] _keyDown = new bool[32];
    Thread? _hookThread, _hidThread, _dispatchThread;
    uint _hookThreadId;
    IntPtr _kbHook, _mouseHook;
    HookProc? _kbProc, _mouseProc; // keep delegates alive
    volatile bool _running;
    FileStream? _hidStream;

    public event Action<InputEvent>? Input;
    public event Action<bool>? ConnectionChanged;
    /// <summary>Raised from the hook thread while <see cref="Recording"/> is true. Keep handlers fast.</summary>
    public event Action<RecordedInput>? Recorded;

    volatile bool _recording, _dormant;
    public volatile bool RecordMouse = true;

    /// <summary>While true, raw key / mouse events are passed to <see cref="Recorded"/> (needs the hooks).</summary>
    public bool Recording { get => _recording; set { _recording = value; UpdateHooks(); } }

    /// <summary>Dormant: only hook the keyboard while the mini keyboard is plugged in (or while recording).</summary>
    public bool Dormant { get => _dormant; set { _dormant = value; UpdateHooks(); } }

    const uint WM_APP_UPDATE_HOOKS = 0x8001;
    void UpdateHooks() { if (_hookThreadId != 0) PostThreadMessage(_hookThreadId, WM_APP_UPDATE_HOOKS, IntPtr.Zero, IntPtr.Zero); }

    /// <summary>Runs on the hook thread: install / remove hooks to match what is needed right now.</summary>
    void ReconcileHooks()
    {
        bool wantKb = !_dormant || Connected || _recording;
        bool wantMouse = _recording;
        var mod = GetModuleHandle(null!);
        if (wantKb && _kbHook == IntPtr.Zero)
        {
            _kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc!, mod, 0);
            if (_kbHook == IntPtr.Zero) Log.Info($"Keyboard hook failed: {Marshal.GetLastWin32Error()}");
        }
        else if (!wantKb && _kbHook != IntPtr.Zero) { UnhookWindowsHookEx(_kbHook); _kbHook = IntPtr.Zero; Array.Clear(_keyDown); }
        if (wantMouse && _mouseHook == IntPtr.Zero) _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc!, mod, 0);
        else if (!wantMouse && _mouseHook != IntPtr.Zero) { UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
    }
    public bool Connected { get; private set; }

    public void Start()
    {
        _running = true;
        _dispatchThread = new Thread(DispatchLoop) { IsBackground = true, Name = "MiniKeys dispatch" };
        _dispatchThread.Start();
        _hookThread = new Thread(HookLoop) { IsBackground = true, Name = "MiniKeys hooks" };
        _hookThread.SetApartmentState(ApartmentState.STA);
        _hookThread.Start();
        _hidThread = new Thread(HidLoop) { IsBackground = true, Name = "MiniKeys HID" };
        _hidThread.Start();
    }

    void DispatchLoop()
    {
        foreach (var e in _queue.GetConsumingEnumerable())
        {
            try { Input?.Invoke(e); } catch (Exception ex) { Log.Error("input handler", ex); }
        }
    }

    // ---------------- keyboard / mouse hooks ----------------
    void HookLoop()
    {
        _hookThreadId = GetCurrentThreadId();
        _kbProc = KeyboardProc;
        _mouseProc = MouseProc;
        ReconcileHooks();
        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            if (msg.message == WM_APP_UPDATE_HOOKS) ReconcileHooks();
        if (_kbHook != IntPtr.Zero) UnhookWindowsHookEx(_kbHook);
        if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
    }

    IntPtr KeyboardProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            int msg = (int)wParam;
            bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
            bool injected = (k.flags & LLKHF_INJECTED) != 0;
            if (!injected && k.vkCode >= VK_F13 && k.vkCode <= VK_F24)
            {
                int id = (int)k.vkCode - VK_F13 + 1;
                if (_keyDown[id] != down) // drop typematic auto-repeat
                {
                    _keyDown[id] = down;
                    _queue.Add(new InputEvent(id, down));
                }
                return (IntPtr)1; // swallow
            }
            if (_recording && !injected)
                Recorded?.Invoke(new RecordedInput(false, (int)k.vkCode, down, 0, 0, DateTime.UtcNow.Ticks));
        }
        return CallNextHookEx(_kbHook, code, wParam, lParam);
    }

    IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && _recording && RecordMouse)
        {
            var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            if ((m.flags & LLMHF_INJECTED) == 0)
            {
                int msg = (int)wParam;
                int button = msg switch
                {
                    WM_LBUTTONDOWN or WM_LBUTTONUP => 0,
                    WM_RBUTTONDOWN or WM_RBUTTONUP => 1,
                    WM_MBUTTONDOWN or WM_MBUTTONUP => 2,
                    WM_XBUTTONDOWN or WM_XBUTTONUP => ((m.mouseData >> 16) & 0xFFFF) == 1 ? 3 : 4,
                    WM_MOUSEWHEEL => 10,
                    WM_MOUSEHWHEEL => 11,
                    _ => -1
                };
                if (button >= 0)
                {
                    bool down = msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN;
                    if (button >= 10) down = (short)((m.mouseData >> 16) & 0xFFFF) > 0; // wheel direction
                    Recorded?.Invoke(new RecordedInput(true, button, down, m.pt.X, m.pt.Y, DateTime.UtcNow.Ticks));
                }
            }
        }
        return CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    // ---------------- knobs (consumer HID collection) ----------------
    void HidLoop()
    {
        while (_running)
        {
            string? path = null;
            try { path = MiniKeyboard.ConsumerInterfacePath(); } catch { }
            if (path == null)
            {
                SetConnected(false);
                Thread.Sleep(1500);
                continue;
            }
            try
            {
                var h = Hid.Open(path, true, false);
                if (h.IsInvalid) { SetConnected(false); Thread.Sleep(1500); continue; }
                int len = Hid.Caps(h)?.InputReportByteLength ?? 3;
                using var fs = new FileStream(h, FileAccess.Read, Math.Max(len, 3), false);
                _hidStream = fs;
                SetConnected(true);
                var buf = new byte[len];
                // The knob reports one usage at a time. Observed on the device:
                //   press            -> [press] ... [0]            (release)
                //   press + turn     -> [press] [turn] [0] [turn] [0] ... [0]   <- extra [0] = press released
                // So a turn while the press is down keeps the press held, and an empty report while
                // nothing else is active is the press being let go.
                int pressHeld = 0, turning = 0;
                while (_running)
                {
                    int n = fs.Read(buf, 0, len);
                    if (n <= 0) break;
                    ushort usage = n >= 3 ? (ushort)(buf[1] | (buf[2] << 8)) : (ushort)0;
                    int id = MiniKeyboard.InputFromUsage(usage);
                    if (id == 0)
                    {
                        if (turning != 0) { _queue.Add(new InputEvent(turning, false)); turning = 0; }
                        else if (pressHeld != 0) { _queue.Add(new InputEvent(pressHeld, false)); pressHeld = 0; }
                    }
                    else if (InputIds.IsRotation(id))
                    {
                        if (turning != 0) _queue.Add(new InputEvent(turning, false));
                        turning = id;
                        _queue.Add(new InputEvent(id, true));
                    }
                    else
                    {
                        if (turning != 0) { _queue.Add(new InputEvent(turning, false)); turning = 0; }
                        if (pressHeld == id) continue;
                        if (pressHeld != 0) _queue.Add(new InputEvent(pressHeld, false)); // missed release
                        pressHeld = id;
                        _queue.Add(new InputEvent(id, true));
                    }
                }
                if (turning != 0) _queue.Add(new InputEvent(turning, false));
                if (pressHeld != 0) _queue.Add(new InputEvent(pressHeld, false));
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or UnauthorizedAccessException)
            {
                // unplugged
            }
            catch (Exception ex) { Log.Error("HID reader", ex); }
            _hidStream = null;
            SetConnected(false);
            Thread.Sleep(1000);
        }
    }

    void SetConnected(bool c)
    {
        if (Connected == c) return;
        Connected = c;
        UpdateHooks();
        ConnectionChanged?.Invoke(c);
    }

    public void Dispose()
    {
        _running = false;
        if (_hookThreadId != 0) PostThreadMessage(_hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        try { _hidStream?.Dispose(); } catch { }
        _queue.CompleteAdding();
    }
}
