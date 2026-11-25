using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using static MiniKeys.Native.Win32;

namespace MiniKeys.Core;

/// <summary>
/// Windows blocks input sent from a normal app into a window running as administrator (UIPI).
/// Many games (HoYoverse titles, games with anti-cheat) run elevated, so MiniKeys must too for them.
/// </summary>
public static class Elevation
{
    public static bool IsElevated { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr token, int cls, IntPtr info, int len, out int ret);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);

    /// <summary>True when the process runs at High integrity or above (or is protected so we can't even ask).</summary>
    public static bool ProcessIsElevated(uint pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return true; // protected / system process: we can't send input to it either
        try
        {
            if (!OpenProcessToken(h, 0x8 /*TOKEN_QUERY*/, out var token)) return true;
            var buf = Marshal.AllocHGlobal(256);
            try
            {
                if (!GetTokenInformation(token, 25 /*TokenIntegrityLevel*/, buf, 256, out _)) return false;
                var sid = Marshal.ReadIntPtr(buf);
                int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                int level = Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
                return level >= 0x3000; // SECURITY_MANDATORY_HIGH_RID
            }
            finally { Marshal.FreeHGlobal(buf); CloseHandle(token); }
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Starts an elevated copy of MiniKeys (UAC prompt). Returns false if the user said no.</summary>
    public static bool RelaunchElevated(string args = "")
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return false; } // cancelled UAC
    }
}
