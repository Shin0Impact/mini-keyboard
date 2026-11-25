using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MiniKeys.Core;

namespace MiniKeys.UI;

/// <summary>A key / knob action in the on-board picture.</summary>
public sealed class OnboardTileVm : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    public OnboardTileVm(int id)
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

    OnboardKey? _key;
    public OnboardKey? Key
    {
        get => _key;
        set
        {
            if (_key != null) _key.PropertyChanged -= KeyChanged;
            _key = value;
            if (_key != null) _key.PropertyChanged += KeyChanged;
            Raise(nameof(Summary));
        }
    }
    void KeyChanged(object? s, PropertyChangedEventArgs e) { if (e.PropertyName == nameof(OnboardKey.Summary)) Raise(nameof(Summary)); }
    public string Summary => _key?.Summary ?? "";

    bool _sel;
    public bool IsSelected { get => _sel; set { _sel = value; Raise(); } }
}

/// <summary>Editor for on-board layouts: what the keyboard does by itself, within its memory limits.</summary>
public partial class OnboardPage : UserControl
{
    readonly Dictionary<int, OnboardTileVm> _tiles = new();
    readonly List<OnboardTileVm> _keyTiles = new();
    Config _cfg = null!;
    OnboardLayout? _layout;
    OnboardTileVm? _selected;
    bool _fillingClosed;

    public OnboardPage()
    {
        InitializeComponent();
        foreach (var id in InputIds.All) _tiles[id] = new OnboardTileVm(id);
    }

    /// <summary>Called by the main window once the app's config is loaded.</summary>
    public void Init(Config cfg)
    {
        _cfg = cfg;
        LayoutList.ItemsSource = cfg.OnboardLayouts;
        cfg.OnboardLayouts.CollectionChanged += (_, _) => { RefreshEmptyHint(); FillClosedCombo(); };
        cfg.Settings.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Settings.Model)) Dispatcher.BeginInvoke(BuildDevice); };
        BuildDevice();
        FillClosedCombo();
        RefreshEmptyHint();
        if (cfg.OnboardLayouts.Count > 0) LayoutList.SelectedIndex = 0; else ShowLayout(null);
    }

    void RefreshEmptyHint() => NoLayouts.Visibility = _cfg.OnboardLayouts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    void BuildDevice()
    {
        var model = _cfg.Settings.Model;
        int keys = InputIds.KeyCount(model), knobs = InputIds.KnobCount(model);
        _keyTiles.Clear();
        for (int id = 1; id <= keys; id++) _keyTiles.Add(_tiles[id]);
        var panel = new FrameworkElementFactory(typeof(UniformGrid));
        panel.SetValue(UniformGrid.ColumnsProperty, keys <= 6 ? 3 : 4);
        KeyGrid.ItemsPanel = new ItemsPanelTemplate(panel);
        KeyGrid.ItemsSource = null;
        KeyGrid.ItemsSource = _keyTiles;

        KnobPanel.Children.Clear();
        var template = (DataTemplate)FindResource("ObKnob");
        var all = new[] { (knobs == 1 ? "KNOB" : "KNOB 1", new[] { 13, 14, 15 }), ("KNOB 2", new[] { 16, 17, 18 }) };
        foreach (var (title, ids) in all.Take(knobs))
        {
            var box = new StackPanel { Margin = new Thickness(8, 0, 8, 0) };
            box.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("Caption"), HorizontalAlignment = HorizontalAlignment.Center });
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var id in ids) row.Children.Add(new ContentControl { Content = _tiles[id], ContentTemplate = template });
            box.Children.Add(row);
            KnobPanel.Children.Add(box);
        }
    }

    // ================================================================ layouts
    void LayoutList_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowLayout(LayoutList.SelectedItem as OnboardLayout);

    void ShowLayout(OnboardLayout? layout)
    {
        _layout = layout;
        LayoutPanel.DataContext = layout;
        LayoutPanel.Visibility = layout == null ? Visibility.Collapsed : Visibility.Visible;
        foreach (var t in _tiles.Values) t.Key = layout?.Find(t.Id);
        RefreshUsedBy();
        if (layout == null) { Editor.Visibility = Visibility.Collapsed; EditorEmpty.Visibility = Visibility.Visible; return; }
        Select(_selected ?? _tiles[1]);
    }

    void RefreshUsedBy()
    {
        if (_layout == null) return;
        var users = _cfg.Profiles.Where(p => p.OnboardLayoutId == _layout.Id).Select(p => p.Name).ToList();
        if (_cfg.Settings.ClosedLayoutId == _layout.Id) users.Add("MiniKeys closed");
        UsedBy.Text = users.Count == 0
            ? "Not used yet. Assign it to a profile (Macros tab → profile → Keyboard memory)."
            : "Used by: " + string.Join(", ", users);
    }

    void NewLayout_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var blank = new MenuItem { Header = "Blank layout" };
        blank.Click += (_, _) => AddLayout(new OnboardLayout { Name = "New layout" });
        menu.Items.Add(blank);
        var from = new MenuItem { Header = "Start from a mode (keeps what fits)" };
        foreach (var p in _cfg.Profiles)
            foreach (var m in p.Modes)
            {
                var item = new MenuItem { Header = $"{p.Name} · {m.Name}" };
                item.Click += (_, _) => AddLayout(OnboardLayout.FromMode(m, _cfg.Settings.Model, $"{p.Name} · {m.Name}"));
                from.Items.Add(item);
            }
        menu.Items.Add(from);
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
    }

    void AddLayout(OnboardLayout l)
    {
        _cfg.OnboardLayouts.Add(l);
        LayoutList.SelectedItem = l;
    }

    void DupLayout_Click(object sender, RoutedEventArgs e)
    {
        if (_layout == null) return;
        var copy = ConfigStore.DeepClone(_layout);
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = _layout.Name + " copy";
        AddLayout(copy);
    }

    void DeleteLayout_Click(object sender, RoutedEventArgs e)
    {
        if (_layout == null) return;
        if (MessageBox.Show(Window.GetWindow(this), $"Delete the on-board layout \"{_layout.Name}\"? Profiles using it go back to app macros.",
                "MiniKeys", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        foreach (var p in _cfg.Profiles.Where(p => p.OnboardLayoutId == _layout.Id)) p.OnboardLayoutId = "";
        if (_cfg.Settings.ClosedLayoutId == _layout.Id) _cfg.Settings.ClosedLayoutId = "";
        _cfg.OnboardLayouts.Remove(_layout);
        LayoutList.SelectedIndex = _cfg.OnboardLayouts.Count > 0 ? 0 : -1;
        if (_cfg.OnboardLayouts.Count == 0) ShowLayout(null);
        App.Current.ScheduleKeyboardSync();
    }

    // ================================================================ closed-app layout
    void FillClosedCombo()
    {
        _fillingClosed = true;
        ClosedCombo.Items.Clear();
        ClosedCombo.Items.Add(new ComboBoxItem { Content = "Automatic (simple actions of Default)", Tag = "" });
        foreach (var l in _cfg.OnboardLayouts) ClosedCombo.Items.Add(new ComboBoxItem { Content = l.Name, Tag = l.Id });
        ClosedCombo.SelectedItem = ClosedCombo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == _cfg.Settings.ClosedLayoutId) ?? ClosedCombo.Items[0];
        _fillingClosed = false;
    }

    void ClosedCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingClosed || ClosedCombo.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        _cfg.Settings.ClosedLayoutId = id;
        RefreshUsedBy();
    }

    // ================================================================ editor
    void Tile_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is OnboardTileVm t) Select(t);
    }

    void Select(OnboardTileVm t)
    {
        if (_selected != null) _selected.IsSelected = false;
        _selected = t;
        t.IsSelected = true;
        if (_layout == null) return;
        var key = _layout.Get(t.Id); // empty (None) keys are harmless: they stay app keys
        key.PropertyChanged -= KeyEdited;
        key.PropertyChanged += KeyEdited;
        t.Key = key;
        Editor.DataContext = key;
        EditorTitle.Text = InputIds.Name(t.Id);
        EditorSub.Text = _layout.Name;
        Editor.Visibility = Visibility.Visible;
        EditorEmpty.Visibility = Visibility.Collapsed;
    }

    /// <summary>Editing the layout that's live right now: re-sync once the edits settle (one write, not one per click).</summary>
    void KeyEdited(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(OnboardKey.Summary) && e.PropertyName != nameof(OnboardKey.Kind)) return;
        if (_layout != null && App.Current.Engine.ActiveProfile.OnboardLayoutId == _layout.Id) App.Current.ScheduleKeyboardSync(2500);
    }

    void AddStroke_Click(object sender, RoutedEventArgs e)
    {
        if (Editor.DataContext is OnboardKey k && k.CanAddStroke) k.Strokes.Add(new OnboardStroke());
    }

    void RemoveStroke_Click(object sender, RoutedEventArgs e)
    {
        if (Editor.DataContext is OnboardKey k && ((FrameworkElement)sender).Tag is OnboardStroke s) k.Strokes.Remove(s);
    }

    async void WriteNow_Click(object sender, RoutedEventArgs e)
    {
        if (_layout == null) return;
        var layout = _layout;
        WriteStatus.Text = "Writing to the keyboard…";
        try
        {
            int n = await Task.Run(() => DeviceSync.EnsureLayout(_cfg, layout));
            WriteStatus.Text = $"Stored: {n} input(s) now come from the keyboard itself. It switches back to the active profile's setup the next time profiles change.";
        }
        catch (Exception ex) { WriteStatus.Text = ex.Message; }
    }

    /// <summary>Re-read after outside changes (e.g. profile assignments).</summary>
    public void Refresh()
    {
        RefreshUsedBy();
        FillClosedCombo();
    }
}
