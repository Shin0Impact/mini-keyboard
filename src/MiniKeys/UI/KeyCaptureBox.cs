using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MiniKeys.Core;

namespace MiniKeys.UI;

/// <summary>Click it, then press a key or shortcut to capture it.</summary>
public sealed class KeyCaptureBox : Button
{
    public static readonly DependencyProperty KeyCodeProperty = DependencyProperty.Register(nameof(KeyCode), typeof(int), typeof(KeyCaptureBox),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((KeyCaptureBox)d).Refresh()));
    public static readonly DependencyProperty ModsProperty = DependencyProperty.Register(nameof(Mods), typeof(Mods), typeof(KeyCaptureBox),
        new FrameworkPropertyMetadata(Mods.None, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((KeyCaptureBox)d).Refresh()));
    public static readonly DependencyProperty AllowModsProperty = DependencyProperty.Register(nameof(AllowMods), typeof(bool), typeof(KeyCaptureBox), new PropertyMetadata(true));

    public int KeyCode { get => (int)GetValue(KeyCodeProperty); set => SetValue(KeyCodeProperty, value); }
    public Mods Mods { get => (Mods)GetValue(ModsProperty); set => SetValue(ModsProperty, value); }
    public bool AllowMods { get => (bool)GetValue(AllowModsProperty); set => SetValue(AllowModsProperty, value); }

    bool _capturing;
    int _lastModifier;

    public KeyCaptureBox()
    {
        SetResourceReference(StyleProperty, typeof(Button));
        HorizontalContentAlignment = HorizontalAlignment.Left;
        MinWidth = 150;
        Loaded += (_, _) => Refresh();
        ToolTip = "Click, then press the key or shortcut";
    }

    protected override void OnClick()
    {
        _capturing = !_capturing;
        _lastModifier = 0;
        if (_capturing) { Focus(); Content = "Press a key…"; BorderBrush = (System.Windows.Media.Brush)FindResource("Accent"); }
        else Refresh();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        if (_capturing) { _capturing = false; Refresh(); }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!_capturing) { base.OnPreviewKeyDown(e); return; }
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;
        if (KeyNames.IsModifier(vk))
        {
            _lastModifier = vk;
            Content = KeyNames.Combo(CurrentMods(), 0) + " + …";
            return;
        }
        // Modifiers held while capturing win; with none held, keep the ones toggled in the editor (e.g. Win for Win + D).
        var held = CurrentMods();
        Commit(!AllowMods ? Mods.None : held != Mods.None ? held : Mods, vk);
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        if (!_capturing) { base.OnPreviewKeyUp(e); return; }
        e.Handled = true;
        // A modifier pressed and released on its own = bind that modifier key itself (e.g. hold Shift).
        if (_lastModifier != 0 && Keyboard.Modifiers == ModifierKeys.None) Commit(Mods.None, _lastModifier);
    }

    void Commit(Mods mods, int vk)
    {
        _capturing = false;
        Mods = mods;
        KeyCode = vk;
        Refresh();
    }

    static Mods CurrentMods()
    {
        var m = Mods.None;
        var k = Keyboard.Modifiers;
        if (k.HasFlag(ModifierKeys.Control)) m |= Mods.Ctrl;
        if (k.HasFlag(ModifierKeys.Shift)) m |= Mods.Shift;
        if (k.HasFlag(ModifierKeys.Alt)) m |= Mods.Alt;
        if (k.HasFlag(ModifierKeys.Windows)) m |= Mods.Win;
        return m;
    }

    void Refresh()
    {
        if (_capturing) return;
        Content = KeyCode == 0 && Mods == Mods.None ? "Click to set key" : KeyNames.Combo(Mods, KeyCode);
        ClearValue(BorderBrushProperty);
    }
}
