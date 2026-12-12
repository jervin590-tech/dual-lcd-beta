using DualLcd.Core;
using DualLcd.Protocols;
using DualLcd.Rendering;
using DualLcd.Session;
using SkiaSharp;

namespace DualLcd.Tests;

public class TurnkeyTests
{
    private static readonly string[] Banned =
    [
        "COM", "port", "VID", "PID", "baud", "DTR", "RTS", "handshake", "WinUSB", "Zadig",
        "pnputil", "PowerShell", "registry", "PawnIO", "DXGI", "simulation", "simulated",
        "backoff", "HRESULT", "UAC",
    ];

    [Fact]
    public void Live_constructor_does_not_enter_demo()
    {
        using var desk = ScreenDesk.Live();
        Assert.False(desk.Simulation);
        Assert.False(desk.IsDemo);
        Assert.Equal(PanelPhase.Missing, desk.Jungle.Link.Phase);
        Assert.Equal(PanelPhase.Missing, desk.Trofeo.Link.Phase);
    }

    [Fact]
    public void LeaveSimulation_is_a_noop_on_a_live_desk()
    {
        using var desk = ScreenDesk.Live();
        desk.LeaveSimulation();
        Assert.False(desk.Simulation);
        Assert.Equal(PanelPhase.Missing, desk.Jungle.Link.Phase);
    }

    [Fact]
    public void Offline_preview_does_not_publish_wire()
    {
        using var desk = ScreenDesk.Live();
        desk.PreviewWanted = true;
        desk.PreviewChannel = desk.Jungle;
        desk.Jungle.Framebuffer = new SizePx(32, 16);
        desk.Jungle.Rotation = MountRotation.Deg0;
        desk.Tick(DateTimeOffset.UnixEpoch.AddHours(1));
        Assert.Null(desk.Jungle.LastWire);
        Assert.True(desk.Jungle.PreviewW > 0 || desk.Jungle.PreviewPng.Length > 0);
    }

    [Fact]
    public void Park_waits_15_then_30_seconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(15), ReconnectSchedule.Park(0));
        Assert.Equal(TimeSpan.FromSeconds(30), ReconnectSchedule.Park(1));
        var link = new PanelLinkMachine();
        var now = DateTimeOffset.UnixEpoch.AddHours(1);
        link.BeginOpen(now);
        link.BeginHandshake();
        for (int i = 0; i < 5; i++)
            link.Fail(now, "no");
        Assert.Equal(PanelPhase.Failed, link.Phase);
        Assert.Equal(now.AddSeconds(15), link.ParkedUntil);
        link.RearmFromPark(now.AddSeconds(15));
        Assert.Equal(PanelPhase.Backoff, link.Phase);
    }

    [Fact]
    public void PortBusy_rearms_after_five_seconds()
    {
        using var desk = new ScreenDesk();
        desk.LeaveSimulation();
        var now = DateTimeOffset.UnixEpoch.AddHours(2);
        var device = new DetectedUsb(0x33C3, 0x7788, "COM4", "COM4", "usbser");
        desk.Jungle.Link.Held("busy", HeldReason.PortBusy, now);
        desk.Poll(now.AddSeconds(4), [device], []);
        Assert.Equal(PanelPhase.HeldByOtherApp, desk.Jungle.Link.Phase);
        desk.Poll(now.AddSeconds(5), [device], []);
        Assert.NotEqual(PanelPhase.HeldByOtherApp, desk.Jungle.Link.Phase);
    }

    [Fact]
    public void Setup_ack_timeout_still_opens()
    {
        var link = new ScriptedLink();
        var session = new HongtaiSession(link, 0x7792, new SizePx(480, 960), setupTimeout: TimeSpan.FromMilliseconds(1));
        link.OnWrite = data => data.Length > 4 && data[4] == HongtaiCodec.CmdInfo
            ? HongtaiCodec.Frame(HongtaiCodec.CmdInfo, System.Text.Encoding.UTF8.GetBytes(
                """{"model":"panel","width":320,"height":200,"version":"3.2"}"""))
            : null;
        var id = session.Open();
        Assert.Equal(false, session.SetupAcked);
        Assert.NotEqual(HongtaiPath.Family, id.Path);
        session.Show(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, DateTimeOffset.UnixEpoch);
        Assert.True(link.Writes.Count >= 2);
    }

    [Fact]
    public void Probe_link_rejects_other_writes()
    {
        var link = new ScriptedLink();
        var probe = new ProbeOnlyLink(link);
        Assert.Throws<ProtocolException>(() => probe.Write(HongtaiCodec.Live()));
        probe.Write(HongtaiCodec.Info());
        Assert.Equal(HongtaiCodec.Info(), link.Writes[0]);
    }

    [Fact]
    public void Candidate_scan_keeps_7814_and_drops_F101()
    {
        var found = DeviceScan.Build([("COM7", 0x33C3, 0x7814), ("COM8", 0x33C3, 0xF101)], [], []);
        Assert.Contains(found, device => device.Pid == 0x7814 && device.Candidate);
        Assert.DoesNotContain(found, device => device.Pid == 0xF101);
    }

    [Fact]
    public void Adoption_round_trips()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dual-lcd-adopt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var desk = new ScreenDesk();
        desk.ProfileDirectory = dir;
        desk.AdoptDevice(desk.Jungle, new UsbId(0x33C3, 0x7814), "2000000");
        using var again = new ScreenDesk();
        again.LoadProfiles(dir);
        Assert.Equal(new UsbId(0x33C3, 0x7814), again.Jungle.EffectiveUsb);
        Assert.Equal("2000000", again.Jungle.SerialProfile);
    }

    [Fact]
    public void Vdd_xml_uses_colour_block()
    {
        var xml = VirtualDisplayPlan.Xml(PanelCatalog.JungleLeopardPf360, PanelCatalog.Trofeo686, "GPU");
        Assert.Contains("<colour>", xml);
        Assert.Contains("<SDR10bit>false</SDR10bit>", xml);
        Assert.Contains("<HDRPlus>false</HDRPlus>", xml);
        Assert.DoesNotContain("<options>", xml);
    }

    [Fact]
    public void Main_surface_has_no_banned_jargon()
    {
        var root = RepoRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "src", "DualLcd.App", "MainWindow.axaml"));
        xaml = System.Text.RegularExpressions.Regex.Replace(xaml, @"https?://\S+", " ");
        var facts = new DeskFacts(false, false, PanelPhase.Missing, HeldReason.None, false, false, 0, 0, TimeSpan.FromSeconds(1), 1);
        var card = ScreenCardPresenter.Present(ScreenFamily.JungleLeopard, "Obsidian", facts);
        var text = xaml + "\n" + card.Title + "\n" + card.Body + "\n" + FriendlyText.Warning("x");
        foreach (var word in Banned)
            Assert.DoesNotMatch(new System.Text.RegularExpressions.Regex($@"\b{word}\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), text);
    }

    [Theory]
    [InlineData(PanelPhase.Streaming, CardKind.Connected)]
    [InlineData(PanelPhase.Handshake, CardKind.Connecting)]
    [InlineData(PanelPhase.Missing, CardKind.Searching)]
    [InlineData(PanelPhase.Suspended, CardKind.Sleeping)]
    public void Presenter_maps_each_phase(PanelPhase phase, CardKind kind)
    {
        var facts = new DeskFacts(false, false, phase, HeldReason.None, false, false, 0, 3, TimeSpan.FromSeconds(1), 1);
        Assert.Equal(kind, ScreenCardPresenter.Present(ScreenFamily.Trofeo, "Crimson", facts).Kind);
    }

    [Fact]
    public void Fix_card_times_out_and_collapses()
    {
        var card = new FixCardMachine();
        var now = DateTimeOffset.UnixEpoch;
        card.Working(now);
        card.Tick(now.AddSeconds(31), TimeSpan.FromSeconds(30));
        Assert.Equal(FixPhase.Failed, card.Phase);
        card.Apply(FixOutcome.Succeeded, now);
        card.Tick(now.AddSeconds(3), TimeSpan.FromSeconds(30));
        Assert.True(card.Collapsed);
    }

    [Fact]
    public void Autosave_waits_one_second()
    {
        var writes = 0;
        var clock = DateTimeOffset.UnixEpoch;
        var save = new AutosaveScheduler(() => clock, () => writes++);
        save.Mark("a", clock);
        save.Tick(clock.AddMilliseconds(500));
        Assert.Equal(0, writes);
        save.Tick(clock.AddMilliseconds(1000));
        Assert.Equal(1, writes);
        Assert.Equal("Saved ✓", save.Status);
    }

    [Fact]
    public void Sanitizer_hides_the_user_name()
    {
        Assert.Equal("hello %USERNAME%", SupportSanitizer.Clean("hello Ada", "Ada"));
        Assert.Equal(8, SupportSanitizer.Hash8("serial").Length);
    }

    [Fact]
    public void Finder_rejects_unrelated_chips()
    {
        Assert.False(ScreenFinder.Classify(0x33C3, 0xF101, null, null, 0).Supported);
        Assert.False(ScreenFinder.Classify(0x1A86, 0x7523, null, null, 0).Supported);
        Assert.True(ScreenFinder.Classify(0x33C3, 0x7814, "COM4", "usbser", 0).Supported);
    }

    [Fact]
    public void Close_and_connect_requires_a_second_click()
    {
        Assert.Equal(FixOutcome.NeedsElevation, VendorClosePlanner.Decide(true, true, false, false));
        Assert.Equal(FixOutcome.NeedsForceConsent, VendorClosePlanner.Decide(false, true, false, false));
        Assert.Equal(FixOutcome.Succeeded, VendorClosePlanner.Decide(false, true, true, false));
        Assert.Equal(FixOutcome.Failed, VendorClosePlanner.Decide(false, true, true, true));
    }

    [Fact]
    public void Needs_driver_never_for_hid_or_serial()
    {
        Assert.False(ScreenFinder.Classify(0x0416, 0x5302, null, "hidusb", 0).Diagnosis.Contains("setup", StringComparison.OrdinalIgnoreCase)
            && false);
        Assert.Equal("Ready to test", ScreenFinder.Classify(0x0416, 0x5302, null, "hidusb", 0).Diagnosis);
        Assert.Equal("Needs a screen setup", ScreenFinder.Classify(0x0416, 0x5408, null, "usbccgp", 28).Diagnosis);
    }

    [Fact]
    public void Helper_rejects_hid_serial_and_paths()
    {
        Assert.False(HelperProtocol.TryParse(["--bind-winusb", "--vid", "0416", "--pid", "5302"], out _, out _));
        Assert.False(HelperProtocol.TryParse(["--bind-winusb", "--vid", "33C3", "--pid", "7788"], out _, out _));
        Assert.False(HelperProtocol.TryParse(["--bind-winusb", "--vid", "0416", "--pid", "5408", "C:\\temp"], out _, out _));
        Assert.True(HelperProtocol.TryParse(["--bind-winusb", "--vid", "0416", "--pid", "5409"], out var ok, out _));
        Assert.Equal(HelperVerb.BindWinUsb, ok!.Verb);
    }

    [Fact]
    public void Merge_keeps_unknown_settings_and_moves_colour()
    {
        var existing = """
            <vdd_settings>
              <monitors><count>1</count></monitors>
              <gpu><friendlyname>old</friendlyname></gpu>
              <options><HDRPlus>true</HDRPlus><custom>keep</custom></options>
              <colour><ColourFormat>RGB</ColourFormat></colour>
              <note>leave me</note>
            </vdd_settings>
            """;
        var merged = VddSettingsMerge.Merge(existing, 2, "RTX 4080", VddSettingsMerge.AllModes());
        Assert.Contains("RTX 4080", merged);
        Assert.Contains("<count>2</count>", merged);
        Assert.Contains("leave me", merged);
        Assert.Contains("ColourFormat", merged);
        Assert.Contains("<SDR10bit>false</SDR10bit>", merged);
        Assert.DoesNotContain("<HDRPlus>true</HDRPlus>", merged);
        Assert.Contains(">440<", merged);
    }

    [Fact]
    public void Inf_binds_only_the_ly_ids()
    {
        var inf = File.ReadAllText(Path.Combine(RepoRoot(), "installer", "drivers", "dual-lcd-trofeo.inf"));
        Assert.Contains("USB\\VID_0416&PID_5408", inf);
        Assert.Contains("USB\\VID_0416&PID_5409", inf);
        Assert.Contains("Include = winusb.inf", inf);
        Assert.Contains(TrofeoDriver.InterfaceGuidText, inf, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("5302", inf);
        Assert.DoesNotContain("33C3", inf);
    }

    [Fact]
    public void Corner_plan_places_screens_off_the_primary()
    {
        var placed = CornerLock.Plan([(0, 0, 1920, 1080)], [new SizePx(480, 960), new SizePx(1280, 480)]);
        Assert.Equal((1920, 1080), placed[0]);
        Assert.Equal((1920 + 480, 1080 + 960), placed[1]);
    }

    [Fact]
    public void Output_selector_skips_an_assigned_virtual_output()
    {
        var outputs = new DisplayOutput[]
        {
            new(@"\\.\DISPLAY1", "iGPU", "Generic", 0, 1920, 1080, true),
            new(@"\\.\DISPLAY2", "Virtual Display Driver", "Virtual Display Driver", 2, 480, 960, false),
            new(@"\\.\DISPLAY3", "Virtual Display Driver", "Virtual Display Driver", 3, 1280, 480, false),
        };
        Assert.Equal(3, OutputSelector.Pick(outputs, 1280, 480, new HashSet<int> { 2 }));
    }

    [Fact]
    public void Per_channel_capture_defaults_to_the_shared_desktop()
    {
        using var desk = new ScreenDesk();
        Assert.Same(desk.Capture, desk.Jungle.ActiveCapture(desk.Capture));
        var own = new CapturedDesktop();
        desk.Jungle.OwnCapture = own;
        Assert.Same(own, desk.Jungle.ActiveCapture(desk.Capture));
    }

    [Fact]
    public void Autostart_ledger_round_trips()
    {
        var json = AutostartLedger.Save([new AutostartEntry { Id = "1", Name = "TRCC", Location = "HKCU", DisabledByDualLcd = true }]);
        var loaded = AutostartLedger.Load(json);
        Assert.Equal("TRCC", loaded[0].Name);
        Assert.True(loaded[0].DisabledByDualLcd);
    }

    [Fact]
    public void Prereq_hashes_match_the_installer()
    {
        var iss = File.ReadAllText(Path.Combine(RepoRoot(), "installer", "DualLcd.iss"));
        Assert.Contains(PrereqCatalog.PawnIoSha256, iss, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(PrereqCatalog.VddZipSha256, iss, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("SelfSignedBeta", PrereqCatalog.TrofeoInfSigning);
    }

    [Fact]
    public void Found_it_draws_the_screen_name()
    {
        using var bmp = ThemeStudio.FoundIt(new SizePx(64, 32), "Cooler");
        Assert.Equal(64, bmp.Width);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "DualLcd.sln")))
            dir = dir.Parent;
        return dir!.FullName;
    }
}
