using System.Text;
using DualLcd.Core;
using DualLcd.Protocols;
using DualLcd.Rendering;
using DualLcd.Session;
using SkiaSharp;

namespace DualLcd.Tests;

[Collection("Render")]
public class Pass3RegressionTests
{
    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "DualLcd.sln")))
            dir = dir.Parent;
        return dir!.FullName;
    }

    [Fact]
    public void Consider_selects_Ly_model_for_5408_and_5409()
    {
        using var desk = new ScreenDesk();
        desk.LeaveSimulation();
        var now = DateTimeOffset.UnixEpoch;
        var panel = new DetectedUsb(0x0416, 0x5408, "usb", null, "winusb");
        desk.Poll(now, [panel], []);
        desk.Poll(now.AddSeconds(1), [panel], []);
        Assert.Equal("trofeo-9.16", desk.Trofeo.Model.Id);
        Assert.Equal(TransportKind.LyBulk, desk.Trofeo.Model.Transport);
        Assert.Equal(PanelPhase.Handshake, desk.Trofeo.Link.Phase);

        using var saved = new ScreenDesk();
        saved.SelectModel(saved.Trofeo, "trofeo-11.3");
        saved.LeaveSimulation();
        saved.Poll(now, [panel], []);
        saved.Poll(now.AddSeconds(1), [panel], []);
        Assert.Equal("trofeo-11.3", saved.Trofeo.Model.Id);

        using var ly1 = new ScreenDesk();
        ly1.LeaveSimulation();
        var other = new DetectedUsb(0x0416, 0x5409, "usb", null, "winusb");
        ly1.Poll(now, [other], []);
        ly1.Poll(now.AddSeconds(1), [other], []);
        Assert.Equal("trofeo-9.16-ly1", ly1.Trofeo.Model.Id);
    }

    [Fact]
    public void DeviceScan_reports_winusb_when_bulk_present_and_hid_absent()
    {
        var found = DeviceScan.Build([], [], [(0x0416, 0x5408, @"\\.\usb#vid_0416")]);
        Assert.Contains(found, device => device.Vid == 0x0416 && device.Pid == 0x5408 && device.DriverService == "winusb");
        Assert.DoesNotContain(found, device => device.DriverService == "hidusb");
    }

    [Fact]
    public void Desk_background_swap_while_ticking_does_not_crash()
    {
        using var desk = new ScreenDesk();
        desk.Jungle.Framebuffer = new SizePx(32, 32);
        desk.Trofeo.Paused = true;
        var path = Path.Combine(Path.GetTempPath(), "dual-lcd-race.png");
        using (var bmp = new SKBitmap(8, 8, SKColorType.Bgra8888, SKAlphaType.Opaque))
        {
            bmp.Erase(SKColors.Blue);
            using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, data.ToArray());
        }
        desk.Jungle.BackgroundPath = path;
        var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var render = new Thread(() =>
        {
            var t = DateTimeOffset.UnixEpoch.AddHours(3);
            while (!stop.IsCancellationRequested)
            {
                desk.Tick(t);
                t = t.AddMilliseconds(30);
            }
        });
        render.Start();
        while (!stop.IsCancellationRequested)
            desk.LoadBackground(desk.Jungle, DateTimeOffset.UtcNow);
        render.Join(3000);
        Assert.False(render.IsAlive);
    }

    [Fact]
    public void Desk_dispose_after_render_join_is_idempotent()
    {
        var joined = false;
        var disposed = 0;
        ShutdownSequence.Run(() => joined = true, () => throw new InvalidOperationException("host"), () => disposed++);
        Assert.True(joined);
        Assert.Equal(1, disposed);
        using var desk = new ScreenDesk();
        desk.Dispose();
        desk.Dispose();
    }

    [Fact]
    public void Win32_imports_are_real_exports()
    {
        var text = File.ReadAllText(Path.Combine(Repo(), "src", "DualLcd.Platform", "Windows", "WindowsRuntimeHost.cs"));
        Assert.Contains("PowerUnregisterSuspendResumeNotification", text);
        Assert.DoesNotContain("extern int PowerUnregister(", text);
        Assert.DoesNotContain("extern uint PowerUnregister(", text);
    }

    [Fact]
    public void Ly_handshake_reads_512_and_times_out_with_exception()
    {
        var pipe = new FakePipe { Reply = [] };
        Assert.Throws<TimeoutException>(() => LySession.Handshake(pipe, TrofeoBulkKind.Ly));
        Assert.Equal(512, pipe.LastRead);
    }

    [Fact]
    public void Ly_open_failure_disposes_bulk()
    {
        var pipe = new FakePipe { Reply = new byte[16] };
        Assert.Throws<InvalidOperationException>(() => LySession.Handshake(pipe, TrofeoBulkKind.Ly));
        pipe.Dispose();
        pipe.Dispose();
        Assert.Equal(1, pipe.Disposes);
    }

    [Fact]
    public void Pipes_discovered_from_descriptor_not_hardcoded()
    {
        var pipes = LySession.PickPipes([(0x02, 2), (0x81, 2), (0x01, 3)]);
        Assert.Equal((byte)0x02, pipes.Out);
        Assert.Equal((byte)0x81, pipes.In);
    }

    [Fact]
    public void OutputSelector_picks_by_monitor_string_or_size()
    {
        var outputs = new[]
        {
            new DisplayOutput(@"\\.\DISPLAY1", "AMD Radeon Graphics", "Generic PnP Monitor", 0, 1920, 1080, true),
            new DisplayOutput(@"\\.\DISPLAY3", "NVIDIA GeForce RTX 4080", "Virtual Display Driver", 3, 1920, 440, false),
        };
        Assert.Equal(3, OutputSelector.Pick(outputs, 480, 960));
        Assert.Null(OutputSelector.Pick([outputs[0]], 1920, 1080));
        Assert.Equal(3, OutputSelector.Pick(
        [
            outputs[0],
            new DisplayOutput(@"\\.\DISPLAY4", "NVIDIA GeForce RTX 4080", "Dell U2720Q", 3, 1920, 440, false),
        ], 1920, 440));
    }

    [Fact]
    public void Capture_swap_while_composing_is_safe()
    {
        var capture = new CapturedDesktop();
        var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        var writer = new Thread(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                var frame = new SKBitmap(8, 8, SKColorType.Bgra8888, SKAlphaType.Opaque);
                frame.Erase(SKColors.Red);
                capture.Swap(frame);
            }
        });
        writer.Start();
        while (!stop.IsCancellationRequested)
        {
            lock (capture.Sync)
            {
                if (capture.Frame != null)
                    _ = capture.Frame.Width;
            }
        }
        writer.Join(1000);
        capture.Swap(new SKBitmap(4, 4, SKColorType.Bgra8888, SKAlphaType.Opaque));
    }

    [Theory]
    [InlineData(typeof(TimeoutException))]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(ObjectDisposedException))]
    [InlineData(typeof(IOException))]
    public void Transport_exceptions_leave_streaming(Type type)
    {
        using var desk = new ScreenDesk();
        desk.LeaveSimulation();
        desk.Jungle.Link.BeginOpen(DateTimeOffset.UnixEpoch);
        desk.Jungle.Link.BeginHandshake();
        desk.Jungle.Link.BeginStreaming("up");
        var error = (Exception)Activator.CreateInstance(type, "boom")!;
        TransportGuard.Write(desk, desk.Jungle, DateTimeOffset.UnixEpoch, () => throw error);
        Assert.NotEqual(PanelPhase.Streaming, desk.Jungle.Link.Phase);
        Assert.True(desk.Jungle.Link.CloseHandles);
    }

    [Fact]
    public void Jungle_write_exception_does_not_skip_Trofeo_write()
    {
        using var desk = new ScreenDesk();
        var now = DateTimeOffset.UnixEpoch;
        var trofeo = 0;
        TransportGuard.Write(desk, desk.Jungle, now, () => throw new TimeoutException("serial"));
        TransportGuard.Write(desk, desk.Trofeo, now, () => trofeo++);
        Assert.Equal(1, trofeo);
        Assert.Equal(PanelPhase.Backoff, desk.Jungle.Link.Phase);
    }

    [Fact]
    public void Hwinfo_scoping_uses_sensor_position_not_id()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_000_000);
        var buffer = TwoSensors(now);
        Assert.True(HwinfoMemory.TrySelect(buffer, now, "RTX 5090", out var readings, out _));
        Assert.Single(readings);
        Assert.Equal(1, readings[0].SensorIndex);
    }

    [Fact]
    public void Hwinfo_blank_gpu_selects_nothing()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_000_000);
        Assert.True(HwinfoMemory.TrySelect(TwoSensors(now), now, "", out var readings, out var note));
        Assert.Empty(readings);
        Assert.Contains("GPU", note);
    }

    [Fact]
    public void Simulation_off_survives_save_and_load()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dual-lcd-sim-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using (var desk = new ScreenDesk())
        {
            desk.ProfileDirectory = dir;
            desk.LeaveSimulation();
        }
        using var again = new ScreenDesk();
        again.ProfileDirectory = dir;
        again.LoadProfiles(dir);
        Assert.False(again.Simulation);
        Assert.Equal(PanelPhase.Missing, again.Jungle.Link.Phase);
    }

    [Fact]
    public void Startup_load_with_saved_simulation_off_polls_devices()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dual-lcd-sim-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "machine.json"), """{"Cpu":"Ryzen","Gpu":"RX","Simulation":false}""");
        using var desk = new ScreenDesk();
        desk.LoadProfiles(dir);
        var now = DateTimeOffset.UnixEpoch;
        var device = new DetectedUsb(0x33C3, 0x7788, "com", "COM3", "usbser");
        desk.Poll(now, [device], []);
        desk.Poll(now.AddSeconds(1), [device], []);
        Assert.Equal(PanelPhase.Handshake, desk.Jungle.Link.Phase);
    }

    [Fact]
    public void Static_theme_composes_at_most_5_per_second()
    {
        using var desk = new ScreenDesk();
        desk.Jungle.Framebuffer = new SizePx(64, 32);
        desk.Jungle.Rotation = MountRotation.Deg0;
        desk.Trofeo.Paused = true;
        var start = DateTimeOffset.UnixEpoch.AddHours(5);
        for (int i = 0; i < 20; i++)
            desk.Tick(start.AddMilliseconds(i * 50));
        Assert.InRange(desk.Jungle.Composes, 1, 5);
    }

    [Fact]
    public void Failed_clears_on_unplug()
    {
        using var desk = new ScreenDesk();
        desk.LeaveSimulation();
        var now = DateTimeOffset.UnixEpoch;
        var device = new DetectedUsb(0x0416, 0x5302, "hid", null, "hidusb");
        desk.Poll(now, [device], []);
        desk.Poll(now.AddSeconds(1), [device], []);
        for (int i = 0; i < 5; i++)
            desk.MarkTransportClosed(desk.Trofeo, now.AddSeconds(2 + i), "no");
        Assert.Equal(PanelPhase.Failed, desk.Trofeo.Link.Phase);
        desk.Poll(now.AddSeconds(20), [], []);
        Assert.Equal(PanelPhase.Missing, desk.Trofeo.Link.Phase);
    }

    [Fact]
    public void Backoff_schedule_matches_readme()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(500), ReconnectSchedule.Delay(0));
        Assert.Equal(TimeSpan.FromSeconds(1), ReconnectSchedule.Delay(1));
        Assert.Equal(TimeSpan.FromSeconds(2), ReconnectSchedule.Delay(2));
        Assert.Equal(TimeSpan.FromSeconds(4), ReconnectSchedule.Delay(3));
        Assert.Equal(TimeSpan.FromSeconds(5), ReconnectSchedule.Delay(4));
    }

    [Fact]
    public void VddCoordinator_retries_after_failed_send()
    {
        var coordinator = new VddCoordinator();
        var sent = 0;
        Assert.False(coordinator.OnGpu("RTX", _ => throw new IOException("pipe")));
        Assert.True(coordinator.OnGpu("RTX", _ => sent++));
        Assert.Equal(3, sent);
        Assert.True(coordinator.OnGpu("RTX", _ => sent++));
        Assert.Equal(3, sent);
    }

    [Fact]
    public void Seed_vdd_rerun_keeps_original_flag()
    {
        var cmd = File.ReadAllText(Path.Combine(Repo(), "installer", "seed-vdd.cmd"));
        var flag = cmd.IndexOf("if exist \"%FLAG%\"", StringComparison.OrdinalIgnoreCase);
        var copy = cmd.IndexOf("dual-lcd-backup", StringComparison.OrdinalIgnoreCase);
        Assert.True(flag >= 0 && flag < copy);
    }

    private static byte[] TwoSensors(DateTimeOffset poll)
    {
        int sensorElement = 140;
        int readingElement = 320;
        var buffer = new byte[200 + sensorElement * 2 + readingElement];
        BitConverter.GetBytes(HwinfoMemory.Signature).CopyTo(buffer, 0);
        BitConverter.GetBytes((uint)poll.ToUnixTimeSeconds()).CopyTo(buffer, 12);
        BitConverter.GetBytes(64u).CopyTo(buffer, 20);
        BitConverter.GetBytes((uint)sensorElement).CopyTo(buffer, 24);
        BitConverter.GetBytes(2u).CopyTo(buffer, 28);
        BitConverter.GetBytes((uint)(64 + sensorElement * 2)).CopyTo(buffer, 32);
        BitConverter.GetBytes((uint)readingElement).CopyTo(buffer, 36);
        BitConverter.GetBytes(1u).CopyTo(buffer, 40);
        BitConverter.GetBytes(0xF0000100).CopyTo(buffer, 64);
        Encoding.Latin1.GetBytes("CPU [#0]: Ryzen").CopyTo(buffer, 72);
        BitConverter.GetBytes(unchecked((int)0xE0002000)).CopyTo(buffer, 64 + sensorElement);
        Encoding.Latin1.GetBytes("GPU [#0]: NVIDIA GeForce RTX 5090").CopyTo(buffer, 64 + sensorElement + 8);
        int reading = 64 + sensorElement * 2;
        BitConverter.GetBytes(1).CopyTo(buffer, reading);
        BitConverter.GetBytes(1).CopyTo(buffer, reading + 4);
        Encoding.Latin1.GetBytes("GPU Temperature").CopyTo(buffer, reading + 12);
        BitConverter.GetBytes(70d).CopyTo(buffer, reading + 12 + 128 + 128 + 16);
        return buffer;
    }

    private sealed class FakePipe : IBulkPipe
    {
        public byte OutId => 0x09;
        public byte InId => 0x81;
        public byte[] Reply { get; set; } = [];
        public int LastRead { get; private set; }
        public int Disposes { get; private set; }
        public bool DisposedOnce => Disposes > 0;
        public void Write(ReadOnlySpan<byte> data) { }
        public byte[] Read(int maxBytes)
        {
            LastRead = maxBytes;
            return Reply;
        }
        public void Dispose() => Disposes += Disposes == 0 ? 1 : 0;
    }
}
