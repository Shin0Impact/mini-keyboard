using System.ComponentModel;
using System.Runtime.CompilerServices;
using MiniKeys.Core;

namespace MiniKeys.UI;

/// <summary>View model for one key / knob action on the device picture.</summary>
public sealed class TileVm : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Set<T>(ref T f, T v, [CallerMemberName] string? n = null)
    {
        if (Equals(f, v)) return;
        f = v;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    public TileVm(int id)
    {
        Id = id;
        Label = InputIds.Name(id);
        bool press = id is InputIds.Knob1Press or InputIds.Knob2Press;
        Glyph = id switch { InputIds.Knob1Left or InputIds.Knob2Left => "⟲", InputIds.Knob1Right or InputIds.Knob2Right => "⟳", _ => "●" };
        Size = press ? 80 : 56;
        GlyphSize = press ? 16 : 24;
    }

    public int Id { get; }
    public string Label { get; }
    public string Glyph { get; }
    public double Size { get; }
    public double GlyphSize { get; }

    Binding? _binding; bool _selected, _down, _running;
    public Binding? Binding { get => _binding; set => Set(ref _binding, value); }
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    public bool IsDown { get => _down; set => Set(ref _down, value); }
    public bool IsRunning { get => _running; set => Set(ref _running, value); }

    bool _dropTarget;
    /// <summary>Another tile is being dragged over this one.</summary>
    public bool IsDropTarget { get => _dropTarget; set => Set(ref _dropTarget, value); }

    int _combos;
    /// <summary>How many "hold another key + this" combos are set on this input.</summary>
    public int ComboCount { get => _combos; set { Set(ref _combos, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ComboText))); } }
    public string ComboText => _combos == 0 ? "" : _combos == 1 ? "+1 combo" : $"+{_combos} combos";
}
