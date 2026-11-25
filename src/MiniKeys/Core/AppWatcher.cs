using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using static MiniKeys.Native.Win32;

namespace MiniKeys.Core;

public readonly record struct ForegroundApp(string Exe, bool Elevated);

/// <summary>Reports the app that owns the foreground window. Must be created on a thread with a message loop.</summary>
public sealed class AppWatcher : IDisposable
{
    readonly WinEventProc _proc;
    readonly IntPtr _hook;
    public event Action<ForegroundApp>? ForegroundChanged;

    // Shell surfaces that briefly take focus (taskbar, desktop, Start, Alt+Tab, notifications). Switching
    // profile for these would just flicker back to the default profile, so they are ignored.
    static readonly HashSet<string> TransientClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "MultitaskingViewFrame",
        "XamlExplorerHostIslandWindow", "TaskSwitcherWnd", "ForegroundStaging", "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland", "Windows.UI.Core.CoreWindow", "#32768" /* menus */
    };
    static readonly HashSet<string> TransientExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "StartMenuExperienceHost.exe", "SearchHost.exe", "SearchApp.exe", "ShellExperienceHost.exe",
        "LockApp.exe", "ShellHost.exe"
    };

    public AppWatcher()
    {
        _proc = (_, _, hwnd, _, _, _, _) => Fire(hwnd);
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT);
    }

    public void FireCurrent() => Fire(GetForegroundWindow());

    void Fire(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero || TransientClasses.Contains(ClassOf(hwnd))) return;
            var (exe, pid) = Resolve(hwnd);
            if (string.IsNullOrEmpty(exe) || TransientExes.Contains(exe)) return;
            ForegroundChanged?.Invoke(new ForegroundApp(exe, Elevation.ProcessIsElevated(pid)));
        }
        catch (Exception ex) { Log.Error("foreground", ex); }
    }

    /// <summary>Finds the real app behind a window, including Store / UWP apps hosted by ApplicationFrameHost.</summary>
    static (string Exe, uint Pid) Resolve(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        var exe = ExeOfPid(pid);
        if (!exe.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) return (exe, pid);
        (string, uint) found = (exe, pid);
        EnumChildWindows(hwnd, (child, _) =>
        {
            GetWindowThreadProcessId(child, out uint cpid);
            if (cpid == pid) return true;
            var cexe = ExeOfPid(cpid);
            if (cexe.Length == 0) return true;
            found = (cexe, cpid);
            return false;
        }, IntPtr.Zero);
        return found;
    }

    public static string ExeOf(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "";
        return Resolve(hwnd).Exe;
    }

    static string ExeOfPid(uint pid)
    {
        if (pid == 0) return "";
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero)
        {
            try { using var p = Process.GetProcessById((int)pid); return p.ProcessName + ".exe"; } catch { return ""; }
        }
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? Path.GetFileName(sb.ToString()) : "";
        }
        finally { CloseHandle(h); }
    }

    static string ClassOf(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int max);

    /// <summary>Executables that currently have a visible window (for the "add app" picker).</summary>
    public static List<string> RunningApps()
    {
        var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        int session = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.MainWindowHandle != IntPtr.Zero && p.SessionId == session)
                {
                    var exe = ExeOf(p.MainWindowHandle);
                    set.Add(exe.Length > 0 ? exe : p.ProcessName + ".exe");
                }
            }
            catch { }
            finally { p.Dispose(); }
        }
        set.Remove(Process.GetCurrentProcess().ProcessName + ".exe");
        return set.ToList();
    }

    public void Dispose() => UnhookWinEvent(_hook);
}
