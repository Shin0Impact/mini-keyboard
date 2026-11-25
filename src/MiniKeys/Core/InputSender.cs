using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using static MiniKeys.Native.Win32;

namespace MiniKeys.Core;

/// <summary>Synthesises keyboard and mouse input with SendInput (scan codes, so games see it too).</summary>
public static class InputSender
{
    static readonly int Size = Marshal.SizeOf<INPUT>();
    static readonly IntPtr Tag = new(0x4D4B4559); // "MKEY" marker in dwExtraInfo

    static readonly HashSet<int> Extended = new()
    {
        0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2C, 0x2D, 0x2E, 0x5B, 0x5C, 0x5D, 0x6F, 0x90,
        0xA3, 0xA5, 0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xAB, 0xAC, 0xAD, 0xAE, 0xAF, 0xB0, 0xB1, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7
    };

    static INPUT Key(int vk, bool up)
    {
        ushort scan = (ushort)MapVirtualKey((uint)vk, 0 /*MAPVK_VK_TO_VSC*/);
        uint flags = up ? KEYEVENTF_KEYUP : 0;
        if (Extended.Contains(vk)) flags |= KEYEVENTF_EXTENDEDKEY;
        if (vk == 0x2C)
        {
            // Print Screen: Windows maps it to scan 0x54 (the old Alt+SysRq code), which does nothing.
            // The real key is E0 37 and Windows acts on the virtual key, so send VK + the proper extended scan.
            scan = 0x37;
            return new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = 0x2C, wScan = scan, dwFlags = flags | KEYEVENTF_EXTENDEDKEY, dwExtraInfo = Tag } } };
        }
        // Send as a virtual key (not a scan code) when the scan code is ambiguous:
        //  * media / browser keys have no real scan code,
        //  * numpad digits and Num . share scan codes with the arrow / navigation keys, so Windows would turn
        //    them into arrows depending on the Num Lock state,
        //  * Num Lock's scan code maps to an invalid key when injected.
        bool vkOnly = vk is (>= 0xA6 and <= 0xB7) or (>= 0x60 and <= 0x69) or 0x6E or 0x90;
        if (scan != 0 && !vkOnly) flags |= KEYEVENTF_SCANCODE;
        return new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = scan, dwFlags = flags, dwExtraInfo = Tag } } };
    }

    static void Send(params INPUT[] inputs) { if (inputs.Length > 0) SendInput((uint)inputs.Length, inputs, Size); }

    static IEnumerable<int> ModKeys(Mods m)
    {
        if (m.HasFlag(Mods.Ctrl)) yield return 0xA2;
        if (m.HasFlag(Mods.Shift)) yield return 0xA0;
        if (m.HasFlag(Mods.Alt)) yield return 0xA4;
        if (m.HasFlag(Mods.Win)) yield return 0x5B;
    }

    public static void KeyDown(Mods mods, int vk)
    {
        var list = new List<INPUT>();
        foreach (var m in ModKeys(mods)) list.Add(Key(m, false));
        if (vk != 0) list.Add(Key(vk, false));
        Send(list.ToArray());
    }

    public static void KeyUp(Mods mods, int vk)
    {
        var list = new List<INPUT>();
        if (vk != 0) list.Add(Key(vk, true));
        var mk = new List<int>(ModKeys(mods)); mk.Reverse();
        foreach (var m in mk) list.Add(Key(m, true));
        Send(list.ToArray());
    }

    public static void TypeChar(char c)
    {
        Send(new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE, dwExtraInfo = Tag } } },
             new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP, dwExtraInfo = Tag } } });
    }

    static INPUT Mouse(uint flags, int dx = 0, int dy = 0, uint data = 0) =>
        new() { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = Tag } } };

    public static void MouseButtonEvent(MouseButton b, bool down)
    {
        var (flags, data) = b switch
        {
            MouseButton.Left => (down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP, 0u),
            MouseButton.Right => (down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP, 0u),
            MouseButton.Middle => (down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP, 0u),
            MouseButton.Back => (down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP, 1u),
            _ => (down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP, 2u),
        };
        Send(Mouse(flags, 0, 0, data));
    }

    public static void MoveRelative(int dx, int dy) => Send(Mouse(MOUSEEVENTF_MOVE, dx, dy));

    public static void MoveAbsolute(int x, int y)
    {
        int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
        if (vw <= 1 || vh <= 1) return;
        int nx = (int)Math.Round((x - vx) * 65535.0 / (vw - 1));
        int ny = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
        Send(Mouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, nx, ny));
    }

    public static void Scroll(int notches, bool horizontal) =>
        Send(Mouse(horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL, 0, 0, unchecked((uint)(notches * 120))));

    public static int MediaVk(MediaAction a) => a switch
    {
        MediaAction.VolumeUp => 0xAF, MediaAction.VolumeDown => 0xAE, MediaAction.Mute => 0xAD,
        MediaAction.PlayPause => 0xB3, MediaAction.Next => 0xB0, MediaAction.Previous => 0xB1, _ => 0xB2
    };
}
