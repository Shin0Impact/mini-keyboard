using System;
using System.Collections.Generic;
using System.Linq;
using MiniKeys.Device;

namespace MiniKeys.Core;

/// <summary>
/// One input's fate when MiniKeys closes: stored on the keyboard (exactly, or partially when <see cref="Dropped"/>
/// lists what had to be left out), or left as an app trigger (<see cref="Skipped"/> says why).
/// </summary>
public sealed record PlanItem(int Input, DeviceAction? Action, string What, string? Skipped, string? Dropped = null);

/// <summary>
/// Works out which bindings of the Default profile's main mode the keyboard can do by itself:
/// a shortcut or up to 5 keystrokes, one media key, or one simple mouse action, run once per press.
/// Everything else (delays, repeats, toggles, text, app launches...) needs MiniKeys running.
/// </summary>
public static class Standalone
{
    public static Mode? SourceMode(Config cfg) => cfg.Profiles.FirstOrDefault(p => p.IsDefault)?.Modes.FirstOrDefault();

    public static List<PlanItem> Plan(Config cfg)
    {
        var mode = SourceMode(cfg);
        var list = new List<PlanItem>();
        foreach (var id in InputIds.For(cfg.Settings.Model))
        {
            var b = mode?.Find(id);
            if (b == null || b.Steps.Count == 0) { list.Add(new PlanItem(id, null, "", null)); continue; }
            var (action, reason) = Translate(b);
            if (action == null && cfg.Settings.PartialSaves)
            {
                var (approx, dropped, why) = Approximate(b);
                list.Add(approx != null ? new PlanItem(id, approx, b.Summary, null, dropped) : new PlanItem(id, null, b.Summary, why ?? reason));
                continue;
            }
            list.Add(new PlanItem(id, action, b.Summary, reason));
        }
        return list;
    }

    static (DeviceAction?, string?) Translate(Binding b)
    {
        if (b.Behavior is not (Behavior.OnPress or Behavior.Hold))
            return (null, "repeat / toggle / release behaviours need the app");
        var steps = b.Steps.ToList();
        if (steps.Any(s => s.Type == StepType.Delay)) return (null, "waits need the app");

        if (steps.All(s => s.Type == StepType.KeyTap))
        {
            if (steps.Count == 1 && MediaUsageOfVk(steps[0].Key) is ushort mu && steps[0].Mods == Mods.None)
                return (new DeviceAction.Media(mu), null);
            if (steps.Count > 5) return (null, "the keyboard stores at most 5 keystrokes");
            var seq = new List<(byte, byte)>();
            foreach (var s in steps)
            {
                byte mods = (byte)s.Mods;
                if (ModifierBit(s.Key) is byte bit) { seq.Add(((byte)(mods | bit), 0)); continue; }
                if (HidUsage(s.Key) is not byte code) return (null, $"{KeyNames.Name(s.Key)} can't be stored on the keyboard");
                seq.Add((mods, code));
            }
            return (new DeviceAction.Keys(seq.ToArray()), null);
        }

        if (steps.Count != 1) return (null, "mixed steps need the app");
        var st = steps[0];
        switch (st.Type)
        {
            case StepType.Media:
                return (new DeviceAction.Media(MediaUsage(st.Media)), null);
            case StepType.MouseClick when st.Clicks == 1 && st.Button is MouseButton.Left or MouseButton.Right or MouseButton.Middle:
                return (new DeviceAction.Mouse(st.Button switch { MouseButton.Left => 1, MouseButton.Right => 2, _ => 4 }, 0, 0, 0, 0), null);
            case StepType.Scroll when !st.Horizontal && st.Amount != 0:
                return (new DeviceAction.Mouse(0, 0, 0, (sbyte)Math.Clamp(st.Amount, -127, 127), 0), null);
            case StepType.MouseMove when st.Relative && Math.Abs(st.X) <= 127 && Math.Abs(st.Y) <= 127:
                return (new DeviceAction.Mouse(0, (sbyte)st.X, (sbyte)st.Y, 0, 0), null);
            default:
                return (null, $"\"{Labels_Of(st.Type)}\" needs the app");
        }
    }

    /// <summary>
    /// Best effort for bindings that don't fit exactly: keep the keystrokes (and short typed text), drop waits and
    /// app-only steps, run repeats once. Falls back to one media key / mouse action if there are no keystrokes.
    /// </summary>
    static (DeviceAction? Action, string? Dropped, string? Why) Approximate(Binding b)
    {
        var dropped = new List<string>();
        if (b.Behavior is not (Behavior.OnPress or Behavior.Hold)) dropped.Add("runs once instead of repeating / toggling");
        var keys = new List<(byte, byte)>();
        DeviceAction? other = null;
        int others = 0;
        void Other(DeviceAction a) { others++; other ??= a; }

        foreach (var st in b.Steps)
        {
            switch (st.Type)
            {
                case StepType.KeyTap or StepType.KeyDown:
                    if (ModifierBit(st.Key) is byte bit) keys.Add(((byte)((byte)st.Mods | bit), 0));
                    else if (HidUsage(st.Key) is byte code) keys.Add(((byte)st.Mods, code));
                    else if (MediaUsageOfVk(st.Key) is ushort mu) Other(new DeviceAction.Media(mu));
                    else dropped.Add(KeyNames.Name(st.Key));
                    break;
                case StepType.KeyUp: break; // the keyboard releases keys by itself
                case StepType.TypeText:
                    foreach (var c in st.Text)
                    {
                        if (CharKey(c) is { } k) keys.Add(k);
                        else if (c != (char)13) { dropped.Add("some characters"); }
                    }
                    break;
                case StepType.Delay: dropped.Add("waits"); break;
                case StepType.Media: Other(new DeviceAction.Media(MediaUsage(st.Media))); break;
                case StepType.MouseClick when st.Button is MouseButton.Left or MouseButton.Right or MouseButton.Middle:
                    Other(new DeviceAction.Mouse(st.Button switch { MouseButton.Left => 1, MouseButton.Right => 2, _ => 4 }, 0, 0, 0, 0));
                    if (st.Clicks > 1) dropped.Add("extra clicks");
                    break;
                case StepType.Scroll when !st.Horizontal && st.Amount != 0:
                    Other(new DeviceAction.Mouse(0, 0, 0, (sbyte)Math.Clamp(st.Amount, -127, 127), 0)); break;
                case StepType.MouseMove when st.Relative:
                    Other(new DeviceAction.Mouse(0, (sbyte)Math.Clamp(st.X, -127, 127), (sbyte)Math.Clamp(st.Y, -127, 127), 0, 0)); break;
                default: dropped.Add(Labels_Of(st.Type).ToLowerInvariant()); break;
            }
        }

        DeviceAction? result = null;
        if (keys.Count > 0)
        {
            if (keys.Count > 5) { dropped.Add($"keystrokes after the 5th ({keys.Count - 5} more)"); keys = keys.Take(5).ToList(); }
            if (others > 0) dropped.Add("media / mouse steps");
            result = new DeviceAction.Keys(keys.ToArray());
        }
        else if (other != null)
        {
            if (others > 1) dropped.Add("extra media / mouse steps");
            result = other;
        }
        if (result == null) return (null, null, "nothing in it the keyboard can do by itself");
        return (result, dropped.Count == 0 ? null : string.Join(", ", dropped.Distinct()), null);
    }

    /// <summary>Exact translation if possible, otherwise the best-effort one (used to seed on-board layouts).</summary>
    public static (DeviceAction? Action, string? Dropped, string? Why) ApproximateAction(Binding b)
    {
        var (exact, _) = Translate(b);
        return exact != null ? (exact, null, null) : Approximate(b);
    }

    /// <summary>One keystroke (modifier bits + HID code) for a virtual key, or null if the keyboard can't send it.</summary>
    public static (byte Mods, byte Code)? KeyToStroke(Mods mods, int vk)
    {
        if (vk == 0) return mods == Mods.None ? null : ((byte)mods, (byte)0);
        if (ModifierBit(vk) is byte bit) return ((byte)((byte)mods | bit), 0);
        return HidUsage(vk) is byte code ? ((byte)mods, code) : null;
    }

    /// <summary>Reverse of the VK → HID table (for showing stored keystrokes in the editor).</summary>
    public static int VkOfHid(byte code)
    {
        if (code == 0) return 0;
        for (int vk = 'A'; vk <= 'Z'; vk++) if (HidUsage(vk) == code) return vk;
        for (int vk = 1; vk < 256; vk++) if (HidUsage(vk) == code) return vk;
        return 0;
    }

    /// <summary>Character → keystroke for a US keyboard layout (what the keyboard sends as raw key codes).</summary>
    static (byte Mods, byte Code)? CharKey(char c)
    {
        const byte S = 0x02; // shift
        if (c >= 'a' && c <= 'z') return (0, (byte)(0x04 + c - 'a'));
        if (c >= 'A' && c <= 'Z') return (S, (byte)(0x04 + c - 'A'));
        if (c >= '1' && c <= '9') return (0, (byte)(0x1E + c - '1'));
        return c switch
        {
            '0' => (0, 0x27), ' ' => (0, 0x2C), '\n' => (0, 0x28), '\t' => (0, 0x2B),
            '-' => (0, 0x2D), '=' => (0, 0x2E), '[' => (0, 0x2F), ']' => (0, 0x30), '\\' => (0, 0x31), ';' => (0, 0x33),
            '\'' => (0, 0x34), '`' => (0, 0x35), ',' => (0, 0x36), '.' => (0, 0x37), '/' => (0, 0x38),
            '!' => (S, 0x1E), '@' => (S, 0x1F), '#' => (S, 0x20), '$' => (S, 0x21), '%' => (S, 0x22), '^' => (S, 0x23),
            '&' => (S, 0x24), '*' => (S, 0x25), '(' => (S, 0x26), ')' => (S, 0x27), '_' => (S, 0x2D), '+' => (S, 0x2E),
            '{' => (S, 0x2F), '}' => (S, 0x30), '|' => (S, 0x31), ':' => (S, 0x33), '"' => (S, 0x34), '~' => (S, 0x35),
            '<' => (S, 0x36), '>' => (S, 0x37), '?' => (S, 0x38),
            _ => null
        };
    }

    static string Labels_Of(StepType t) => t switch
    {
        StepType.TypeText => "Type text", StepType.Launch => "Open app", StepType.SwitchMode => "Switch mode",
        StepType.StopAll => "Stop all", StepType.ReleaseAll => "Let go of held keys",
        StepType.MicMute => "Mic mute", StepType.AudioOutput => "Audio output", StepType.KeyDown or StepType.KeyUp => "Key down / up",
        StepType.MouseDown or StepType.MouseUp => "Mouse down / up", StepType.MouseClick => "Multi / side-button click",
        StepType.MouseMove => "Absolute mouse move", StepType.Scroll => "Horizontal scroll", _ => t.ToString()
    };

    /// <summary>Stable text form of a device action, used to skip writes when the keyboard already holds it.</summary>
    public static string Signature(DeviceAction a) => a switch
    {
        DeviceAction.Keys k => "K:" + string.Join(",", k.Sequence.Select(x => $"{x.Mods:X2}{x.Code:X2}")),
        DeviceAction.Media m => $"M:{m.Usage:X4}",
        DeviceAction.Mouse m => $"P:{m.Buttons}:{m.X}:{m.Y}:{m.Wheel}:{m.Mods}",
        _ => "?"
    };

    static ushort MediaUsage(MediaAction a) => a switch
    {
        MediaAction.VolumeUp => 0xE9, MediaAction.VolumeDown => 0xEA, MediaAction.Mute => 0xE2,
        MediaAction.PlayPause => 0xCD, MediaAction.Next => 0xB5, MediaAction.Previous => 0xB6, _ => 0xB7
    };

    static ushort? MediaUsageOfVk(int vk) => vk switch
    {
        0xAF => 0xE9, 0xAE => 0xEA, 0xAD => 0xE2, 0xB3 => 0xCD, 0xB0 => 0xB5, 0xB1 => 0xB6, 0xB2 => 0xB7,
        0xA6 => 0x224, 0xA7 => 0x225, 0xA8 => 0x227, 0xAC => 0x223, 0xB4 => 0x18A, 0xB7 => 0x192,
        _ => null
    };

    static byte? ModifierBit(int vk) => vk switch
    {
        0x11 or 0xA2 => 0x01, 0x10 or 0xA0 => 0x02, 0x12 or 0xA4 => 0x04, 0x5B => 0x08,
        0xA3 => 0x10, 0xA1 => 0x20, 0xA5 => 0x40, 0x5C => 0x80, _ => null
    };

    /// <summary>Windows virtual key → USB HID keyboard usage.</summary>
    static byte? HidUsage(int vk)
    {
        if (vk >= 'A' && vk <= 'Z') return (byte)(0x04 + vk - 'A');
        if (vk >= '1' && vk <= '9') return (byte)(0x1E + vk - '1');
        if (vk == '0') return 0x27;
        if (vk >= 0x70 && vk <= 0x7B) return (byte)(0x3A + vk - 0x70);  // F1..F12
        if (vk >= 0x7C && vk <= 0x87) return (byte)(0x68 + vk - 0x7C);  // F13..F24
        if (vk >= 0x61 && vk <= 0x69) return (byte)(0x59 + vk - 0x61);  // Num 1..9
        return vk switch
        {
            0x0D => 0x28, 0x1B => 0x29, 0x08 => 0x2A, 0x09 => 0x2B, 0x20 => 0x2C, 0xBD => 0x2D, 0xBB => 0x2E,
            0xDB => 0x2F, 0xDD => 0x30, 0xDC => 0x31, 0xBA => 0x33, 0xDE => 0x34, 0xC0 => 0x35, 0xBC => 0x36,
            0xBE => 0x37, 0xBF => 0x38, 0x14 => 0x39, 0x2C => 0x46, 0x91 => 0x47, 0x13 => 0x48, 0x2D => 0x49,
            0x24 => 0x4A, 0x21 => 0x4B, 0x2E => 0x4C, 0x23 => 0x4D, 0x22 => 0x4E, 0x27 => 0x4F, 0x25 => 0x50,
            0x28 => 0x51, 0x26 => 0x52, 0x90 => 0x53, 0x6F => 0x54, 0x6A => 0x55, 0x6D => 0x56, 0x6B => 0x57,
            0x60 => 0x62, 0x6E => 0x63, 0x5D => 0x65, 0xE2 => 0x64,
            _ => null
        };
    }
}
