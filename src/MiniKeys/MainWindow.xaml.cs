using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using MiniKeys.Core;
using MiniKeys.Device;
using MiniKeys.UI;
using Binding = MiniKeys.Core.Binding;

namespace MiniKeys;

public partial class MainWindow : Window
{
    static readonly string[] Palette = { "#7C5CFF", "#FF4D6D", "#2ED47A", "#FFB547", "#3DB8FF", "#FF7AE0", "#9AA3B8" };

    readonly App _app = App.Current;
    readonly Config _cfg;
    readonly Engine _engine;
    readonly List<TileVm> _keyTiles = new();
    readonly Dictionary<int, TileVm> _tiles = new();
    Profile? _profile;
    Mode? _mode;
    TileVm? _selected;
    Binding? _binding;
    bool _forceClose, _toldAboutTray;

    public MainWindow()
    {
        InitializeComponent();
        _cfg = _app.Config;
        _engine = _app.Engine;

        foreach (var id in InputIds.All) _tiles[id] = new TileVm(id);
        BuildDevice();
        _cfg.Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Settings.Model)) Dispatcher.BeginInvoke(BuildDevice);
        };

        OnboardTab.Init(_cfg);
        ColorSwatches.ItemsSource = Palette;
        ProfileList.ItemsSource = _cfg.Profiles;
        SettingsOverlay.DataContext = _cfg.Settings;
        SetupBanner.Visibility = _cfg.Settings.KeyboardSetupDone ? Visibility.Collapsed : Visibility.Visible;

        ProfileList.SelectedItem = _engine.ActiveProfile;
        SetConnected(_app.Listener.Connected);
        RefreshStatus();
        Select(_tiles[1]);
    }

    /// <summary>Draws only the keys / knobs that exist on the selected keyboard model.</summary>
    void BuildDevice()
    {
        var model = _cfg.Settings.Model;
        int keys = InputIds.KeyCount(model), knobs = InputIds.KnobCount(model);

        _keyTiles.Clear();
        for (int id = 1; id <= keys; id++) _keyTiles.Add(_tiles[id]);
        var panel = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.UniformGrid));
        panel.SetValue(System.Windows.Controls.Primitives.UniformGrid.ColumnsProperty, keys <= 6 ? 3 : 4);
        KeyGrid.ItemsPanel = new ItemsPanelTemplate(panel);
        KeyGrid.ItemsSource = null;
        KeyGrid.ItemsSource = _keyTiles;

        KnobPanel.Children.Clear();
        var template = (DataTemplate)FindResource("KnobPartTemplate");
        var all = new[] { (knobs == 1 ? "KNOB" : "KNOB 1", new[] { 13, 14, 15 }), ("KNOB 2", new[] { 16, 17, 18 }) };
        foreach (var (title, ids) in all.Take(knobs))
        {
            var box = new StackPanel { Margin = new Thickness(8, 0, 8, 0) };
            box.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("Caption"), HorizontalAlignment = HorizontalAlignment.Center });
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var id in ids)
                row.Children.Add(new ContentControl { Content = _tiles[id], ContentTemplate = template, VerticalAlignment = VerticalAlignment.Center });
            box.Children.Add(row);
            KnobPanel.Children.Add(box);
        }
    }

    // ================================================================ window chrome
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        int on = 1;
        Native.Win32.DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); // immersive dark mode
        int caption = 0x0016100E;                                            // BGR of the background
        Native.Win32.DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_forceClose) return;
        e.Cancel = true;
        if (_cfg.Settings.CloseToTray)
        {
            Hide();
            if (!_toldAboutTray)
            {
                _toldAboutTray = true;
                _app.Notify("MiniKeys is still running", "Your keyboard keeps working. Open MiniKeys from the tray icon.");
            }
        }
        else Dispatcher.BeginInvoke(() => _app.ExitApp());
    }

    public void ForceClose() { _forceClose = true; Close(); }

    // ================================================================ status
    public void SetConnected(bool connected)
    {
        ConnDot.Fill = (Brush)FindResource(connected ? "Good" : "Bad");
        ConnText.Text = connected ? "Keyboard connected" : "Keyboard not found";
        ConnPill.Background = new SolidColorBrush(connected ? Color.FromArgb(0x22, 0x2E, 0xD4, 0x7A) : Color.FromArgb(0x22, 0xFF, 0x5A, 0x6A));
    }

    public void RefreshStatus()
    {
        var p = _engine.ActiveProfile;
        var m = _engine.ActiveMode;
        var onboard = _cfg.Layout(p.OnboardLayoutId);
        ActiveText.Text = $"{p.Name} · {m?.Name ?? "-"}{(onboard != null ? "  ·  ⌨ " + onboard.Name : "")}{(_engine.LockedProfile != null ? "  🔒" : "")}";
        ActiveApp.Text = string.IsNullOrEmpty(_engine.ForegroundExe) ? "" : _engine.ForegroundExe;
        try { ActiveDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(m?.Color ?? "#7C5CFF")); } catch { }
        PauseToggle.IsChecked = _engine.Paused;
        // Viewing the active profile: keep the highlighted pill on the active mode (e.g. after a key switched it).
        if (_profile != null && ReferenceEquals(_profile, p) && ModeList.SelectedIndex != _engine.ActiveModeIndex)
            ModeList.SelectedIndex = _engine.ActiveModeIndex;
        AdminPill.Visibility = Elevation.IsElevated ? Visibility.Visible : Visibility.Collapsed;
        AdminBanner.Visibility = _engine.ForegroundBlocked ? Visibility.Visible : Visibility.Collapsed;
        AdminBannerTitle.Text = $"{_engine.ForegroundExe} runs as administrator";
        RefreshRunning();
    }

    public void RefreshRunning()
    {
        foreach (var t in _tiles.Values) t.IsRunning = _engine.IsRunning(t.Id);
        StopAllBtn.IsEnabled = _engine.RunningCount > 0;
    }

    public async void FlashInput(int id, bool down)
    {
        if (!_tiles.TryGetValue(id, out var t)) return;
        if (down) { t.IsDown = true; return; }
        await Task.Delay(InputIds.IsRotation(id) ? 140 : 0);
        t.IsDown = false;
    }

    void Pause_Click(object sender, RoutedEventArgs e) => _engine.Paused = PauseToggle.IsChecked == true;
    void StopAll_Click(object sender, RoutedEventArgs e) => _engine.StopAll();

    // ================================================================ profiles
    void ProfileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _profile = ProfileList.SelectedItem as Profile;
        if (_profile == null) { if (_cfg.Profiles.Count > 0) ProfileList.SelectedIndex = 0; return; }
        ProfilePanel.DataContext = _profile;
        AppsSection.Visibility = _profile.IsDefault ? Visibility.Collapsed : Visibility.Visible;
        DefaultHint.Visibility = _profile.IsDefault ? Visibility.Visible : Visibility.Collapsed;
        DeleteProfileBtn.IsEnabled = !_profile.IsDefault;
        ProfileName.IsEnabled = true;
        FillProfileMemoryCombo();
        ModeList.ItemsSource = _profile.Modes;
        int idx = ReferenceEquals(_profile, _engine.ActiveProfile) ? _engine.ActiveModeIndex : 0;
        ModeList.SelectedIndex = Math.Clamp(idx, 0, _profile.Modes.Count - 1);
    }

    // ---------------- tabs
    void TabMacros_Click(object sender, RoutedEventArgs e) => ShowTab(onboard: false);
    void TabOnboard_Click(object sender, RoutedEventArgs e) => ShowTab(onboard: true);

    void ShowTab(bool onboard)
    {
        TabMacros.IsChecked = !onboard;
        TabOnboard.IsChecked = onboard;
        MacroPage.Visibility = onboard ? Visibility.Collapsed : Visibility.Visible;
        OnboardTab.Visibility = onboard ? Visibility.Visible : Visibility.Collapsed;
        if (onboard) OnboardTab.Refresh(); else if (_profile != null) FillProfileMemoryCombo();
    }

    // ---------------- per-profile keyboard memory
    bool _fillingMemory;
    void FillProfileMemoryCombo()
    {
        if (_profile == null) return;
        _fillingMemory = true;
        ProfileMemoryCombo.Items.Clear();
        ProfileMemoryCombo.Items.Add(new ComboBoxItem { Content = "App macros", Tag = "" });
        foreach (var l in _cfg.OnboardLayouts) ProfileMemoryCombo.Items.Add(new ComboBoxItem { Content = "On-board: " + l.Name, Tag = l.Id });
        ProfileMemoryCombo.SelectedItem = ProfileMemoryCombo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == _profile.OnboardLayoutId)
                                          ?? ProfileMemoryCombo.Items[0];
        _fillingMemory = false;
    }

    void ProfileMemoryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingMemory || _profile == null || ProfileMemoryCombo.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        _profile.OnboardLayoutId = id;
        if (ReferenceEquals(_profile, _engine.ActiveProfile)) _app.ScheduleKeyboardSync(300);
    }

    void AddProfile_Click(object sender, RoutedEventArgs e)
    {
        var p = new Profile { Name = "New profile" };
        p.Modes.Add(new Mode { Name = "Main", Color = Palette[0] });
        _cfg.Profiles.Add(p);
        ProfileList.SelectedItem = p;
        NewApp.Focus();
    }

    void DupProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_profile == null) return;
        var copy = ConfigStore.DeepClone(_profile);
        copy.Name = _profile.Name + " copy";
        copy.IsDefault = false;
        _cfg.Profiles.Add(copy);
        ProfileList.SelectedItem = copy;
    }

    void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_profile == null || _profile.IsDefault) return;
        if (MessageBox.Show(this, $"Delete the profile \"{_profile.Name}\"?", "MiniKeys", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _cfg.Profiles.Remove(_profile);
        ProfileList.SelectedIndex = 0;
        _engine.Reevaluate();
    }

    void ExportProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_profile == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "MiniKeys profile (*.json)|*.json", FileName = _profile.Name + ".minikeys.json" };
        if (dlg.ShowDialog(this) == true) File.WriteAllText(dlg.FileName, ConfigStore.ToJson(_profile));
    }

    void ImportProfile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "MiniKeys profile (*.json)|*.json|All files|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var p = ConfigStore.FromJson<Profile>(File.ReadAllText(dlg.FileName)) ?? throw new InvalidDataException("Empty file");
            p.IsDefault = false;
            if (p.Modes.Count == 0) p.Modes.Add(new Mode { Name = "Main" });
            _cfg.Profiles.Add(p);
            ProfileList.SelectedItem = p;
            _engine.Reevaluate();
        }
        catch (Exception ex) { MessageBox.Show(this, "Could not import that file:\n" + ex.Message, "MiniKeys", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    void AddApp(string exe)
    {
        if (_profile == null || string.IsNullOrWhiteSpace(exe)) return;
        exe = Profile.Normalize(exe);
        if (!_profile.Apps.Any(a => string.Equals(Profile.Normalize(a), exe, StringComparison.OrdinalIgnoreCase))) _profile.Apps.Add(exe);
        NewApp.Text = "";
        _engine.Reevaluate();
    }

    void AddApp_Click(object sender, RoutedEventArgs e) => AddApp(NewApp.Text);
    void NewApp_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) AddApp(NewApp.Text); }

    void RemoveApp_Click(object sender, RoutedEventArgs e)
    {
        if (_profile != null && ((FrameworkElement)sender).Tag is string s) { _profile.Apps.Remove(s); _engine.Reevaluate(); }
    }

    void RunningApps_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var exe in AppWatcher.RunningApps())
        {
            var item = new MenuItem { Header = exe };
            item.Click += (_, _) => AddApp(exe);
            menu.Items.Add(item);
        }
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
    }

    // ================================================================ modes
    void ModeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _mode = ModeList.SelectedItem as Mode;
        ModePanel.DataContext = _mode;
        foreach (var t in _tiles.Values) t.Binding = _mode?.Find(t.Id);
        RefreshComboCounts();
        if (_selected != null) Select(_selected);
    }

    void AddMode_Click(object sender, RoutedEventArgs e)
    {
        if (_profile == null) return;
        var m = new Mode { Name = $"Mode {_profile.Modes.Count + 1}", Color = Palette[_profile.Modes.Count % Palette.Length] };
        // Keep a way to switch modes on the new mode: copy knob 2 press if it switches modes.
        var sw = _mode?.Find(InputIds.Knob2Press);
        if (sw != null && sw.Steps.Any(s => s.Type == StepType.SwitchMode)) m.Bindings.Add(ConfigStore.DeepClone(sw));
        _profile.Modes.Add(m);
        ModeList.SelectedItem = m;
    }

    void DupMode_Click(object sender, RoutedEventArgs e)
    {
        if (_profile == null || _mode == null) return;
        var copy = ConfigStore.DeepClone(_mode);
        copy.Name = _mode.Name + " copy";
        _profile.Modes.Insert(_profile.Modes.IndexOf(_mode) + 1, copy);
        ModeList.SelectedItem = copy;
    }

    void DeleteMode_Click(object sender, RoutedEventArgs e)
    {
        if (_profile == null || _mode == null || _profile.Modes.Count <= 1) return;
        if (MessageBox.Show(this, $"Delete the mode \"{_mode.Name}\" and all its bindings?", "MiniKeys", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        int i = _profile.Modes.IndexOf(_mode);
        _profile.Modes.Remove(_mode);
        ModeList.SelectedIndex = Math.Max(0, i - 1);
        _engine.Reevaluate();
    }

    void MoveMode(int delta)
    {
        if (_profile == null || _mode == null) return;
        int i = _profile.Modes.IndexOf(_mode), j = i + delta;
        if (j < 0 || j >= _profile.Modes.Count) return;
        _profile.Modes.Move(i, j);
        ModeList.SelectedItem = _mode;
    }
    void ModeLeft_Click(object sender, RoutedEventArgs e) => MoveMode(-1);
    void ModeRight_Click(object sender, RoutedEventArgs e) => MoveMode(1);

    void ModeMore_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        void Add(string text, RoutedEventHandler h, bool enabled = true)
        {
            var i = new MenuItem { Header = text, IsEnabled = enabled };
            i.Click += h;
            menu.Items.Add(i);
        }
        int idx = _profile != null && _mode != null ? _profile.Modes.IndexOf(_mode) : -1;
        Add("Move left", ModeLeft_Click, idx > 0);
        Add("Move right", ModeRight_Click, idx >= 0 && idx < (_profile?.Modes.Count ?? 0) - 1);
        Add("Duplicate", DupMode_Click);
        Add("Delete", DeleteMode_Click, (_profile?.Modes.Count ?? 0) > 1);
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
    }

    void ActivateMode_Click(object sender, RoutedEventArgs e)
    {
        if (_profile == null || _mode == null) return;
        _engine.SetMode(_profile, _profile.Modes.IndexOf(_mode));
    }

    void Swatch_Click(object sender, RoutedEventArgs e)
    {
        if (_mode != null && ((FrameworkElement)sender).Tag is string hex) { _mode.Color = hex; RefreshStatus(); }
    }

    // ================================================================ binding editor
    void Tile_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is TileVm t) Select(t);
    }

    int _hold; // combo being edited: the input held down (0 = the input on its own)
    bool _fillingTrigger;

    void Select(TileVm t, int hold = 0)
    {
        if (_selected != null) _selected.IsSelected = false;
        _selected = t;
        t.IsSelected = true;
        if (_mode == null) { Editor.Visibility = Visibility.Collapsed; EditorEmpty.Visibility = Visibility.Visible; return; }
        _hold = hold;

        if (_binding != null) _binding.PropertyChanged -= Binding_PropertyChanged;
        _binding = _mode.Find(t.Id, hold) ?? new Binding { Input = t.Id, HoldInput = hold };
        _binding.PropertyChanged += Binding_PropertyChanged;
        if (hold == 0) t.Binding = _mode.Find(t.Id) ?? _binding;

        Editor.DataContext = _binding;
        EditorTitle.Text = hold == 0 ? InputIds.Name(t.Id) : $"Hold {InputIds.Name(hold)} + {InputIds.Name(t.Id)}";
        EditorSub.Text = $"{_profile?.Name} · {_mode.Name}";
        UpdateHelp();
        FillTriggerCombo();
        Editor.Visibility = Visibility.Visible;
        EditorEmpty.Visibility = Visibility.Collapsed;
    }

    /// <summary>"Press alone" plus one entry per other key you could hold for a combo (● = already has a macro).</summary>
    void FillTriggerCombo()
    {
        if (_selected == null || _mode == null) return;
        _fillingTrigger = true;
        TriggerCombo.Items.Clear();
        int id = _selected.Id;
        TriggerCombo.Items.Add(new ComboBoxItem { Content = $"{InputIds.Name(id)} on its own", Tag = 0 });
        // Keys and the knob press can be held; turning the knob is momentary so it can't.
        foreach (var h in InputIds.For(_cfg.Settings.Model).Where(h => h != id && !InputIds.IsRotation(h)))
        {
            bool set = _mode.Find(id, h) is { Steps.Count: > 0 };
            TriggerCombo.Items.Add(new ComboBoxItem { Content = $"While holding {InputIds.Name(h)}{(set ? "   ●" : "")}", Tag = h });
        }
        TriggerCombo.SelectedItem = TriggerCombo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == _hold) ?? TriggerCombo.Items[0];
        _fillingTrigger = false;
    }

    void TriggerCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingTrigger || _selected == null || TriggerCombo.SelectedItem is not ComboBoxItem { Tag: int hold } || hold == _hold) return;
        Select(_selected, hold);
    }

    void UpdateHelp()
    {
        if (_binding == null || _mode == null) return;
        var text = Labels.BehaviorHelp(_binding.Behavior);
        if (_hold != 0) text += $" Fires only while {InputIds.Name(_hold)} is held down.";
        else if (_selected != null && _mode.IsHolder(_selected.Id) && _binding.Behavior == Behavior.OnPress)
            text += " This key is also held for combos, so this action runs when you let go, and only if you didn't use a combo.";
        BehaviorHelp.Text = text;
    }

    void RefreshComboCounts()
    {
        foreach (var t in _tiles.Values)
            t.ComboCount = _mode?.Bindings.Count(b => b.Input == t.Id && b.HoldInput != 0 && b.Steps.Count > 0) ?? 0;
    }

    /// <summary>Bindings are only added to the mode once they get content, so empty keys don't clutter the config.</summary>
    Binding EnsureBinding()
    {
        if (_binding == null || _mode == null) throw new InvalidOperationException();
        if (!_mode.Bindings.Contains(_binding))
        {
            var existing = _mode.Find(_binding.Input, _binding.HoldInput);
            if (existing != null) return existing;
            _mode.Bindings.Add(_binding);
            if (_selected != null && _binding.HoldInput == 0) _selected.Binding = _binding;
        }
        return _binding;
    }

    void Binding_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_binding == null) return;
        if (e.PropertyName == nameof(Binding.Behavior)) UpdateHelp();
        if (e.PropertyName is nameof(Binding.Name) or nameof(Binding.Behavior) or nameof(Binding.Summary)) EnsureBinding();
        if (e.PropertyName == nameof(Binding.IsEmpty))
        {
            RefreshComboCounts();
            Dispatcher.BeginInvoke(FillTriggerCombo);
        }
    }

    void AddStep_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var type in Lists.StepTypes)
        {
            var item = new MenuItem { Header = Labels.Of(type) };
            item.Click += (_, _) => AddStep(NewStep(type));
            menu.Items.Add(item);
        }
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
    }

    static MacroStep NewStep(StepType t) => t switch
    {
        StepType.TypeText => new MacroStep { Type = t, DelayMin = 0, DelayMax = 0 },
        StepType.Delay => new MacroStep { Type = t, DelayMin = 100, DelayMax = 100 },
        StepType.MouseClick => new MacroStep { Type = t, PressMin = 20, PressMax = 40 },
        StepType.KeyTap => new MacroStep { Type = t, PressMin = 30, PressMax = 30 },
        _ => new MacroStep { Type = t },
    };

    void AddStep(MacroStep s) => EnsureBinding().Steps.Add(s);

    static MacroStep? StepOf(object sender) => ((FrameworkElement)sender).Tag as MacroStep;

    /// <summary>The list (press steps or release steps) a step lives in.</summary>
    ObsList<MacroStep>? ListOf(MacroStep s) =>
        _binding == null ? null : _binding.Steps.Contains(s) ? _binding.Steps : _binding.ReleaseSteps.Contains(s) ? _binding.ReleaseSteps : null;

    void StepUp_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is not { } s || ListOf(s) is not { } list) return;
        int i = list.IndexOf(s);
        if (i > 0) list.Move(i, i - 1);
    }
    void StepDown_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is not { } s || ListOf(s) is not { } list) return;
        int i = list.IndexOf(s);
        if (i >= 0 && i < list.Count - 1) list.Move(i, i + 1);
    }
    void StepDup_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is not { } s || ListOf(s) is not { } list) return;
        list.Insert(list.IndexOf(s) + 1, s.Clone());
    }
    void StepDel_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is { } s) ListOf(s)?.Remove(s);
    }

    void AddReleaseStep_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var type in Lists.StepTypes)
        {
            var item = new MenuItem { Header = Labels.Of(type) };
            item.Click += (_, _) => EnsureBinding().ReleaseSteps.Add(NewStep(type));
            menu.Items.Add(item);
        }
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
    }

    void SpecialKeys_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is not { } step) return;
        var menu = new ContextMenu();
        foreach (var (name, vk) in KeyNames.SpecialKeys())
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => { step.Mods = Mods.None; step.Key = vk; };
            menu.Items.Add(item);
        }
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
    }

    async void PickPos_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is not { } step || sender is not Button btn) return;
        var old = btn.Content;
        btn.IsEnabled = false;
        for (int i = 3; i > 0; i--) { btn.Content = $"Move mouse… {i}"; await Task.Delay(1000); }
        Native.Win32.GetCursorPos(out var p);
        step.Relative = false;
        step.X = p.X;
        step.Y = p.Y;
        btn.Content = old;
        btn.IsEnabled = true;
    }

    // ---------------- audio output picker
    bool _fillingDevices;
    void OutputDevices_Load(object? sender, EventArgs e)
    {
        if (sender is not ComboBox box || box.Tag is not MacroStep step) return;
        _fillingDevices = true;
        try
        {
            var devs = Audio.OutputDevices();
            // Keep a saved device visible even when it's unplugged right now.
            if (step.DeviceName.Length > 0 && !devs.Any(d => d.Id == step.DeviceId || d.Name == step.DeviceName))
                devs.Insert(0, new AudioDevice(step.DeviceId, step.DeviceName + " (not connected)", false));
            box.ItemsSource = devs;
            box.SelectedItem = devs.FirstOrDefault(d => d.Id == step.DeviceId) ?? devs.FirstOrDefault(d => d.Name.StartsWith(step.DeviceName) && step.DeviceName.Length > 0);
        }
        catch (Exception ex) { Log.Error("list audio outputs", ex); }
        finally { _fillingDevices = false; }
    }

    void OutputDevice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingDevices || sender is not ComboBox { Tag: MacroStep step, SelectedItem: AudioDevice d } || d.Name.EndsWith("(not connected)")) return;
        step.DeviceId = d.Id;
        step.DeviceName = d.Name;
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is not { } step) return;
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Programs (*.exe;*.bat;*.cmd;*.lnk)|*.exe;*.bat;*.cmd;*.lnk|All files|*.*" };
        if (dlg.ShowDialog(this) == true) step.Path = dlg.FileName;
    }

    void Record_Click(object sender, RoutedEventArgs e)
    {
        var rec = _app.Recorder;
        if (!rec.IsRecording)
        {
            if (_binding == null) return;
            rec.Start(RecordMouse.IsChecked == true);
            RecordBtn.Content = "■ Stop";
            RecordBtn.Foreground = (Brush)FindResource("Bad");
            RecordHint.Visibility = Visibility.Visible;
            return;
        }
        var source = PresentationSource.FromVisual(this);
        var steps = rec.Stop((x, y) =>
        {
            if (!IsVisible) return false;
            var pt = PointFromScreen(new Point(x, y));
            return pt.X >= 0 && pt.Y >= 0 && pt.X <= ActualWidth && pt.Y <= ActualHeight && IsActive;
        });
        RecordBtn.Content = "● Record";
        RecordBtn.ClearValue(ForegroundProperty);
        RecordHint.Visibility = Visibility.Collapsed;
        if (steps.Count == 0) return;
        var b = EnsureBinding();
        foreach (var s in steps) b.Steps.Add(s);
    }

    async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_binding == null || _binding.Steps.Count == 0 || sender is not Button btn) return;
        var b = _binding;
        btn.IsEnabled = false;
        for (int i = 3; i > 0; i--) { btn.Content = $"Running in {i}…"; await Task.Delay(1000); }
        _engine.Test(b);
        btn.Content = "▶ Test";
        btn.IsEnabled = true;
    }

    void ClearBinding_Click(object sender, RoutedEventArgs e)
    {
        if (_binding == null || _mode == null) return;
        _mode.Bindings.Remove(_binding);
        RefreshComboCounts();
        if (_selected != null) { if (_hold == 0) _selected.Binding = null; Select(_selected, _hold); }
    }

    // ================================================================ settings & keyboard setup
    void Settings_Click(object sender, RoutedEventArgs e)
    {
        SettingsStatus.Text = "";
        if (ModelCombo.Items.Count == 0)
            foreach (var m in Enum.GetValues<KeyboardModel>())
                ModelCombo.Items.Add(new ComboBoxItem { Content = InputIds.ModelName(m), Tag = m });
        ModelCombo.SelectedItem = ModelCombo.Items.Cast<ComboBoxItem>().First(i => (KeyboardModel)i.Tag == _cfg.Settings.Model);
        RefreshStandalonePreview();
        SettingsOverlay.Visibility = Visibility.Visible;
    }

    void Standalone_Click(object sender, RoutedEventArgs e) => RefreshStandalonePreview();
    void HideUnplugged_Click(object sender, RoutedEventArgs e) => _app.RefreshTrayVisibility();

    /// <summary>Shows, per input, what the keyboard will do by itself once MiniKeys is closed.</summary>
    void RefreshStandalonePreview()
    {
        StandalonePreview.Children.Clear();
        StandalonePreview.Opacity = _cfg.Settings.StandaloneOnExit ? 1 : 0.45;
        if (_cfg.Layout(_cfg.Settings.ClosedLayoutId) is { } closed)
        {
            StandalonePreview.Children.Add(new TextBlock { Text = $"Uses the on-board layout \"{closed.Name}\" (choose in the On-board memory tab).", Style = (Style)FindResource("Hint"), Foreground = (Brush)FindResource("Good") });
            return;
        }
        var mode = Standalone.SourceMode(_cfg);
        StandalonePreview.Children.Add(new TextBlock { Text = $"From Default · {mode?.Name ?? "-"}", Style = (Style)FindResource("Hint"), Margin = new Thickness(0, 0, 0, 6) });
        foreach (var p in Standalone.Plan(_cfg))
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var name = new TextBlock { Text = InputIds.Name(p.Input), Width = 120, Foreground = (Brush)FindResource("SubText") };
            DockPanel.SetDock(name, Dock.Left);
            row.Children.Add(name);
            string text; Brush color;
            if (p.Action != null && p.Dropped != null) { text = $"≈  {p.What}  (without: {p.Dropped})"; color = (Brush)FindResource("Warn"); }
            else if (p.Action != null) { text = "✓  " + p.What; color = (Brush)FindResource("Good"); }
            else if (p.Skipped != null) { text = $"✕  {p.What}  ({p.Skipped})"; color = (Brush)FindResource("Faint"); }
            else { text = "—  nothing"; color = (Brush)FindResource("Faint"); }
            row.Children.Add(new TextBlock { Text = text, Foreground = color, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = text });
            StandalonePreview.Children.Add(row);
        }
        StandalonePreview.Children.Add(new TextBlock
        {
            Text = "✓ stored exactly · ≈ stored partly · ✕ needs the app. Only keys that change are rewritten, to spare the keyboard's memory.",
            Style = (Style)FindResource("Hint"), Margin = new Thickness(0, 8, 0, 0)
        });
    }

    void ModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModelCombo.SelectedItem is ComboBoxItem { Tag: KeyboardModel m } && m != _cfg.Settings.Model)
        {
            _cfg.Settings.Model = m;
            if (_selected != null && !InputIds.For(m).Contains(_selected.Id)) Select(_tiles[1]);
        }
    }
    void CloseSettings_Click(object sender, RoutedEventArgs e) => SettingsOverlay.Visibility = Visibility.Collapsed;
    void SettingsOverlay_MouseDown(object sender, MouseButtonEventArgs e) => SettingsOverlay.Visibility = Visibility.Collapsed;
    void SettingsCard_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;
    void Autostart_Click(object sender, RoutedEventArgs e) => Autostart.Apply(_cfg.Settings.StartWithWindows, _cfg.Settings.RunAsAdmin);

    void RunAsAdmin_Click(object sender, RoutedEventArgs e)
    {
        if (_cfg.Settings.RunAsAdmin && !Elevation.IsElevated)
        {
            if (MessageBox.Show(this, "Restart MiniKeys as administrator now? Windows will ask for permission.", "MiniKeys",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                RestartAdmin_Click(sender, e);
        }
        else Autostart.Apply(_cfg.Settings.StartWithWindows, _cfg.Settings.RunAsAdmin);
    }

    void RestartAdmin_Click(object sender, RoutedEventArgs e)
    {
        _cfg.Settings.RunAsAdmin = true;
        if (!_app.RestartAsAdmin())
            MessageBox.Show(this, "MiniKeys is still running without administrator rights, so macros won't reach admin apps.",
                "MiniKeys", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ConfigStore.Folder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ConfigStore.Folder) { UseShellExecute = true });
    }

    async void ApplyLed_Click(object sender, RoutedEventArgs e)
    {
        int mode = _cfg.Settings.LedMode;
        SettingsStatus.Text = "Applying…";
        try { await Task.Run(() => MiniKeyboard.SetLedMode(mode)); SettingsStatus.Text = "LED effect applied."; }
        catch (Exception ex) { SettingsStatus.Text = ex.Message; }
    }

    async void Setup_Click(object sender, RoutedEventArgs e)
    {
        SettingsOverlay.Visibility = Visibility.Collapsed;
        BusyText.Text = "Programming keyboard…";
        BusyProgress.Value = 0;
        BusyOverlay.Visibility = Visibility.Visible;
        var progress = new Progress<double>(v => BusyProgress.Value = v);
        try
        {
            // Full rewrite: forget what we think is stored, then put every input into app-trigger mode.
            DeviceSync.Forget(_cfg);
            await Task.Run(() => DeviceSync.EnsureAppMode(_cfg));
            _cfg.Settings.KeyboardSetupDone = true;
            SetupBanner.Visibility = Visibility.Collapsed;
            BusyOverlay.Visibility = Visibility.Collapsed;
            _app.Notify("Keyboard ready", "Every key and knob now goes through MiniKeys.");
        }
        catch (Exception ex)
        {
            BusyOverlay.Visibility = Visibility.Collapsed;
            Log.Error("setup", ex);
            MessageBox.Show(this, ex.Message, "Keyboard setup failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
