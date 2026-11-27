using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using MiniKeys.Core;
using MiniKeys.Device;
using MiniKeys.UI;

namespace MiniKeys;

public partial class App : Application
{
    const string MutexName = "MiniKeys.SingleInstance.{6D1F4A8E}";
    const string ShowEventName = "MiniKeys.Show.{6D1F4A8E}";
    const string ExitEventName = "MiniKeys.Exit.{6D1F4A8E}";

    Mutex? _mutex;
    EventWaitHandle? _showEvent;
    public Config Config { get; private set; } = null!;
    public Engine Engine { get; private set; } = null!;
    public InputListener Listener { get; private set; } = null!;
    public Recorder Recorder { get; private set; } = null!;
    AppWatcher? _watcher;
    TrayIcon? _tray;
    OsdWindow? _osd;
    MainWindow? _main;

    public static new App Current => (App)Application.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length >= 2 && e.Args[0] == "--watchdog") { RunWatchdog(e.Args[1]); Shutdown(); return; }
        bool exitRequest = e.Args.Contains("--exit"); // "MiniKeys.exe --exit" closes a running copy cleanly
        if (!AcquireSingleInstance(exitRequest) || exitRequest) { Shutdown(); return; }

        // Games that run as administrator ignore input from normal apps, so optionally restart elevated.
        Config = ConfigStore.Load();
        if (Config.Settings.RunAsAdmin && !Elevation.IsElevated && !e.Args.Contains("--no-elevate"))
        {
            _mutex?.ReleaseMutex();
            _mutex?.Dispose();
            _mutex = null;
            if (Elevation.RelaunchElevated(string.Join(" ", e.Args))) { Shutdown(); return; }
            if (!AcquireSingleInstance()) { Shutdown(); return; } // UAC declined: keep running without admin
        }
        DispatcherUnhandledException += (_, ex) => { Log.Error("UI", ex.Exception); ex.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log.Error("fatal", (Exception)ex.ExceptionObject);

        Native.Win32.timeBeginPeriod(1); // 1 ms timer resolution for accurate macro timing

        StartWatchdog();
        Engine = new Engine(Config);
        Listener = new InputListener();
        Recorder = new Recorder(Listener);
        _osd = new OsdWindow();

        Listener.Input += Engine.OnInput;
        Engine.StateChanged += announce => Dispatcher.BeginInvoke(() => OnEngineState(announce));
        Listener.ConnectionChanged += c => Dispatcher.BeginInvoke(() => OnConnectionChanged(c));
        Engine.InputSeen += (id, down) => Dispatcher.BeginInvoke(() => _main?.FlashInput(id, down));
        Engine.RunningChanged += () => Dispatcher.BeginInvoke(() => _main?.RefreshRunning());
        Engine.Notice += (text, color) => Dispatcher.BeginInvoke(() =>
        {
            if (!Config.Settings.ShowOsd || _osd == null) return;
            Brush b;
            try { b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); } catch { b = Brushes.White; }
            _osd.Flash(text, "MiniKeys", b);
        });
        Listener.Dormant = Config.Settings.HideWhenUnplugged;
        Listener.Start();

        _watcher = new AppWatcher();
        _watcher.ForegroundChanged += Engine.OnForegroundChanged;
        _watcher.FireCurrent();

        _tray = new TrayIcon(Engine, Config, ShowMain, ExitApp);
        _tray.UpdateText();
        _tray.Visible = Listener.Connected || !Config.Settings.HideWhenUnplugged;
        SessionEnding += (_, _) => WriteStandalone(); // Windows shutdown / sign-out
        Autostart.Apply(Config.Settings.StartWithWindows, Config.Settings.RunAsAdmin);

        bool startHidden = e.Args.Contains("--tray") || Config.Settings.StartMinimized;
        _main = new MainWindow();
        if (!startHidden) _main.Show();
    }

    /// <summary>
    /// Starts a hidden helper that outlives this process. If MiniKeys is killed (Task Manager, crash) before it
    /// could store the basic actions on the keyboard, the helper does it, so the keyboard never stays "dead".
    /// </summary>
    static void StartWatchdog()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!,
                $"--watchdog {Environment.ProcessId}") { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (Exception ex) { Log.Error("watchdog start", ex); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

    /// <summary>
    /// MiniKeys was killed or crashed: a macro may have left keys held down (Shift, Win, W for auto-run...), which
    /// makes the whole PC type wrong. Send key-up for every key Windows still thinks is down.
    /// Mouse buttons are left alone so a real click in progress isn't cut off.
    /// </summary>
    static void ReleaseStuckKeys()
    {
        var released = new System.Collections.Generic.List<string>();
        for (int vk = 0x08; vk <= 0xFE; vk++)
        {
            if (vk is 0x10 or 0x11 or 0x12) continue; // generic Shift/Ctrl/Alt: the left/right versions are handled
            if ((GetAsyncKeyState(vk) & 0x8000) == 0) continue;
            InputSender.KeyUp(Mods.None, vk);
            released.Add(KeyNames.Name(vk));
        }
        if (released.Count > 0) Log.Info($"watchdog: released keys left held down: {string.Join(", ", released)}");
    }

    static void RunWatchdog(string pidText)
    {
        try
        {
            if (!int.TryParse(pidText, out int pid)) return;
            try { using var p = System.Diagnostics.Process.GetProcessById(pid); p.WaitForExit(); } catch (ArgumentException) { }
            ReleaseStuckKeys();
            Thread.Sleep(2000);
            // MiniKeys restarted (e.g. as admin): the new copy owns the keyboard, leave it alone.
            if (Mutex.TryOpenExisting(MutexName, out var m)) { m.Dispose(); return; }
            var cfg = ConfigStore.Load();
            if (!cfg.Settings.StandaloneOnExit || !cfg.Settings.KeyboardSetupDone || !MiniKeyboard.IsPresent()) return;
            int n = DeviceSync.EnsureStandalone(cfg); // no-op (no writes) after a clean exit
            ConfigStore.Save();
            Log.Info($"watchdog: MiniKeys closed; keyboard does {n} action(s) on its own");
        }
        catch (UnauthorizedAccessException) { } // an elevated copy owns the mutex: it's running
        catch (Exception ex) { Log.Error("watchdog", ex); }
    }

    bool AcquireSingleInstance(bool exitRequest = false)
    {
        bool first;
        try { _mutex = new Mutex(true, MutexName, out first); }
        catch (UnauthorizedAccessException) { first = false; } // an elevated copy already owns it
        if (first)
        {
            if (_showEvent == null)
            {
                _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
                var ev = _showEvent;
                new Thread(() =>
                {
                    try { while (ev.WaitOne()) Dispatcher.BeginInvoke(ShowMain); }
                    catch (ObjectDisposedException) { } // closed by RestartAsAdmin
                }) { IsBackground = true }.Start();
                var exitEv = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
                new Thread(() => { if (exitEv.WaitOne()) Dispatcher.BeginInvoke(() => ExitApp()); }) { IsBackground = true }.Start();
            }
            return true;
        }
        try { EventWaitHandle.OpenExisting(exitRequest ? ExitEventName : ShowEventName).Set(); } catch { }
        return false;
    }

    /// <summary>Restart MiniKeys elevated (asks UAC). Returns false if the user declined.</summary>
    public bool RestartAsAdmin()
    {
        ConfigStore.Save();
        _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        _mutex = null;
        _showEvent?.Dispose();
        _showEvent = null;
        if (!Elevation.RelaunchElevated()) { AcquireSingleInstance(); return false; }
        ExitApp(restarting: true);
        return true;
    }

    readonly System.Collections.Generic.HashSet<string> _warnedBlocked = new(StringComparer.OrdinalIgnoreCase);

    void OnEngineState(bool announce)
    {
        if (!ReferenceEquals(_syncedProfile, Engine.ActiveProfile))
        {
            _syncedProfile = Engine.ActiveProfile;
            ScheduleKeyboardSync();
        }
        _tray?.UpdateText();
        _main?.RefreshStatus();
        if (Engine.ForegroundBlocked && _warnedBlocked.Add(Engine.ForegroundExe))
            Notify($"Macros can't reach {Engine.ForegroundExe}",
                "It runs as administrator, so Windows blocks MiniKeys' input. Turn on Settings → Run as administrator.");
        if (announce && Config.Settings.ShowOsd && _osd != null)
        {
            var mode = Engine.ActiveMode;
            Brush color;
            try { color = new SolidColorBrush((Color)ColorConverter.ConvertFromString(mode?.Color ?? "#7C5CFF")); }
            catch { color = Brushes.MediumPurple; }
            _osd.Flash(Engine.Paused ? "Macros paused" : mode?.Name ?? "", Engine.ActiveProfile.Name, color);
        }
    }

    void OnConnectionChanged(bool connected)
    {
        _main?.SetConnected(connected);
        if (_tray != null) _tray.Visible = connected || !Config.Settings.HideWhenUnplugged;
        // Plugged in (or app started): put the keyboard in the state the active profile wants.
        if (connected) ScheduleKeyboardSync(0);
    }

    // ------------------------------------------------------------------ keyboard memory follows the profile
    System.Threading.CancellationTokenSource? _syncCts;
    Profile? _syncedProfile;
    const int SettleMs = 1500;

    /// <summary>
    /// Puts the keyboard's memory in the state the active profile wants, after a short settle time so quick
    /// Alt+Tabs don't cause writes. The active profile's on-board layout is written (real hardware keys);
    /// profiles without one get app triggers. Nothing is written if the keyboard already holds that state.
    /// </summary>
    public void ScheduleKeyboardSync(int delayMs = SettleMs)
    {
        _syncCts?.Cancel();
        var cts = _syncCts = new System.Threading.CancellationTokenSource();
        System.Threading.Tasks.Task.Run(async () =>
        {
            try { await System.Threading.Tasks.Task.Delay(delayMs, cts.Token); }
            catch (System.Threading.Tasks.TaskCanceledException) { return; }
            SyncKeyboardNow();
        });
    }

    void SyncKeyboardNow()
    {
        if (!Config.Settings.KeyboardSetupDone || !Listener.Connected) return;
        var profile = Engine.ActiveProfile;
        var layout = Config.Layout(profile.OnboardLayoutId);
        try
        {
            if (layout != null)
            {
                bool already = DeviceSync.Holds(Config, layout);
                int n = DeviceSync.EnsureLayout(Config, layout);
                if (!already) Log.Info($"keyboard: on-board layout '{layout.Name}' for profile '{profile.Name}' ({n} hardware action(s))");
            }
            else DeviceSync.EnsureAppMode(Config);
        }
        catch (Exception ex) { Dispatcher.BeginInvoke(() => Notify("Couldn't update the keyboard", ex.Message)); }
        Dispatcher.BeginInvoke(() => _main?.RefreshStatus());
    }

    public void RefreshTrayVisibility()
    {
        if (_tray != null) _tray.Visible = Listener.Connected || !Config.Settings.HideWhenUnplugged;
        Listener.Dormant = Config.Settings.HideWhenUnplugged;
    }

    bool _standaloneWritten;
    /// <summary>MiniKeys is closing: leave the Default profile's simple actions on the keyboard.</summary>
    void WriteStandalone()
    {
        Log.Info($"exit: standalone={Config.Settings.StandaloneOnExit} setup={Config.Settings.KeyboardSetupDone} already={_standaloneWritten}");
        if (_standaloneWritten || !Config.Settings.StandaloneOnExit || !Config.Settings.KeyboardSetupDone) return;
        _standaloneWritten = true;
        try
        {
            if (!MiniKeyboard.IsPresent()) { Log.Info("exit: keyboard not connected, nothing written"); return; }
            int n = DeviceSync.EnsureStandalone(Config);
            Log.Info($"exit: keyboard now does {n} action(s) on its own");
        }
        catch (Exception ex) { Log.Error("standalone on exit", ex); }
        ConfigStore.Save();
    }

    public void ShowMain()
    {
        _main ??= new MainWindow();
        if (!_main.IsVisible) _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    public void Notify(string title, string text) => _tray?.Notify(title, text);

    public void ExitApp() => ExitApp(false);

    /// <param name="restarting">A new copy takes over right away, so skip the keyboard round-trip (saves flash writes).</param>
    public void ExitApp(bool restarting)
    {
        try { Engine.StopAll(); } catch { }
        _syncCts?.Cancel(); // a pending profile sync must not race the exit write
        if (!restarting) WriteStandalone();
        ConfigStore.Save();
        Listener.Dispose();
        _watcher?.Dispose();
        _tray?.Dispose();
        _main?.ForceClose();
        Shutdown();
    }
}
