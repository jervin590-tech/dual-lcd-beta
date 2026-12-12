using DualLcd.Core;
using DualLcd.Session;

namespace DualLcd.Platform;

/// <summary>
/// The app's entry to the turnkey fixes. On an installed Windows copy these are the real helper,
/// window closing, Find My Screen, virtual display and Wallpaper Engine pieces; elsewhere the fixes
/// report honestly that they only run on Windows.
/// </summary>
public static class TurnkeyPlatform
{
    public static IFixServices CreateFixServices(ScreenDesk desk)
    {
#if DUALLCD_WINDOWS
        if (OperatingSystem.IsWindows())
            return new Windows.WindowsFixServices(desk);
#endif
        return new TurnkeyFixServices(desk, new UnavailableHelperRunner(), new NoVendorWindows(), new NoVirtualDisplayHost());
    }

    public static ScreenFinderFlow CreateFinder(ScreenDesk desk)
    {
#if DUALLCD_WINDOWS
        if (OperatingSystem.IsWindows())
            return new ScreenFinderFlow(desk, new Windows.ScreenFinderService());
#endif
        return new ScreenFinderFlow(desk, new NoScreenInventory());
    }

    public static bool WallpaperEngineInstalled()
    {
#if DUALLCD_WINDOWS
        if (OperatingSystem.IsWindows())
            return Windows.WallpaperEngineApp.Installed();
#endif
        return false;
    }

    public static bool WallpaperEngineRunning()
    {
#if DUALLCD_WINDOWS
        if (OperatingSystem.IsWindows())
            return Windows.WallpaperEngineApp.Running();
#endif
        return false;
    }

    public static bool OpenWallpaperEngine()
    {
#if DUALLCD_WINDOWS
        if (OperatingSystem.IsWindows())
        {
            Windows.WallpaperEngineApp.Open();
            return true;
        }
#endif
        return false;
    }

    public static int VirtualOutputCount()
    {
#if DUALLCD_WINDOWS
        if (OperatingSystem.IsWindows())
            return Windows.DisplayArranger.VirtualOutputs().Count;
#endif
        return 0;
    }

    public static void NoteDisplayChange()
    {
#if DUALLCD_WINDOWS
        if (OperatingSystem.IsWindows())
            Windows.DisplayArranger.NoteDisplayChange();
#endif
    }
}
