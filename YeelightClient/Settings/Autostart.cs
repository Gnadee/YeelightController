using Microsoft.Win32;

namespace YeelightClient.Settings;

/// <summary>Starts the app when the current user signs in. The registry is the only place this is stored.</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "YeelightClient";

    private static string Command => $"\"{Environment.ProcessPath}\"";

    /// <summary>False also if the entry belongs to a copy of the app in another folder.</summary>
    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return Command.Equals(key?.GetValue(ValueName) as string, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
            key.SetValue(ValueName, Command);
        else
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
