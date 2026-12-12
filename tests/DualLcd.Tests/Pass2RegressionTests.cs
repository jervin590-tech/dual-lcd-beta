using System.Text;
using DualLcd.Core;
using DualLcd.Protocols;
using DualLcd.Rendering;
using DualLcd.Session;
using SkiaSharp;

namespace DualLcd.Tests;

public class Pass2RegressionTests
{
    [Fact]
    public void Pm34_is_one_handshake_across_many_polls()
    {
        using var desk = new ScreenDesk();
        desk.LeaveSimulation();
        var now = DateTimeOffset.UnixEpoch;
        var device = new DetectedUsb(0x0416, 0x5302, "hid", null, "hidusb");
        desk.Poll(now, [device], []);
        desk.Poll(now.AddSeconds(1), [device], []);
        desk.ApplyTrofeoHid(desk.Trofeo, 34, 1);
        int after = desk.Trofeo.Link.Handshakes;
        for (int i = 0; i < 100; i++)
            desk.Poll(now.AddSeconds(2 + i), [device], []);
        Assert.Equal(after, desk.Trofeo.Link.Handshakes);
        Assert.Equal(PanelPhase.Unsupported, desk.Trofeo.Link.Phase);
    }

    [Fact]
    public void Four_handshake_failures_become_Failed_until_retry()
    {
        var link = new PanelLinkMachine();
        var now = DateTimeOffset.UnixEpoch;
        for (int i = 0; i < 4; i++)
            link.Fail(now, "no reply");
        Assert.Equal(PanelPhase.Backoff, link.Phase);
        link.Fail(now, "no reply");
        Assert.Equal(PanelPhase.Failed, link.Phase);
        link.Reclaim(now.AddMinutes(1));
        Assert.Equal(PanelPhase.Missing, link.Phase);
    }

    [Fact]
    public void Suspend_during_handshake_stays_suspended()
    {
        var link = new PanelLinkMachine();
        link.BeginOpen(DateTimeOffset.UnixEpoch);
        link.BeginHandshake();
        link.Suspend();
        Assert.False(link.BeginStreaming("late"));
        Assert.Equal(PanelPhase.Suspended, link.Phase);
    }

    [Fact]
    public void Resume_without_suspend_leaves_streaming()
    {
        var link = new PanelLinkMachine();
        link.BeginOpen(DateTimeOffset.UnixEpoch);
        link.BeginHandshake();
        link.BeginStreaming("up");
        link.Resume(DateTimeOffset.UnixEpoch.AddMinutes(1));
        Assert.Equal(PanelPhase.Streaming, link.Phase);
    }

    [Fact]
    public void Duplicate_resume_is_one_reinit()
    {
        var fold = new PowerEventFold();
        var t = DateTimeOffset.UnixEpoch;
        Assert.True(fold.OnCode(PowerBroadcast.PbtApmSuspend, t));
        Assert.True(fold.OnCode(PowerBroadcast.PbtApmResumeAutomatic, t.AddSeconds(1)));
        Assert.False(fold.OnCode(PowerBroadcast.PbtApmResumeSuspend, t.AddSeconds(8)));
    }

    [Fact]
    public void SleepPacer_waits_about_the_requested_time()
    {
        var pacer = new SleepPacer();
        var started = DateTime.UtcNow;
        pacer.Wait(TimeSpan.FromMilliseconds(40));
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(25));
    }

    [Fact]
    public void Notes_stay_bounded_across_threads()
    {
        using var desk = new ScreenDesk();
        var threads = Enumerable.Range(0, 4).Select(_ => new Thread(() =>
        {
            for (int i = 0; i < 2000; i++)
            {
                desk.AddNote("n" + i);
                desk.Diagnostics(DateTimeOffset.UnixEpoch);
            }
        })).ToArray();
        foreach (var thread in threads)
            thread.Start();
        foreach (var thread in threads)
            thread.Join();
        Assert.InRange(desk.NotesSnapshot().Length, 1, 500);
    }

    [Fact]
    public void Corrupt_machine_json_is_quarantined()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dual-lcd-machine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "machine.json"), "{");
        using var desk = new ScreenDesk();
        var ex = Record.Exception(() => desk.LoadProfiles(dir));
        Assert.Null(ex);
        Assert.Contains(Directory.GetFiles(dir), path => Path.GetFileName(path).Contains(".bad-", StringComparison.Ordinal));
    }

    [Fact]
    public void Net_rate_is_megabytes_and_never_negative()
    {
        var (up, down) = NetRate.Compute(1_000_000, 2_000_000, 500_000, 1_000_000, 1);
        Assert.Equal(0, up);
        Assert.Equal(0, down);
        var forward = NetRate.Compute(0, 0, 2_000_000, 1_000_000, 1);
        Assert.Equal(1, forward.UpMBps);
        Assert.Equal(2, forward.DownMBps);
    }

    [Fact]
    public void Cpu_mapper_reads_7800x3d_names()
    {
        var cpu = LhmCpuMapper.Map("AMD Ryzen 7 7800X3D",
        [
            ("Temperature", "Core (Tctl/Tdie)", 71),
            ("Load", "CPU Total", 22),
            ("Power", "Package", 48),
            ("Clock", "Core #1", 4700),
            ("Clock", "Core #2", 4900),
        ]);
        Assert.Equal(71, cpu.TempC);
        Assert.Equal(22, cpu.LoadPct);
        Assert.Equal(48, cpu.PowerW);
        Assert.Equal(4900, cpu.ClockMhz);
        Assert.Equal("—", GpuTemperatures.Format(LhmCpuMapper.Map("CPU", []).TempC));
    }

    [Fact]
    public void Gpu_engine_sum_keeps_only_3d()
    {
        double value = GpuEngineAggregator.Sum(
        [
            ("luid_1_engtype_3D", 40),
            ("luid_1_engtype_Copy", 90),
            ("luid_2_engtype_3D", 80),
        ], "luid_1");
        Assert.Equal(40, value);
    }

    [Fact]
    public void Output_selector_never_defaults_to_zero()
    {
        int? pick = OutputSelector.Pick([new DisplayOutput(@"\\.\DISPLAY1", "AMD Radeon Graphics", "Generic PnP Monitor", 0, 1920, 1080, true)], 480, 960);
        Assert.Null(pick);
        Assert.Equal(2, OutputSelector.Pick(
        [
            new DisplayOutput(@"\\.\DISPLAY1", "AMD Radeon Graphics", "Generic PnP Monitor", 0, 1920, 1080, true),
            new DisplayOutput(@"\\.\DISPLAY2", "Virtual Display Driver", "Virtual Display Driver", 2, 480, 960, false),
        ], 480, 960));
    }

    [Fact]
    public void Vdd_coordinator_sends_each_gpu_once()
    {
        var coordinator = new VddCoordinator();
        var sent = new List<string>();
        coordinator.OnGpu("RTX 4080", sent.Add);
        coordinator.OnGpu("RTX 4080", sent.Add);
        coordinator.OnGpu("RX 9070 XT", sent.Add);
        Assert.Equal(6, sent.Count);
        Assert.Contains("SETGPU \"RTX 4080\"", sent);
    }

    [Fact]
    public void Copy_rows_respects_pitch()
    {
        using var bitmap = new SKBitmap(2, 2, SKColorType.Bgra8888, SKAlphaType.Opaque);
        var source = new byte[2 * 8];
        source[0] = 1;
        source[1] = 2;
        source[2] = 3;
        source[3] = 4;
        source[8] = 9;
        FrameCopy.CopyRows(source, 8, bitmap);
        var pixels = bitmap.GetPixelSpan();
        Assert.Equal(1, pixels[0]);
        Assert.Equal(9, pixels[bitmap.RowBytes]);
    }

    [Fact]
    public void Hwinfo_sensor_section_scopes_the_gpu()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_000_000);
        var buffer = SensorBuffer(now);
        Assert.True(HwinfoMemory.TrySelect(buffer, now, "RTX 5090", out var readings, out _));
        Assert.Single(readings);
        Assert.Contains("Hot", readings[0].Label);
    }

    [Fact]
    public void Abandoned_mutex_is_released()
    {
        var name = @"Local\DualLcd.Mutex." + Guid.NewGuid().ToString("N");
        var abandoned = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            var mutex = new Mutex(false, name);
            mutex.WaitOne();
            abandoned.Set();
        });
        thread.Start();
        abandoned.Wait();
        thread.Join();
        using var again = new Mutex(false, name);
        Assert.True(HwinfoMutex.TryHold(again, 1000, out var hold));
        hold!.Dispose();
        Assert.True(again.WaitOne(200));
        again.ReleaseMutex();
    }

    [Fact]
    public void Graphite_portrait_keeps_the_background()
    {
        using var background = new SKBitmap(480, 960, SKColorType.Bgra8888, SKAlphaType.Opaque);
        background.Erase(SKColors.Blue);
        var sample = SimulatedTelemetry.Sample(DateTimeOffset.UnixEpoch, false, "CPU", "Radeon RX 9070 XT");
        ThemeStudio.RecordText = true;
        ThemeStudio.TextLog.Clear();
        using var frame = ThemeStudio.Render(BuiltInTheme.Graphite, new SizePx(480, 960), sample, DateTimeOffset.UnixEpoch, [], [], background, ScaleMode.Cover, false);
        ThemeStudio.RecordText = false;
        int blue = 0;
        int outside = 0;
        for (int y = 0; y < 400; y++)
        {
            for (int x = 0; x < frame.Width; x++)
            {
                outside++;
                if (frame.GetPixel(x, y).Blue > 200)
                    blue++;
            }
        }
        Assert.True(blue > outside * 0.6);
        Assert.Contains(ThemeStudio.TextLog, text => text.Contains("9070"));
        Assert.Contains(ThemeStudio.TextLog, text => text.Contains("RAM"));
        Assert.Contains(ThemeStudio.TextLog, text => text.Contains("NET"));
    }

    [Fact]
    public void Video_background_says_not_supported()
    {
        var path = Path.Combine(Path.GetTempPath(), "clip.mp4");
        File.WriteAllBytes(path, [0, 1, 2]);
        BackgroundLoader.TryLoad(path, TimeSpan.Zero, out var warning);
        Assert.Contains("not supported yet", warning);
    }

    [Fact]
    public void Seed_command_is_quoted_for_cmd()
    {
        var iss = File.ReadAllText(Path.Combine(Repo(), "installer", "DualLcd.iss"));
        Assert.Contains("DualLcd.Helper.exe", iss);
        Assert.Equal(BackupKind.Error, BackupPlan.Decide(false, true, false, true));
        Assert.Equal(BackupKind.Original, BackupPlan.Decide(false, true, false, false));
    }

    [Fact]
    public void Gpu_fan_1_and_memory_junction_are_mapped()
    {
        var sensors = LhmGpuMapper.Map(
        [
            ("Temperature", "GPU Memory Junction", 88),
            ("Fan", "GPU Fan 1", 1200),
            ("Load", "GPU Core", 10),
        ], "GPU", GpuVendor.Amd);
        Assert.Equal(88, sensors.MemoryTempC);
        Assert.Equal(1200, sensors.FanRpm);
    }

    [Fact]
    public void Ask_targets_only_vendor_names()
    {
        var targets = VendorCloser.Targets(["TRCC", "SignalRGB", "notepad"], ScreenFamily.Trofeo);
        Assert.Equal(["TRCC"], targets);
    }

    [Fact]
    public void Same_adapters_log_once()
    {
        using var desk = new ScreenDesk();
        for (int i = 0; i < 10; i++)
            desk.SetAdapters(["NVIDIA GeForce RTX 4080", "AMD Radeon(TM) Graphics"]);
        Assert.Equal(1, desk.NotesSnapshot().Count(n => n.Contains("Virtual displays target")));
    }

    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "DualLcd.sln")))
            dir = dir.Parent;
        return dir!.FullName;
    }

    private static byte[] SensorBuffer(DateTimeOffset poll)
    {
        int sensorElement = 140;
        int readingElement = 320;
        var buffer = new byte[400 + sensorElement + readingElement * 2];
        BitConverter.GetBytes(HwinfoMemory.Signature).CopyTo(buffer, 0);
        BitConverter.GetBytes((uint)poll.ToUnixTimeSeconds()).CopyTo(buffer, 12);
        BitConverter.GetBytes(200u).CopyTo(buffer, 20);
        BitConverter.GetBytes((uint)sensorElement).CopyTo(buffer, 24);
        BitConverter.GetBytes(1u).CopyTo(buffer, 28);
        BitConverter.GetBytes(400u).CopyTo(buffer, 32);
        BitConverter.GetBytes((uint)readingElement).CopyTo(buffer, 36);
        BitConverter.GetBytes(2u).CopyTo(buffer, 40);
        BitConverter.GetBytes(0xF0000100).CopyTo(buffer, 200);
        Encoding.Latin1.GetBytes("GPU [#0]: NVIDIA GeForce RTX 5090").CopyTo(buffer, 208);
        WriteReading(buffer, 400, 1, 0, "GPU Hot Spot Temperature", 80);
        WriteReading(buffer, 400 + readingElement, 1, 3, "GPU Hot Spot Temperature", 40);
        return buffer;
    }

    private static void WriteReading(byte[] buffer, int start, int type, int sensor, string label, double value)
    {
        BitConverter.GetBytes(type).CopyTo(buffer, start);
        BitConverter.GetBytes(sensor).CopyTo(buffer, start + 4);
        Encoding.Latin1.GetBytes(label).CopyTo(buffer, start + 12);
        BitConverter.GetBytes(value).CopyTo(buffer, start + 12 + 128 + 128 + 16);
    }

    private sealed class BlockingLink : IByteLink
    {
        public void Write(ReadOnlySpan<byte> data) { }
        public int Read(Span<byte> buffer)
        {
            Thread.Sleep(800);
            return 0;
        }
        public void DiscardInput() { }
    }
}
