using DualLcd.Core;
using DualLcd.Protocols;

namespace DualLcd.Session;

/// <summary>
/// The hardware worker's decisions, without USB. Poll stops at Handshake.
/// Streaming starts only after a successful handshake. CloseHandles disposes the fake port.
/// </summary>
public sealed class FakeTransportHost
{
    public bool Disposed { get; private set; }
    public int Handshakes { get; private set; }
    public bool FailHandshake { get; set; }

    public void Step(ScreenDesk desk, DateTimeOffset now, bool junglePresent, bool trofeoPresent, IReadOnlyList<string>? processes = null)
    {
        var devices = new List<DetectedUsb>();
        if (junglePresent)
            devices.Add(new DetectedUsb(desk.Jungle.Model.Usb.Vid, desk.Jungle.Model.Usb.Pid, "usb", "COM9", "usbser"));
        if (trofeoPresent)
            devices.Add(new DetectedUsb(desk.Trofeo.Model.Usb.Vid, desk.Trofeo.Model.Usb.Pid, "usb", null, "hidusb"));
        desk.Poll(now, devices, processes ?? [], false, false);
        Advance(desk, desk.Jungle, now, Hongtai: true);
        Advance(desk, desk.Trofeo, now, Hongtai: false);
    }

    private void Advance(ScreenDesk desk, ScreenChannel channel, DateTimeOffset now, bool Hongtai)
    {
        if (channel.Link.CloseHandles)
        {
            Disposed = true;
            channel.Link.ConsumeCloseRequest();
        }
        if (channel.Link.Phase != PanelPhase.Handshake)
            return;
        Handshakes++;
        if (FailHandshake)
        {
            desk.MarkTransportClosed(channel, now, "handshake failed");
            return;
        }
        if (Hongtai)
        {
            desk.ApplyHongtaiIdentity(channel, new HongtaiIdentity(
                HongtaiPath.Family, channel.Framebuffer, channel.Model.Product, "3.1", false, false, null));
        }
        else if (channel.Model.Transport == TransportKind.Hid)
        {
            desk.ApplyTrofeoHid(channel, 128, 1);
        }
    }
}
