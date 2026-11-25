using System;
using System.Collections.Generic;
using System.Linq;
using MiniKeys.Device;

namespace MiniKeys.Core;

/// <summary>
/// Keeps the keyboard's memory in the right state:
///   MiniKeys running → every input sends its app trigger (so the app can run full macros),
///   MiniKeys closed  → inputs with a simple binding in the Default profile do it by themselves.
/// Each write wears the keyboard's flash a little, so only inputs whose stored action changes are written.
/// </summary>
public static class DeviceSync
{
    static readonly object Gate = new();

    public static void EnsureAppMode(Config cfg) => Apply(cfg, InputIds.For(cfg.Settings.Model)
        .Select(id => (id, MiniKeyboard.TriggerFor(id))).ToList());

    /// <summary>MiniKeys is closing: keep the chosen on-board layout, or the Default profile's simple actions.</summary>
    /// <returns>How many inputs now do something by themselves.</returns>
    public static int EnsureStandalone(Config cfg)
    {
        if (cfg.Layout(cfg.Settings.ClosedLayoutId) is { } layout) return EnsureLayout(cfg, layout);
        var plan = Standalone.Plan(cfg);
        // Inputs with no simple action keep their app trigger; that is harmless when the app is closed.
        Apply(cfg, plan.Select(p => (p.Input, p.Action ?? MiniKeyboard.TriggerFor(p.Input))).ToList());
        return plan.Count(p => p.Action != null);
    }

    /// <summary>
    /// Writes an on-board layout: its inputs become real hardware keys / media / mouse actions; inputs the layout
    /// leaves empty stay app triggers, so app macros keep working on them.
    /// </summary>
    public static int EnsureLayout(Config cfg, OnboardLayout layout)
    {
        var items = InputIds.For(cfg.Settings.Model)
            .Select(id => (id, Action: layout.Find(id)?.ToAction()))
            .ToList();
        Apply(cfg, items.Select(x => (x.id, x.Action ?? MiniKeyboard.TriggerFor(x.id))).ToList());
        return items.Count(x => x.Action != null);
    }

    /// <summary>True when the keyboard holds exactly this layout already (nothing would be written).</summary>
    public static bool Holds(Config cfg, OnboardLayout layout) =>
        InputIds.For(cfg.Settings.Model).All(id =>
            cfg.Settings.StoredOnDevice.TryGetValue(id, out var sig) &&
            sig == Standalone.Signature(layout.Find(id)?.ToAction() ?? MiniKeyboard.TriggerFor(id)));

    /// <summary>Forget what we think is stored (e.g. after another tool changed the keyboard) so everything is rewritten.</summary>
    public static void Forget(Config cfg) { lock (Gate) cfg.Settings.StoredOnDevice = new(); ConfigStore.MarkDirty(); }

    static void Apply(Config cfg, List<(int Input, DeviceAction Action)> wanted)
    {
        lock (Gate)
        {
            var stored = cfg.Settings.StoredOnDevice;
            var todo = wanted.Where(w => !stored.TryGetValue(w.Input, out var sig) || sig != Standalone.Signature(w.Action)).ToList();
            if (todo.Count == 0) return;
            try
            {
                MiniKeyboard.Write(todo);
                var copy = new Dictionary<int, string>(stored);
                foreach (var t in todo) copy[t.Input] = Standalone.Signature(t.Action);
                cfg.Settings.StoredOnDevice = copy;
                ConfigStore.MarkDirty();
                Log.Info($"keyboard: wrote {todo.Count} input(s): {string.Join(", ", todo.Select(t => $"{t.Input}={Standalone.Signature(t.Action)}"))}");
            }
            catch (Exception ex)
            {
                // Partial writes leave us unsure, so forget everything and rewrite next time.
                cfg.Settings.StoredOnDevice = new();
                Log.Error("keyboard write", ex);
                throw;
            }
        }
    }
}
