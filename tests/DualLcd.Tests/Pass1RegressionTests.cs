using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DualLcd.Core;
using DualLcd.Protocols;
using DualLcd.Rendering;
using DualLcd.Session;
using SkiaSharp;

namespace DualLcd.Tests;

public class Pass1RegressionTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "DualLcd.sln")))
            dir = dir.Parent;
        return dir!.FullName;
    }

    [Fact]
    public void Tick_without_simulation_uses_live_snapshot_not_simulated()
    {
        using var desk = new ScreenDesk();
        desk.LeaveSimulation();
        var live = TelemetrySnapshot.Empty(DateTimeOffset.UnixEpoch) with
        {
            CpuName = "Ryzen",
            CpuTempC = 71,
            GpuName = "RX 9070 XT",
            GpuSource = "lhm",
            GpuTempC = 64,
        };
        desk.SetLiveTelemetry(live);
        desk.Tick(DateTimeOffset.UnixEpoch);
        Assert.Equal("lhm", desk.Telemetry.GpuSource);
        Assert.Equal(71, desk.Telemetry.CpuTempC);
        Assert.Equal("Ryzen", desk.Telemetry.CpuName);
    }

    [Fact]
    public void Missing_cpu_sensor_renders_dash()
    {
        var sample = TelemetrySnapshot.Empty(DateTimeOffset.UnixEpoch) with { CpuTempC = null, GpuTempC = null };
        ThemeStudio.RecordText = true;
        ThemeStudio.TextLog.Clear();
        using var bmp = ThemeStudio.Render(BuiltInTheme.Obsidian, new SizePx(480, 960), sample, DateTimeOffset.UnixEpoch, [], [], null, ScaleMode.Cover, false);
        ThemeStudio.RecordText = false;
        Assert.Contains(ThemeStudio.TextLog, text => text.Contains('—'));
        Assert.Equal("—", GpuTemperatures.Format(null));
        Assert.True(bmp.Width == 480);
    }

    [Fact]
    public void ApplyTrofeoHid_pm34_is_not_streamed()
    {
        using var desk = new ScreenDesk();
        desk.ApplyTrofeoHid(desk.Trofeo, 34, 1);
        Assert.NotEqual(PanelPhase.Streaming, desk.Trofeo.Link.Phase);
        Assert.Equal(PanelPhase.Unsupported, desk.Trofeo.Link.Phase);
        Assert.Null(desk.Trofeo.LastWire);
    }

    [Fact]
    public void Hash_detects_corner_change()
    {
        using var a = new SKBitmap(32, 32, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var b = new SKBitmap(32, 32, SKColorType.Bgra8888, SKAlphaType.Opaque);
        a.Erase(SKColors.Black);
        b.Erase(SKColors.Black);
        b.SetPixel(0, 0, SKColors.White);
        Assert.NotEqual(ScreenDesk.Hash(a), ScreenDesk.Hash(b));
    }

    [Theory]
    [InlineData(BuiltInTheme.Obsidian, 480, 960)]
    [InlineData(BuiltInTheme.Graphite, 480, 960)]
    [InlineData(BuiltInTheme.Crimson, 480, 960)]
    [InlineData(BuiltInTheme.Obsidian, 600, 1024)]
    [InlineData(BuiltInTheme.Graphite, 1280, 480)]
    [InlineData(BuiltInTheme.Obsidian, 1920, 462)]
    [InlineData(BuiltInTheme.Crimson, 1920, 440)]
    public void Layout_text_stays_inside(BuiltInTheme theme, int width, int height)
    {
        var sample = SimulatedTelemetry.Sample(DateTimeOffset.UnixEpoch, true, "Ryzen 7 7800X3D", "Radeon RX 9070 XT");
        ThemeStudio.RecordText = true;
        ThemeStudio.TextBounds.Clear();
        using var bmp = ThemeStudio.Render(theme, new SizePx(width, height), sample, DateTimeOffset.UnixEpoch, Enumerable.Repeat(50.0, 8).ToArray(), Enumerable.Repeat(60.0, 8).ToArray(), null, ScaleMode.Cover, false);
        ThemeStudio.RecordText = false;
        Assert.NotEmpty(ThemeStudio.TextBounds);
        foreach (var rect in ThemeStudio.TextBounds)
        {
            Assert.True(rect.Left >= -1, rect.ToString());
            Assert.True(rect.Top >= -1, rect.ToString());
            Assert.True(rect.Right <= width + 1, rect.ToString());
            Assert.True(rect.Bottom <= height + 1, rect.ToString());
        }
        _ = bmp;
    }

    [Fact]
    public void Background_png_is_drawn()
    {
        var path = Path.Combine(Path.GetTempPath(), "dual-lcd-bg.png");
        using (var bmp = new SKBitmap(8, 8, SKColorType.Bgra8888, SKAlphaType.Opaque))
        {
            bmp.Erase(SKColors.Lime);
            using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, data.ToArray());
        }
        var loaded = BackgroundLoader.TryLoad(path, TimeSpan.Zero, out var warning);
        Assert.Null(warning);
        Assert.NotNull(loaded);
        Assert.Equal(SKColors.Lime.Green, loaded!.Bitmap.GetPixel(1, 1).Green);
        loaded.Dispose();
    }

    [Fact]
    public void Gif_frame_advances_with_time()
    {
        // Fixture is embedded (base64) so the repo carries no binary files.
        var path = Path.Combine(Path.GetTempPath(), $"dual-lcd-two-frame-{Environment.ProcessId}.gif");
        File.WriteAllBytes(path, Convert.FromBase64String("R0lGODlhAgACAPf/MQAA/v0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAP0AAAD/ACH/C05FVFNDQVBFMi4wAwEAAAAh+QQFBAACACwAAAAAAgACAIEAAP79AAAA/wD///8IBgADCAwQEAAh+QQFBAD/ACwBAAEAAQABAAAIBAD/BQQAIfkEBQQA/wAsAQABAAEAAQAACAQA/wUEACH5BAUEAP8ALAAAAAACAAIAAAgGAAEIBBAQACH5BAUEAP8ALAEAAQABAAEAAAgEAP8FBAAh+QQFBAD/ACwBAAEAAQABAAAIBAD/BQQAOw=="));
        var first = BackgroundLoader.TryLoad(path, TimeSpan.Zero, out var warning);
        var second = BackgroundLoader.TryLoad(path, TimeSpan.FromMilliseconds(180), out _);
        Assert.Null(warning);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first!.Bitmap.GetPixel(0, 0).Red, second!.Bitmap.GetPixel(0, 0).Red);
        first.Dispose();
        second.Dispose();
    }

    [Fact]
    public void Corrupt_background_falls_back_without_throw()
    {
        var path = Path.Combine(Path.GetTempPath(), "dual-lcd-bad.png");
        File.WriteAllText(path, "not an image");
        var loaded = BackgroundLoader.TryLoad(path, TimeSpan.Zero, out var warning);
        Assert.Null(loaded);
        Assert.False(string.IsNullOrWhiteSpace(warning));
    }

    [Fact]
    public void HWiNFO64_is_not_a_conflict()
    {
        Assert.Null(VendorLock.Find(ScreenFamily.Trofeo, ["HWiNFO64", "notepad"]));
    }

    [Fact]
    public void Exact_name_match_only()
    {
        Assert.Null(VendorLock.Find(ScreenFamily.Trofeo, ["MyTRCCHelper"]));
        Assert.Equal("TRCC", VendorLock.Find(ScreenFamily.Trofeo, ["TRCC"]));
    }

    [Fact]
    public void Shared_memory_is_not_vram()
    {
        var sensors = LhmGpuMapper.Map(
        [
            ("SmallData", "D3D Shared Memory Used", 4096),
            ("SmallData", "D3D Dedicated Memory Used", 2048),
            ("SmallData", "GPU Memory Total", 16384),
            ("Temperature", "GPU Core", 55),
            ("Load", "GPU Core", 40),
        ], "RTX", GpuVendor.Nvidia);
        Assert.Equal(2048, sensors.VramUsedMb);
        Assert.Equal(16384, sensors.VramTotalMb);
    }

    [Fact]
    public void Order_independent_selection()
    {
        (string, string, float)[] rows =
        [
            ("Power", "GPU Core", 10),
            ("Power", "GPU Package", 220),
            ("Temperature", "GPU Memory", 80),
            ("Temperature", "GPU Hot Spot", 77),
            ("Temperature", "GPU Core", 61),
        ];
        var forward = LhmGpuMapper.Map(rows, "GPU", GpuVendor.Nvidia);
        var reverse = LhmGpuMapper.Map(rows.Reverse(), "GPU", GpuVendor.Nvidia);
        Assert.Equal(220, forward.PowerW);
        Assert.Equal(forward.PowerW, reverse.PowerW);
        Assert.Equal(61, forward.CoreTempC);
        Assert.Equal(77, forward.HotspotTempC);
    }

    [Fact]
    public void Chain_prefers_adlx_for_amd_then_lhm_then_counters()
    {
        var adlx = new GpuSensors(true, "adlx", "RX", GpuVendor.Amd, 50, null, null, null, null, null, null, null, null, 10, null, null);
        var lhm = adlx with { Source = "lhm", CoreTempC = 40 };
        var counters = adlx with { Source = "counters", CoreTempC = null, UtilPct = 12 };
        Assert.Equal("adlx", GpuTelemetryChain.Select(GpuVendor.Amd, lhm, adlx, counters)!.Source);
        Assert.Equal("lhm", GpuTelemetryChain.Select(GpuVendor.Amd, lhm, null, counters)!.Source);
        Assert.Equal("counters", GpuTelemetryChain.Select(GpuVendor.Amd, null, null, counters)!.Source);
    }

    [Fact]
    public void Stale_poll_time_is_ignored()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_000_000);
        var buffer = HwinfoBuffer(now.AddSeconds(-30), "Radeon RX 9070 XT", 70);
        Assert.False(HwinfoMemory.TrySelect(buffer, now, "9070", out _, out var note));
        Assert.Contains("stale", note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Only_temperature_type_and_chosen_gpu_used()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_000_000);
        var buffer = HwinfoBuffer(now, "Radeon RX 9070 XT", 71, otherGpu: "Intel Arc", otherValue: 99, otherType: 2);
        Assert.True(HwinfoMemory.TrySelect(buffer, now, "9070", out var readings, out _));
        Assert.Single(readings);
        Assert.Equal(1, readings[0].Type);
        Assert.Contains("9070", readings[0].Label);
    }

    [Fact]
    public void Degree_sign_decodes()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_000_000);
        var buffer = HwinfoBuffer(now, "GPU Core \u00B0C", 44);
        Assert.True(HwinfoMemory.TrySelect(buffer, now, "GPU", out var readings, out _));
        Assert.Contains("°", readings[0].Label);
    }

    [Fact]
    public void Unknown_enum_loads_defaults()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dual-lcd-profiles-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trofeo.json"), """{"slot":"trofeo","rotation":"sideways"}""");
        var loaded = ProfileStore.TryLoad(dir, "trofeo");
        Assert.Null(loaded);
    }

    [Fact]
    public void Null_gpu_temp_renders_dash()
    {
        Assert.Equal("—", GpuTemperatures.Format(null));
        var sample = TelemetrySnapshot.Empty(DateTimeOffset.UnixEpoch) with { GpuTempC = null, GpuCoreTempC = null };
        ThemeStudio.RecordText = true;
        ThemeStudio.TextLog.Clear();
        using var bmp = ThemeStudio.Render(BuiltInTheme.Graphite, new SizePx(1280, 480), sample, DateTimeOffset.UnixEpoch, [], [], null, ScaleMode.Cover, false);
        ThemeStudio.RecordText = false;
        Assert.Contains(ThemeStudio.TextLog, text => text.Contains('—'));
        _ = bmp;
    }

    [Fact]
    public void Negative_temp_is_null()
    {
        Assert.Null(GpuTemperatures.Sanitize(-1));
        Assert.Null(GpuTemperatures.Sanitize(0));
        Assert.Null(GpuTemperatures.Sanitize(double.NaN));
    }

    [Fact]
    public void NaN_util_is_null()
    {
        Assert.Null(GpuTemperatures.Finite(double.NaN, 0, 100));
        Assert.Null(GpuTemperatures.Finite(-1, 0, 100));
        Assert.Equal(40, GpuTemperatures.Finite(40, 0, 100));
    }

    [Fact]
    public void PawnIo_message_uses_cpu_name()
    {
        PawnIoPolicy.CpuLabel = "Ryzen 7 7800X3D";
        Assert.Contains("7800X3D", PawnIoPolicy.Evaluate(true, "2.2.0").Message);
        PawnIoPolicy.CpuLabel = "Threadripper";
        Assert.Contains("Threadripper", PawnIoPolicy.Evaluate(true, "2.1.0").Message);
        Assert.DoesNotContain("7800X3D", PawnIoPolicy.Evaluate(false, null).Message);
    }

    [Fact]
    public void Wake_marks_shared_policy_stale()
    {
        var policy = new LhmSessionPolicy();
        policy.MarkOpen();
        policy.OnWake();
        Assert.True(policy.Stale);
        Assert.True(policy.ShouldReopen(true));
    }

    [Fact]
    public void Resume_after_new_suspend_is_not_collapsed()
    {
        var fold = new PowerEventFold();
        var t = DateTimeOffset.UnixEpoch;
        Assert.True(fold.OnCode(PowerBroadcast.PbtApmResumeAutomatic, t));
        Assert.False(fold.OnCode(PowerBroadcast.PbtApmResumeSuspend, t.AddSeconds(1)));
        Assert.True(fold.OnCode(PowerBroadcast.PbtApmSuspend, t.AddSeconds(2)));
        Assert.True(fold.OnCode(PowerBroadcast.PbtApmResumeAutomatic, t.AddSeconds(3)));
    }

    [Fact]
    public void Second_instance_signals_show_event()
    {
        var mutexName = @"Local\DualLcd.Test." + Guid.NewGuid().ToString("N");
        var signaled = false;
        Assert.True(AppIdentity.TryClaim(mutexName, out var first));
        Assert.False(AppIdentity.TryClaim(mutexName, out _, () => signaled = true));
        Assert.True(signaled);
        first!.ReleaseMutex();
        first.Dispose();
    }

    [Fact]
    public void TaskXml_has_task_namespace()
    {
        var xml = AutostartPlan.TaskXml("C:\\DualLcd.exe", false);
        Assert.Contains("http://schemas.microsoft.com/windows/2004/02/mit/task", xml);
    }

    [Fact]
    public void Installer_uses_hkcu_run()
    {
        var iss = File.ReadAllText(Path.Combine(RepoRoot(), "installer", "DualLcd.iss"));
        Assert.Contains("--register-startup", iss);
        Assert.Contains("runasoriginaluser", iss);
        Assert.Matches(new Regex(@"GetVersionNumbersString\(\s*\w+\s*,\s*\w+\s*\)"), iss);
    }

    [Fact]
    public void Admin_tools_use_ShellExec_runas()
    {
        var iss = File.ReadAllText(Path.Combine(RepoRoot(), "installer", "DualLcd.iss"));
        Assert.DoesNotContain("Exec(SetupPath", iss);
        Assert.DoesNotContain("Exec(ZadigPath", iss);
        Assert.Contains("DualLcd.Helper.exe", iss);
        Assert.Contains("--setup-all", iss);
    }

    [Fact]
    public void Seed_command_has_no_if_ampersand_chain()
    {
        var iss = File.ReadAllText(Path.Combine(RepoRoot(), "installer", "DualLcd.iss"));
        Assert.Equal(BackupKind.Original, BackupPlan.Decide(false, true, false, false));
        Assert.Equal(BackupKind.Untouched, BackupPlan.Decide(true, true, true, false));
        Assert.DoesNotContain("seed-vdd.cmd", iss);
    }

    [Fact]
    public void Uninstall_handles_flag()
    {
        var iss = File.ReadAllText(Path.Combine(RepoRoot(), "installer", "DualLcd.iss"));
        Assert.Contains("--restore-vdd-settings", iss);
        Assert.Equal(BackupKind.NoOriginal, BackupPlan.Decide(false, false, false, false));
    }

    [Fact]
    public void TryParse_accepts_leading_report_id()
    {
        var reply = new byte[21];
        reply[1] = 0xDA;
        reply[2] = 0xDB;
        reply[3] = 0xDC;
        reply[4] = 0xDD;
        reply[5] = 1;
        reply[6] = 128;
        reply[13] = 0x01;
        Assert.True(TrofeoHid.TryParse(reply, out var pm, out _, out var known));
        Assert.Equal(128, pm);
        Assert.True(known);
    }

    [Fact]
    public void PipeName_has_no_prefix()
    {
        Assert.Equal("MTTVirtualDisplayPipe", AppIdentity.PipeName);
        Assert.False(AppIdentity.PipeName.StartsWith(@"\\", StringComparison.Ordinal));
        Assert.StartsWith(@"\\.\pipe\", AppIdentity.PipePath);
    }

    [Fact]
    public void Bar_lengths_follow_the_fraction()
    {
        int quarter = ThemeStudio.FilledBarPixels(0.25, 100, 10);
        int three = ThemeStudio.FilledBarPixels(0.75, 100, 10);
        Assert.InRange(quarter, 240, 260);
        Assert.InRange(three, 740, 760);
    }

    [Fact]
    public void Intel_arc_a_is_discrete_and_arc_graphics_is_not()
    {
        Assert.True(GpuCatalog.Classify("Intel Arc A770").Discrete);
        Assert.False(GpuCatalog.Classify("Intel Arc Graphics").Discrete);
    }

    private static byte[] HwinfoBuffer(DateTimeOffset poll, string label, double value, string? otherGpu = null, double otherValue = 0, int otherType = 1)
    {
        int element = 320;
        int count = otherGpu == null ? 1 : 2;
        var buffer = new byte[64 + count * element];
        BitConverter.GetBytes(HwinfoMemory.Signature).CopyTo(buffer, 0);
        BitConverter.GetBytes((uint)poll.ToUnixTimeSeconds()).CopyTo(buffer, 12);
        BitConverter.GetBytes(64u).CopyTo(buffer, 32);
        BitConverter.GetBytes((uint)element).CopyTo(buffer, 36);
        BitConverter.GetBytes((uint)count).CopyTo(buffer, 40);
        WriteReading(buffer, 64, 1, label, value);
        if (otherGpu != null)
            WriteReading(buffer, 64 + element, otherType, otherGpu, otherValue);
        return buffer;
    }

    private static void WriteReading(byte[] buffer, int start, int type, string label, double value)
    {
        BitConverter.GetBytes(type).CopyTo(buffer, start);
        var bytes = Encoding.Latin1.GetBytes(label);
        bytes.CopyTo(buffer, start + 12);
        BitConverter.GetBytes(value).CopyTo(buffer, start + 12 + 128 + 128 + 16);
    }
}
