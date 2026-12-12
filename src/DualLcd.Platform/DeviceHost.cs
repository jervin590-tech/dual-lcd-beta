using DualLcd.Session;

namespace DualLcd.Platform;

/// <summary>
/// Starts the Windows transport, telemetry, and virtual-monitor workers.
/// On Linux the workers are not started; the session still simulates.
/// </summary>
public sealed class DeviceHost : IDisposable
{
    private readonly ScreenDesk _desk;
    private CancellationTokenSource? _stop;

    public DeviceHost(ScreenDesk desk) => _desk = desk;

    public void Start()
    {
        _stop = new CancellationTokenSource();
        if (!OperatingSystem.IsWindows())
            return;
        WindowsRuntime.Start(_desk, _stop.Token);
    }

    public void Stop()
    {
        _stop?.Cancel();
        if (OperatingSystem.IsWindows())
            WindowsRuntime.Stop();
    }

    public void Dispose()
    {
        Stop();
        _stop?.Dispose();
    }
}

public static class VendorWindow
{
    public static void CloseByName(IReadOnlyList<string> names)
    {
#if DUALLCD_WINDOWS
        Windows.VendorWindowNative.Close(names);
#else
        _ = names;
#endif
    }
}

public static class WindowsRuntime
{
    public static void Start(ScreenDesk desk, CancellationToken token)
    {
#if DUALLCD_WINDOWS
        Windows.WindowsRuntimeHost.Start(desk, token);
#else
        _ = desk;
        _ = token;
#endif
    }

    public static void Stop()
    {
#if DUALLCD_WINDOWS
        Windows.WindowsRuntimeHost.Stop();
#endif
    }
}
