using System.Buffers.Binary;

namespace DualLcd.Protocols;

/// <summary>Builds panel packets into a caller-owned buffer. Byte-identical to the allocating builders.</summary>
public static class WireImage
{
    public static int WriteHid(Span<byte> dest, int width, int height, ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length > TrofeoHid.MaxJpeg)
            throw new ProtocolException($"Trofeo JPEG is {jpeg.Length} bytes. The panel ignores frames past {TrofeoHid.MaxJpeg}.");
        int payload = 20 + jpeg.Length;
        int padded = (payload + 511) & ~511;
        if (dest.Length < padded)
            throw new ProtocolException("HID wire buffer is shorter than the padded frame.");
        dest[..padded].Clear();
        dest[0] = 0xDA;
        dest[1] = 0xDB;
        dest[2] = 0xDC;
        dest[3] = 0xDD;
        dest[4] = 0x02;
        BinaryPrimitives.WriteUInt16LittleEndian(dest[8..], (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(dest[10..], (ushort)height);
        dest[12] = 0x02;
        BinaryPrimitives.WriteInt32LittleEndian(dest[16..], jpeg.Length);
        jpeg.CopyTo(dest[20..]);
        return padded;
    }
}
