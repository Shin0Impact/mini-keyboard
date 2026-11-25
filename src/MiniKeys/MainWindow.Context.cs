using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MiniKeys.Core;
using MiniKeys.UI;
using Binding = MiniKeys.Core.Binding;

namespace MiniKeys;

/// <summary>Right-click menus and drag-to-swap for keys, knob actions, profiles, modes and steps.</summary>
public partial class MainWindow
{
    // ================================================================ menu helpers
    static MenuItem Item(string header, Action onClick, bool enabled = true)
    {
        var i = new MenuItem { Header = header, IsEnabled = enabled };
        i.Click += (_, _) => onClick();
        return i;
    }

    static MenuItem Sub(string header, params object[] children)
    {
        var i = new MenuItem { Header = header, IsEnabled = children.Length > 0 };
        foreach (var c in children) i.Items.Add(c);
        return i;
    }

    /// <summary>Non-clickable heading row (not "disabled", so it isn't greyed out).</summary>
    static MenuItem Title(string text) => new()
    {
        Header = text, IsHitTestVisible = false, Focusable = false, FontWeight = FontWeights.SemiBold,
        Foreground = (Brush)Application.Current.FindResource("SubText")
    };

    static void Open(ContextMenu menu, UIElement target)
    {
        menu.PlacementTarget = target;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    static Binding? _bindingClipboard;
    static MacroStep? _stepClipboard;

    /// <summary>Re-reads every tile's binding from the current mode after bulk changes (swap, copy, clear...).</summary>
    void RefreshTiles()
    {
        foreach (var t in _tiles.Values) t.Binding = _mode?.Find(t.Id);
        RefreshComboCounts();
        if (_selected != null) Select(_selected, _mode?.Find(_selected.Id, _hold) != null ? _hold : 0);
    }

    System.Collections.Generic.List<int> OtherInputs(int self) => InputIds.For(_cfg.Settings.Model).Where(i => i != self).ToList();

    // ================================================================ key / knob tiles
    void Tile_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not TileVm t || _mode == null) return;
        e.Handled = true;
        var b = _mode.Find(t.Id);
        bool has = b is { Steps.Count: > 0 };
        var others = OtherInputs(t.Id);
        var menu = new ContextMenu();
        menu.Items.Add(Title(InputIds.Name(t.Id) + (has ? $" · {b!.Summary}" : "")));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Edit", () => Select(t)));
        menu.Items.Add(Item("Test (runs in 3 s)", () => { Select(t); Test_Click(new Button(), new RoutedEventArgs()); }, has));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Copy action", () => _bindingClipboard = ConfigStore.DeepClone(b!), has));
        menu.Items.Add(Item("Paste action", () =>
        {
            var old = _mode.Find(t.Id);
            if (old != null) _mode.Bindings.Remove(old);
            var copy = ConfigStore.DeepClone(_bindingClipboard!);
            copy.Input = t.Id; copy.HoldInput = 0;
            _mode.Bindings.Add(copy);
            RefreshTiles();
            Select(t);
        }, _bindingClipboard != null));
        menu.Items.Add(Sub("Swap with", others.Select(o => (object)Item(InputIds.Name(o), () => { _mode.SwapInputs(t.Id, o); RefreshTiles(); })).ToArray()));
        menu.Items.Add(Sub("Copy to", others.Select(o => (object)Item(InputIds.Name(o), () => { _mode.CopyInput(t.Id, o); RefreshTiles(); }, has)).ToArray()));
        var holders = others.Where(o => !InputIds.IsRotation(o)).ToList();
        if (holders.Count > 0)
            menu.Items.Add(Sub("Combo: while holding", holders.Select(h =>
                (object)Item(InputIds.Name(h) + (_mode.Find(t.Id, h) is { Steps.Count: > 0 } ? "   ●" : ""), () => Select(t, h))).ToArray()));
        if (_profile != null && _profile.Modes.Count > 1)
            menu.Items.Add(Sub("Copy to mode", _profile.Modes.Where(m => m != _mode).Select(m => (object)Item(m.Name, () =>
            {
                var old = m.Find(t.Id);
                if (old != null) m.Bindings.Remove(old);
                var copy = ConfigStore.DeepClone(b!);
                m.Bindings.Add(copy);
            }, has)).ToArray()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Clear", () =>
        {
            foreach (var x in _mode.Bindings.Where(x => x.Input == t.Id && x.HoldInput == 0).ToList()) _mode.Bindings.Remove(x);
            RefreshTiles();
        }, has));
        Open(menu, (UIElement)sender);
    }

    // ================================================================ drag to swap (Ctrl = copy)
    Point? _dragStart;
    TileVm? _dragTile;
    const string DragFormat = "MiniKeys.Tile";

    void Tile_PreviewDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _dragTile = ((FrameworkElement)sender).Tag as TileVm;
    }

    void Tile_PreviewMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not Point start || _dragTile == null || e.LeftButton != MouseButtonState.Pressed) return;
        var d = e.GetPosition(this) - start;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var tile = _dragTile;
        _dragStart = null;
        try { DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(DragFormat, tile), DragDropEffects.Move | DragDropEffects.Copy); }
        finally { foreach (var t in _tiles.Values) t.IsDropTarget = false; _dragTile = null; }
    }

    TileVm? DropTarget(object sender, DragEventArgs e) =>
        e.Data.GetData(DragFormat) is TileVm src && ((FrameworkElement)sender).Tag is TileVm dst && src != dst ? dst : null;

    void Tile_DragOver(object sender, DragEventArgs e)
    {
        var dst = DropTarget(sender, e);
        e.Effects = dst == null ? DragDropEffects.None : (e.KeyStates & DragDropKeyStates.ControlKey) != 0 ? DragDropEffects.Copy : DragDropEffects.Move;
        if (dst != null) dst.IsDropTarget = true;
        e.Handled = true;
    }

    void Tile_DragLeave(object sender, DragEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is TileVm t) t.IsDropTarget = false;
    }

    void Tile_Drop(object sender, DragEventArgs e)
    {
        var dst = DropTarget(sender, e);
        if (dst == null || _mode == null || e.Data.GetData(DragFormat) is not TileVm src) return;
        dst.IsDropTarget = false;
        bool copy = (e.KeyStates & DragDropKeyStates.ControlKey) != 0;
        if (copy) _mode.CopyInput(src.Id, dst.Id); else _mode.SwapInputs(src.Id, dst.Id);
        RefreshTiles();
        Select(dst);
        EditorSub.Text = copy ? $"Copied from {InputIds.Name(src.Id)}" : $"Swapped with {InputIds.Name(src.Id)}";
        e.Handled = true;
    }

    // ================================================================ profiles
    void ProfileList_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(ProfileList, (DependencyObject)e.OriginalSource) is not ListBoxItem { DataContext: Profile p }) return;
        e.Handled = true;
        ProfileList.SelectedItem = p;
        bool locked = _engine.LockedProfile == p;
        var menu = new ContextMenu();
        menu.Items.Add(Title(p.Name));
        menu.Items.Add(new Separator());
        menu.Items.Add(locked
            ? Item("Follow the focused app again", () => _engine.LockProfile(null))
            : Item("Use this profile everywhere (lock)", () => _engine.LockProfile(p)));
        menu.Items.Add(Item("Rename", () => { ProfileName.Focus(); ProfileName.SelectAll(); }));
        if (!p.IsDefault)
            menu.Items.Add(Sub("Add running app", AppWatcher.RunningApps().Select(exe => (object)Item(exe, () => AddApp(exe))).ToArray()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Duplicate", () => DupProfile_Click(this, new RoutedEventArgs())));
        menu.Items.Add(Item("Export…", () => ExportProfile_Click(this, new RoutedEventArgs())));
        menu.Items.Add(Item("Delete", () => DeleteProfile_Click(this, new RoutedEventArgs()), !p.IsDefault));
        Open(menu, ProfileList);
    }

    // ================================================================ modes
    void ModeList_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(ModeList, (DependencyObject)e.OriginalSource) is not ListBoxItem { DataContext: Mode m } || _profile == null) return;
        e.Handled = true;
        ModeList.SelectedItem = m;
        int idx = _profile.Modes.IndexOf(m);
        var menu = new ContextMenu();
        menu.Items.Add(Title(m.Name));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Rename", FocusModeName));
        menu.Items.Add(Sub("Color", Palette.Select(hex =>
        {
            var i = Item("●  " + hex, () => { m.Color = hex; RefreshStatus(); });
            try { i.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); } catch { }
            return (object)i;
        }).ToArray()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Move left", () => ModeLeft_Click(this, new RoutedEventArgs()), idx > 0));
        menu.Items.Add(Item("Move right", () => ModeRight_Click(this, new RoutedEventArgs()), idx < _profile.Modes.Count - 1));
        menu.Items.Add(Item("Duplicate", () => DupMode_Click(this, new RoutedEventArgs())));
        menu.Items.Add(Item("Delete", () => DeleteMode_Click(this, new RoutedEventArgs()), _profile.Modes.Count > 1));
        Open(menu, ModeList);
    }

    /// <summary>Clicking a mode pill both opens it for editing and makes it the active mode.</summary>
    void ModeList_Click(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(ModeList, (DependencyObject)e.OriginalSource) is not ListBoxItem { DataContext: Mode m } || _profile == null) return;
        _engine.SetMode(_profile, _profile.Modes.IndexOf(m));
    }

    void FocusModeName()
    {
        if (ModePanel.Children.OfType<TextBox>().FirstOrDefault() is { } box) { box.Focus(); box.SelectAll(); }
    }

    // ================================================================ steps
    void Step_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not MacroStep step || _binding == null) return;
        e.Handled = true;
        if (ListOf(step) is not { } steps) return;
        int i = steps.IndexOf(step);
        MenuItem Fwd(string header, RoutedEventHandler h, bool enabled = true)
        {
            var it = new MenuItem { Header = header, Tag = step, IsEnabled = enabled };
            it.Click += h;
            return it;
        }
        var menu = new ContextMenu();
        menu.Items.Add(Title($"Step {i + 1} · {step.Summary}"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Fwd("Move up", StepUp_Click, i > 0));
        menu.Items.Add(Fwd("Move down", StepDown_Click, i < steps.Count - 1));
        menu.Items.Add(Fwd("Duplicate", StepDup_Click));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Copy step", () => _stepClipboard = step.Clone()));
        menu.Items.Add(Item("Paste step below", () => steps.Insert(steps.IndexOf(step) + 1, _stepClipboard!.Clone()), _stepClipboard != null));
        menu.Items.Add(Sub("Insert step above", Lists.StepTypes.Select(tp => (object)Item(Labels.Of(tp), () => steps.Insert(steps.IndexOf(step), NewStep(tp)))).ToArray()));
        menu.Items.Add(Sub("Insert step below", Lists.StepTypes.Select(tp => (object)Item(Labels.Of(tp), () => steps.Insert(steps.IndexOf(step) + 1, NewStep(tp)))).ToArray()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Fwd("Delete", StepDel_Click));
        Open(menu, (UIElement)sender);
    }
}
