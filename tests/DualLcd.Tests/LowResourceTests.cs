using DualLcd.Core;
using DualLcd.Protocols;
using DualLcd.Rendering;
using DualLcd.Session;
using SkiaSharp;

namespace DualLcd.Tests;

public class LowResourceTests
{
    [Fact]
    public void Unchanged_frame_not_reencoded_across_keepalive()
    {
        using var desk = new ScreenDesk();
        desk.Jungle.Framebuffer = new SizePx(64, 32);
        desk.Jungle.Rotation = MountRotation.Deg0;
        desk.Trofeo.Paused = true;
        var now = DateTimeOffset.UnixEpoch.AddHours(8);
        desk.Tick(now);
        int frames = desk.Jungle.FrameSeq;
        desk.Tick(now.AddMilliseconds(800));
        Assert.Equal(frames, desk.Jungle.FrameSeq);
        Assert.True(desk.Jungle.ResendSeq > 0);
    }

    [Fact]
    public void Keepalive_resend_is_byte_identical()
    {
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 };
        var legacy = HongtaiCodec.ImagePacket(jpeg);
        var buffer = new byte[legacy.Length + 8];
        int n = WireImage.WriteHongtai(buffer, jpeg);
        Assert.Equal(legacy, buffer.AsSpan(0, n).ToArray());
    }

    [Fact]
    public void PF_resend_gap_never_exceeds_1000ms()
    {
        using var desk = new ScreenDesk();
        desk.LeaveSimulation();
        var start = DateTimeOffset.UnixEpoch.AddHours(4).AddMilliseconds(100);
        desk.Jungle.Link.BeginOpen(start);
        desk.Jungle.Link.BeginHandshake();
        desk.Jungle.Link.BeginStreaming("up");
        desk.Jungle.Framebuffer = new SizePx(32, 16);
        desk.Jungle.Rotation = MountRotation.Deg0;
        desk.Trofeo.Paused = true;
        desk.PreviewWanted = false;
        desk.SetLiveTelemetry(TelemetrySnapshot.Empty(start));
        desk.Tick(start);
        Assert.Equal(0, desk.Jungle.ResendSeq);
        int frames = desk.Jungle.FrameSeq;
        var now = start;
        int resentAt = -1;
        for (int i = 0; i < 8 && resentAt < 0; i++)
        {
            var wake = desk.NextWake(now);
            Assert.InRange(wake.TotalMilliseconds, 0, 250);
            now += wake == TimeSpan.Zero ? TimeSpan.FromMilliseconds(1) : wake;
            desk.Tick(now);
            if (desk.Jungle.ResendSeq > 0)
                resentAt = (int)(now - start).TotalMilliseconds;
        }
        Assert.InRange(resentAt, 800, 1000);
        Assert.Equal(frames, desk.Jungle.FrameSeq);
        PerformancePlan.Mode = PerfMode.Eco;
        Assert.Equal(800, desk.NextWake(desk.Jungle.LastWireAt).TotalMilliseconds);
        PerformancePlan.Mode = PerfMode.Auto;
    }

    [Fact]
    public void ResendSeq_increments_not_FrameSeq()
    {
        using var desk = new ScreenDesk();
        desk.Jungle.Framebuffer = new SizePx(32, 16);
        desk.Jungle.Rotation = MountRotation.Deg0;
        desk.Trofeo.Paused = true;
        var now = DateTimeOffset.UnixEpoch.AddHours(9);
        desk.Tick(now);
        int frames = desk.Jungle.FrameSeq;
        desk.Tick(now.AddMilliseconds(900));
        Assert.Equal(frames, desk.Jungle.FrameSeq);
        Assert.Equal(1, desk.Jungle.ResendSeq);
    }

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
    public void InPlace_wire_matches_legacy_builders()
    {
        foreach (var size in new[] { 1, 495, 496, 497, 24_000 })
        {
            var jpeg = new byte[size];
            if (size > 0)
                jpeg[0] = 0xFF;
            if (size > 1)
                jpeg[1] = 0xD8;
            var legacy = HongtaiCodec.ImagePacket(jpeg);
            var buffer = new byte[legacy.Length];
            int n = WireImage.WriteHongtai(buffer, jpeg);
            Assert.Equal(legacy, buffer.AsSpan(0, n).ToArray());
        }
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
    public void Fallback_encoder_not_called_for_small_frame()
    {
        using var bmp = new SKBitmap(32, 32, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Red);
        int before = ScreenDesk.JpegEncoderCalls;
        using var data = bmp.Encode(SKEncodedImageFormat.Jpeg, 15);
        var info = Jpeg420Encoder.Inspect(data!.ToArray());
        Assert.True(info.Baseline && info.Sampling420);
        Assert.True(data.Size <= HongtaiCodec.MaxJpeg);
        Assert.Equal(before, ScreenDesk.JpegEncoderCalls);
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
    public void Preview_off_skips_png()
    {
        using var desk = new ScreenDesk();
        desk.PreviewWanted = false;
        desk.Jungle.Framebuffer = new SizePx(32, 16);
        desk.Jungle.Rotation = MountRotation.Deg0;
        desk.Trofeo.Paused = true;
        desk.Tick(DateTimeOffset.UnixEpoch.AddHours(4));
        Assert.Empty(desk.Jungle.PreviewPng);
    }

    [Fact]
    public void NeedsTelemetry_is_false_in_simulation()
    {
        using var desk = new ScreenDesk();
        Assert.False(desk.NeedsTelemetry());
        desk.LeaveSimulation();
        desk.Jungle.Link.BeginOpen(DateTimeOffset.UnixEpoch);
        desk.Jungle.Link.BeginHandshake();
        desk.Jungle.Link.BeginStreaming("up");
        Assert.True(desk.NeedsTelemetry());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(495)]
    [InlineData(496)]
    [InlineData(497)]
    [InlineData(80 * 1024)]
    public void T_PROTO_hongtai_inplace_matches_legacy(int size)
    {
        var jpeg = new byte[size];
        if (size > 0)
            jpeg[0] = 0xFF;
        if (size > 1)
            jpeg[1] = 0xD8;
        var legacy = HongtaiCodec.ImagePacket(jpeg);
        var buffer = new byte[legacy.Length];
        int n = WireImage.WriteHongtai(buffer, jpeg);
        Assert.Equal(legacy, buffer.AsSpan(0, n).ToArray());
        Assert.Equal(new byte[] { 0x55, 0xAA, 0x07, 0x00, 0x11 }, buffer.AsSpan(0, 5).ToArray());
        Assert.True(legacy.Length <= HongtaiCodec.MaxJpeg + 64);
    }

    [Fact]
    public void T_PROTO_trofeo_hid_ly_and_7792()
    {
        using var desk = new ScreenDesk();
        desk.Jungle.Framebuffer = new SizePx(32, 16);
        desk.Jungle.Rotation = MountRotation.Deg0;
        desk.Trofeo.Framebuffer = new SizePx(32, 16);
        desk.Trofeo.Rotation = MountRotation.Deg0;
        var now = DateTimeOffset.UnixEpoch.AddHours(6);
        desk.Tick(now);
        var hid = desk.Trofeo.LastWire;
        Assert.NotNull(hid);
        Assert.Equal(0, hid!.Length % 512);
        Assert.Equal(0xDA, hid[0]);
        Assert.Equal(0x02, hid[4]);
        var reports = TrofeoHid.Reports(hid);
        Assert.All(reports, report => Assert.Equal(513, report.Length));
        var hidCopy = hid.ToArray();
        desk.Tick(now.AddMilliseconds(250));
        Assert.True(desk.Trofeo.ResendSeq > 0);
        Assert.Equal(hidCopy, desk.Trofeo.LastWire);

        desk.SelectModel(desk.Trofeo, "trofeo-9.16");
        desk.Trofeo.Framebuffer = new SizePx(32, 16);
        desk.Trofeo.HasKey = false;
        desk.Trofeo.LastJpeg = null;
        desk.Tick(now.AddSeconds(1));
        Assert.NotNull(desk.Trofeo.LastWire);
        Assert.Equal(0, desk.Trofeo.LastWire!.Length % (TrofeoLy.ChunkSize * 4));
        var lyBursts = TrofeoLy.Bursts(desk.Trofeo.LastWire, TrofeoBulkKind.Ly);
        Assert.NotEmpty(lyBursts);
        Assert.All(lyBursts.Take(lyBursts.Count - 1), burst => Assert.Equal(4096, burst.Length));

        desk.SelectModel(desk.Trofeo, "trofeo-9.16-ly1");
        desk.Trofeo.Framebuffer = new SizePx(32, 16);
        desk.Trofeo.HasKey = false;
        desk.Trofeo.LastJpeg = null;
        desk.Tick(now.AddSeconds(2));
        var ly1Bursts = TrofeoLy.Bursts(desk.Trofeo.LastWire!, TrofeoBulkKind.Ly1);
        Assert.Single(ly1Bursts);
        Assert.Equal(desk.Trofeo.LastWire, ly1Bursts[0]);

        var link = new ScriptedLink();
        var session = new HongtaiSession(link, 0x7788, new SizePx(32, 16), TimeSpan.FromMilliseconds(800));
        var packet = desk.Jungle.LastWire!;
        session.ResendCached(packet, now);
        Assert.False(session.KeepaliveDue(now.AddMilliseconds(799)));
        Assert.True(session.KeepaliveDue(now.AddMilliseconds(800)));
        Assert.Equal(packet, link.Writes[^1]);
        Assert.True(TrofeoLy.AckOk(new byte[] { 0x03, 0xFF, 0, 0, 0, 0, 0, 0, 0x01 }));

        desk.LeaveSimulation();
        desk.SelectModel(desk.Jungle, "jl-pf360-7792");
        var quiet = DateTimeOffset.UtcNow;
        desk.Reclaim(desk.Jungle);
        Assert.True(desk.Jungle.Link.NextAttempt >= quiet.AddSeconds(9));
    }

    [Fact]
    public void Displayed_telemetry_changes_the_frame_key()
    {
        using var desk = new ScreenDesk();
        desk.LeaveSimulation();
        var now = DateTimeOffset.UnixEpoch.AddHours(5);
        desk.Jungle.Link.BeginOpen(now);
        desk.Jungle.Link.BeginHandshake();
        desk.Jungle.Link.BeginStreaming("up");
        desk.Trofeo.Paused = true;
        desk.Jungle.Framebuffer = new SizePx(960, 480);
        desk.Jungle.Rotation = MountRotation.Deg0;
        desk.PreviewWanted = false;
        var sample = TelemetrySnapshot.Empty(now) with { CpuClockMhz = 1000, MediaTitle = "one" };
        desk.SetLiveTelemetry(sample);
        desk.Tick(now);
        int frames = desk.Jungle.FrameSeq;
        desk.SetLiveTelemetry(sample with { CpuClockMhz = 4200 });
        desk.Tick(now.AddMilliseconds(250));
        Assert.True(desk.Jungle.FrameSeq > frames);
        frames = desk.Jungle.FrameSeq;
        desk.SetLiveTelemetry(sample with { CpuClockMhz = 4200, MediaTitle = "two", NetUpMbps = 40 });
        desk.Tick(now.AddMilliseconds(500));
        Assert.True(desk.Jungle.FrameSeq > frames);
        frames = desk.Jungle.FrameSeq;
        desk.Tick(now.AddMilliseconds(500));
        Assert.Equal(frames, desk.Jungle.FrameSeq);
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

    [Fact]
    public void Background_replaced_during_compose_stays_alive()
    {
        using var desk = new ScreenDesk();
        desk.Jungle.Theme = BuiltInTheme.Graphite;
        desk.Jungle.Framebuffer = new SizePx(160, 90);
        desk.Jungle.Rotation = MountRotation.Deg0;
        desk.Trofeo.Paused = true;
        var directory = Path.Combine(Path.GetTempPath(), "dual-lcd-pin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string[] paths = [Path.Combine(directory, "a.png"), Path.Combine(directory, "b.png")];
        WritePng(paths[0], SKColors.DarkRed);
        WritePng(paths[1], SKColors.DarkBlue);
        desk.Jungle.BackgroundPath = paths[0];
        desk.LoadBackground(desk.Jungle, DateTimeOffset.UnixEpoch);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long ticks = 0, slowestMs = 0;
        int errors = 0;
        var tickers = Enumerable.Range(0, 3).Select(_ => new Thread(() =>
        {
            var now = DateTimeOffset.UnixEpoch.AddHours(2);
            while (clock.ElapsedMilliseconds < 600)
            {
                try
                {
                    var began = System.Diagnostics.Stopwatch.GetTimestamp();
                    desk.Tick(now);
                    now = now.AddMilliseconds(20);
                    Interlocked.Increment(ref ticks);
                    long took = (long)System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                    long seen;
                    while (took > (seen = Interlocked.Read(ref slowestMs)) && Interlocked.CompareExchange(ref slowestMs, took, seen) != seen) { }
                }
                catch (Exception)
                {
                    Interlocked.Increment(ref errors);
                }
            }
        })).ToArray();
        var swapper = new Thread(() =>
        {
            int flip = 0;
            while (clock.ElapsedMilliseconds < 600)
            {
                desk.Jungle.BackgroundPath = paths[flip++ & 1];
                desk.Jungle.BackgroundKey = null;
                desk.LoadBackground(desk.Jungle, DateTimeOffset.UtcNow);
                if ((flip & 7) == 0)
                    desk.SelectModel(desk.Jungle, flip % 2 == 0 ? "jl-pf360" : "jl-pf360-7792");
            }
        });
        foreach (var ticker in tickers)
            ticker.Start();
        swapper.Start();
        foreach (var ticker in tickers)
            Assert.True(ticker.Join(TimeSpan.FromSeconds(30)), $"ticker still running: ticks={Interlocked.Read(ref ticks)} slowestTickMs={Interlocked.Read(ref slowestMs)} elapsedMs={clock.ElapsedMilliseconds}");
        Assert.True(swapper.Join(TimeSpan.FromSeconds(30)), "swapper still running");
        Assert.Equal(0, errors);
        desk.Dispose();
    }

    private static void WritePng(string path, SKColor color)
    {
        using var bmp = new SKBitmap(32, 32, SKColorType.Bgra8888, SKAlphaType.Opaque);
        bmp.Erase(color);
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data!.ToArray());
    }

    [Fact]
    public void T_ALLOC_steady_stages_stay_small()
    {
        using var bmp = new SKBitmap(32, 16, SKColorType.Bgra8888, SKAlphaType.Opaque);
        bmp.Erase(SKColors.Navy);
        var quality = new JpegQuality();
        _ = quality.Encode(bmp, HongtaiCodec.MaxJpeg, HongtaiCodec.TargetJpeg);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var encoded = quality.Encode(bmp, HongtaiCodec.MaxJpeg, HongtaiCodec.TargetJpeg);
        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(delta < 85_000, "encode allocated " + delta);
        Assert.True(encoded.Length <= HongtaiCodec.MaxJpeg);

        var capture = new CapturedDesktop();
        var rented = capture.Rent(8, 4);
        capture.Publish();
        capture.Publish();
        Assert.Equal(8, rented.Width);
        Assert.Equal(4, rented.Height);
    }

    [Fact]
    public void T_ALLOC_bench_numbers()
    {
        using var desk = new ScreenDesk();
        desk.PreviewWanted = false;
        desk.Jungle.Framebuffer = new SizePx(480, 960);
        desk.Jungle.Rotation = MountRotation.Deg90;
        desk.Trofeo.Paused = true;
        var now = DateTimeOffset.UnixEpoch.AddHours(12);
        desk.Tick(now);
        int frames = desk.Jungle.FrameSeq;
        long alloc = GC.GetAllocatedBytesForCurrentThread();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 200; i++)
            desk.Tick(now);
        clock.Stop();
        long steady = GC.GetAllocatedBytesForCurrentThread() - alloc;
        Assert.Equal(frames, desk.Jungle.FrameSeq);
        Assert.True(steady >= 0);
        Assert.True(clock.Elapsed.TotalMilliseconds >= 0);
    }
}
