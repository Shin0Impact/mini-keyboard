using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using MiniKeys.Core;
using static MiniKeys.Native.Win32;

namespace MiniKeys.Device;

/// <summary>
/// Talks to the 1189:8890 "MINI KeyBoard" (CH55x based, 12 keys + 2 knobs, 3 hardware layers).
///
/// Protocol (reverse engineered, firmware with output report ID 3):
///   every packet is a 65 byte output report on interface MI_01 (usage page 0xFF00): [reportId, payload...]
///   select layer      : A1 LL                                  (LL = layer 1..3)
///   keyboard binding  : KK (LL&lt;&lt;4|1) N i MM CC                 one packet per i = 0..N (i=0 carries the
///                                                              first modifier and keycode 0)
///   media binding     : KK (LL&lt;&lt;4|2) lo hi                      (16 bit consumer usage)
///   mouse binding     : KK (LL&lt;&lt;4|3) buttons x y wheel mods
///   LED mode          : B0 (LL&lt;&lt;4|8) mode    (0..2 = built-in effects, 3 = off; 3 is not exposed by the vendor app)
///   commit to flash   : AA AA   (after a key binding)   /   AA A1 (after an LED change)
///   KK = 1..12 keys, 13/14/15 = knob 1 left/press/right, 16/17/18 = knob 2 left/press/right.
/// </summary>
/// <summary>Something the keyboard can do by itself, stored in its memory.</summary>
public abstract record DeviceAction
{
    public sealed record Keys((byte Mods, byte Code)[] Sequence) : DeviceAction
    {
        public bool Equals(Keys? o) => o != null && Sequence.SequenceEqual(o.Sequence);
        public override int GetHashCode() => Sequence.Aggregate(17, (h, x) => h * 31 + x.GetHashCode());
    }
    public sealed record Media(ushort Usage) : DeviceAction;
    public sealed record Mouse(byte Buttons, sbyte X, sbyte Y, sbyte Wheel, byte Mods) : DeviceAction;
}

public static class MiniKeyboard
{
    public const ushort Vid = 0x1189, Pid = 0x8890;
    const string VidPid = "vid_1189&pid_8890";

    public static string? ConfigInterfacePath() =>
        Hid.DevicePaths().FirstOrDefault(p => p.Contains(VidPid, StringComparison.OrdinalIgnoreCase)
                                              && p.Contains("mi_01", StringComparison.OrdinalIgnoreCase));

    /// <summary>The consumer-control collection that the knobs report through.</summary>
    public static string? ConsumerInterfacePath()
    {
        foreach (var p in Hid.DevicePaths())
        {
            if (!p.Contains(VidPid, StringComparison.OrdinalIgnoreCase)) continue;
            using var h = Hid.Open(p, false, false);
            if (h.IsInvalid) continue;
            var caps = Hid.Caps(h);
            if (caps is { UsagePage: 0x0C, Usage: 0x01 }) return p;
        }
        return null;
    }

    public static bool IsPresent() => ConfigInterfacePath() != null;

    /// <summary>Consumer usage the app programs for a knob input. 0x07..0x1F are reserved in the HID
    /// usage tables, so Windows ignores them and nothing leaks to other apps.</summary>
    public static ushort TriggerUsage(int inputId) => (ushort)(0x06 + inputId);
    public static int InputFromUsage(ushort usage) => usage >= 0x07 && usage <= 0x18 ? usage - 0x06 : 0;

    /// <summary>HID keyboard usage (F13..F24) for a key input 1..12.</summary>
    public static byte TriggerKeyUsage(int inputId) => (byte)(0x68 + inputId - 1);

    sealed class Session : IDisposable
    {
        readonly SafeFileHandle _h;
        public byte ReportId { get; }
        public Session(string path)
        {
            _h = Hid.Open(path, true, true);
            if (_h.IsInvalid) throw new InvalidOperationException($"Could not open the keyboard (error {Marshal.GetLastWin32Error()}). Close the vendor app if it is running.");
            // Same detection the firmware family expects: the report ID that the driver accepts.
            foreach (byte id in new byte[] { 3, 0, 2 })
            {
                var probe = new byte[65]; probe[0] = id;
                if (WriteFile(_h, probe, probe.Length, out _, IntPtr.Zero)) { ReportId = id; return; }
            }
            throw new InvalidOperationException("The keyboard rejected every report format.");
        }
        public void Send(params byte[] payload)
        {
            var b = new byte[65];
            b[0] = ReportId;
            Array.Copy(payload, 0, b, 1, Math.Min(payload.Length, 64));
            if (!WriteFile(_h, b, b.Length, out _, IntPtr.Zero))
                throw new InvalidOperationException($"Write to keyboard failed (error {Marshal.GetLastWin32Error()}).");
            Thread.Sleep(12);
        }
        byte TypeByte(int layer, int type) => (byte)(ReportId == 0 ? type & 0x0F : (layer << 4) | type);
        public void SelectLayer(int layer) { if (ReportId != 0) Send(0xA1, (byte)layer); }

        public void BindKeyboard(int layer, int key, byte mods, params byte[] codes) =>
            BindKeys(layer, key, codes.Select((c, i) => (i == 0 ? mods : (byte)0, c)).ToArray());

        /// <summary>Up to 5 keystrokes, each with its own modifier byte (Ctrl 1, Shift 2, Alt 4, Win 8).</summary>
        public void BindKeys(int layer, int key, (byte Mods, byte Code)[] seq)
        {
            SelectLayer(layer);
            int n = seq.Length;
            byte t = TypeByte(layer, 1);
            Send((byte)key, t, (byte)n, 0, n > 0 ? seq[0].Mods : (byte)0, 0);
            for (int i = 1; i <= n; i++) Send((byte)key, t, (byte)n, (byte)i, seq[i - 1].Mods, seq[i - 1].Code);
            Send(0xAA, 0xAA);
        }

        /// <summary>Mouse action: buttons (1 L, 2 R, 4 M), relative move, wheel (+1 up / -1 down), held modifiers.</summary>
        public void BindMouse(int layer, int key, byte buttons, sbyte x, sbyte y, sbyte wheel, byte mods)
        {
            SelectLayer(layer);
            Send((byte)key, TypeByte(layer, 3), buttons, (byte)x, (byte)y, (byte)wheel, mods);
            Send(0xAA, 0xAA);
        }

        public void Write(int key, DeviceAction a)
        {
            switch (a)
            {
                case DeviceAction.Keys k: BindKeys(1, key, k.Sequence); break;
                case DeviceAction.Media m: BindMedia(1, key, m.Usage); break;
                case DeviceAction.Mouse m: BindMouse(1, key, m.Buttons, m.X, m.Y, m.Wheel, m.Mods); break;
            }
        }
        public void BindMedia(int layer, int key, ushort usage)
        {
            SelectLayer(layer);
            Send((byte)key, TypeByte(layer, 2), (byte)(usage & 0xFF), (byte)(usage >> 8));
            Send(0xAA, 0xAA);
        }
        public void SetLed(int mode)
        {
            SelectLayer(1);
            Send(0xB0, TypeByte(1, 8), (byte)mode);
            Send(0xAA, 0xA1);
        }
        public void Dispose() => _h.Dispose();
    }

    static Session OpenSession() => new(ConfigInterfacePath() ?? throw new InvalidOperationException("Mini keyboard not found. Is it plugged in?"));

    /// <summary>The action an input sends in app mode (an otherwise unused key / consumer code MiniKeys catches).</summary>
    public static DeviceAction TriggerFor(int id) => InputIds.IsKnob(id)
        ? new DeviceAction.Media(TriggerUsage(id))
        : new DeviceAction.Keys(new[] { ((byte)0, TriggerKeyUsage(id)) });

    /// <summary>
    /// Writes actions to the keyboard's memory. This firmware always runs layer 1 (the layer command only picks
    /// which layer is being programmed), so only layer 1 is written. Every write is a flash write, so callers
    /// should only pass inputs whose stored action actually changes.
    /// </summary>
    public static void Write(IReadOnlyList<(int Input, DeviceAction Action)> items, IProgress<double>? progress = null)
    {
        if (items.Count == 0) return;
        using var s = OpenSession();
        int done = 0;
        foreach (var (id, action) in items)
        {
            s.Write(id, action);
            progress?.Report(++done / (double)items.Count);
        }
        s.SelectLayer(1);
    }

    /// <summary>Full setup: every input on this model becomes an app trigger.</summary>
    public static void ProgramForApp(KeyboardModel model, IProgress<double>? progress = null) =>
        Write(InputIds.For(model).Select(id => (id, TriggerFor(id))).ToList(), progress);

    public static void SetLedMode(int mode)
    {
        using var s = OpenSession();
        s.SetLed(mode);
    }
}
