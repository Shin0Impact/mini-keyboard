using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace MiniKeys.Core;

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

/// <summary>
/// Windows Core Audio: microphone mute and switching the default playback device.
/// Uses only built-in COM interfaces (MMDevice API, IAudioEndpointVolume, and the IPolicyConfig interface
/// that Windows' own sound settings use to change the default device).
/// </summary>
public static class Audio
{
    const int eRender = 0, eCapture = 1, DEVICE_STATE_ACTIVE = 1, CLSCTX_ALL = 23;

    // ------------------------------------------------------------------ microphone
    /// <summary>Mutes / unmutes the default microphone. Returns the new state (true = muted), or null if there's no mic.</summary>
    public static bool? SetMicMute(bool? mute)
    {
        var dev = DefaultDevice(eCapture);
        if (dev == null) return null;
        try
        {
            var vol = Volume(dev);
            try
            {
                Marshal.ThrowExceptionForHR(vol.GetMute(out bool current));
                bool target = mute ?? !current;
                var ctx = Guid.Empty;
                Marshal.ThrowExceptionForHR(vol.SetMute(target, ref ctx));
                return target;
            }
            finally { Marshal.ReleaseComObject(vol); }
        }
        finally { Marshal.ReleaseComObject(dev); }
    }

    public static bool? IsMicMuted()
    {
        var dev = DefaultDevice(eCapture);
        if (dev == null) return null;
        try
        {
            var vol = Volume(dev);
            try { return vol.GetMute(out bool m) == 0 ? m : null; }
            finally { Marshal.ReleaseComObject(vol); }
        }
        finally { Marshal.ReleaseComObject(dev); }
    }

    // ------------------------------------------------------------------ output devices
    public static List<AudioDevice> OutputDevices()
    {
        var list = new List<AudioDevice>();
        var en = Enumerator();
        try
        {
            string defId = "";
            if (en.GetDefaultAudioEndpoint(eRender, 0, out var def) == 0) { def.GetId(out defId); Marshal.ReleaseComObject(def); }
            Marshal.ThrowExceptionForHR(en.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out var col));
            try
            {
                col.GetCount(out int n);
                for (int i = 0; i < n; i++)
                {
                    col.Item(i, out var d);
                    try
                    {
                        d.GetId(out string id);
                        list.Add(new AudioDevice(id, FriendlyName(d) ?? id, id == defId));
                    }
                    finally { Marshal.ReleaseComObject(d); }
                }
            }
            finally { Marshal.ReleaseComObject(col); }
        }
        finally { Marshal.ReleaseComObject(en); }
        return list.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Makes a playback device the default for every role (apps, media, calls).</summary>
    public static void SetDefaultOutput(string id)
    {
        var policy = (IPolicyConfig)new CPolicyConfigClient();
        try
        {
            for (int role = 0; role <= 2; role++) Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(id, role));
        }
        finally { Marshal.ReleaseComObject(policy); }
    }

    /// <summary>Cycles to the next / previous output. Returns the device that is now default.</summary>
    public static AudioDevice? CycleOutput(int direction)
    {
        var devs = OutputDevices();
        if (devs.Count == 0) return null;
        int cur = devs.FindIndex(d => d.IsDefault);
        var next = devs[((cur < 0 ? 0 : cur) + direction % devs.Count + devs.Count) % devs.Count];
        SetDefaultOutput(next.Id);
        return next;
    }

    /// <summary>Switches to a device by saved id, falling back to a name match (ids change if a device is re-installed).</summary>
    public static AudioDevice? SelectOutput(string id, string name)
    {
        var devs = OutputDevices();
        var d = devs.FirstOrDefault(x => x.Id == id)
                ?? devs.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? devs.FirstOrDefault(x => !string.IsNullOrEmpty(name) && x.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        if (d == null) return null;
        SetDefaultOutput(d.Id);
        return d;
    }

    // ------------------------------------------------------------------ helpers
    static IMMDeviceEnumerator Enumerator() => (IMMDeviceEnumerator)new MMDeviceEnumerator();

    static IMMDevice? DefaultDevice(int flow)
    {
        var en = Enumerator();
        try { return en.GetDefaultAudioEndpoint(flow, 0, out var d) == 0 ? d : null; }
        finally { Marshal.ReleaseComObject(en); }
    }

    static IAudioEndpointVolume Volume(IMMDevice dev)
    {
        var iid = typeof(IAudioEndpointVolume).GUID;
        Marshal.ThrowExceptionForHR(dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var o));
        return (IAudioEndpointVolume)o;
    }

    static string? FriendlyName(IMMDevice d)
    {
        if (d.OpenPropertyStore(0, out var store) != 0) return null;
        try
        {
            var key = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
            if (store.GetValue(ref key, out var pv) != 0) return null;
            try { return pv.vt == 31 /*VT_LPWSTR*/ ? Marshal.PtrToStringUni(pv.ptr) : null; }
            finally { PropVariantClear(ref pv); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);

    [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public int pid; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr ptr; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }
    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")] class CPolicyConfigClient { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out int count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(int channel, float levelDb, ref Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, ref Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(int channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    /// <summary>Undocumented but stable since Vista; used by Windows' sound settings and tools like EarTrumpet/SoundSwitch.</summary>
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
        [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
        [PreserveSig] int ResetDeviceFormat(IntPtr a);
        [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
        [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int GetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }
}
