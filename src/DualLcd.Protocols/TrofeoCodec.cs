using System.Buffers.Binary;
using DualLcd.Core;

namespace DualLcd.Protocols;

public static class TrofeoHid
{
    public const int ReportPayload = 512;
    public const int ReportWrite = 513;
    public const byte ReportId = 0x00;
    public const int MaxJpeg = 450_000;
    /// <summary>Idle HID resend. The old 8 ms figure was a hardware note, not a host loop rate.</summary>
    public static readonly TimeSpan Sub1ResendDefault = TimeSpan.FromMilliseconds(250);

    public static byte[] Handshake()
    {
        var buf = new byte[ReportPayload];
        buf[0] = 0xDA;
        buf[1] = 0xDB;
        buf[2] = 0xDC;
        buf[3] = 0xDD;
        buf[12] = 0x01;
        return buf;
    }

    public static byte[] HandshakeReport()
    {
        var report = new byte[ReportWrite];
        Handshake().CopyTo(report, 1);
        return report;
    }

    public static bool TryParse(ReadOnlySpan<byte> response, out byte pm, out byte sub, out bool knownTrofeo)
    {
        pm = 0;
        sub = 0;
        knownTrofeo = false;
        if (response.Length >= 21 && response[0] == 0x00 && response[1] == 0xDA)
            response = response[1..];
        if (response.Length < 20)
            return false;
        if (response[0] != 0xDA || response[1] != 0xDB || response[2] != 0xDC || response[3] != 0xDD)
            return false;
        if (response[12] != 0x01)
            return false;
        sub = response[4];
        pm = response[5];
        knownTrofeo = pm is 128 or 68;
        return true;
    }

    public static SizePx SizeForKnownPm(byte pm) => pm is 128 or 68
        ? new SizePx(1280, 480)
        : throw new ProtocolException($"HID PM {pm} is not a Trofeo Vision 6.86\" (expected 128 or 68).");

    public static byte[] Frame(int width, int height, ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length > MaxJpeg)
            throw new ProtocolException($"Trofeo JPEG is {jpeg.Length} bytes. The panel ignores frames past {MaxJpeg}.");
        int payload = 20 + jpeg.Length;
        int padded = (payload + 511) & ~511;
        var buf = new byte[padded];
        buf[0] = 0xDA;
        buf[1] = 0xDB;
        buf[2] = 0xDC;
        buf[3] = 0xDD;
        buf[4] = 0x02;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(8), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(10), (ushort)height);
        buf[12] = 0x02;
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(16), jpeg.Length);
        jpeg.CopyTo(buf.AsSpan(20));
        return buf;
    }

    /// <summary>Consecutive 513-byte HID writes. Never one large write.</summary>
    public static List<byte[]> Reports(ReadOnlySpan<byte> paddedFrame)
    {
        if (paddedFrame.Length == 0 || paddedFrame.Length % ReportPayload != 0)
            throw new ProtocolException("HID frame must be a non-empty multiple of 512 bytes.");
        var list = new List<byte[]>(paddedFrame.Length / ReportPayload);
        for (int i = 0; i < paddedFrame.Length; i += ReportPayload)
        {
            var report = new byte[ReportWrite];
            paddedFrame.Slice(i, ReportPayload).CopyTo(report.AsSpan(1));
            list.Add(report);
        }
        return list;
    }
}

public enum TrofeoBulkKind
{
    Ly,
    Ly1,
}

public sealed record TrofeoLyInfo(int Pm, int Sub, int ReportedWidth, int ReportedHeight, SizePx Picture, bool ElevenThree);

public static class TrofeoLy
{
    public const int ChunkSize = 512;
    public const int Payload = 496;
    public const int MaxJpeg = 450_000;
    public static readonly TimeSpan Keepalive = TimeSpan.FromMilliseconds(150);

    public static int[] HandshakeLengths(TrofeoBulkKind kind) =>
        kind == TrofeoBulkKind.Ly1 ? [2048, 512] : [2048];

    public static byte[] Handshake(TrofeoBulkKind kind)
    {
        int len = HandshakeLengths(kind)[0];
        var buf = new byte[len];
        buf[0] = 0x02;
        buf[1] = 0xFF;
        buf[8] = 0x01;
        return buf;
    }

    /// <summary>Byte 20 of the LY handshake. 0x05 is the 11.3" and is not clamped.</summary>
    public static bool IsElevenThree(int rawByte20) => rawByte20 == 0x05;

    public static int ProductMode(int rawByte20) => 64 + (rawByte20 <= 3 ? 1 : rawByte20);

    public static bool TryParse(ReadOnlySpan<byte> response, TrofeoBulkKind kind, bool forceFullHeight, out TrofeoLyInfo info, SizePx? elevenThree = null)
    {
        info = new TrofeoLyInfo(0, 0, 0, 0, new SizePx(1920, 462), false);
        if (response.Length < 37)
            return false;
        if (response[0] != 0x03 || response[1] != 0xFF || response[8] != 0x01)
            return false;
        int raw20 = response[20];
        int pm;
        int sub;
        if (kind == TrofeoBulkKind.Ly)
        {
            pm = ProductMode(raw20);
            sub = response[22] + 1;
        }
        else
        {
            pm = 49 + raw20;
            sub = response[22];
        }
        int width = BinaryPrimitives.ReadInt32LittleEndian(response.Slice(24));
        int height = BinaryPrimitives.ReadInt32LittleEndian(response.Slice(28));
        bool eleven = kind == TrofeoBulkKind.Ly && (IsElevenThree(raw20) || pm == 69);
        var picture = PictureSize(pm, width, height, forceFullHeight, eleven ? elevenThree : null);
        info = new TrofeoLyInfo(pm, sub, width, height, picture, eleven);
        return true;
    }

    public static SizePx PictureSize(int pm, int width, int height, bool forceFullHeight, SizePx? elevenThree = null)
    {
        if (pm == 69 || height is 440 or 441)
            return elevenThree ?? Trofeo113Sizes.Default;
        if (!forceFullHeight && (pm == 65 || height is 0 or 462 or 480 or 599 or 600))
            return new SizePx(width > 0 ? width : 1920, 462);
        if (forceFullHeight && height is 480 or 599 or 600)
            return new SizePx(1920, 480);
        if (width > 0 && height > 0)
            return new SizePx(width, height);
        return new SizePx(1920, 462);
    }

    public static byte[] BuildTransfer(ReadOnlySpan<byte> jpeg, TrofeoBulkKind kind)
    {
        if (jpeg.Length > MaxJpeg)
            throw new ProtocolException($"Trofeo JPEG is {jpeg.Length} bytes. Keep it at or under {MaxJpeg}.");
        int dataChunks = jpeg.Length / Payload + 1;
        var chunks = new byte[dataChunks * ChunkSize];
        int offset = 0;
        for (int index = 0; index < dataChunks; index++)
        {
            int n = Math.Min(Payload, jpeg.Length - offset);
            if (n < 0)
                n = 0;
            var chunk = chunks.AsSpan(index * ChunkSize, ChunkSize);
            chunk[0] = 0x01;
            chunk[1] = 0xFF;
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.Slice(2), (uint)jpeg.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(chunk.Slice(6), (ushort)n);
            chunk[8] = kind == TrofeoBulkKind.Ly1 ? (byte)0x02 : (byte)0x01;
            BinaryPrimitives.WriteUInt16LittleEndian(chunk.Slice(9), (ushort)dataChunks);
            BinaryPrimitives.WriteUInt16LittleEndian(chunk.Slice(11), (ushort)index);
            if (n > 0)
            {
                jpeg.Slice(offset, n).CopyTo(chunk.Slice(16));
                offset += n;
            }
        }
        if (kind == TrofeoBulkKind.Ly1)
            return chunks;
        int paddedChunks = (dataChunks + 3) & ~3;
        if (paddedChunks == dataChunks)
            return chunks;
        var padded = new byte[paddedChunks * ChunkSize];
        chunks.CopyTo(padded, 0);
        return padded;
    }

    public static List<byte[]> Bursts(ReadOnlySpan<byte> transfer, TrofeoBulkKind kind)
    {
        if (kind == TrofeoBulkKind.Ly1)
            return [transfer.ToArray()];
        var list = new List<byte[]>();
        int offset = 0;
        while (offset < transfer.Length)
        {
            int remaining = transfer.Length - offset;
            int take = remaining >= 4096 ? 4096 : remaining;
            list.Add(transfer.Slice(offset, take).ToArray());
            offset += take;
        }
        return list;
    }

    public static bool AckOk(ReadOnlySpan<byte> ack) =>
        ack.Length >= 9 && ack[0] == 0x03 && ack[1] == 0xFF && ack[8] == 0x01;
}
