namespace DualLcd.Protocols;

public interface IBulkPipe : IDisposable
{
    byte OutId { get; }
    byte InId { get; }
    void Write(ReadOnlySpan<byte> data);
    byte[] Read(int maxBytes);
}

public static class LySession
{
    public static TrofeoLyInfo Handshake(IBulkPipe pipe, TrofeoBulkKind kind)
    {
        foreach (var length in TrofeoLy.HandshakeLengths(kind))
        {
            var hello = new byte[length];
            var stock = TrofeoLy.Handshake(kind);
            stock.AsSpan(0, Math.Min(stock.Length, length)).CopyTo(hello);
            pipe.Write(hello);
            var reply = pipe.Read(512);
            if (reply.Length == 0)
                throw new TimeoutException("The Trofeo LY handshake read timed out.");
            if (TrofeoLy.TryParse(reply, kind, false, out var info))
                return info;
        }
        throw new InvalidOperationException("The Trofeo LY handshake was not understood.");
    }

    public static (byte Out, byte In) PickPipes(IEnumerable<(byte Id, int PipeType)> pipes)
    {
        byte? outbound = null;
        byte? inbound = null;
        foreach (var pipe in pipes)
        {
            if (pipe.PipeType != 2)
                continue;
            if ((pipe.Id & 0x80) == 0 && outbound == null)
                outbound = pipe.Id;
            if ((pipe.Id & 0x80) != 0 && inbound == null)
                inbound = pipe.Id;
        }
        return (outbound ?? 0x09, inbound ?? 0x81);
    }
}
