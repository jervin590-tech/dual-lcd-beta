using DualLcd.Core;

namespace DualLcd.Session;

public static class DeviceScan
{
    public static IReadOnlyList<DetectedUsb> Build(
        IEnumerable<(string Port, int Vid, int Pid)> serialPorts,
        IEnumerable<(int Vid, int Pid)> hidPresent,
        IEnumerable<(int Vid, int Pid, string Path)> bulkPresent)
    {
        var list = new List<DetectedUsb>();
        var seen = new HashSet<(int Vid, int Pid)>();
        foreach (var port in serialPorts)
        {
            bool catalog = PanelCatalog.Match(port.Vid, port.Pid).Any(m => m.Transport == TransportKind.UsbSerial);
            bool candidate = !catalog && port.Vid == 0x33C3 && port.Pid != 0xF101;
            if (!catalog && !candidate)
                continue;
            if (!seen.Add((port.Vid, port.Pid)))
                continue;
            list.Add(new DetectedUsb(port.Vid, port.Pid, port.Port, port.Port, "usbser", candidate));
        }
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
