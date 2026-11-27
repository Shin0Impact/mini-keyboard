using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace MiniKeys.Core;

public abstract class Obs : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        Raise(name);
        OnChanged(name);
        ConfigStore.MarkDirty();
        return true;
    }
    protected void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected virtual void OnChanged(string? name) { }
}

/// <summary>Observable list that marks the config dirty whenever it changes.</summary>
public class ObsList<T> : ObservableCollection<T>
{
    protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        base.OnCollectionChanged(e);
        ConfigStore.MarkDirty();
    }
}

// ======================================================================
//  How a binding reacts to the physical key
// ======================================================================
public enum Behavior
{
    /// <summary>Run the steps once when the key goes down.</summary>
    OnPress,
    /// <summary>Run the steps once when the key is released.</summary>
    OnRelease,
    /// <summary>Repeat the steps for as long as the key is held.</summary>
    WhileHeld,
    /// <summary>Press once to start repeating, press again to stop (auto clicker / button masher).</summary>
    Toggle,
    /// <summary>Run the steps N times.</summary>
    RepeatCount,
    /// <summary>The keys / mouse buttons in the steps are held down for as long as the key is held (remap).</summary>
    Hold,
    /// <summary>Press once to hold the keys / buttons down, press again to release them (auto-run, auto-fire hold).</summary>
    ToggleHold,
    /// <summary>Run the steps when the key goes down, and the release steps when it comes back up.</summary>
    PressAndRelease,
}

/// <summary>What a one-shot binding does when pressed again while it is still running.</summary>
public enum Overlap { Ignore, Queue, Restart }

public enum StepType
{
    KeyTap, KeyDown, KeyUp, TypeText,
    MouseClick, MouseDown, MouseUp, MouseMove, Scroll,
    Delay, Media, Launch, SwitchMode, StopAll, ReleaseAll, MicMute, AudioOutput
}

public enum MouseButton { Left, Right, Middle, Back, Forward }
public enum MediaAction { VolumeUp, VolumeDown, Mute, PlayPause, Next, Previous, Stop }
public enum ModeTarget { Next, Previous, Number }
public enum MicAction { Toggle, Mute, Unmute }
public enum OutputAction { Next, Previous, Specific }

[Flags]
public enum Mods { None = 0, Ctrl = 1, Shift = 2, Alt = 4, Win = 8 }

public class MacroStep : Obs
{
    StepType _type = StepType.KeyTap;
    int _key; Mods _mods;
    string _text = "";
    MouseButton _button;
    int _clicks = 1;
    int _x, _y; bool _relative = true;
    int _amount = 1; bool _horizontal;
    int _min = 50, _max = 50;
    int _pressMin = 30, _pressMax = 30;
    MediaAction _media;
    string _path = "", _args = "";
    ModeTarget _modeTarget; int _modeNumber = 1;

    public StepType Type { get => _type; set { if (Set(ref _type, value)) Raise(nameof(Summary)); } }
    /// <summary>Virtual key code.</summary>
    public int Key { get => _key; set { if (Set(ref _key, value)) Raise(nameof(Summary)); } }
    public Mods Mods
    {
        get => _mods;
        set
        {
            if (!Set(ref _mods, value)) return;
            Raise(nameof(Summary)); Raise(nameof(Ctrl)); Raise(nameof(Shift)); Raise(nameof(Alt)); Raise(nameof(Win));
        }
    }

    // Individual modifier toggles for the editor (shortcuts like Win + D can't be captured by pressing them).
    [JsonIgnore] public bool Ctrl { get => _mods.HasFlag(Mods.Ctrl); set => Mods = Flag(Mods.Ctrl, value); }
    [JsonIgnore] public bool Shift { get => _mods.HasFlag(Mods.Shift); set => Mods = Flag(Mods.Shift, value); }
    [JsonIgnore] public bool Alt { get => _mods.HasFlag(Mods.Alt); set => Mods = Flag(Mods.Alt, value); }
    [JsonIgnore] public bool Win { get => _mods.HasFlag(Mods.Win); set => Mods = Flag(Mods.Win, value); }
    Mods Flag(Mods f, bool on) => on ? _mods | f : _mods & ~f;
    public string Text { get => _text; set { if (Set(ref _text, value ?? "")) Raise(nameof(Summary)); } }
    public MouseButton Button { get => _button; set { if (Set(ref _button, value)) Raise(nameof(Summary)); } }
    public int Clicks { get => _clicks; set { if (Set(ref _clicks, Math.Clamp(value, 1, 10))) Raise(nameof(Summary)); } }
    public int X { get => _x; set { if (Set(ref _x, value)) Raise(nameof(Summary)); } }
    public int Y { get => _y; set { if (Set(ref _y, value)) Raise(nameof(Summary)); } }
    public bool Relative { get => _relative; set { if (Set(ref _relative, value)) Raise(nameof(Summary)); } }
    /// <summary>Scroll notches (positive = up / right).</summary>
    public int Amount { get => _amount; set { if (Set(ref _amount, value)) Raise(nameof(Summary)); } }
    public bool Horizontal { get => _horizontal; set { if (Set(ref _horizontal, value)) Raise(nameof(Summary)); } }
    /// <summary>Delay range in ms (Delay step). Also used as per-character delay for TypeText.</summary>
    public int DelayMin { get => _min; set { if (Set(ref _min, Math.Max(0, value))) Raise(nameof(Summary)); } }
    public int DelayMax { get => _max; set { if (Set(ref _max, Math.Max(0, value))) Raise(nameof(Summary)); } }
    /// <summary>How long a tap/click holds the key down, random in range.</summary>
    public int PressMin { get => _pressMin; set { if (Set(ref _pressMin, Math.Max(0, value))) Raise(nameof(Summary)); } }
    public int PressMax { get => _pressMax; set { if (Set(ref _pressMax, Math.Max(0, value))) Raise(nameof(Summary)); } }
    public MediaAction Media { get => _media; set { if (Set(ref _media, value)) Raise(nameof(Summary)); } }
    public string Path { get => _path; set { if (Set(ref _path, value ?? "")) Raise(nameof(Summary)); } }
    public string Args { get => _args; set { if (Set(ref _args, value ?? "")) Raise(nameof(Summary)); } }
    public ModeTarget ModeTarget { get => _modeTarget; set { if (Set(ref _modeTarget, value)) Raise(nameof(Summary)); } }
    public int ModeNumber { get => _modeNumber; set { if (Set(ref _modeNumber, Math.Max(1, value))) Raise(nameof(Summary)); } }

    MicAction _mic; OutputAction _output; string _deviceId = "", _deviceName = "";
    public MicAction Mic { get => _mic; set { if (Set(ref _mic, value)) Raise(nameof(Summary)); } }
    public OutputAction Output { get => _output; set { if (Set(ref _output, value)) Raise(nameof(Summary)); } }
    /// <summary>Audio output to switch to (OutputAction.Specific): Windows endpoint id, plus the name as a fallback.</summary>
    public string DeviceId { get => _deviceId; set => Set(ref _deviceId, value ?? ""); }
    public string DeviceName { get => _deviceName; set { if (Set(ref _deviceName, value ?? "")) Raise(nameof(Summary)); } }

    [JsonIgnore]
    public string Summary => Type switch
    {
        StepType.KeyTap => $"Tap {KeyNames.Combo(Mods, Key)}",
        StepType.KeyDown => $"Hold down {KeyNames.Combo(Mods, Key)}",
        StepType.KeyUp => $"Release {KeyNames.Combo(Mods, Key)}",
        StepType.TypeText => $"Type \"{(Text.Length > 24 ? Text[..24] + "…" : Text)}\"",
        StepType.MouseClick => Clicks switch { 1 => $"{Button} click", 2 => $"{Button} double-click", _ => $"{Button} click ×{Clicks}" },
        StepType.MouseDown => $"{Button} button down",
        StepType.MouseUp => $"{Button} button up",
        StepType.MouseMove => Relative ? $"Move mouse by {X}, {Y}" : $"Move mouse to {X}, {Y}",
        StepType.Scroll => Horizontal ? $"Scroll {(Amount >= 0 ? "right" : "left")} {Math.Abs(Amount)}" : $"Scroll {(Amount >= 0 ? "up" : "down")} {Math.Abs(Amount)}",
        StepType.Delay => DelayMin == DelayMax ? $"Wait {DelayMin} ms" : $"Wait {DelayMin}–{DelayMax} ms",
        StepType.Media => Media switch
        {
            MediaAction.VolumeUp => "Volume up", MediaAction.VolumeDown => "Volume down", MediaAction.Mute => "Mute",
            MediaAction.PlayPause => "Play / pause", MediaAction.Next => "Next track", MediaAction.Previous => "Previous track", _ => "Stop media"
        },
        StepType.Launch => string.IsNullOrWhiteSpace(Path) ? "Launch…" : "Open " + LaunchName(),
        StepType.SwitchMode => ModeTarget switch { ModeTarget.Next => "Next mode", ModeTarget.Previous => "Previous mode", _ => $"Go to mode {ModeNumber}" },
        StepType.StopAll => "Stop all running macros",
        StepType.ReleaseAll => "Let go of all held keys & buttons",
        StepType.MicMute => Mic switch { MicAction.Mute => "Mute mic", MicAction.Unmute => "Unmute mic", _ => "Toggle mic mute" },
        StepType.AudioOutput => Output switch
        {
            OutputAction.Next => "Next audio output", OutputAction.Previous => "Previous audio output",
            _ => string.IsNullOrEmpty(DeviceName) ? "Audio output…" : "Output: " + DeviceName
        },
        _ => Type.ToString()
    };

    string LaunchName()
    {
        if (Path.Contains("://")) return Path;
        var f = System.IO.Path.GetFileName(Path.TrimEnd('/', '\\'));
        return f.Length > 0 ? f : Path;
    }

    /// <summary>Copy without the event subscribers of the original.</summary>
    public MacroStep Clone() => ConfigStore.DeepClone(this);
}

public class Binding : Obs
{
    int _input;
    string _name = "";
    Behavior _behavior = Behavior.OnPress;
    int _intervalMin = 100, _intervalMax = 100, _repeat = 3;
    ObsList<MacroStep> _steps = new();

    public Binding()
    {
        Hook(_steps);
        _releaseSteps.CollectionChanged += (_, _) => { Raise(nameof(IsReleaseEmpty)); RaiseSummaries(); };
    }

    public int Input { get => _input; set => Set(ref _input, value); }
    int _hold;
    /// <summary>Combo: this binding only fires while this other input is held down (0 = no combo).</summary>
    public int HoldInput { get => _hold; set => Set(ref _hold, value); }
    public string Name { get => _name; set { if (Set(ref _name, value ?? "")) RaiseSummaries(); } }
    public Behavior Behavior { get => _behavior; set { if (Set(ref _behavior, value)) Raise(nameof(Summary)); } }
    /// <summary>Random pause between repetitions (WhileHeld / Toggle / RepeatCount).</summary>
    public int IntervalMin { get => _intervalMin; set => Set(ref _intervalMin, Math.Max(0, value)); }
    public int IntervalMax { get => _intervalMax; set => Set(ref _intervalMax, Math.Max(0, value)); }
    public int RepeatTimes { get => _repeat; set => Set(ref _repeat, Math.Clamp(value, 1, 100000)); }
    Overlap _overlap = Overlap.Ignore;
    /// <summary>Pressed again while running (e.g. several knob clicks): ignore, queue, or restart.</summary>
    public Overlap Overlap { get => _overlap; set => Set(ref _overlap, value); }

    public ObsList<MacroStep> Steps
    {
        get => _steps;
        set { _steps = value ?? new(); Hook(_steps); Raise(nameof(Steps)); RaiseSummaries(); ConfigStore.MarkDirty(); }
    }

    ObsList<MacroStep> _releaseSteps = new();
    /// <summary>Steps run when the key is let go (Behavior.PressAndRelease).</summary>
    public ObsList<MacroStep> ReleaseSteps
    {
        get => _releaseSteps;
        set
        {
            _releaseSteps = value ?? new();
            _releaseSteps.CollectionChanged += (_, _) => { Raise(nameof(IsReleaseEmpty)); RaiseSummaries(); };
            Raise(nameof(ReleaseSteps)); Raise(nameof(IsReleaseEmpty)); ConfigStore.MarkDirty();
        }
    }
    [JsonIgnore] public bool IsReleaseEmpty => ReleaseSteps.Count == 0;

    void Hook(ObsList<MacroStep> list)
    {
        list.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null) foreach (MacroStep s in e.NewItems) s.PropertyChanged += StepChanged;
            RaiseSummaries(); Raise(nameof(IsEmpty));
        };
        foreach (var s in list) s.PropertyChanged += StepChanged;
    }
    void StepChanged(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName == nameof(MacroStep.Summary)) RaiseSummaries(); }
    void RaiseSummaries() { Raise(nameof(Summary)); Raise(nameof(ActionSummary)); Raise(nameof(Detail)); }

    [JsonIgnore] public bool IsEmpty => Steps.Count == 0;

    /// <summary>Title shown on the key: the label if set, otherwise what it does.</summary>
    [JsonIgnore]
    public string Summary => !string.IsNullOrWhiteSpace(Name) ? Name : ActionSummary;

    /// <summary>What the steps do, e.g. "Tap Ctrl + C" or "Left click …".</summary>
    [JsonIgnore]
    public string ActionSummary
    {
        get
        {
            if (Steps.Count == 0) return "";
            var first = Steps.FirstOrDefault(s => s.Type != StepType.Delay) ?? Steps[0];
            return Steps.Count(s => s.Type != StepType.Delay) > 1 ? first.Summary + " …" : first.Summary;
        }
    }

    /// <summary>Second line on the key when a label is set (so changes to the steps are always visible).</summary>
    [JsonIgnore]
    public string Detail => string.IsNullOrWhiteSpace(Name) ? "" : ActionSummary;

    [JsonIgnore]
    public string BehaviorGlyph => Behavior switch
    {
        Behavior.WhileHeld => "⟳ held", Behavior.Toggle => "⟳ toggle", Behavior.RepeatCount => $"×{RepeatTimes}",
        Behavior.Hold => "⤓ hold", Behavior.ToggleHold => "⤓ toggle", Behavior.OnRelease => "on release",
        Behavior.PressAndRelease => "⇅ press/release", _ => ""
    };

    protected override void OnChanged(string? name)
    {
        if (name is nameof(Behavior) or nameof(RepeatTimes)) Raise(nameof(BehaviorGlyph));
    }
}

public class Mode : Obs
{
    string _name = "Mode";
    string _color = "#7C5CFF";
    public string Name { get => _name; set => Set(ref _name, value ?? ""); }
    public string Color { get => _color; set => Set(ref _color, value ?? "#7C5CFF"); }
    public ObsList<Binding> Bindings { get; set; } = new();

    public Binding? Find(int input, int hold = 0) => Bindings.FirstOrDefault(b => b.Input == input && b.HoldInput == hold);
    public Binding Get(int input, int hold = 0)
    {
        var b = Find(input, hold);
        if (b == null) { b = new Binding { Input = input, HoldInput = hold }; Bindings.Add(b); }
        return b;
    }

    /// <summary>Swaps everything two inputs do, including combos they trigger or are held for.</summary>
    public void SwapInputs(int a, int b)
    {
        if (a == b) return;
        int Map(int x) => x == a ? b : x == b ? a : x;
        foreach (var bd in Bindings)
        {
            bd.Input = Map(bd.Input);
            if (bd.HoldInput != 0) bd.HoldInput = Map(bd.HoldInput);
        }
    }

    /// <summary>Copies one input's own action (not its combos) onto another, replacing what was there.</summary>
    public void CopyInput(int from, int to)
    {
        if (from == to) return;
        var src = Find(from);
        var old = Find(to);
        if (old != null) Bindings.Remove(old);
        if (src == null) return;
        var copy = ConfigStore.DeepClone(src);
        copy.Input = to;
        Bindings.Add(copy);
    }

    /// <summary>True when some combo uses this input as the key you hold.</summary>
    public bool IsHolder(int input) => Bindings.Any(b => b.HoldInput == input && b.Steps.Count > 0);
}

public class Profile : Obs
{
    string _name = "Profile";
    bool _isDefault;
    public string Name { get => _name; set => Set(ref _name, value ?? ""); }
    public bool IsDefault { get => _isDefault; set => Set(ref _isDefault, value); }
    /// <summary>Executable names (e.g. "chrome.exe") that activate this profile when focused.</summary>
    public ObsList<string> Apps { get; set; } = new();
    public ObsList<Mode> Modes { get; set; } = new();
    string _onboard = "";
    /// <summary>Id of an on-board layout written to the keyboard while this profile is active ("" = app macros).</summary>
    public string OnboardLayoutId { get => _onboard; set => Set(ref _onboard, value ?? ""); }

    public bool Matches(string exe) =>
        Apps.Any(a => string.Equals(Normalize(a), Normalize(exe), StringComparison.OrdinalIgnoreCase));
    public static string Normalize(string exe)
    {
        exe = exe.Trim();
        return exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe : exe + ".exe";
    }
}

public class Settings : Obs
{
    bool _startWithWindows, _startMinimized, _closeToTray = true, _showOsd = true, _setupDone;
    int _ledMode;
    public bool StartWithWindows { get => _startWithWindows; set => Set(ref _startWithWindows, value); }
    public bool StartMinimized { get => _startMinimized; set => Set(ref _startMinimized, value); }
    public bool CloseToTray { get => _closeToTray; set => Set(ref _closeToTray, value); }
    public bool ShowOsd { get => _showOsd; set => Set(ref _showOsd, value); }
    public bool KeyboardSetupDone { get => _setupDone; set => Set(ref _setupDone, value); }
    public int LedMode { get => _ledMode; set => Set(ref _ledMode, value); }

    bool _standalone = true, _hideUnplugged = true, _partial = true;
    /// <summary>Store an approximation (waits dropped, repeats run once...) when a binding doesn't fit exactly.</summary>
    public bool PartialSaves { get => _partial; set => Set(ref _partial, value); }
    /// <summary>When MiniKeys closes, store the Default profile's simple actions on the keyboard itself.</summary>
    public bool StandaloneOnExit { get => _standalone; set => Set(ref _standalone, value); }
    /// <summary>Stay dormant (no tray icon, no keyboard hook) while the keyboard is unplugged.</summary>
    public bool HideWhenUnplugged { get => _hideUnplugged; set => Set(ref _hideUnplugged, value); }
    /// <summary>What we last wrote to each input on the keyboard (signature), to avoid needless flash writes.</summary>
    public System.Collections.Generic.Dictionary<int, string> StoredOnDevice { get; set; } = new();

    string _closedLayout = "";
    /// <summary>On-board layout kept on the keyboard while MiniKeys is closed ("" = automatic from the Default profile).</summary>
    public string ClosedLayoutId { get => _closedLayout; set => Set(ref _closedLayout, value ?? ""); }

    bool _runAsAdmin;
    /// <summary>Relaunch elevated so macros also reach apps/games that run as administrator.</summary>
    public bool RunAsAdmin { get => _runAsAdmin; set => Set(ref _runAsAdmin, value); }

    KeyboardModel _model = KeyboardModel.Keys3Knob1;
    /// <summary>Which variant of the 1189:8890 board is plugged in (they share one protocol).</summary>
    public KeyboardModel Model { get => _model; set => Set(ref _model, value); }
}

public class Config
{
    public int Version { get; set; } = 1;
    public Settings Settings { get; set; } = new();
    public ObsList<Profile> Profiles { get; set; } = new();
    public ObsList<OnboardLayout> OnboardLayouts { get; set; } = new();

    public OnboardLayout? Layout(string? id) => string.IsNullOrEmpty(id) ? null : OnboardLayouts.FirstOrDefault(l => l.Id == id);
}
