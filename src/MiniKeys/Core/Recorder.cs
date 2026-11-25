using System;
using System.Collections.Generic;
using MiniKeys.Device;

namespace MiniKeys.Core;

/// <summary>Records real keyboard / mouse input into macro steps (with the pauses between them).</summary>
public sealed class Recorder
{
    readonly InputListener _listener;
    readonly List<RecordedInput> _events = new();
    readonly object _gate = new();

    public Recorder(InputListener listener) => _listener = listener;

    public bool IsRecording => _listener.Recording;
    public event Action<int>? CountChanged;

    public void Start(bool includeMouse)
    {
        lock (_gate) _events.Clear();
        _listener.RecordMouse = includeMouse;
        _listener.Recorded += OnRecorded;
        _listener.Recording = true;
    }

    void OnRecorded(RecordedInput e)
    {
        int n;
        lock (_gate) { _events.Add(e); n = _events.Count; }
        CountChanged?.Invoke(n);
    }

    /// <param name="ignore">Mouse events at these screen points are dropped (e.g. the click on "Stop").</param>
    public List<MacroStep> Stop(Func<int, int, bool>? ignore = null, bool keepDelays = true)
    {
        _listener.Recording = false;
        _listener.Recorded -= OnRecorded;
        List<RecordedInput> evs;
        lock (_gate) evs = new List<RecordedInput>(_events);

        var steps = new List<MacroStep>();
        var down = new HashSet<int>();
        long last = 0;
        foreach (var e in evs)
        {
            if (e.IsMouse && ignore != null && ignore(e.X, e.Y)) continue;
            // drop keyboard auto-repeat
            int key = e.IsMouse ? 1000 + e.Code : e.Code;
            if (!e.IsMouse || e.Code < 10)
            {
                if (e.Down && !down.Add(key)) continue;
                if (!e.Down && !down.Remove(key)) continue;
            }
            if (keepDelays && last != 0)
            {
                int ms = (int)((e.Ticks - last) / TimeSpan.TicksPerMillisecond);
                if (ms >= 5) steps.Add(new MacroStep { Type = StepType.Delay, DelayMin = ms, DelayMax = ms });
            }
            last = e.Ticks;
            if (!e.IsMouse)
                steps.Add(new MacroStep { Type = e.Down ? StepType.KeyDown : StepType.KeyUp, Key = e.Code });
            else if (e.Code >= 10)
                steps.Add(new MacroStep { Type = StepType.Scroll, Horizontal = e.Code == 11, Amount = e.Down ? 1 : -1 });
            else
                steps.Add(new MacroStep { Type = e.Down ? StepType.MouseDown : StepType.MouseUp, Button = (MouseButton)e.Code });
        }
        // Release anything still held at the end so the macro never leaves keys stuck.
        foreach (var k in down)
            steps.Add(k >= 1000
                ? new MacroStep { Type = StepType.MouseUp, Button = (MouseButton)(k - 1000) }
                : new MacroStep { Type = StepType.KeyUp, Key = k });
        return Simplify(steps);
    }

    /// <summary>Turns "down, short wait, up" of the same key into a single tap / click.</summary>
    static List<MacroStep> Simplify(List<MacroStep> s)
    {
        var r = new List<MacroStep>();
        for (int i = 0; i < s.Count; i++)
        {
            var a = s[i];
            MacroStep? wait = i + 1 < s.Count && s[i + 1].Type == StepType.Delay ? s[i + 1] : null;
            var b = i + (wait != null ? 2 : 1) < s.Count ? s[i + (wait != null ? 2 : 1)] : null;
            int press = wait?.DelayMin ?? 0;
            if (b != null && press <= 250)
            {
                if (a.Type == StepType.KeyDown && b.Type == StepType.KeyUp && a.Key == b.Key)
                {
                    r.Add(new MacroStep { Type = StepType.KeyTap, Key = a.Key, PressMin = Math.Max(press, 10), PressMax = Math.Max(press, 10) });
                    i += wait != null ? 2 : 1; continue;
                }
                if (a.Type == StepType.MouseDown && b.Type == StepType.MouseUp && a.Button == b.Button)
                {
                    r.Add(new MacroStep { Type = StepType.MouseClick, Button = a.Button, PressMin = Math.Max(press, 10), PressMax = Math.Max(press, 10) });
                    i += wait != null ? 2 : 1; continue;
                }
            }
            r.Add(a);
        }
        return r;
    }
}
