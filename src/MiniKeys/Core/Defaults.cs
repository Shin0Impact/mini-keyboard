namespace MiniKeys.Core;

/// <summary>Starter configuration so the keyboard is useful (and shows off the features) on first run.</summary>
public static class Defaults
{
    public static Config Create()
    {
        var cfg = new Config();
        cfg.Profiles.Add(DefaultProfile());
        return cfg;
    }

    public static Profile DefaultProfile()
    {
        var p = new Profile { Name = "Default", IsDefault = true };

        // Laid out for the 3 key + 1 knob board; key 3 flips between modes.
        var main = new Mode { Name = "Main", Color = "#7C5CFF" };
        Media(main, InputIds.Knob1Left, MediaAction.VolumeDown);
        Media(main, InputIds.Knob1Right, MediaAction.VolumeUp);
        Media(main, InputIds.Knob1Press, MediaAction.PlayPause);
        Add(main, 1, "Copy", Behavior.OnPress, Tap(0x43, Mods.Ctrl));
        Add(main, 2, "Paste", Behavior.OnPress, Tap(0x56, Mods.Ctrl));
        Add(main, 3, "Next mode", Behavior.OnPress, new MacroStep { Type = StepType.SwitchMode, ModeTarget = ModeTarget.Next });
        p.Modes.Add(main);

        var game = new Mode { Name = "Gaming", Color = "#FF4D6D" };
        Media(game, InputIds.Knob1Left, MediaAction.VolumeDown);
        Media(game, InputIds.Knob1Right, MediaAction.VolumeUp);
        Media(game, InputIds.Knob1Press, MediaAction.Mute);
        var clicker = Add(game, 1, "Auto clicker", Behavior.Toggle,
            new MacroStep { Type = StepType.MouseClick, Button = MouseButton.Left, PressMin = 15, PressMax = 35 });
        clicker.IntervalMin = 60; clicker.IntervalMax = 140;
        var masher = Add(game, 2, "Mash E", Behavior.WhileHeld, Tap(0x45, Mods.None, 20, 40));
        masher.IntervalMin = 40; masher.IntervalMax = 90;
        Add(game, 3, "Next mode", Behavior.OnPress, new MacroStep { Type = StepType.SwitchMode, ModeTarget = ModeTarget.Next });
        p.Modes.Add(game);
        return p;
    }

    static MacroStep Tap(int vk, Mods mods = Mods.None, int pressMin = 30, int pressMax = 30) =>
        new() { Type = StepType.KeyTap, Key = vk, Mods = mods, PressMin = pressMin, PressMax = pressMax };

    static void Media(Mode m, int input, MediaAction a) =>
        Add(m, input, "", Behavior.OnPress, new MacroStep { Type = StepType.Media, Media = a });

    static Binding Add(Mode m, int input, string name, Behavior behavior, params MacroStep[] steps)
    {
        var b = m.Get(input);
        b.Name = name;
        b.Behavior = behavior;
        foreach (var s in steps) b.Steps.Add(s);
        return b;
    }
}
