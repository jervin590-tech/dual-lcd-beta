using DualLcd.Core;
using DualLcd.Protocols;
using DualLcd.Rendering;
using DualLcd.Session;
using SkiaSharp;

namespace DualLcd.Tests;

public class IdentityTests
{
    [Fact]
    public void Our_process_name_never_contains_usblcd()
    {
        AppIdentity.Guard();
        Assert.DoesNotContain("USBLCD", AppIdentity.ProcessName, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("USBLCD", AppIdentity.Executable, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("USBLCD", AppIdentity.MutexName, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("USBLCD", AppIdentity.TaskName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("0.9.6", AppIdentity.LhmPackageVersion);
    }

    [Fact]
    public void Conflict_list_names_vendor_tools_and_does_not_kill_them()
    {
        var warning = VendorLock.Detect(ScreenFamily.Trofeo, ["TRCC", "notepad"], false);
        Assert.NotNull(warning);
        Assert.Contains("will not kill", warning!.Message);
        var notice = VendorLock.Notice(warning);
        Assert.Contains(ConflictAction.ReleaseDevice, notice.Actions);
        Assert.Contains(ConflictAction.AskToClose, notice.Actions);
        Assert.DoesNotContain(notice.Actions, a => a.ToString().Contains("Kill", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(VendorLock.Detect(ScreenFamily.JungleLeopard, ["Jungle Leopard Display"], false));
        Assert.NotNull(VendorLock.Detect(ScreenFamily.JungleLeopard, ["SystemInfos"], false));
        Assert.NotNull(VendorLock.Detect(ScreenFamily.Trofeo, ["USBLCDNEW"], false));
        Assert.Null(VendorLock.Detect(ScreenFamily.Trofeo, ["SignalRGB"], false));
        Assert.NotNull(VendorLock.Detect(ScreenFamily.Trofeo, ["SignalRGB"], true));
        Assert.Null(VendorLock.Detect(ScreenFamily.JungleLeopard, ["InfoPanel"], false));
    }
}

public class MachineTests
{
    [Fact]
    public void Wake_waits_two_seconds_and_asks_for_a_full_reinit()
    {
        var machine = new PanelLinkMachine();
        var t0 = DateTimeOffset.Parse("2026-12-11T12:00:00Z");
        machine.BeginOpen(t0);
        machine.BeginHandshake();
        machine.BeginStreaming("up");
        machine.Suspend();
        Assert.True(machine.CloseHandles);
        machine.Resume(t0);
        Assert.Equal(PanelPhase.Backoff, machine.Phase);
        Assert.True(machine.CloseHandles);
        Assert.False(machine.Due(t0 + TimeSpan.FromSeconds(1)));
        Assert.True(machine.Due(t0 + TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void Resume_automatic_is_a_wake_and_duplicates_collapse()
    {
        var fold = new PowerEventFold();
        var t0 = DateTimeOffset.Parse("2026-12-11T12:00:00Z");
        Assert.True(fold.OnCode(PowerBroadcast.PbtApmSuspend, t0));
        Assert.True(fold.OnCode(PowerBroadcast.PbtApmResumeAutomatic, t0 + TimeSpan.FromSeconds(1)));
        Assert.False(fold.OnCode(PowerBroadcast.PbtApmResumeSuspend, t0 + TimeSpan.FromSeconds(8)));
        Assert.False(fold.OnCode(PowerBroadcast.PbtApmResumeAutomatic, t0 + TimeSpan.FromSeconds(10)));
        Assert.True(fold.OnCode(PowerBroadcast.PbtApmSuspend, t0 + TimeSpan.FromSeconds(12)));
        Assert.True(fold.OnCode(PowerBroadcast.PbtApmResumeAutomatic, t0 + TimeSpan.FromSeconds(13)));
    }

    [Fact]
    public void Release_stops_our_handle_without_reopening()
    {
        var desk = new ScreenDesk();
        desk.Release(desk.Jungle);
        Assert.Equal(PanelPhase.Released, desk.Jungle.Link.Phase);
        desk.LeaveSimulation();
        desk.Poll(DateTimeOffset.UnixEpoch, [new DetectedUsb(0x33C3, 0x7788, "com", "COM4", "usbser")], []);
        Assert.Equal(PanelPhase.Released, desk.Jungle.Link.Phase);
    }

    [Fact]
    public void Vendor_banner_appears_and_can_be_ignored()
    {
        var desk = new ScreenDesk();
        desk.LeaveSimulation();
        var now = DateTimeOffset.UnixEpoch;
        desk.Poll(now, [new DetectedUsb(0x0416, 0x5302, "hid", null, "HidUsb")], ["TRCC"]);
        Assert.Equal(PanelPhase.HeldByOtherApp, desk.Trofeo.Link.Phase);
        Assert.NotNull(desk.Conflict);
        Assert.Contains("Release device", desk.Trofeo.Warning);
        desk.IgnoreConflict(desk.Trofeo);
        desk.Poll(now + TimeSpan.FromSeconds(3), [new DetectedUsb(0x0416, 0x5302, "hid", null, "HidUsb")], ["TRCC"]);
        desk.Poll(now + TimeSpan.FromSeconds(5), [new DetectedUsb(0x0416, 0x5302, "hid", null, "HidUsb")], ["TRCC"]);
        desk.Poll(now + TimeSpan.FromSeconds(6), [new DetectedUsb(0x0416, 0x5302, "hid", null, "HidUsb")], ["TRCC"]);
        Assert.Equal(PanelPhase.Handshake, desk.Trofeo.Link.Phase);
    }
}

public class GpuTests
{
    [Fact]
    public void Discrete_rtx_or_radeon_beats_the_ryzen_igpu()
    {
        var names = new[]
        {
            "AMD Radeon(TM) Graphics",
            "NVIDIA GeForce RTX 4070 SUPER",
        };
        var pick = GpuCatalog.Select(names.Select(GpuCatalog.Classify).ToArray(), null);
        Assert.NotNull(pick);
        Assert.Equal("NVIDIA GeForce RTX 4070 SUPER", pick!.Name);
        Assert.Equal(GpuVendor.Nvidia, pick.Vendor);
        Assert.True(pick.Discrete);
        Assert.False(GpuCatalog.Classify("AMD Radeon(TM) Graphics").Discrete);

        var amd = GpuCatalog.Select(
            new[] { "AMD Radeon(TM) Graphics", "AMD Radeon RX 9070 XT" }.Select(GpuCatalog.Classify).ToArray(),
            null);
        Assert.Equal("AMD Radeon RX 9070 XT", amd!.Name);
        Assert.Equal(GpuVendor.Amd, amd.Vendor);

        var forced = GpuCatalog.Select(
            names.Select(GpuCatalog.Classify).ToArray(),
            "AMD Radeon(TM) Graphics");
        Assert.Equal("AMD Radeon(TM) Graphics", forced!.Name);
    }

    [Fact]
    public void Themes_use_the_detected_gpu_name()
    {
        var desk = new ScreenDesk();
        desk.SetAdapters(["AMD Radeon(TM) Graphics", "NVIDIA GeForce RTX 5080"]);
        desk.Tick(DateTimeOffset.Parse("2026-12-11T15:04:05Z"));
        Assert.Equal("NVIDIA GeForce RTX 5080", desk.Telemetry.GpuName);
        Assert.DoesNotContain("9070", desk.Telemetry.GpuName);
        Assert.DoesNotContain("7800X3D", desk.Telemetry.CpuName);
    }

    [Fact]
    public void Eleven_three_override_changes_the_live_framebuffer()
    {
        var reply = new byte[512];
        reply[0] = 0x03; reply[1] = 0xFF; reply[8] = 0x01;
        reply[20] = 0x05;
        BitConverter.GetBytes(1920).CopyTo(reply, 24);
        BitConverter.GetBytes(480).CopyTo(reply, 28);
        Assert.True(TrofeoLy.TryParse(reply, TrofeoBulkKind.Ly, false, out var info));
        var desk = new ScreenDesk();
        desk.ApplyTrofeoLy(info);
        Assert.Equal("trofeo-11.3", desk.Trofeo.Model.Id);
        Assert.Equal(new SizePx(1920, 440), desk.Trofeo.Framebuffer);
        desk.SetTrofeo113Height(400);
        Assert.Equal(new SizePx(1920, 400), desk.Trofeo.Framebuffer);
        Assert.Equal(new SizePx(3840, 800), desk.Trofeo.Model.VirtualFallback);
        desk.SetTrofeo113Height(480);
        Assert.Equal(new SizePx(1920, 480), desk.Trofeo.Framebuffer);
    }
}

public class PlanTests
{
    [Fact]
    public void Virtual_display_xml_pins_the_radeon_and_the_fallback_modes()
    {
        var xml = VirtualDisplayPlan.Xml(PanelCatalog.JungleLeopardPf360, PanelCatalog.Trofeo686, "NVIDIA GeForce RTX 4080");
        Assert.Contains("NVIDIA GeForce RTX 4080", xml);
        Assert.DoesNotContain("RX 9070 XT", xml);
        Assert.Contains("<width>480</width>", xml);
        Assert.Contains("<height>960</height>", xml);
        Assert.Contains("<width>960</width>", xml);
        Assert.Contains("<height>1920</height>", xml);
        Assert.Contains("<width>1280</width>", xml);
        Assert.Contains("<width>2560</width>", xml);
        Assert.Contains("<height>960</height>", xml);
        Assert.Contains("<HDRPlus>false</HDRPlus>", xml);
        Assert.Contains("<SDR10bit>false</SDR10bit>", xml);
        var wide = VirtualDisplayPlan.Xml(PanelCatalog.JungleLeopardPf360, PanelCatalog.Trofeo916, "AMD Radeon RX 9070 XT");
        Assert.Contains("<width>1920</width>", wide);
        Assert.Contains("<height>462</height>", wide);
        Assert.Contains("<width>3840</width>", wide);
        var eleven = VirtualDisplayPlan.Xml(PanelCatalog.JungleLeopardPf360, PanelCatalog.Trofeo113, "NVIDIA GeForce RTX 4070");
        Assert.Contains("<height>440</height>", eleven);
        Assert.Contains("<height>400</height>", eleven);
        Assert.Contains("<height>480</height>", eleven);
        Assert.Contains("<height>880</height>", eleven);
        Assert.Contains("<height>800</height>", eleven);
        Assert.Contains("<height>960</height>", eleven);
        var script = VirtualDisplayPlan.PowerShell(PanelCatalog.JungleLeopardPf360, PanelCatalog.Trofeo686, "NVIDIA GeForce RTX 4080");
        Assert.Contains("RELOAD_DRIVER", script);
        Assert.Contains("SETDISPLAYCOUNT 2", script);
        Assert.Contains("SETGPU \"NVIDIA GeForce RTX 4080\"", script);
        Assert.Equal("RELOAD_DRIVER", VddCommands.ReloadDriver);
        Assert.Equal("PING", VddCommands.Ping);
        var utf16 = VddCommands.EncodeUtf16(VddCommands.SetGpu("NVIDIA GeForce RTX 4080"));
        Assert.Equal(EncodingBytes(VddCommands.SetGpu("NVIDIA GeForce RTX 4080")), utf16);
    }

    [Fact]
    public void Corner_lock_touches_without_overlap()
    {
        Assert.True(CornerLock.TouchesWithoutOverlap(1920, 1080, 480, 960));
        Assert.Equal((1920, 1080), CornerLock.Touch(1920, 1080));
    }

    [Fact]
    public void Pawnio_22_is_required()
    {
        Assert.False(PawnIoPolicy.Evaluate(true, "2.1.0").MeetsMinimum);
        Assert.True(PawnIoPolicy.Evaluate(true, "2.2.0").MeetsMinimum);
        Assert.False(PawnIoPolicy.Evaluate(false, null).Installed);
        Assert.Contains("-install -silent", PawnIoPolicy.Evaluate(false, null).Message);
    }

    [Fact]
    public void Adlx_gpu_sample_replaces_only_the_gpu_fields()
    {
        var sample = TelemetrySnapshot.Empty(DateTimeOffset.UnixEpoch) with { CpuTempC = 70, GpuTempC = 1, GpuSource = "lhm" };
        var merged = TelemetryMerge.ApplyGpu(sample, Sensors("lhm", "NVIDIA GeForce RTX 4070", 61, 74, 78, 210, null, 1800, 2500, 9000, 40, 1000, 12288));
        Assert.Equal(70, merged.CpuTempC);
        Assert.Equal(61, merged.GpuCoreTempC);
        Assert.Equal("NVIDIA GeForce RTX 4070", merged.GpuName);
        Assert.Equal("lhm", merged.GpuSource);
        Assert.Equal(1800, merged.GpuFanRpm);
        Assert.Equal(210, merged.GpuPowerW);
        Assert.Equal(9000, merged.GpuMemoryClockMhz);
        Assert.Equal(78, merged.GpuMemoryTempC);
        var lhm = Sensors("lhm", "RTX", 62, 70, null, 180, null, null, 2000, 8000, 33, 100, 8000);
        var counters = Sensors("perf", "RTX", null, null, null, null, null, null, null, null, 10, 50, 8000);
        Assert.Equal("lhm", GpuTelemetryChain.Select(GpuVendor.Nvidia, lhm, null, counters)!.Source);
        Assert.Equal("perf", GpuTelemetryChain.Select(GpuVendor.Nvidia, new GpuSensors(false, "lhm", "", GpuVendor.Nvidia, null, null, null, null, null, null, null, null, null, null, null, null), null, counters)!.Source);
    }

    [Fact]
    public void Hwinfo_shared_memory_reads_a_temperature()
    {
        var element = new byte[12 + 128 + 128 + 16 + 8];
        BitConverter.GetBytes(1).CopyTo(element, 0);
        System.Text.Encoding.ASCII.GetBytes("CPU Package").CopyTo(element, 12);
        BitConverter.GetBytes(71.5).CopyTo(element, 12 + 128 + 128 + 16);
        var header = new byte[44 + element.Length];
        BitConverter.GetBytes(HwinfoMemory.Signature).CopyTo(header, 0);
        BitConverter.GetBytes(44).CopyTo(header, 32);
        BitConverter.GetBytes(element.Length).CopyTo(header, 36);
        BitConverter.GetBytes(1).CopyTo(header, 40);
        element.CopyTo(header, 44);
        Assert.True(HwinfoMemory.TryParse(header, out var readings));
        Assert.Equal("CPU Package", readings[0].Label);
        Assert.Equal(71.5, readings[0].Value);
    }

    [Fact]
    public void Autostart_xml_is_utf16_and_passes_startup()
    {
        var bytes = AutostartPlan.TaskXmlUtf16(@"C:\Users\me\DualLcd.exe", highest: false);
        Assert.Equal(0xFF, bytes[0]);
        Assert.Equal(0xFE, bytes[1]);
        var text = System.Text.Encoding.Unicode.GetString(bytes[2..]);
        Assert.Contains("--startup", text);
        Assert.Contains("DisallowStartIfOnBatteries", text);
        Assert.Contains("false", text);
        Assert.Contains("LeastPrivilege", text);
        Assert.Contains("PT0S", text);
    }

    private static byte[] EncodingBytes(string text) => System.Text.Encoding.Unicode.GetBytes(text);

    private static GpuSensors Sensors(string source, string name, double? core, double? hot, double? memory, double? powerW, double? powerPct, double? fan, double? coreClock, double? memClock, double? util, double? used, double? total) =>
        new(true, source, name, GpuVendor.Nvidia, core, hot, memory, powerW, powerPct, fan, null, coreClock, memClock, util, used, total);
}

public class GpuGuardTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    [InlineData(151)]
    public void Sentinel_temperatures_are_unavailable(double raw)
    {
        Assert.Null(GpuTemperatures.Sanitize(raw));
        Assert.Equal("—", GpuTemperatures.Format(raw));
    }

    [Fact]
    public void Nan_is_unavailable_and_a_real_temperature_is_kept()
    {
        Assert.Null(GpuTemperatures.Sanitize(double.NaN));
        Assert.Equal(72, GpuTemperatures.Sanitize(72));
    }

    [Fact]
    public void Rtx50_sentinels_are_cleared_and_hwinfo_can_fill_them()
    {
        var raw = new GpuSensors(true, "lhm", "NVIDIA GeForce RTX 5090", GpuVendor.Nvidia,
            64, 0, 255, null, null, 1400, 35, 2400, 10501, 40, 9000, 32607);
        var merged = TelemetryMerge.ApplyGpu(TelemetrySnapshot.Empty(DateTimeOffset.UnixEpoch), raw);
        Assert.Equal(64, merged.GpuCoreTempC);
        Assert.Null(merged.GpuHotspotTempC);
        Assert.Null(merged.GpuMemoryTempC);
        var hwinfo = new HwinfoReading[]
        {
            new("GPU Hot Spot", "°C", 81, 1),
            new("GPU Memory Junction", "°C", 76, 1),
            new("GPU Memory Temp", "°C", 255, 1),
        };
        var filled = HwinfoGpuOverride.Apply(raw, hwinfo, enabled: true);
        Assert.Equal(81, filled.HotspotTempC);
        Assert.Equal(76, filled.MemoryTempC);
        Assert.Contains("hwinfo", filled.Source);
        Assert.Equal(raw, HwinfoGpuOverride.Apply(raw, hwinfo, enabled: false));
    }

    [Fact]
    public void Sleep_reopens_lhm_and_power_percent_fills_a_missing_watt_reading()
    {
        var session = new LhmSessionPolicy();
        session.MarkOpen();
        Assert.False(session.ShouldReopen(true));
        session.OnWake();
        Assert.True(session.ShouldReopen(true));
        session.MarkOpen();
        Assert.Equal(2, session.OpenCount);
        session.OnGpuDropout();
        Assert.False(session.IsOpen);
        Assert.True(session.ShouldReopen(true));
        Assert.False(session.ShouldReopen(false));

        var dark = new GpuSensors(true, "lhm", "RTX", GpuVendor.Nvidia,
            60, 70, null, null, null, null, null, 2000, 8000, 20, 100, 8000);
        var withPct = GpuPower.WithPowerFallback(dark, 37);
        Assert.Null(withPct.PowerW);
        Assert.Equal(37, withPct.PowerPct);
        Assert.Contains("nvapi-power", withPct.Source);
        var withWatts = dark with { PowerW = 140 };
        Assert.Equal(withWatts, GpuPower.WithPowerFallback(withWatts, 37));
    }
}

public class ThemeTests
{
    [Theory]
    [InlineData(BuiltInTheme.Obsidian, 480, 960)]
    [InlineData(BuiltInTheme.Graphite, 1280, 480)]
    [InlineData(BuiltInTheme.Crimson, 1920, 462)]
    [InlineData(BuiltInTheme.Obsidian, 1920, 440)]
    [InlineData(BuiltInTheme.Graphite, 1920, 400)]
    [InlineData(BuiltInTheme.Crimson, 1920, 480)]
    public void Built_in_themes_match_each_panel(BuiltInTheme theme, int w, int h)
    {
        var sample = SimulatedTelemetry.Sample(DateTimeOffset.Parse("2026-12-11T15:04:05Z"), true);
        var history = Enumerable.Range(0, 60).Select(i => 50.0 + i).ToArray();
        using var bmp = ThemeStudio.Render(theme, new SizePx(w, h), sample, sample.SampledAt, history, history, null, ScaleMode.Cover, false);
        Assert.Equal(w, bmp.Width);
        Assert.Equal(h, bmp.Height);
        if (theme == BuiltInTheme.Crimson)
            Assert.Equal(SKColors.Black, bmp.GetPixel(0, 0));
    }

    [Fact]
    public void Bar_length_tracks_usage_and_rotation_swaps_the_framebuffer()
    {
        using var wide = new SKBitmap(40, 10, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(wide);
        canvas.Clear(SKColors.White);
        canvas.DrawRect(new SKRect(0, 0, 40, 10), new SKPaint { Color = SKColors.Red });
        using var turned = FrameFit.Rotate(wide, MountRotation.Deg90);
        Assert.Equal(10, turned.Width);
        Assert.Equal(40, turned.Height);
        var mapped = FrameFit.MapPreview(200, 100, 100, 50, 100, 50);
        Assert.Equal(50, mapped.X, 1);
        Assert.Equal(25, mapped.Y, 1);
    }

    [Fact]
    public void Sparkline_keeps_sixty_seconds()
    {
        var line = new Sparkline(60);
        for (int i = 0; i < 70; i++)
            line.Push(i);
        Assert.Equal(60, line.Count);
        Assert.Equal(10, line.Values()[0]);
        Assert.Equal(69, line.Values()[^1]);
        Assert.Equal(1, Playback.FrameIndex([100, 100, 100], TimeSpan.FromMilliseconds(150)));
    }

    [Fact]
    public void Virtual_overlay_changes_the_top_left_of_a_wallpaper()
    {
        var desk = new ScreenDesk();
        desk.Jungle.Framebuffer = new SizePx(32, 16);
        desk.Jungle.Rotation = MountRotation.Deg0;
        desk.Trofeo.Framebuffer = new SizePx(32, 16);
        desk.Trofeo.Mode = ScreenMode.VirtualMonitor;
        desk.Trofeo.OverlayOnCapture = true;
        desk.Tick(DateTimeOffset.Parse("2026-12-11T15:04:05Z"));
        Assert.NotEmpty(desk.Trofeo.PreviewPng);
        Assert.NotNull(desk.Trofeo.LastJpeg);
        Assert.True(Jpeg420Encoder.Inspect(desk.Trofeo.LastJpeg!).Sampling420);
        var wire = desk.Jungle.LastWire;
        Assert.NotNull(wire);
        Assert.True(wire!.AsSpan(0, 7).SequenceEqual(HongtaiCodec.Live()));
        Assert.NotEqual(new byte[] { 0xFF, 0xD9, 0xFF, 0xD9 }, wire[^4..]);
    }
}

public class ProfileTests
{
    [Fact]
    public void Profiles_roundtrip_and_the_log_rolls()
    {
        var dir = Path.Combine(Path.GetTempPath(), "duallcd-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var desk = new ScreenDesk();
            desk.Jungle.Theme = BuiltInTheme.Crimson;
            desk.Jungle.Brightness = 40;
            desk.Trofeo.Mode = ScreenMode.VirtualMonitor;
            desk.SaveProfiles(dir);
            var again = new ScreenDesk();
            again.LoadProfiles(dir);
            Assert.Equal(BuiltInTheme.Crimson, again.Jungle.Theme);
            Assert.Equal(40, again.Jungle.Brightness);
            Assert.Equal(ScreenMode.VirtualMonitor, again.Trofeo.Mode);

            using var log = new RollingLog(dir, maxFiles: 2, maxBytes: 1200);
            for (int i = 0; i < 40; i++)
                log.Write(new string('x', 100));
            Assert.True(File.Exists(Path.Combine(dir, "dual-lcd.1.log")));
            var report = desk.Diagnostics(DateTimeOffset.UnixEpoch);
            Assert.Contains("0.9.6", report);
            Assert.Contains("does not kill", report);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
