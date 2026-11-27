using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using MiniKeys.Core;

namespace MiniKeys.UI;

/// <summary>Visible when the bound enum value is one of the comma separated names in the parameter.</summary>
public sealed class EnumInVisibility : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type t, object parameter, CultureInfo c)
    {
        var names = (parameter as string ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        bool hit = value != null && names.Contains(value.ToString());
        return hit ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class BoolVisibility : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        bool b = value switch { bool x => x, int i => i != 0, string s => !string.IsNullOrEmpty(s), null => false, _ => true };
        return b ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class HexBrush : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(value as string ?? "#7C5CFF")); }
        catch { return Brushes.MediumPurple; }
    }
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Friendly labels for enums shown in combo boxes.</summary>
public sealed class EnumLabel : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => Labels.Of(value);
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public static class Labels
{
    public static string Of(object? v) => v switch
    {
        StepType s => s switch
        {
            StepType.KeyTap => "Key press / shortcut", StepType.KeyDown => "Key down (hold)", StepType.KeyUp => "Key up (release)",
            StepType.TypeText => "Type text", StepType.MouseClick => "Mouse click", StepType.MouseDown => "Mouse button down",
            StepType.MouseUp => "Mouse button up", StepType.MouseMove => "Move mouse", StepType.Scroll => "Scroll wheel",
            StepType.Delay => "Wait / delay", StepType.Media => "Media & volume", StepType.Launch => "Open app / file / URL",
            StepType.SwitchMode => "Switch mode", StepType.StopAll => "Stop all macros",
            StepType.ReleaseAll => "Let go of held keys",
            StepType.MicMute => "Microphone mute", StepType.AudioOutput => "Audio output device", _ => s.ToString()
        },
        Behavior b => b switch
        {
            Behavior.OnPress => "Run once on press", Behavior.OnRelease => "Run once on release",
            Behavior.WhileHeld => "Repeat while held", Behavior.Toggle => "Toggle repeat (press to start / stop)",
            Behavior.RepeatCount => "Repeat N times", Behavior.Hold => "Hold down while key is held",
            Behavior.ToggleHold => "Toggle hold (press to hold / release)",
            Behavior.PressAndRelease => "Press does one thing, release does another", _ => b.ToString()
        },
        MediaAction m => m switch
        {
            MediaAction.VolumeUp => "Volume up", MediaAction.VolumeDown => "Volume down", MediaAction.Mute => "Mute",
            MediaAction.PlayPause => "Play / pause", MediaAction.Next => "Next track", MediaAction.Previous => "Previous track", _ => "Stop"
        },
        OnboardKind k => k switch
        {
            OnboardKind.None => "Nothing (stays an app key)",
            OnboardKind.Keys => "Keystrokes / shortcut",
            OnboardKind.Media => "Media / system key",
            _ => "Mouse action"
        },
        OnboardMedia om => OnboardKey.Labels(om),
        MicAction m => m switch { MicAction.Mute => "Mute", MicAction.Unmute => "Unmute", _ => "Toggle" },
        OutputAction o2 => o2 switch { OutputAction.Next => "Next device", OutputAction.Previous => "Previous device", _ => "Specific device" },
        Overlap o => o switch
        {
            Overlap.Ignore => "Ignore extra presses until it finishes",
            Overlap.Queue => "Queue them (run once per press)",
            _ => "Restart from the latest press"
        },
        ModeTarget m => m switch { ModeTarget.Next => "Next mode", ModeTarget.Previous => "Previous mode", _ => "Specific mode number" },
        MouseButton mb => mb switch { MouseButton.Back => "Back (X1)", MouseButton.Forward => "Forward (X2)", _ => mb.ToString() },
        null => "",
        _ => v.ToString() ?? ""
    };

    public static string BehaviorHelp(Behavior b) => b switch
    {
        Behavior.OnPress => "Runs the steps one time each time you press the key.",
        Behavior.OnRelease => "Runs the steps one time when you let go of the key.",
        Behavior.WhileHeld => "Runs the steps over and over while you hold the key, waiting a random time in the interval between runs.",
        Behavior.Toggle => "Press once to start repeating, press again to stop. Perfect for a button masher or auto clicker.",
        Behavior.RepeatCount => "Runs the steps a fixed number of times. Press again to cancel early.",
        Behavior.Hold => "Keys and mouse buttons in the steps stay held down for as long as you hold this key (a remap). A \"Switch mode\" step makes it a momentary mode: you're in that mode while holding, and back when you let go.",
        Behavior.ToggleHold => "Press once to hold the keys / mouse buttons down, press again to let go (auto-run, hold-to-aim...). With a \"Switch mode\" step: press to enter the mode, press again to go back.",
        Behavior.PressAndRelease => "Runs the steps below when you press the key, and the \"When released\" steps when you let go. The release steps always wait for the press steps to finish, even on a quick tap.",
        _ => ""
    };
}

public static class Lists
{
    public static StepType[] StepTypes { get; } = Enum.GetValues<StepType>();
    public static Behavior[] Behaviors { get; } = Enum.GetValues<Behavior>();
    public static MouseButton[] Buttons { get; } = Enum.GetValues<MouseButton>();
    public static MediaAction[] MediaActions { get; } = Enum.GetValues<MediaAction>();
    public static ModeTarget[] ModeTargets { get; } = Enum.GetValues<ModeTarget>();
    public static Overlap[] Overlaps { get; } = Enum.GetValues<Overlap>();
    public static MicAction[] MicActions { get; } = Enum.GetValues<MicAction>();
    public static OutputAction[] OutputActions { get; } = Enum.GetValues<OutputAction>();
    public static OnboardKind[] OnboardKinds { get; } = Enum.GetValues<OnboardKind>();
    public static OnboardMedia[] OnboardMedias { get; } = Enum.GetValues<OnboardMedia>();
}
