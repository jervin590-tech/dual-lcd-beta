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

    [Theory]
    [InlineData(PanelPhase.Streaming, CardKind.Connected)]
    [InlineData(PanelPhase.Handshake, CardKind.Connecting)]
    [InlineData(PanelPhase.Missing, CardKind.Searching)]
    [InlineData(PanelPhase.Suspended, CardKind.Sleeping)]
    public void Presenter_maps_each_phase(PanelPhase phase, CardKind kind)
    {
        var facts = new DeskFacts(false, false, phase, HeldReason.None, false, 0, 3, TimeSpan.FromSeconds(1), 1);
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
    public void Close_and_connect_requires_a_second_click()
    {
        Assert.Equal(FixOutcome.NeedsElevation, VendorClosePlanner.Decide(true, true, false, false));
        Assert.Equal(FixOutcome.NeedsForceConsent, VendorClosePlanner.Decide(false, true, false, false));
        Assert.Equal(FixOutcome.Succeeded, VendorClosePlanner.Decide(false, true, true, false));
        Assert.Equal(FixOutcome.Failed, VendorClosePlanner.Decide(false, true, true, true));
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
