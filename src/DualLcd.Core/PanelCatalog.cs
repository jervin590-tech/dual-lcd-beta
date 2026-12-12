namespace DualLcd.Core;

/// <summary>
/// Screens this program drives. JPEG size always comes from the panel's own
/// info reply when the device is open. The sizes here are the defaults used
/// before that reply, and the virtual-monitor modes Wallpaper Engine should target.
/// </summary>
public static class PanelCatalog
{
    public static readonly PanelModel JungleLeopardPf360 = new(
        "jl-pf360",
        ScreenFamily.JungleLeopard,
        "Jungle Leopard PF 360",
        new UsbId(0x33C3, 0x7788),
        TransportKind.UsbSerial,
        new SizePx(960, 480),
        new SizePx(480, 960),
        new SizePx(960, 1920),
        "USB CDC COM port, inbox usbser, 2 Mbaud 8N1 DTR on. getInfo supplies the real JPEG size. Portrait view is a host rotation of the 960×480 framebuffer Krux verified.");

    public static readonly PanelModel JungleLeopardPf360Pid7792 = new(
        "jl-pf360-7792",
        ScreenFamily.JungleLeopard,
        "Jungle Leopard PF 360 (7792)",
        new UsbId(0x33C3, 0x7792),
        TransportKind.UsbSerial,
        new SizePx(960, 480),
        new SizePx(480, 960),
        new SizePx(960, 1920),
        "Same Hongtai frames. 7792 is several products; width, height and version from getInfo decide PF 360 versus the 9.16\" Majesty path.");

    public static readonly PanelModel Trofeo686 = new(
        "trofeo-6.86",
        ScreenFamily.Trofeo,
        "Trofeo Vision 6.86\"",
        new UsbId(0x0416, 0x5302),
        TransportKind.Hid,
        new SizePx(1280, 480),
        new SizePx(1280, 480),
        new SizePx(2560, 960),
        "USB HID, inbox driver. PM 128 or 68 is 1280×480 JPEG. Other 0416:5302 products are left alone unless forced.");

    public static readonly PanelModel Trofeo916 = new(
        "trofeo-9.16",
        ScreenFamily.Trofeo,
        "Trofeo Vision 9.16\"",
        new UsbId(0x0416, 0x5408),
        TransportKind.LyBulk,
        new SizePx(1920, 462),
        new SizePx(1920, 462),
        new SizePx(3840, 924),
        "LY bulk. Native picture is 1920×462. Dual LCD sets up the screen driver. Virtual fallback is 2× because 462 is under 640.");

    public static readonly PanelModel Trofeo916Ly1 = new(
        "trofeo-9.16-ly1",
        ScreenFamily.Trofeo,
        "Trofeo Vision 9.16\" (LY1)",
        new UsbId(0x0416, 0x5409),
        TransportKind.Ly1Bulk,
        new SizePx(1920, 462),
        new SizePx(1920, 462),
        new SizePx(3840, 924),
        "LY1 bulk from the vendor decompile. Not confirmed on glass; handshake and chunk flag differ from 5408.");

    public static readonly PanelModel Trofeo113 = new(
        "trofeo-11.3",
        ScreenFamily.Trofeo,
        "Trofeo Vision 11.3\"",
        new UsbId(0x0416, 0x5408),
        TransportKind.LyBulk,
        new SizePx(1920, 440),
        new SizePx(1920, 440),
        new SizePx(3840, 880),
        "Same 0416:5408 LY bulk port as the 9.16\". Handshake byte 20 equal to 0x05 is PM 69. Default picture is 1920×440. WinUSB is required.");

    public static IReadOnlyList<PanelModel> All { get; } =
    [
        JungleLeopardPf360,
        JungleLeopardPf360Pid7792,
        Trofeo686,
        Trofeo916,
        Trofeo916Ly1,
        Trofeo113,
    ];

    public static PanelModel? ById(string id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<PanelModel> Match(int vid, int pid) =>
        All.Where(p => p.Usb.Vid == vid && p.Usb.Pid == pid).ToArray();

    public static ScreenFamily? MatchFamily(int vid, int pid)
    {
        if (vid == 0x33C3 && pid != 0xF101)
            return ScreenFamily.JungleLeopard;
        if (vid == 0x0416 && pid is 0x5302 or 0x5408 or 0x5409)
            return ScreenFamily.Trofeo;
        return null;
    }

    public static IReadOnlyList<PanelModel> ForFamily(ScreenFamily family) =>
        All.Where(p => p.Family == family).ToArray();

    public static readonly int[] Trofeo113Heights = [440, 400, 480];

    public static IReadOnlyList<(SizePx Size, int Hertz)> VirtualModes(PanelModel panel)
    {
        var list = new List<(SizePx, int)>();
        foreach (var size in new[] { panel.VirtualMonitor, panel.VirtualFallback })
        {
            list.Add((size, 60));
            list.Add((size, 30));
        }
        return list;
    }
}

public static class Trofeo113Sizes
{
    public static readonly SizePx Default = new(1920, 440);
    public static readonly SizePx Alternate400 = new(1920, 400);
    public static readonly SizePx Reported480 = new(1920, 480);

    public static bool IsChoice(int height) => height is 440 or 400 or 480;

    public static SizePx Of(int height) => IsChoice(height) ? new SizePx(1920, height) : Default;

    public static SizePx Fallback(int height) => new(3840, Of(height).Height * 2);
}
