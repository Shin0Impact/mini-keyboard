using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static MiniKeys.Native.Win32;

namespace MiniKeys.Device;

/// <summary>Minimal HID enumeration helpers built directly on SetupAPI/hid.dll.</summary>
internal static class Hid
{
    public static List<string> DevicePaths()
    {
        var result = new List<string>();
        HidD_GetHidGuid(out var guid);
        var set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return result;
        try
        {
            for (int i = 0; ; i++)
            {
                var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data)) break;
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int required, IntPtr.Zero);
                if (required <= 0) continue;
                var buf = Marshal.AllocHGlobal(required);
                try
                {
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetail(set, ref data, buf, required, out _, IntPtr.Zero))
                        result.Add(Marshal.PtrToStringUni(buf + 4) ?? "");
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return result;
    }

    public static SafeFileHandle Open(string path, bool read, bool write)
    {
        uint access = (read ? GENERIC_READ : 0) | (write ? GENERIC_WRITE : 0);
        return CreateFile(path, access, FILE_SHARE_RW, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
    }

    public static HIDP_CAPS? Caps(SafeFileHandle h)
    {
        if (!HidD_GetPreparsedData(h, out var pp)) return null;
        try { return HidP_GetCaps(pp, out var caps) == 0x110000 ? caps : null; }
        finally { HidD_FreePreparsedData(pp); }
    }
}
