using System.Collections.Generic;
using System.Linq;
using System.Text;
using MiniKeys.Native;

namespace MiniKeys.Core;

public static class KeyNames
{
    static readonly Dictionary<int, string> Names = new()
    {
        [0x08] = "Backspace", [0x09] = "Tab", [0x0D] = "Enter", [0x10] = "Shift", [0x11] = "Ctrl", [0x12] = "Alt",
        [0x13] = "Pause", [0x14] = "Caps Lock", [0x1B] = "Esc", [0x20] = "Space", [0x21] = "Page Up", [0x22] = "Page Down",
        [0x23] = "End", [0x24] = "Home", [0x25] = "Left", [0x26] = "Up", [0x27] = "Right", [0x28] = "Down",
        [0x2C] = "Print Screen", [0x2D] = "Insert", [0x2E] = "Delete", [0x5B] = "Left Win", [0x5C] = "Right Win", [0x5D] = "Menu",
        [0x60] = "Num 0", [0x61] = "Num 1", [0x62] = "Num 2", [0x63] = "Num 3", [0x64] = "Num 4", [0x65] = "Num 5",
        [0x66] = "Num 6", [0x67] = "Num 7", [0x68] = "Num 8", [0x69] = "Num 9", [0x6A] = "Num *", [0x6B] = "Num +",
        [0x6D] = "Num -", [0x6E] = "Num .", [0x6F] = "Num /", [0x90] = "Num Lock", [0x91] = "Scroll Lock",
        [0xA0] = "Left Shift", [0xA1] = "Right Shift", [0xA2] = "Left Ctrl", [0xA3] = "Right Ctrl", [0xA4] = "Left Alt", [0xA5] = "Right Alt",
        [0xA6] = "Browser Back", [0xA7] = "Browser Forward", [0xA8] = "Browser Refresh", [0xAC] = "Browser Home",
        [0xAD] = "Mute", [0xAE] = "Volume Down", [0xAF] = "Volume Up", [0xB0] = "Next Track", [0xB1] = "Prev Track",
        [0xB2] = "Stop Media", [0xB3] = "Play/Pause", [0xB4] = "Mail", [0xB7] = "Calculator",
        [0xBA] = ";", [0xBB] = "=", [0xBC] = ",", [0xBD] = "-", [0xBE] = ".", [0xBF] = "/", [0xC0] = "`",
        [0xDB] = "[", [0xDC] = "\\", [0xDD] = "]", [0xDE] = "'",
    };

    static KeyNames()
    {
        for (int i = 0; i < 24; i++) Names[0x70 + i] = $"F{i + 1}";
        for (int c = '0'; c <= '9'; c++) Names[c] = ((char)c).ToString();
        for (int c = 'A'; c <= 'Z'; c++) Names[c] = ((char)c).ToString();
    }

    public static string Name(int vk)
    {
        if (vk == 0) return "(none)";
        if (Names.TryGetValue(vk, out var n)) return n;
        uint scan = Win32.MapVirtualKey((uint)vk, 0);
        var sb = new StringBuilder(64);
        if (scan != 0 && Win32.GetKeyNameText((int)(scan << 16), sb, sb.Capacity) > 0) return sb.ToString();
        return $"VK 0x{vk:X2}";
    }

    public static string Combo(Mods mods, int vk)
    {
        var parts = new List<string>();
        if (mods.HasFlag(Mods.Ctrl)) parts.Add("Ctrl");
        if (mods.HasFlag(Mods.Shift)) parts.Add("Shift");
        if (mods.HasFlag(Mods.Alt)) parts.Add("Alt");
        if (mods.HasFlag(Mods.Win)) parts.Add("Win");
        if (vk != 0 || parts.Count == 0) parts.Add(Name(vk));
        return string.Join(" + ", parts);
    }

    public static bool IsModifier(int vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5);

    /// <summary>Keys that are awkward to press while capturing (shown in the "special keys" menu).</summary>
    public static IEnumerable<(string Name, int Vk)> SpecialKeys()
    {
        foreach (var vk in new[] { 0x5B, 0x5D, 0x2C, 0x13, 0x91, 0x90, 0x14, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x09, 0x1B,
                     0xAD, 0xAE, 0xAF, 0xB0, 0xB1, 0xB2, 0xB3, 0xA6, 0xA7, 0xA8, 0xAC, 0xB4, 0xB7 })
            yield return (Name(vk), vk);
        foreach (var vk in Enumerable.Range(0x7C, 12)) yield return (Name(vk), vk);
    }
}
