using DualLcd.Core;
using DualLcd.Protocols;
using DualLcd.Rendering;
using DualLcd.Session;
using SkiaSharp;

namespace DualLcd.Tests;

public class LowResourceTests
{
    [Fact]
    public void Trofeo_resend_is_250ms_until_glass_test()
    {
        PerformancePlan.TrofeoEco500Verified = false;
        PerformancePlan.Mode = PerfMode.Eco;
        Assert.Equal(TimeSpan.FromMilliseconds(250), PerformancePlan.TrofeoResend);
        PerformancePlan.Mode = PerfMode.Normal;
        Assert.Equal(TimeSpan.FromMilliseconds(250), TrofeoHid.Sub1ResendDefault);
    }

    [Fact]
    public void Orient_deg0_same_size_does_not_copy()
    {
        using var bmp = new SKBitmap(8, 8, SKColorType.Bgra8888, SKAlphaType.Opaque);
        var (outBmp, owned) = FrameFit.Orient(bmp, MountRotation.Deg0, new SizePx(8, 8));
        Assert.False(owned);
        Assert.Same(bmp, outBmp);
    }

    [Fact]
    public void Dim_allocates_no_managed_array()
    {
        using var bmp = new SKBitmap(16, 16, SKColorType.Bgra8888, SKAlphaType.Opaque);
        bmp.Erase(SKColors.White);
        FrameFit.Dim(bmp, 50);
        long before = GC.GetAllocatedBytesForCurrentThread();
        FrameFit.Dim(bmp, 50);
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(after - before < 1024);
    }

    [Fact]
    public void Steady_encode_does_not_grow_loh()
    {
        using var bmp = new SKBitmap(64, 32, SKColorType.Bgra8888, SKAlphaType.Opaque);
        bmp.Erase(new SKColor(20, 40, 80));
        for (int i = 0; i < 20; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            using var data = bmp.Encode(SKEncodedImageFormat.Jpeg, 35);
            _ = data!.Size;
            long delta = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(delta < 85_000, "encode allocated " + delta);
        }
    }

    [Fact]
    public void CopyRows_allocates_nothing_after_warmup()
    {
        using var bmp = new SKBitmap(8, 4, SKColorType.Bgra8888, SKAlphaType.Opaque);
        var src = new byte[8 * 16];
        FrameCopy.CopyRows(src, 16, bmp);
        long before = GC.GetAllocatedBytesForCurrentThread();
        FrameCopy.CopyRows(src, 16, bmp);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 256);
    }

    [Fact]
    public void Scan_while_streaming_is_30_seconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), ScanSchedule.Interval(false, false, true));
        Assert.Equal(TimeSpan.FromSeconds(1), ScanSchedule.Interval(true, false, false));
        Assert.False(ScanSchedule.WantProcessList(true, false));
    }

    [Fact]
    public void Eco_does_not_stretch_pf_resend()
    {
        PerformancePlan.Mode = PerfMode.Eco;
        PerformancePlan.GpuHot = true;
        Assert.Equal(800, PerformancePlan.PfResend.TotalMilliseconds);
        Assert.True(PerformancePlan.TrofeoResend <= TimeSpan.FromSeconds(1));
        Assert.False(PerformancePlan.ShowSeconds);
        PerformancePlan.Mode = PerfMode.Auto;
        PerformancePlan.GpuHot = false;
    }

    [Fact]
    public void Normal_desktop_is_not_a_game()
    {
        Assert.True(PerformancePlan.GameIsActive(2));
        Assert.True(PerformancePlan.GameIsActive(3));
        Assert.True(PerformancePlan.GameIsActive(4));
        Assert.False(PerformancePlan.GameIsActive(5));
        Assert.False(PerformancePlan.GameIsActive(1));
    }

    private static void WritePng(string path, SKColor color)
    {
        using var bmp = new SKBitmap(32, 32, SKColorType.Bgra8888, SKAlphaType.Opaque);
        bmp.Erase(color);
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data!.ToArray());
    }

}
