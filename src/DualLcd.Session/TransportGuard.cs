namespace DualLcd.Session;

public static class TransportGuard
{
    public static void Write(ScreenDesk desk, ScreenChannel channel, DateTimeOffset now, Action write)
    {
        try
        {
            write();
        }
        catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException)
        {
            desk.MarkTransportClosed(channel, now, ex.Message);
        }
    }
}

public sealed class ScanClock
{
    public int Scans { get; private set; }
    public DateTimeOffset Last { get; private set; } = DateTimeOffset.MinValue;

    public bool Due(DateTimeOffset now, TimeSpan every)
    {
        if (now - Last < every)
            return false;
        Last = now;
        Scans++;
        return true;
    }
}
