using System;
using System.Linq;
using System.Text.Json.Serialization;
using MiniKeys.Device;

namespace MiniKeys.Core;

// ======================================================================
//  On-board layouts: things the keyboard does by itself (real hardware input, no app involved)
// ======================================================================

public enum OnboardKind { None, Keys, Media, Mouse }

/// <summary>Consumer-control actions the keyboard can send by itself (16-bit HID consumer usages).</summary>
public enum OnboardMedia : ushort
{
    VolumeUp = 0xE9, VolumeDown = 0xEA, Mute = 0xE2, PlayPause = 0xCD, NextTrack = 0xB5, PreviousTrack = 0xB6,
    Stop = 0xB7, BrightnessUp = 0x6F, BrightnessDown = 0x70, BrowserBack = 0x224, BrowserForward = 0x225,
    BrowserRefresh = 0x227, BrowserHome = 0x223, BrowserSearch = 0x221, Mail = 0x18A, Calculator = 0x192,
    ThisPC = 0x194,
}

/// <summary>One keystroke in an on-board key sequence.</summary>
public class OnboardStroke : Obs
{
    int _key; Mods _mods;
    public int Key { get => _key; set { if (Set(ref _key, value)) Raise(nameof(Summary)); } }
    public Mods Mods
    {
        get => _mods;
        set { if (!Set(ref _mods, value)) return; Raise(nameof(Summary)); Raise(nameof(Ctrl)); Raise(nameof(Shift)); Raise(nameof(Alt)); Raise(nameof(Win)); }
    }
    [JsonIgnore] public bool Ctrl { get => _mods.HasFlag(Mods.Ctrl); set => Mods = value ? _mods | Mods.Ctrl : _mods & ~Mods.Ctrl; }
    [JsonIgnore] public bool Shift { get => _mods.HasFlag(Mods.Shift); set => Mods = value ? _mods | Mods.Shift : _mods & ~Mods.Shift; }
    [JsonIgnore] public bool Alt { get => _mods.HasFlag(Mods.Alt); set => Mods = value ? _mods | Mods.Alt : _mods & ~Mods.Alt; }
    [JsonIgnore] public bool Win { get => _mods.HasFlag(Mods.Win); set => Mods = value ? _mods | Mods.Win : _mods & ~Mods.Win; }
    [JsonIgnore] public string Summary => KeyNames.Combo(Mods, Key);
    /// <summary>False when the key can't be sent by the keyboard itself (e.g. media keys belong in the Media type).</summary>
    [JsonIgnore] public bool Storable => Key == 0 ? Mods != Mods.None : Standalone.KeyToStroke(Mods, Key) != null;
}

/// <summary>What one input does in an on-board layout.</summary>
public class OnboardKey : Obs
{
    public const int MaxStrokes = 5;
    int _input;
    OnboardKind _kind;
    OnboardMedia _media = OnboardMedia.VolumeUp;
    bool _left, _right, _middle;
    int _x, _y, _wheel;
    Mods _mouseMods;

    public OnboardKey() => Hook();

    public int Input { get => _input; set => Set(ref _input, value); }
    public OnboardKind Kind { get => _kind; set { if (Set(ref _kind, value)) Raise(nameof(Summary)); } }
    public ObsList<OnboardStroke> Strokes { get => _strokes; set { _strokes = value ?? new(); Hook(); Raise(nameof(Summary)); } }
    ObsList<OnboardStroke> _strokes = new();
    public OnboardMedia Media { get => _media; set { if (Set(ref _media, value)) Raise(nameof(Summary)); } }
    public bool Left { get => _left; set { if (Set(ref _left, value)) Raise(nameof(Summary)); } }
    public bool Right { get => _right; set { if (Set(ref _right, value)) Raise(nameof(Summary)); } }
    public bool Middle { get => _middle; set { if (Set(ref _middle, value)) Raise(nameof(Summary)); } }
    /// <summary>Relative cursor move per press, -127..127.</summary>
    public int X { get => _x; set { if (Set(ref _x, Math.Clamp(value, -127, 127))) Raise(nameof(Summary)); } }
    public int Y { get => _y; set { if (Set(ref _y, Math.Clamp(value, -127, 127))) Raise(nameof(Summary)); } }
    /// <summary>Wheel notches per press, -127..127 (positive = up).</summary>
    public int Wheel { get => _wheel; set { if (Set(ref _wheel, Math.Clamp(value, -127, 127))) Raise(nameof(Summary)); } }
    /// <summary>Modifiers held during the mouse action (e.g. Ctrl + wheel = zoom).</summary>
    public Mods MouseMods
    {
        get => _mouseMods;
        set { if (!Set(ref _mouseMods, value)) return; Raise(nameof(Summary)); Raise(nameof(MCtrl)); Raise(nameof(MShift)); Raise(nameof(MAlt)); }
    }
    [JsonIgnore] public bool MCtrl { get => _mouseMods.HasFlag(Mods.Ctrl); set => MouseMods = value ? _mouseMods | Mods.Ctrl : _mouseMods & ~Mods.Ctrl; }
    [JsonIgnore] public bool MShift { get => _mouseMods.HasFlag(Mods.Shift); set => MouseMods = value ? _mouseMods | Mods.Shift : _mouseMods & ~Mods.Shift; }
    [JsonIgnore] public bool MAlt { get => _mouseMods.HasFlag(Mods.Alt); set => MouseMods = value ? _mouseMods | Mods.Alt : _mouseMods & ~Mods.Alt; }

    void Hook()
    {
        _strokes.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null) foreach (OnboardStroke s in e.NewItems) s.PropertyChanged += (_, _) => Raise(nameof(Summary));
            Raise(nameof(Summary)); Raise(nameof(CanAddStroke));
        };
        foreach (var s in _strokes) s.PropertyChanged += (_, _) => Raise(nameof(Summary));
    }

    [JsonIgnore] public bool CanAddStroke => Strokes.Count < MaxStrokes;

    [JsonIgnore]
    public string Summary => Kind switch
    {
        OnboardKind.Keys when Strokes.Count == 0 => "",
        OnboardKind.Keys => string.Join(", ", Strokes.Select(s => s.Summary)),
        OnboardKind.Media => Labels(Media),
        OnboardKind.Mouse => MouseSummary(),
        _ => ""
    };

    string MouseSummary()
    {
        var parts = new System.Collections.Generic.List<string>();
        if (Left) parts.Add("Left click");
        if (Right) parts.Add("Right click");
        if (Middle) parts.Add("Middle click");
        if (Wheel != 0) parts.Add(Wheel > 0 ? $"Scroll up {Wheel}" : $"Scroll down {-Wheel}");
        if (X != 0 || Y != 0) parts.Add($"Move {X}, {Y}");
        var s = parts.Count == 0 ? "" : string.Join(" + ", parts);
        return MouseMods == Mods.None || s == "" ? s : KeyNames.Combo(MouseMods, 0) + " + " + s;
    }

    public static string Labels(OnboardMedia m) => m switch
    {
        OnboardMedia.VolumeUp => "Volume up", OnboardMedia.VolumeDown => "Volume down", OnboardMedia.PlayPause => "Play / pause",
        OnboardMedia.NextTrack => "Next track", OnboardMedia.PreviousTrack => "Previous track",
        OnboardMedia.BrightnessUp => "Brightness up", OnboardMedia.BrightnessDown => "Brightness down",
        OnboardMedia.BrowserBack => "Browser back", OnboardMedia.BrowserForward => "Browser forward",
        OnboardMedia.BrowserRefresh => "Browser refresh", OnboardMedia.BrowserHome => "Browser home",
        OnboardMedia.BrowserSearch => "Browser search", OnboardMedia.ThisPC => "This PC",
        _ => m.ToString()
    };

    /// <summary>The device action to store, or null when this input should stay app-controlled.</summary>
    public DeviceAction? ToAction()
    {
        switch (Kind)
        {
            case OnboardKind.Keys:
                var seq = Strokes.Take(MaxStrokes).Select(s => Standalone.KeyToStroke(s.Mods, s.Key)).Where(x => x != null).Select(x => x!.Value).ToArray();
                return seq.Length == 0 ? null : new DeviceAction.Keys(seq);
            case OnboardKind.Media:
                return new DeviceAction.Media((ushort)Media);
            case OnboardKind.Mouse:
                byte buttons = (byte)((Left ? 1 : 0) | (Right ? 2 : 0) | (Middle ? 4 : 0));
                if (buttons == 0 && X == 0 && Y == 0 && Wheel == 0) return null;
                return new DeviceAction.Mouse(buttons, (sbyte)X, (sbyte)Y, (sbyte)Wheel, (byte)MouseMods);
            default:
                return null;
        }
    }
}

/// <summary>A full set of on-board actions that can be written to the keyboard's memory.</summary>
public class OnboardLayout : Obs
{
    string _name = "On-board layout";
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => _name; set => Set(ref _name, value ?? ""); }
    public ObsList<OnboardKey> Keys { get; set; } = new();

    public OnboardKey? Find(int input) => Keys.FirstOrDefault(k => k.Input == input);
    public OnboardKey Get(int input)
    {
        var k = Find(input);
        if (k == null) { k = new OnboardKey { Input = input }; Keys.Add(k); }
        return k;
    }

    /// <summary>Starts a layout from a mode's bindings, keeping what the keyboard can do by itself.</summary>
    public static OnboardLayout FromMode(Mode mode, KeyboardModel model, string name)
    {
        var layout = new OnboardLayout { Name = name };
        foreach (var id in InputIds.For(model))
        {
            var b = mode.Find(id);
            if (b == null || b.Steps.Count == 0) continue;
            var (action, _, _) = Standalone.ApproximateAction(b);
            if (action == null) continue;
            var k = layout.Get(id);
            switch (action)
            {
                case DeviceAction.Keys keys:
                    k.Kind = OnboardKind.Keys;
                    foreach (var (mods, code) in keys.Sequence)
                        k.Strokes.Add(new OnboardStroke { Mods = (Mods)(mods & 0x0F), Key = Standalone.VkOfHid(code) });
                    break;
                case DeviceAction.Media m:
                    k.Kind = OnboardKind.Media;
                    if (Enum.IsDefined(typeof(OnboardMedia), m.Usage)) k.Media = (OnboardMedia)m.Usage;
                    break;
                case DeviceAction.Mouse ms:
                    k.Kind = OnboardKind.Mouse;
                    k.Left = (ms.Buttons & 1) != 0; k.Right = (ms.Buttons & 2) != 0; k.Middle = (ms.Buttons & 4) != 0;
                    k.X = ms.X; k.Y = ms.Y; k.Wheel = ms.Wheel; k.MouseMods = (Mods)(ms.Mods & 0x0F);
                    break;
            }
        }
        return layout;
    }
}
