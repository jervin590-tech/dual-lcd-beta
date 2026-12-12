namespace DualLcd.Core;

/// <summary>
/// Names that ship in the process, mutex, task and installer.
/// Thermalright TRCC kills any process whose name contains USBLCD.
/// </summary>
public static class AppIdentity
{
    public const string Product = "Dual LCD";
    public const string ProcessName = "DualLcd";
    public const string Executable = "DualLcd.exe";
    public const string MutexName = @"Local\DualLcd.Instance";
    public const string ShowEventName = @"Local\DualLcd.Show";
    public const string TaskName = "DualLcdStartup";
    public const string PipeName = "MTTVirtualDisplayPipe";
    public const string PipePath = @"\\.\pipe\MTTVirtualDisplayPipe";
    public const string SettingsXml = @"C:\VirtualDisplayDriver\vdd_settings.xml";
    public const string LhmPackageVersion = "0.9.6";
    public const string PawnIoMinimum = "2.2.0";

    public static bool TryClaim(string mutexName, out Mutex? mutex, Action? signalExisting = null)
    {
        mutex = null;
        try
        {
            mutex = new Mutex(true, mutexName, out var created);
            if (created)
                return true;
            signalExisting?.Invoke();
            mutex.Dispose();
            mutex = null;
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            mutex?.Dispose();
            mutex = null;
            return false;
        }
    }

    public static void Guard()
    {
        foreach (var value in new[] { Product, ProcessName, Executable, MutexName, ShowEventName, TaskName })
        {
            if (value.Contains("USBLCD", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"'{value}' must not contain USBLCD. TRCC kills those processes.");
        }
    }
}
