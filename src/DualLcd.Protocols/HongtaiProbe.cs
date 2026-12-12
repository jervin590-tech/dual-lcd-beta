using DualLcd.Core;

namespace DualLcd.Protocols;

/// <summary>Allows only the read-only getInfo sequence. Any other write throws.</summary>
public sealed class ProbeOnlyLink : IByteLink
{
    private readonly IByteLink _inner;

    public ProbeOnlyLink(IByteLink inner) => _inner = inner;

    public void Write(ReadOnlySpan<byte> data)
    {
        if (!Allowed(data))
            throw new ProtocolException("A probe may only send the flush marker, the zero gap, or getInfo.");
        _inner.Write(data);
    }

    public int Read(Span<byte> buffer) => _inner.Read(buffer);

    public void DiscardInput() => _inner.DiscardInput();

    public static bool Allowed(ReadOnlySpan<byte> data) =>
        data.SequenceEqual(HongtaiCodec.FlushMarker)
        || data.SequenceEqual(HongtaiCodec.FlushZeros)
        || data.SequenceEqual(HongtaiCodec.Info());
}

public static class HongtaiProbe
{
    public static HongtaiIdentity? TryRead(IByteLink link, IPacer pacer, int pid, SizePx fallback, TimeSpan readFor)
    {
        var gate = new ProbeOnlyLink(link);
        gate.Write(HongtaiCodec.FlushMarker);
        pacer.Wait(TimeSpan.FromMilliseconds(100));
        gate.Write(HongtaiCodec.FlushZeros);
        pacer.Wait(TimeSpan.FromMilliseconds(150));
        gate.DiscardInput();
        gate.Write(HongtaiCodec.Info());
        var inbox = new List<byte>();
        var deadline = DateTime.UtcNow + readFor;
        var buffer = new byte[256];
        while (DateTime.UtcNow < deadline)
        {
            int n = gate.Read(buffer);
            if (n > 0)
            {
                inbox.AddRange(buffer.AsSpan(0, n).ToArray());
                if (HongtaiCodec.TryTakeFrame(inbox, out var command, out var payload) && command == HongtaiCodec.CmdInfo)
                {
                    var json = System.Text.Encoding.UTF8.GetString(payload).Trim('\0', ' ', '\r', '\n');
                    var identity = HongtaiIdentityParser.Parse(json, pid, fallback);
                    if (identity.Native.Width > 0 && identity.Native.Height > 0)
                        return identity;
                }
            }
            else
                pacer.Wait(TimeSpan.FromMilliseconds(20));
        }
        return null;
    }
}
