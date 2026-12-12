namespace DualLcd.Platform;

public static class PlatformInfo
{
    public static bool HasWindowsBackends =>
#if DUALLCD_WINDOWS
        true;
#else
        false;
#endif

    public const string ProcessName = "DualLcd";
}
