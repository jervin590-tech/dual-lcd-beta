using DualLcd.Core;
using SkiaSharp;

namespace DualLcd.Rendering;

public static class FrameFit
{
    public static SKBitmap Fit(SKBitmap source, SizePx target, ScaleMode mode, SKColor pad)
    {
        var bmp = new SKBitmap(target.Width, target.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(pad);
        if (source.Width <= 0 || source.Height <= 0)
            return bmp;
        var src = new SKRect(0, 0, source.Width, source.Height);
        SKRect dst;
        if (mode == ScaleMode.Stretch)
            dst = new SKRect(0, 0, target.Width, target.Height);
        else
        {
            float sx = (float)target.Width / source.Width;
            float sy = (float)target.Height / source.Height;
            float s = mode == ScaleMode.Cover ? Math.Max(sx, sy) : Math.Min(sx, sy);
            float w = source.Width * s;
            float h = source.Height * s;
            float x = (target.Width - w) / 2f;
            float y = (target.Height - h) / 2f;
            dst = new SKRect(x, y, x + w, y + h);
        }
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
        canvas.DrawBitmap(source, src, dst, paint);
        return bmp;
    }

    public static SKBitmap Rotate(SKBitmap source, MountRotation rotation)
    {
        if (rotation == MountRotation.Deg0)
            return source;
        bool swap = rotation is MountRotation.Deg90 or MountRotation.Deg270;
        var bmp = new SKBitmap(swap ? source.Height : source.Width, swap ? source.Width : source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Black);
        canvas.Translate(bmp.Width / 2f, bmp.Height / 2f);
        canvas.RotateDegrees((float)rotation);
        canvas.Translate(-source.Width / 2f, -source.Height / 2f);
        canvas.DrawBitmap(source, 0, 0);
        return bmp;
    }

    public static (SKBitmap Bitmap, bool Owned) Orient(SKBitmap design, MountRotation rotation, SizePx framebuffer)
    {
        if (rotation == MountRotation.Deg0 && design.Width == framebuffer.Width && design.Height == framebuffer.Height)
            return (design, false);
        var rotated = Rotate(design, rotation);
        if (rotated.Width == framebuffer.Width && rotated.Height == framebuffer.Height)
            return (rotated, !ReferenceEquals(rotated, design));
        var fitted = Fit(rotated, framebuffer, ScaleMode.Cover, SKColors.Black);
        if (!ReferenceEquals(rotated, design))
            rotated.Dispose();
        return (fitted, true);
    }

    public static void Dim(SKBitmap bmp, int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        if (percent >= 100)
            return;
        var lut = Lut(percent);
        unsafe
        {
            byte* pixels = (byte*)bmp.GetPixels();
            int rowBytes = bmp.RowBytes;
            int widthBytes = bmp.Width * 4;
            for (int y = 0; y < bmp.Height; y++)
            {
                byte* row = pixels + y * rowBytes;
                for (int x = 0; x < widthBytes; x += 4)
                {
                    row[x] = lut[row[x]];
                    row[x + 1] = lut[row[x + 1]];
                    row[x + 2] = lut[row[x + 2]];
                }
            }
        }
    }

    private static readonly byte[][] Luts = new byte[101][];

    private static byte[] Lut(int percent) =>
        Luts[percent] ??= BuildLut(percent);

    private static byte[] BuildLut(int percent)
    {
        var lut = new byte[256];
        for (int i = 0; i < 256; i++)
            lut[i] = (byte)(i * percent / 100);
        return lut;
    }

    public static byte[] ToRgb(SKBitmap bmp)
    {
        var rgb = new byte[bmp.Width * bmp.Height * 3];
        var span = bmp.GetPixelSpan();
        int stride = bmp.RowBytes;
        int i = 0;
        for (int y = 0; y < bmp.Height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < bmp.Width; x++)
            {
                int p = row + x * 4;
                rgb[i++] = span[p + 2];
                rgb[i++] = span[p + 1];
                rgb[i++] = span[p];
            }
        }
        return rgb;
    }

    public static (double X, double Y) MapPreview(double controlW, double controlH, double contentW, double contentH, double x, double y)
    {
        if (controlW <= 0 || controlH <= 0 || contentW <= 0 || contentH <= 0)
            return (0, 0);
        double scale = Math.Min(controlW / contentW, controlH / contentH);
        double drawnW = contentW * scale;
        double drawnH = contentH * scale;
        double ox = (controlW - drawnW) / 2;
        double oy = (controlH - drawnH) / 2;
        return ((x - ox) / scale, (y - oy) / scale);
    }
}

public sealed class Sparkline
{
    private readonly double[] _samples;
    private int _count;
    private int _cursor;
    public int Capacity => _samples.Length;
    public int Count => _count;

    public Sparkline(int capacity = 60)
    {
        _samples = new double[Math.Max(2, capacity)];
    }

    public void Push(double value)
    {
        _samples[_cursor] = value;
        _cursor = (_cursor + 1) % _samples.Length;
        if (_count < _samples.Length)
            _count++;
    }

    public IReadOnlyList<double> Values()
    {
        var list = new double[_count];
        int start = _count == _samples.Length ? _cursor : 0;
        for (int i = 0; i < _count; i++)
            list[i] = _samples[(start + i) % _samples.Length];
        return list;
    }
}

public static class Playback
{
    public static int FrameIndex(IReadOnlyList<int> delaysMs, TimeSpan time)
    {
        if (delaysMs.Count == 0)
            return 0;
        int total = 0;
        foreach (var d in delaysMs)
            total += Math.Max(1, d);
        if (total <= 0)
            return 0;
        int ms = (int)(time.TotalMilliseconds % total);
        if (ms < 0)
            ms += total;
        int acc = 0;
        for (int i = 0; i < delaysMs.Count; i++)
        {
            acc += Math.Max(1, delaysMs[i]);
            if (ms < acc)
                return i;
        }
        return 0;
    }
}
