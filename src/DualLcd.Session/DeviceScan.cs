using DualLcd.Core;

namespace DualLcd.Session;

public static class DeviceScan
{
    public static IReadOnlyList<DetectedUsb> Build(
        IEnumerable<(int Vid, int Pid)> hidPresent,
        IEnumerable<(int Vid, int Pid, string Path)> bulkPresent)
    {
        var list = new List<DetectedUsb>();
        var seen = new HashSet<(int Vid, int Pid)>();
        foreach (var hid in hidPresent)
        {
            if (!PanelCatalog.Match(hid.Vid, hid.Pid).Any(m => m.Transport == TransportKind.Hid))
                continue;
            if (!seen.Add((hid.Vid, hid.Pid)))
                continue;
            list.Add(new DetectedUsb(hid.Vid, hid.Pid, $"{hid.Vid:X4}:{hid.Pid:X4}", null, "hidusb"));
        }
        foreach (var bulk in bulkPresent)
        {
            if (!PanelCatalog.Match(bulk.Vid, bulk.Pid).Any(m => m.Transport is TransportKind.LyBulk or TransportKind.Ly1Bulk))
                continue;
            if (!seen.Add((bulk.Vid, bulk.Pid)))
                continue;
            list.Add(new DetectedUsb(bulk.Vid, bulk.Pid, bulk.Path, null, "winusb"));
        }
        return list;
    }
}
