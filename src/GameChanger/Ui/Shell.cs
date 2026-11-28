using System.Diagnostics;
using GameChanger.Util;
using Microsoft.Win32;

namespace GameChanger.Ui;

internal static class Shell
{
    /// <summary>Opens a file with its default app, or a folder in Explorer.</summary>
    public static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn($"Couldn't open {path}: {ex.Message}"); }
    }

    public static void ShowInFolder(string file)
    {
        try { Process.Start("explorer.exe", $"/select,\"{file}\""); }
        catch (Exception ex) { Log.Warn($"Couldn't show {file}: {ex.Message}"); }
    }
}

/// <summary>"Start with Windows" via the current user's Run key. Starts in the tray.</summary>
internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "GameChanger";

    private static string Command => $"\"{Environment.ProcessPath}\" --tray";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled) key.SetValue(ValueName, Command);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>Keeps the Run entry pointing at this exe if the folder was moved.</summary>
    public static void RefreshPathIfEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(ValueName) is string current && current != Command) key.SetValue(ValueName, Command);
        }
        catch { /* not important */ }
    }
}
