using System;
using System.Diagnostics;
using Microsoft.Win32;

namespace MiniKeys.Core;

/// <summary>
/// Start with Windows. Normal mode uses the HKCU Run key. Admin mode uses a logon scheduled task with
/// "highest privileges", the only way to start elevated at logon without a UAC prompt every boot.
/// </summary>
public static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "MiniKeys";

    public static void Apply(bool enabled, bool asAdmin)
    {
        bool useTask = enabled && asAdmin && Elevation.IsElevated;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled && !useTask) key.SetValue(Name, $"\"{Environment.ProcessPath}\" --tray");
            else key.DeleteValue(Name, false);
        }
        catch (Exception ex) { Log.Error("autostart (run key)", ex); }

        // Creating or deleting a highest-privilege task needs admin, so only touch it when elevated.
        if (!Elevation.IsElevated) return;
        if (useTask)
            Schtasks($"/Create /F /TN \"{Name}\" /SC ONLOGON /RL HIGHEST /TR \"\\\"{Environment.ProcessPath}\\\" --tray\"");
        else
            Schtasks($"/Delete /F /TN \"{Name}\"");
    }

    static void Schtasks(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true });
            p?.WaitForExit(5000);
        }
        catch (Exception ex) { Log.Error("autostart (task)", ex); }
    }
}
