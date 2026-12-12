using System.Runtime.Versioning;

namespace DualLcd.Platform;

public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static int Register(string exe)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(exe))
            return 0;
        RegisterWindows(exe);
        return 0;
    }

    public static int Unregister()
    {
        if (!OperatingSystem.IsWindows())
            return 0;
        UnregisterWindows();
        return 0;
    }

    [SupportedOSPlatform("windows")]
    private static void RegisterWindows(string exe)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
        key?.SetValue("DualLcd", $"\"{exe}\" --startup");
    }

    [SupportedOSPlatform("windows")]
    private static void UnregisterWindows()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue("DualLcd", throwOnMissingValue: false);
    }
}
