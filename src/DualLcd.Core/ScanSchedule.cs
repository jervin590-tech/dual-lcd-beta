namespace DualLcd.Core;

public static class ScanSchedule
{
    public static TimeSpan Interval(bool anyOpening, bool held, bool allStreaming)
    {
        if (anyOpening)
            return TimeSpan.FromSeconds(1);
        if (held)
            return TimeSpan.FromSeconds(10);
        if (allStreaming)
            return TimeSpan.FromSeconds(30);
        return TimeSpan.FromSeconds(3);
    }

    public static bool WantProcessList(bool allStreaming, bool openDenied) =>
        !allStreaming || openDenied;
}
