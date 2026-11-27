using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniKeys.Device;

namespace MiniKeys.Core;

/// <summary>
/// Turns physical presses into actions: picks the active profile (by focused app) and mode,
/// then runs the bound macro with the binding's behaviour (once, while held, toggle, hold...).
/// </summary>
public sealed class Engine
{
    readonly Config _cfg;
    readonly object _gate = new();
    readonly Dictionary<Profile, int> _modeIndex = new();
    // Physical input -> (slot, binding) captured at press time. slot = hold * 100 + input, so a combo
    // (hold key A + press B) runs separately from B on its own.
    readonly Dictionary<int, (int Slot, Binding? B)> _pressed = new();
    readonly List<int> _downOrder = new();             // physical inputs held right now, oldest first
    readonly HashSet<int> _comboUsed = new();          // held inputs that triggered a combo while down
    readonly Dictionary<int, Binding> _deferred = new(); // combo-holder keys whose own press waits for release
    readonly HashSet<int> _toggleHeld = new();          // slots currently latched by ToggleHold
    readonly Dictionary<int, CancellationTokenSource> _holdRepeat = new(); // auto-repeat for held keys
    readonly Dictionary<int, (Profile Profile, int Index)> _modeRestore = new(); // momentary modes to undo on release
    readonly Dictionary<int, LoopRun> _loops = new();
    readonly Dictionary<int, List<HeldInput>> _holds = new();
    readonly Dictionary<int, SemaphoreSlim> _serial = new();
    readonly HashSet<CancellationTokenSource> _allRuns = new();
    // Keys / buttons currently held down by macros (KeyDown/MouseDown steps), released by Stop all.
    readonly HashSet<(Mods, int)> _downKeys = new();
    readonly HashSet<MouseButton> _downButtons = new();

    Profile _active;
    string _foregroundExe = "";
    bool _paused;

    sealed record LoopRun(Binding Binding, CancellationTokenSource Cts);
    readonly record struct HeldInput(bool Mouse, Mods Mods, int Vk, MouseButton Button);

    public Engine(Config cfg)
    {
        _cfg = cfg;
        _active = DefaultProfile;
    }

    /// <summary>Raised when the active profile/mode/pause state changes. bool = user-visible switch (show OSD).</summary>
    public event Action<bool>? StateChanged;
    public event Action<int, bool>? InputSeen;
    public event Action? RunningChanged;
    /// <summary>Short status for the overlay (text, accent colour), e.g. "Mic muted".</summary>
    public event Action<string, string>? Notice;

    public Profile DefaultProfile => _cfg.Profiles.FirstOrDefault(p => p.IsDefault) ?? _cfg.Profiles[0];
    public Profile ActiveProfile { get { lock (_gate) return _active; } }
    /// <summary>Profile chosen manually from the tray; null = follow the focused app.</summary>
    public Profile? LockedProfile { get; private set; }
    public string ForegroundExe => _foregroundExe;
    /// <summary>The focused app runs as admin while MiniKeys doesn't: Windows will drop our input to it.</summary>
    public bool ForegroundBlocked { get; private set; }

    public bool Paused
    {
        get => _paused;
        set { _paused = value; if (value) StopAll(); StateChanged?.Invoke(true); }
    }

    public int ActiveModeIndex
    {
        get
        {
            lock (_gate)
            {
                var p = _active;
                int i = _modeIndex.TryGetValue(p, out var v) ? v : 0;
                return Math.Clamp(i, 0, Math.Max(0, p.Modes.Count - 1));
            }
        }
    }
    public Mode? ActiveMode { get { lock (_gate) { var p = _active; return p.Modes.Count == 0 ? null : p.Modes[ActiveModeIndex]; } } }

    public int RunningCount { get { lock (_gate) return _loops.Count + _holds.Count; } }
    public bool IsRunning(int input) { lock (_gate) return _loops.Keys.Concat(_holds.Keys).Any(k => k % 100 == input); }

    // ------------------------------------------------------------------ profiles & modes
    static readonly string SelfExe = Process.GetCurrentProcess().ProcessName + ".exe";

    public void OnForegroundChanged(ForegroundApp app)
    {
        if (string.IsNullOrEmpty(app.Exe)) return;
        // Our own window keeps the previous profile, so you can edit while looking at what's active.
        if (string.Equals(app.Exe, SelfExe, StringComparison.OrdinalIgnoreCase)) return;
        bool changed = !string.Equals(_foregroundExe, app.Exe, StringComparison.OrdinalIgnoreCase);
        _foregroundExe = app.Exe;
        ForegroundBlocked = app.Elevated && !Elevation.IsElevated;
        var before = ActiveProfile;
        Reevaluate(true);
        if (changed)
            Log.Info($"focus: {app.Exe}{(app.Elevated ? " [admin]" : "")} -> profile '{ActiveProfile.Name}'{(ReferenceEquals(before, ActiveProfile) ? "" : " (switched)")}");
    }

    public void LockProfile(Profile? p) { LockedProfile = p; Reevaluate(true); }

    /// <summary>Re-pick the active profile (after edits or focus changes).</summary>
    public void Reevaluate(bool announce = false)
    {
        Profile next;
        lock (_gate)
        {
            if (LockedProfile != null && !_cfg.Profiles.Contains(LockedProfile)) LockedProfile = null;
            next = LockedProfile
                   ?? _cfg.Profiles.FirstOrDefault(p => !p.IsDefault && p.Matches(_foregroundExe))
                   ?? DefaultProfile;
            if (ReferenceEquals(next, _active) && _cfg.Profiles.Contains(_active)) { StateChanged?.Invoke(false); return; }
            _active = next;
        }
        StateChanged?.Invoke(announce);
    }

    public void SwitchMode(ModeTarget target, int number = 1)
    {
        lock (_gate)
        {
            var p = _active;
            int count = p.Modes.Count;
            if (count == 0) return;
            int cur = ActiveModeIndex;
            int next = target switch
            {
                ModeTarget.Next => (cur + 1) % count,
                ModeTarget.Previous => (cur - 1 + count) % count,
                _ => Math.Clamp(number - 1, 0, count - 1)
            };
            _modeIndex[p] = next;
        }
        StateChanged?.Invoke(true);
    }

    public void SetMode(Profile p, int index)
    {
        lock (_gate) _modeIndex[p] = index;
        StateChanged?.Invoke(true);
    }

    // ------------------------------------------------------------------ input
    static int Slot(int input, int hold) => hold * 100 + input;

    public void OnInput(InputEvent e)
    {
        InputSeen?.Invoke(e.InputId, e.Down);
        int id = e.InputId;
        var mode = ActiveMode;
        if (e.Down)
        {
            if (_downOrder.Contains(id)) return;
            // Combo: is another input being held that has a "hold it + press this" binding? Newest hold wins.
            Binding? combo = null;
            int hold = 0;
            if (mode != null)
                for (int i = _downOrder.Count - 1; i >= 0 && combo == null; i--)
                {
                    var c = mode.Find(id, _downOrder[i]);
                    if (c is { Steps.Count: > 0 }) { combo = c; hold = _downOrder[i]; }
                }
            _downOrder.Add(id);
            if (hold != 0) _comboUsed.Add(hold);
            int slot = Slot(id, hold);

            // A second press always stops something this key started (toggle / repeat / toggle-hold),
            // even if the mode or profile changed in between.
            lock (_gate)
            {
                if (_loops.TryGetValue(slot, out var run) && run.Binding.Behavior is Behavior.Toggle or Behavior.RepeatCount)
                {
                    StopLoop(slot);
                    _pressed[id] = (slot, null);
                    return;
                }
                if (_toggleHeld.Remove(slot))
                {
                    ReleaseHold(slot);
                    _pressed[id] = (slot, null);
                    return;
                }
            }
            if (_paused) { _pressed[id] = (slot, null); return; }
            var b = combo ?? mode?.Find(id);
            _pressed[id] = (slot, b);
            if (b == null || (b.Steps.Count == 0 && !(b.Behavior == Behavior.PressAndRelease && b.ReleaseSteps.Count > 0))) return;
            // A key used to hold combos fires its own press action on release instead (a "tap"),
            // and only if no combo was used meanwhile, so holding it for a combo doesn't trigger it.
            if (hold == 0 && b.Behavior == Behavior.OnPress && mode!.IsHolder(id)) { _deferred[id] = b; return; }
            switch (b.Behavior)
            {
                case Behavior.OnPress: RunOnce(slot, b); break;
                case Behavior.WhileHeld: StartLoop(slot, b, null); break;
                case Behavior.Toggle: StartLoop(slot, b, null); break;
                case Behavior.RepeatCount: StartLoop(slot, b, b.RepeatTimes); break;
                case Behavior.Hold: PressHold(slot, b); break;
                case Behavior.ToggleHold: PressHold(slot, b); lock (_gate) _toggleHeld.Add(slot); break;
                case Behavior.PressAndRelease: RunOnce(slot, b, b.Steps, Overlap.Queue); break;
            }
        }
        else
        {
            _downOrder.Remove(id);
            bool usedAsHolder = _comboUsed.Remove(id);
            if (_deferred.Remove(id, out var tap) && !usedAsHolder && !_paused) RunOnce(id, tap);
            if (!_pressed.Remove(id, out var p) || p.B == null) return;
            switch (p.B.Behavior)
            {
                case Behavior.OnRelease: if (!usedAsHolder) RunOnce(p.Slot, p.B); break;
                case Behavior.WhileHeld: lock (_gate) StopLoop(p.Slot); break;
                case Behavior.Hold: lock (_gate) ReleaseHold(p.Slot); break;
                // Queued on the same slot, so the release steps always run after the press steps finish.
                case Behavior.PressAndRelease: RunOnce(p.Slot, p.B, p.B.ReleaseSteps, Overlap.Queue); break;
            }
        }
    }

    /// <summary>Runs a binding once from the editor ("Test").</summary>
    public void Test(Binding b) => RunOnce(-1, b);

    readonly Dictionary<int, List<CancellationTokenSource>> _inFlight = new(); // one-shot runs per slot (running + queued)

    void RunOnce(int id, Binding b) => RunOnce(id, b, b.Steps, b.Overlap);

    void RunOnce(int id, Binding b, IEnumerable<MacroStep> stepList, Overlap overlap)
    {
        var steps = stepList.ToList();
        if (steps.Count == 0) return;
        SemaphoreSlim gate;
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (!_serial.TryGetValue(id, out gate!)) _serial[id] = gate = new SemaphoreSlim(1, 1);
            if (!_inFlight.TryGetValue(id, out var runs)) _inFlight[id] = runs = new();
            if (runs.Count > 0)
            {
                // Pressed again while still running (a knob turn sends one press per click).
                switch (overlap)
                {
                    case Overlap.Ignore: return;
                    case Overlap.Restart: foreach (var r in runs) r.Cancel(); break;
                }
            }
            cts = Track(new CancellationTokenSource());
            runs.Add(cts);
        }
        Task.Run(() =>
        {
            gate.Wait();
            try { if (!cts.IsCancellationRequested) RunSteps(steps, cts.Token); }
            catch (Exception ex) { Log.Error("macro", ex); }
            finally
            {
                lock (_gate) _inFlight[id].Remove(cts);
                gate.Release();
                Untrack(cts);
            }
        });
    }

    void StartLoop(int id, Binding b, int? count)
    {
        var cts = Track(new CancellationTokenSource());
        lock (_gate)
        {
            StopLoop(id);
            _loops[id] = new LoopRun(b, cts);
        }
        RunningChanged?.Invoke();
        var t = new Thread(() =>
        {
            try
            {
                int done = 0;
                while (!cts.IsCancellationRequested)
                {
                    RunSteps(b.Steps.ToList(), cts.Token);
                    done++;
                    if (count is int c && done >= c) break;
                    Sleep(Rand(b.IntervalMin, b.IntervalMax), cts.Token, minimum: 1);
                }
            }
            catch (Exception ex) { Log.Error("macro loop", ex); }
            finally
            {
                lock (_gate) { if (_loops.TryGetValue(id, out var r) && r.Cts == cts) _loops.Remove(id); }
                Untrack(cts);
                RunningChanged?.Invoke();
            }
        }) { IsBackground = true, Name = $"macro {id}" };
        t.Start();
    }

    void StopLoop(int id)
    {
        if (_loops.Remove(id, out var run)) { run.Cts.Cancel(); RunningChanged?.Invoke(); }
    }

    void PressHold(int id, Binding b)
    {
        lock (_gate) ReleaseHold(id); // a leftover hold on this slot (e.g. a missed release) goes first
        var held = new List<HeldInput>();
        var others = new List<MacroStep>();
        (Profile, int)? restore = null;
        foreach (var s in b.Steps)
        {
            switch (s.Type)
            {
                case StepType.KeyTap or StepType.KeyDown:
                    InputSender.KeyDown(s.Mods, s.Key); held.Add(new HeldInput(false, s.Mods, s.Key, default)); break;
                case StepType.MouseClick or StepType.MouseDown:
                    InputSender.MouseButtonEvent(s.Button, true); held.Add(new HeldInput(true, Mods.None, 0, s.Button)); break;
                case StepType.SwitchMode:
                    // Momentary mode: remember where we were so letting go switches back.
                    restore ??= (ActiveProfile, ActiveModeIndex);
                    SwitchMode(s.ModeTarget, s.ModeNumber);
                    break;
                default: others.Add(s); break;
            }
        }
        lock (_gate)
        {
            _holds[id] = held;
            if (restore is { } r) _modeRestore[id] = r;
        }
        StartAutoRepeat(id, held);
        RunningChanged?.Invoke();
        if (others.Count > 0)
        {
            var cts = Track(new CancellationTokenSource());
            Task.Run(() => { try { RunSteps(others, cts.Token); } finally { Untrack(cts); } });
        }
    }

    void ReleaseHold(int id)
    {
        if (_holdRepeat.Remove(id, out var rc)) rc.Cancel();
        if (_modeRestore.Remove(id, out var back) && ReferenceEquals(back.Profile, _active)) SetMode(back.Profile, back.Index);
        if (_holds.Remove(id, out var held)) { ReleaseList(held); RunningChanged?.Invoke(); }
    }

    /// <summary>
    /// A real keyboard re-sends "key down" ~30x a second while a key is held (typematic repeat). Text boxes and
    /// many games only see a held key through those repeats, so held keys get the same treatment:
    /// first repeat after 300 ms, then every 33 ms, until the hold is released.
    /// </summary>
    void StartAutoRepeat(int id, List<HeldInput> held)
    {
        var keys = held.Where(h => !h.Mouse && h.Vk != 0 && !KeyNames.IsModifier(h.Vk)).Select(h => h.Vk).ToList();
        if (keys.Count == 0) return;
        var rc = new CancellationTokenSource();
        lock (_gate) _holdRepeat[id] = rc;
        new Thread(() =>
        {
            if (rc.Token.WaitHandle.WaitOne(300)) return;
            while (true)
            {
                // Under the lock so a repeat can never land after ReleaseHold's key-up (that would leave W stuck).
                lock (_gate)
                {
                    if (rc.IsCancellationRequested) return;
                    foreach (var vk in keys) InputSender.KeyDown(Mods.None, vk);
                }
                if (rc.Token.WaitHandle.WaitOne(33)) return;
            }
        }) { IsBackground = true, Name = $"hold repeat {id}" }.Start();
    }

    static void ReleaseList(List<HeldInput> held)
    {
        for (int i = held.Count - 1; i >= 0; i--)
        {
            var h = held[i];
            if (h.Mouse) InputSender.MouseButtonEvent(h.Button, false);
            else InputSender.KeyUp(h.Mods, h.Vk);
        }
    }

    /// <summary>Cancels every running macro and releases everything that macros are holding down.</summary>
    public void StopAll()
    {
        List<CancellationTokenSource> runs;
        lock (_gate)
        {
            runs = _allRuns.ToList();
            _loops.Clear();
            ReleaseHeldLocked();
        }
        foreach (var c in runs) { try { c.Cancel(); } catch { } }
        RunningChanged?.Invoke();
    }

    /// <summary>
    /// Lets go of everything macros hold down (Hold / Toggle-hold keys and buttons, Key-down / Mouse-down steps,
    /// momentary modes) but leaves repeating macros running.
    /// </summary>
    public void ReleaseAllHeld()
    {
        lock (_gate) ReleaseHeldLocked();
        RunningChanged?.Invoke();
    }

    void ReleaseHeldLocked()
    {
        _toggleHeld.Clear();
        foreach (var id in _holds.Keys.ToList()) ReleaseHold(id);
        foreach (var k in _downKeys) InputSender.KeyUp(k.Item1, k.Item2);
        foreach (var m in _downButtons) InputSender.MouseButtonEvent(m, false);
        _downKeys.Clear();
        _downButtons.Clear();
    }

    CancellationTokenSource Track(CancellationTokenSource c) { lock (_gate) _allRuns.Add(c); return c; }
    void Untrack(CancellationTokenSource c) { lock (_gate) _allRuns.Remove(c); c.Dispose(); }

    // ------------------------------------------------------------------ step execution
    static int Rand(int a, int b) => a == b ? a : Random.Shared.Next(Math.Min(a, b), Math.Max(a, b) + 1);

    /// <summary>Sleeps (1 ms resolution, see timeBeginPeriod). Returns false if cancelled.</summary>
    static bool Sleep(int ms, CancellationToken t, int minimum = 0)
    {
        ms = Math.Max(ms, minimum);
        if (ms <= 0) return !t.IsCancellationRequested;
        return !t.WaitHandle.WaitOne(ms);
    }

    void RunSteps(List<MacroStep> steps, CancellationToken t)
    {
        foreach (var s in steps)
        {
            if (t.IsCancellationRequested) return;
            Exec(s, t);
        }
    }

    void Exec(MacroStep s, CancellationToken t)
    {
        switch (s.Type)
        {
            case StepType.KeyTap:
                InputSender.KeyDown(s.Mods, s.Key);
                Sleep(Rand(s.PressMin, s.PressMax), t);
                InputSender.KeyUp(s.Mods, s.Key);
                break;
            case StepType.KeyDown:
                InputSender.KeyDown(s.Mods, s.Key);
                lock (_gate) _downKeys.Add((s.Mods, s.Key));
                break;
            case StepType.KeyUp:
                InputSender.KeyUp(s.Mods, s.Key);
                lock (_gate) _downKeys.Remove((s.Mods, s.Key));
                break;
            case StepType.TypeText:
                foreach (var c in s.Text)
                {
                    if (t.IsCancellationRequested) return;
                    if (c == '\r') continue;
                    if (c == '\n') { InputSender.KeyDown(Mods.None, 0x0D); InputSender.KeyUp(Mods.None, 0x0D); }
                    else if (c == '\t') { InputSender.KeyDown(Mods.None, 0x09); InputSender.KeyUp(Mods.None, 0x09); }
                    else InputSender.TypeChar(c);
                    Sleep(Rand(s.DelayMin, s.DelayMax), t);
                }
                break;
            case StepType.MouseClick:
                for (int i = 0; i < s.Clicks; i++)
                {
                    InputSender.MouseButtonEvent(s.Button, true);
                    Sleep(Rand(s.PressMin, s.PressMax), t);
                    InputSender.MouseButtonEvent(s.Button, false);
                    if (i < s.Clicks - 1 && !Sleep(40, t)) break;
                }
                break;
            case StepType.MouseDown:
                InputSender.MouseButtonEvent(s.Button, true);
                lock (_gate) _downButtons.Add(s.Button);
                break;
            case StepType.MouseUp:
                InputSender.MouseButtonEvent(s.Button, false);
                lock (_gate) _downButtons.Remove(s.Button);
                break;
            case StepType.MouseMove:
                if (s.Relative) InputSender.MoveRelative(s.X, s.Y); else InputSender.MoveAbsolute(s.X, s.Y);
                break;
            case StepType.Scroll:
                InputSender.Scroll(s.Amount, s.Horizontal);
                break;
            case StepType.Delay:
                Sleep(Rand(s.DelayMin, s.DelayMax), t);
                break;
            case StepType.Media:
                int vk = InputSender.MediaVk(s.Media);
                InputSender.KeyDown(Mods.None, vk);
                InputSender.KeyUp(Mods.None, vk);
                break;
            case StepType.Launch:
                if (!string.IsNullOrWhiteSpace(s.Path))
                {
                    try { Process.Start(new ProcessStartInfo(s.Path.Trim(), s.Args) { UseShellExecute = true }); }
                    catch (Exception ex) { Log.Error("launch " + s.Path, ex); }
                }
                break;
            case StepType.SwitchMode:
                SwitchMode(s.ModeTarget, s.ModeNumber);
                break;
            case StepType.StopAll:
                StopAll();
                break;
            case StepType.ReleaseAll:
                ReleaseAllHeld();
                break;
            case StepType.MicMute:
                try
                {
                    var muted = Audio.SetMicMute(s.Mic switch { MicAction.Mute => true, MicAction.Unmute => false, _ => null });
                    Notice?.Invoke(muted == null ? "No microphone found" : muted.Value ? "Mic muted" : "Mic on", muted == true ? "#FF5A6A" : "#2ED47A");
                }
                catch (Exception ex) { Log.Error("mic mute", ex); }
                break;
            case StepType.AudioOutput:
                try
                {
                    var dev = s.Output switch
                    {
                        OutputAction.Next => Audio.CycleOutput(1),
                        OutputAction.Previous => Audio.CycleOutput(-1),
                        _ => Audio.SelectOutput(s.DeviceId, s.DeviceName)
                    };
                    Notice?.Invoke(dev == null ? $"Output not found: {s.DeviceName}" : "Output: " + dev.Name, "#3DB8FF");
                }
                catch (Exception ex) { Log.Error("audio output", ex); }
                break;
        }
    }
}
