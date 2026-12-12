using SkiaSharp;

namespace DualLcd.Rendering;

public static class FrameCopy
{
    public static unsafe void CopyRows(IntPtr source, int pitch, SKBitmap destination)
    {
        if (source == IntPtr.Zero)
            return;
        int rowBytes = destination.RowBytes;
        int copy = Math.Min(rowBytes, pitch);
        byte* pixels = (byte*)destination.GetPixels();
        byte* src = (byte*)source;
        for (int y = 0; y < destination.Height; y++)
            Buffer.MemoryCopy(src + y * (long)pitch, pixels + y * rowBytes, copy, copy);
    }

    public static unsafe void CopyRows(ReadOnlySpan<byte> source, int pitch, SKBitmap destination)
    {
        int rowBytes = destination.RowBytes;
        int copy = Math.Min(rowBytes, pitch);
        byte* pixels = (byte*)destination.GetPixels();
        fixed (byte* src = source)
        {
            for (int y = 0; y < destination.Height; y++)
            {
                int from = y * pitch;
                if (from + copy > source.Length)
                    break;
                Buffer.MemoryCopy(src + from, pixels + y * rowBytes, copy, copy);
            }
        }
    }
}
