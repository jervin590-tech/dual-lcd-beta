using System.ComponentModel;
using System.Reflection;
using System.Text.RegularExpressions;
using DualLcd.Core;
using DualLcd.Protocols;
using DualLcd.Session;

namespace DualLcd.Tests;

/// <summary>turnkey-v2: the in-app fixes, the installer contract and the plain-language guard.</summary>
public class TurnkeyV2Tests
{
    private static readonly string[] Banned =
    [
        "COM", "port", "VID", "PID", "baud", "DTR", "RTS", "handshake", "WinUSB", "Zadig",
        "pnputil", "PowerShell", "registry", "PawnIO", "DXGI", "simulation", "simulated",
        "backoff", "HRESULT", "UAC",
    ];

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "DualLcd.sln")))
            dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("repo root not found");
    }

    private static string Iss() => File.ReadAllText(Path.Combine(RepoRoot(), "installer", "DualLcd.iss"));

    private static void AssertPlain(string text, string where)
    {
        foreach (var word in Banned)
            Assert.False(Regex.IsMatch(text, $@"\b{Regex.Escape(word)}\b", RegexOptions.IgnoreCase), $"'{word}' in {where}: {text}");
    }

    // ---------- B1: the installer's literal helper arguments parse ----------

    [Fact]
    public void Installer_helper_arguments_parse_exactly_as_written_in_the_iss()
    {
        var match = Regex.Match(Iss(), @"#define HelperSetupArgs '(?<args>[^']+)'");
        Assert.True(match.Success, "HelperSetupArgs define missing");
        const string app = @"C:\Program Files\Dual LCD";
        var line = match.Groups["args"].Value.Replace("{app}", app);
        var args = HelperProtocol.SplitCommandLine(line);
        Assert.True(HelperProtocol.TryParse(args, out var command, out var error), error);
        Assert.Equal(HelperVerb.SetupAll, command!.Verb);
        Assert.Equal(app + @"\helper-setup.log", command.LogPath);
        Assert.True(HelperLogPath.IsUnder(command.LogPath!, [app]));
        Assert.Contains("Exec(ExpandConstant('{app}\\DualLcd.Helper.exe'), ExpandConstant('{#HelperSetupArgs}')", Iss());
    }

    [Fact]
    public void The_old_inno_log_constant_form_is_rejected()
    {
        // {log} expanded to a quoted Inno log path with spaces used to break TryParse. A path that is
        // not a .log/.txt under a rooted folder must never be accepted.
        Assert.False(HelperProtocol.TryParse(["--setup-all", "--log", "relative.log"], out _, out _));
        Assert.False(HelperProtocol.TryParse(["--setup-all", "--log", @"C:\Windows\System32\evil.exe"], out _, out _));
        Assert.True(HelperProtocol.TryParse(HelperProtocol.SplitCommandLine(@"--setup-all --pipe-none --log ""C:\Users\A B\AppData\Local\Temp\Setup Log 2026.txt"""), out var ok, out var error), error);
        Assert.EndsWith("Setup Log 2026.txt", ok!.LogPath);
    }

    [Fact]
    public void Every_uninstall_and_code_helper_call_in_the_iss_parses()
    {
        var iss = Iss();
        var parameters = Regex.Matches(iss, @"DualLcd\.Helper\.exe""; Parameters: ""(?<p>[^""]+)""").Select(m => m.Groups["p"].Value).ToList();
        parameters.AddRange(Regex.Matches(iss, @"DualLcd\.Helper\.exe'\), '(?<p>[^']+)'").Select(m => m.Groups["p"].Value));
        Assert.True(parameters.Count >= 6, string.Join(" | ", parameters));
        foreach (var p in parameters)
            Assert.True(HelperProtocol.TryParse(HelperProtocol.SplitCommandLine(p), out _, out var error), p + ": " + error);
        Assert.Contains("--unbind-winusb --vid 0416 --pid 5409", iss);
        Assert.Contains("--restore-vendor-autostart", iss);
    }

    [Fact]
    public void Helper_has_one_real_verb_for_every_flag()
    {
        var helper = Assembly.Load("DualLcd.Helper");
        var registry = helper.GetType("DualLcd.Helper.Verbs.VerbRegistry", throwOnError: true)!;
        var problems = (IReadOnlyList<string>)registry.GetMethod("Problems")!.Invoke(null, null)!;
        Assert.Empty(problems);
        var map = (System.Collections.IDictionary)registry.GetMethod("Create")!.Invoke(null, null)!;
        Assert.Equal(Enum.GetValues<HelperVerb>().Length, map.Count);
        var root = Path.Combine(RepoRoot(), "src", "DualLcd.Helper");
        var source = string.Join("\n", Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.DoesNotContain("NotImplementedException", source);
        Assert.DoesNotContain("Done(\"Succeeded\"))", source);
        Assert.Contains("if (!IsAdministrator())", source);
        Assert.Equal(64, HelperProtocol.ExitBadArgs);
    }

    [Fact]
    public void Helper_and_core_reject_unsupported_driver_targets()
    {
        Assert.False(HelperProtocol.TryParse(["--bind-winusb", "--vid", "0416", "--pid", "5302"], out _, out _));
        Assert.False(HelperProtocol.TryParse(["--bind-winusb", "--vid", "33C3", "--pid", "7814"], out _, out _));
        Assert.True(HelperProtocol.TryParse(["--bind-winusb", "--vid", "0416", "--pid", "5408"], out _, out _));
        Assert.True(TrofeoDriverGate.Eligible(ScreenFamily.Trofeo, new UsbId(0x0416, 0x5409)));
        Assert.False(TrofeoDriverGate.Eligible(ScreenFamily.Trofeo, new UsbId(0x0416, 0x5302)));
        Assert.False(TrofeoDriverGate.Eligible(ScreenFamily.JungleLeopard, new UsbId(0x0416, 0x5408)));
    }

    [Fact]
    public void No_assembly_or_process_name_contains_the_forbidden_word()
    {
        foreach (var project in Directory.GetFiles(Path.Combine(RepoRoot(), "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(project);
            foreach (Match m in Regex.Matches(text, "<AssemblyName>(?<n>[^<]+)</AssemblyName>"))
                Assert.DoesNotContain("USBLCD", m.Groups["n"].Value, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("USBLCD", Path.GetFileName(project), StringComparison.OrdinalIgnoreCase);
        }
        Assert.DoesNotContain("USBLCD.exe", Iss(), StringComparison.OrdinalIgnoreCase);
    }

    // ---------- B8 / installer P1 ----------

    [Fact]
    public void Three_hash_sources_agree_and_urls_name_the_real_files()
    {
        var fetch = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "fetch-prereqs.ps1"));
        var iss = Iss();
        Assert.Contains(PrereqCatalog.PawnIoSha256, fetch, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(PrereqCatalog.VddZipSha256, fetch, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"#define PawnIoSha \"{PrereqCatalog.PawnIoSha256.ToUpperInvariant()}\"", iss);
        Assert.Contains($"#define VddZipSha \"{PrereqCatalog.VddZipSha256.ToUpperInvariant()}\"", iss);
        var urls = Regex.Matches(fetch, @"Url = '(?<u>[^']+)'").Select(m => m.Groups["u"].Value).ToArray();
        Assert.Equal(2, urls.Length);
        Assert.EndsWith("/2.2.0/PawnIO_setup.exe", urls[0]);
        Assert.EndsWith("/26.12.3/VirtualDisplayDriver-x64.Driver.Only.zip", urls[1]);
        Assert.All(urls, u => Assert.StartsWith("https://github.com/", u));
        Assert.Contains(".part", fetch);
    }

    [Fact]
    public void Installer_fails_on_missing_payloads_and_ships_the_signed_catalog()
    {
        var iss = Iss();
        Assert.DoesNotContain("#ifexist", iss, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(4, Regex.Matches(iss, @"#error ").Count);
        Assert.Contains(@"Source: ""drivers\dual-lcd-trofeo.cat""", iss);
        Assert.Contains(@"Source: ""prereqs\PawnIO_setup.exe""", iss);
        Assert.Contains(@"Source: ""prereqs\vdd-driver-x64.zip""", iss);
        Assert.DoesNotContain(@"drivers\*", iss);
        Assert.Contains("if not UninstallSilent then", iss);
        Assert.Contains("ExecAsOriginalUser(", iss);
        Assert.Contains("function NeedRestart(): Boolean;", iss);
        Assert.DoesNotContain("procedure LogHashes", iss);
        Assert.DoesNotContain("function ShouldRemovePawnIo", iss);
    }

    [Fact]
    public void Workflow_builds_installer_and_publishes_a_release()
    {
        var wf = File.ReadAllText(Path.Combine(RepoRoot(), ".github", "workflows", "build-windows-installer.yml"));
        Assert.Contains("workflow_dispatch", wf);
        Assert.Contains("contents: write", wf);
        Assert.Contains("gh release create", wf);
        Assert.Contains("DualLcd-Setup.exe DualLcd-win-x64-portable.zip SHA256SUMS.txt", wf);
        Assert.Contains("sign-trofeo-driver.ps1", wf);
        Assert.Contains("-p:DualLcdWindows=true", wf);
        Assert.Contains("build-installer.ps1 -RequireIscc", wf);
        var build = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "build-installer.ps1"));
        Assert.Contains("DualLcd.Helper.exe.sha256".Replace("DualLcd.Helper.exe", "$helper"), build.Replace("\"$helper.sha256\"", "$helper.sha256"));
        Assert.True(File.Exists(Path.Combine(RepoRoot(), "scripts", "sign-trofeo-driver.ps1")));
    }

    [Fact]
    public void Serial_scan_never_falls_back_to_wmi_on_an_empty_list()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "DualLcd.Platform", "Windows", "SerialPortInventory.cs"));
        Assert.DoesNotContain("if (found.Count > 0)", source);
        Assert.Contains("return ScanSetupDi();", source);
        Assert.Contains("WmiEvery", source);
    }

    // ---------- B2 / B3: Close & Connect ----------

    private sealed class FakeClock : IFixClock
    {
        public DateTimeOffset Now { get; private set; } = DateTimeOffset.UnixEpoch.AddDays(1);
        public Action? OnDelay { get; set; }
        public Task Delay(TimeSpan delay, CancellationToken cancel)
        {
            Now += delay;
            OnDelay?.Invoke();
            return Task.CompletedTask;
        }
    }

    private sealed class FakeHelper : IHelperRunner
    {
        public List<string> Calls { get; } = [];
        public Func<IReadOnlyList<string>, HelperRunResult> Reply { get; set; } = _ => HelperRunResult.FromLines(0, [HelperProtocol.Done("Done")]);
        public Action<IReadOnlyList<string>>? OnRun { get; set; }
        public Task<HelperRunResult> RunAsync(IReadOnlyList<string> args, IProgress<string>? progress, CancellationToken cancel)
        {
            Calls.Add(string.Join(' ', args));
            OnRun?.Invoke(args);
            return Task.FromResult(Reply(args));
        }
    }

    private sealed class FakeVendor : IVendorWindows
    {
        public List<string> Alive { get; } = [];
        public bool Denied { get; set; }
        public bool ClosesOnRequest { get; set; }
        public int Posts { get; private set; }
        public IReadOnlyList<string> Running(ScreenFamily family) => Alive.ToArray();
        public VendorCloseAttempt PostClose(IReadOnlyList<string> processNames)
        {
            Posts++;
            if (Denied)
                return new VendorCloseAttempt(1, 0, true);
            if (ClosesOnRequest)
                Alive.Clear();
            return new VendorCloseAttempt(1, 1, false);
        }
    }

    private sealed class FakeDisplay : IVirtualDisplayHost
    {
        public int Outputs { get; set; }
        public List<IReadOnlyList<SizePx>> Arranged { get; } = [];
        public bool DriverResponds() => Outputs > 0;
        public Task<int> WaitForVirtualOutputsAsync(int count, TimeSpan timeout, CancellationToken cancel) => Task.FromResult(Outputs);
        public bool Arrange(IReadOnlyList<SizePx> sizes)
        {
            Arranged.Add(sizes);
            return true;
        }
    }

    private static (ScreenDesk Desk, FakeHelper Helper, FakeVendor Vendor, FakeDisplay Display, FakeClock Clock, TurnkeyFixServices Fix) Rig()
    {
        var desk = ScreenDesk.Live();
        var helper = new FakeHelper();
        var vendor = new FakeVendor();
        var display = new FakeDisplay();
        var clock = new FakeClock();
        return (desk, helper, vendor, display, clock, new TurnkeyFixServices(desk, helper, vendor, display, clock));
    }

    private static void StreamOnFirstDelay(FakeClock clock, ScreenChannel channel)
    {
        clock.OnDelay = () =>
        {
            if (channel.Link.Phase != PanelPhase.Streaming)
            {
                channel.Link.BeginOpen(clock.Now);
                channel.Link.BeginHandshake();
                channel.Link.BeginStreaming("test");
            }
        };
    }

    [Fact]
    public async Task Close_and_connect_first_click_posts_close_then_reconnects()
    {
        var rig = Rig();
        using var desk = rig.Desk;
        rig.Vendor.Alive.Add(VendorLock.JungleProcesses[0]);
        rig.Vendor.ClosesOnRequest = true;
        StreamOnFirstDelay(rig.Clock, desk.Jungle);
        var outcome = await rig.Fix.CloseVendorAndReconnectAsync(desk.Jungle.Slot, new CloseOptions(false, false, false), CancellationToken.None);
        Assert.Equal(FixOutcome.Succeeded, outcome);
        Assert.Equal(1, rig.Vendor.Posts);
        Assert.Empty(rig.Helper.Calls);
    }

    [Fact]
    public async Task Close_and_connect_reports_uipi_as_needing_permission()
    {
        var rig = Rig();
        using var desk = rig.Desk;
        rig.Vendor.Alive.Add(VendorLock.JungleProcesses[0]);
        rig.Vendor.Denied = true;
        var outcome = await rig.Fix.CloseVendorAndReconnectAsync(desk.Jungle.Slot, new CloseOptions(false, false, false), CancellationToken.None);
        Assert.Equal(FixOutcome.NeedsElevation, outcome);
        var card = new FixCardMachine(FixKind.CloseVendor);
        card.Apply(outcome, rig.Clock.Now);
        Assert.True(card.NeedsConsent);
        Assert.Equal(FixCardTexts.ClosePermission, card.Text);
    }

    [Fact]
    public async Task Close_and_connect_asks_before_forcing_after_three_seconds()
    {
        var rig = Rig();
        using var desk = rig.Desk;
        rig.Vendor.Alive.Add(VendorLock.JungleProcesses[0]);
        var start = rig.Clock.Now;
        var outcome = await rig.Fix.CloseVendorAndReconnectAsync(desk.Jungle.Slot, new CloseOptions(false, false, false), CancellationToken.None);
        Assert.Equal(FixOutcome.NeedsForceConsent, outcome);
        Assert.True(rig.Clock.Now - start >= TimeSpan.FromSeconds(3));
        Assert.Empty(rig.Helper.Calls);
    }

    [Fact]
    public async Task Second_click_runs_the_helper_close_and_optional_autostart()
    {
        var rig = Rig();
        using var desk = rig.Desk;
        rig.Vendor.Alive.Add(VendorLock.JungleProcesses[0]);
        StreamOnFirstDelay(rig.Clock, desk.Jungle);
        var outcome = await rig.Fix.CloseVendorAndReconnectAsync(desk.Jungle.Slot, new CloseOptions(true, true, false), CancellationToken.None);
        Assert.Equal(FixOutcome.Succeeded, outcome);
        Assert.Equal(["--close-vendor --family jungle", "--disable-vendor-autostart --family jungle"], rig.Helper.Calls);
        foreach (var call in rig.Helper.Calls)
            Assert.True(HelperProtocol.TryParse(HelperProtocol.SplitCommandLine(call), out _, out var error), error);
    }

    [Fact]
    public async Task Saying_no_to_windows_changes_nothing()
    {
        var rig = Rig();
        using var desk = rig.Desk;
        rig.Helper.Reply = _ => HelperRunResult.UserDeclined();
        var outcome = await rig.Fix.CloseVendorAndReconnectAsync(desk.Trofeo.Slot, new CloseOptions(true, false, false), CancellationToken.None);
        Assert.Equal(FixOutcome.Declined, outcome);
        Assert.Equal(["--close-vendor --family trofeo"], rig.Helper.Calls);
    }

    [Fact]
    public async Task Without_a_helper_a_fix_fails_and_never_pretends()
    {
        using var desk = ScreenDesk.Live();
        var fix = new TurnkeyFixServices(desk, new UnavailableHelperRunner(), new NoVendorWindows(), new NoVirtualDisplayHost(), new FakeClock());
        desk.Trofeo.UserUsb = new UsbId(0x0416, 0x5408);
        Assert.Equal(FixOutcome.Failed, await fix.InstallScreenDriverAsync(desk.Trofeo.Slot, CancellationToken.None));
        Assert.Equal(FixOutcome.Failed, await fix.SetupVirtualDisplayAsync(desk.Jungle.Slot, CancellationToken.None));
        Assert.Equal(FixOutcome.Failed, await fix.CloseVendorAndReconnectAsync(desk.Jungle.Slot, new CloseOptions(true, false, false), CancellationToken.None));
    }

    // ---------- B6: Trofeo Set Up Screen ----------

    [Fact]
    public async Task Set_up_screen_only_binds_the_ly_trofeo_ids()
    {
        var rig = Rig();
        using var desk = rig.Desk;
        desk.Trofeo.UserUsb = new UsbId(0x0416, 0x5302);
        Assert.Equal(FixOutcome.Failed, await rig.Fix.InstallScreenDriverAsync(desk.Trofeo.Slot, CancellationToken.None));
        Assert.Empty(rig.Helper.Calls);
        desk.Trofeo.UserUsb = new UsbId(0x0416, 0x5409);
        desk.SetDriverNeeded(desk.Trofeo, true);
        StreamOnFirstDelay(rig.Clock, desk.Trofeo);
        Assert.Equal(FixOutcome.Succeeded, await rig.Fix.InstallScreenDriverAsync(desk.Trofeo.Slot, CancellationToken.None));
        Assert.Equal(["--bind-winusb --vid 0416 --pid 5409"], rig.Helper.Calls);
        Assert.False(desk.Trofeo.NeedsDriver);
    }

    // ---------- B7: virtual display ----------

    [Fact]
    public async Task Virtual_display_is_one_helper_call_then_placed_and_switched_on()
    {
        var rig = Rig();
        using var desk = rig.Desk;
        desk.Jungle.Mode = ScreenMode.VirtualMonitor;
        desk.Trofeo.Mode = ScreenMode.VirtualMonitor;
        rig.Display.Outputs = 2;
        var outcome = await rig.Fix.SetupVirtualDisplayAsync(desk.Jungle.Slot, CancellationToken.None);
        Assert.Equal(FixOutcome.Succeeded, outcome);
        Assert.Single(rig.Helper.Calls);
        Assert.StartsWith("--setup-virtual-display --count 2", rig.Helper.Calls[0]);
        Assert.Single(rig.Display.Arranged);
        Assert.Equal(2, rig.Display.Arranged[0].Count);
        Assert.True(HelperProtocol.TryParse(HelperProtocol.SplitCommandLine(rig.Helper.Calls[0]), out var command, out var error), error);
        Assert.Equal(2, command!.DisplayCount);
    }

    [Fact]
    public async Task Virtual_display_fails_when_windows_shows_too_few_screens()
    {
        var rig = Rig();
        using var desk = rig.Desk;
        desk.Jungle.Mode = ScreenMode.VirtualMonitor;
        desk.Trofeo.Mode = ScreenMode.VirtualMonitor;
        rig.Display.Outputs = 1;
        Assert.Equal(FixOutcome.Failed, await rig.Fix.SetupVirtualDisplayAsync(desk.Jungle.Slot, CancellationToken.None));
        Assert.Empty(rig.Display.Arranged);
    }

    private sealed class FakeSource(int index) : ICaptureSource
    {
        public int OutputIndex => index;
        public void Pump(CapturedDesktop target, CancellationToken cancel) => cancel.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(20));
        public void Dispose()
        {
        }
    }

    [Fact]
    public void Each_virtual_screen_gets_its_own_output()
    {
        using var desk = ScreenDesk.Live();
        desk.Jungle.Mode = ScreenMode.VirtualMonitor;
        desk.Trofeo.Mode = ScreenMode.VirtualMonitor;
        var capture = new PerChannelCapture(desk, (w, h, exclude) => new FakeSource(new[] { 2, 3 }.First(i => !exclude.Contains(i))), TimeSpan.FromMilliseconds(10));
        capture.Sync();
        var until = DateTime.UtcNow.AddSeconds(5);
        while (capture.Claimed.Count < 2 && DateTime.UtcNow < until)
            Thread.Sleep(10);
        var claimed = capture.Claimed;
        capture.StopAll();
        Assert.Equal(2, claimed.Count);
        Assert.Equal(2, claimed.Values.Distinct().Count());
    }

    [Fact]
    public void Edge_plan_touches_the_desktop_and_matches_checks_positions()
    {
        var physical = new[] { (0, 0, 1920, 1080) };
        var sizes = new[] { new SizePx(480, 960), new SizePx(1280, 480) };
        var edge = CornerLock.EdgePlan(physical, sizes);
        Assert.Equal(2, edge.Count);
        Assert.True(CornerLock.Matches(edge, edge));
        Assert.False(CornerLock.Matches(edge, [(0, 0), (0, 0)]));
    }

    [Fact]
    public void Wallpaper_checklist_needs_a_moving_picture()
    {
        var list = new WallpaperChecklist();
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        list.Update(true, true, 1, now);
        Assert.Equal(2, list.Done);
        list.Update(true, true, 2, now.AddSeconds(1));
        Assert.Equal(3, list.Done);
        list.Update(true, true, 2, now.AddSeconds(10));
        Assert.False(list.FrameChanged);
        Assert.Equal("steam://rungameid/431960", SteamLibrary.WallpaperEngineUri);
    }

    // ---------- B4: reactive cards ----------

    [Fact]
    public void Cards_raise_property_changed_when_the_screen_state_changes()
    {
        using var desk = ScreenDesk.Live();
        var surface = new DeskSurface();
        var now = DateTimeOffset.UtcNow;
        surface.Refresh(desk, desk.Jungle, now);
        var raised = new List<string>();
        surface.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? "");
        surface.Refresh(desk, desk.Jungle, now);
        Assert.Empty(raised);
        desk.Jungle.Link.Held("vendor", HeldReason.Vendor, now);
        surface.Refresh(desk, desk.Jungle, now);
        Assert.Contains(nameof(DeskSurface.JungleCardTitle), raised);
        Assert.Contains(nameof(DeskSurface.PrimaryAction), raised);
        Assert.Equal("Close & Connect", surface.PrimaryAction);
        Assert.Equal(CardKind.BusyOtherApp, surface.SelectedKind);
    }

    [Fact]
    public void Fix_card_state_raises_for_every_phase_change()
    {
        var card = new FixCardState(FixKind.CloseVendor);
        var raised = new HashSet<string>();
        ((INotifyPropertyChanged)card).PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? "");
        var now = DateTimeOffset.UnixEpoch;
        card.Show("jungle");
        card.Begin(now);
        Assert.True(card.Busy);
        card.Report(string.Format(System.Globalization.CultureInfo.InvariantCulture, FixCardTexts.ConnectingIn, 7), now);
        Assert.Equal("Connecting in 7 s…", card.Text);
        card.Finish(FixOutcome.NeedsForceConsent, now);
        Assert.Equal(FixCardTexts.CloseForceButton, card.PrimaryLabel);
        Assert.Contains(nameof(FixCardState.Text), raised);
        Assert.Contains(nameof(FixCardState.Visible), raised);
        Assert.Contains(nameof(FixCardState.PrimaryLabel), raised);
        card.Begin(now);
        card.Finish(FixOutcome.Succeeded, now);
        card.Tick(now.AddSeconds(3), TimeSpan.FromSeconds(60));
        Assert.False(card.Visible);
    }

    // ---------- B5: Find My Screen ----------

    private sealed class NoWaitPacer : IPacer
    {
        public IReadOnlyList<TimeSpan> Waits => [];
        public void Wait(TimeSpan delay)
        {
        }
    }

    private sealed class ProbePort(ScriptedLink link) : IProbePort
    {
        public void Write(ReadOnlySpan<byte> data) => link.Write(data);
        public int Read(Span<byte> buffer) => link.Read(buffer);
        public void DiscardInput() => link.DiscardInput();
        public void Dispose()
        {
        }
    }

    private sealed class FakeInventory(IReadOnlyList<FinderDevice> devices, int answersAtStep) : IScreenInventory
    {
        public List<SerialStep> Opened { get; } = [];
        public IReadOnlyList<FinderDevice> Enumerate() => devices;
        public IProbePort OpenProbe(string port, SerialStep step)
        {
            Opened.Add(step);
            var link = new ScriptedLink();
            bool answer = Opened.Count - 1 == answersAtStep;
            link.OnWrite = data => answer && data.Length > 4 && data[4] == HongtaiCodec.CmdInfo
                ? HongtaiCodec.Frame(HongtaiCodec.CmdInfo, System.Text.Encoding.UTF8.GetBytes("""{"model":"PF360","width":480,"height":960,"version":"1.0"}"""))
                : null;
            return new ProbePort(link);
        }
    }

    [Fact]
    public void Unlisted_cooler_screen_shows_up_as_a_candidate()
    {
        using var desk = ScreenDesk.Live();
        var found = DeviceScan.Build([("COM7", 0x33C3, 0x7814)], [], []);
        var now = DateTimeOffset.UtcNow;
        desk.Poll(now, found, []);
        Assert.True(desk.HasJungleCandidate);
        var flow = new ScreenFinderFlow(desk, new FakeInventory([], -1), new NoWaitPacer(), TimeSpan.FromMilliseconds(30));
        var entries = flow.Scan();
        var entry = Assert.Single(entries);
        Assert.True(entry.CanTest);
        Assert.Equal(CardKind.CandidateFound, DeskSurface.Present(desk, desk.Jungle, now.AddMinutes(1)).Kind);
    }

    [Fact]
    public void Find_my_screen_walks_the_ladder_then_connects_and_saves_33C3_7814()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dual-lcd-finder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var desk = ScreenDesk.Live();
            desk.ProfileDirectory = dir;
            var inventory = new FakeInventory([new FinderDevice(0x33C3, 0x7814, "COM7", "usbser", 0, @"USB\VID_33C3&PID_7814\ABC123", null)], answersAtStep: 1);
            var flow = new ScreenFinderFlow(desk, inventory, new NoWaitPacer(), TimeSpan.FromMilliseconds(60));
            var entry = Assert.Single(flow.Scan());
            Assert.DoesNotContain("ABC123", entry.Technical);
            var probe = flow.Probe(entry, CancellationToken.None);
            Assert.True(probe.Found);
            Assert.Equal(SerialLadder.Steps.Take(2), probe.Tried);
            Assert.Equal(115200, probe.Step!.Baud);
            flow.TryConnect(entry, probe, DateTimeOffset.UtcNow);
            Assert.Equal(new UsbId(0x33C3, 0x7814), desk.Jungle.EffectiveUsb);
            Assert.Equal(IdentifyStyle.FoundIt, desk.Jungle.IdentifyStyle);
            flow.Save(entry, probe);
            using var again = ScreenDesk.Live();
            again.LoadProfiles(dir);
            Assert.Equal(new UsbId(0x33C3, 0x7814), again.Jungle.EffectiveUsb);
            Assert.Equal(probe.Step.Profile, again.Jungle.SerialProfile);
            Assert.Equal(probe.Step, SerialLadder.Parse(again.Jungle.SerialProfile));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Ladder_order_and_legacy_profiles()
    {
        Assert.Equal([new SerialStep(2_000_000, true, false), new SerialStep(115_200, true, true), new SerialStep(2_000_000, true, true)], SerialLadder.Steps);
        Assert.Equal(2_000_000, SerialLadder.Parse("2000000").Baud);
        Assert.Equal(new SerialStep(115_200, true, true), SerialLadder.Parse("115200:1:1"));
    }

    // ---------- B9: autosave ----------

    [Fact]
    public void Autosave_says_saved_only_after_a_real_write()
    {
        var writes = 0;
        var clock = DateTimeOffset.UnixEpoch;
        var save = new AutosaveScheduler(() => clock, () => writes++);
        save.Prime("disk");
        save.Mark("disk", clock);
        save.Tick(clock.AddSeconds(5));
        Assert.Equal(0, writes);
        Assert.Equal("", save.Status);
        save.Mark("changed", clock);
        Assert.Equal("", save.Status);
        save.Tick(clock.AddMilliseconds(999));
        Assert.Equal("", save.Status);
        save.Tick(clock.AddMilliseconds(1000));
        Assert.Equal(1, writes);
        Assert.Equal("Saved ✓", save.Status);
        var failing = new AutosaveScheduler(() => clock, () => throw new IOException("disk full"));
        failing.Mark("x", clock);
        failing.Flush();
        Assert.Equal(FixCardTexts.NotSaved, failing.Status);
    }

    [Fact]
    public void Profile_snapshot_changes_with_a_setting()
    {
        using var desk = ScreenDesk.Live();
        var before = desk.ProfileSnapshot();
        desk.Jungle.Brightness = desk.Jungle.Brightness == 50 ? 60 : 50;
        Assert.NotEqual(before, desk.ProfileSnapshot());
    }

    // ---------- P1: support info and plain language ----------

    [Fact]
    public void Support_info_hides_user_pc_and_serials()
    {
        var text = @"User ada on ADA-DESKTOP, C:\Users\ada\AppData\Local\DualLcd, device USB\VID_33C3&PID_7814\5&2F3A9C&0&3 serial: 1234567890AB";
        var clean = SupportSanitizer.Clean(text, "ada", "ADA-DESKTOP", @"C:\Users\ada");
        Assert.DoesNotContain("ada", clean.Replace("%USERNAME%", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("ADA-DESKTOP", clean);
        Assert.DoesNotContain("5&2F3A9C&0&3", clean);
        Assert.DoesNotContain("1234567890AB", clean);
        Assert.Contains("%USERPROFILE%", clean);
        using var desk = ScreenDesk.Live();
        var bundle = SupportBundle.Build(desk, DateTimeOffset.UnixEpoch, Environment.UserName, Environment.MachineName, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (Environment.UserName.Length > 3)
            Assert.DoesNotContain(Environment.UserName, bundle, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Every_card_state_and_every_main_surface_string_is_plain()
    {
        var kinds = new HashSet<CardKind>();
        foreach (var family in Enum.GetValues<ScreenFamily>())
        foreach (var phase in Enum.GetValues<PanelPhase>())
        foreach (var hold in Enum.GetValues<HeldReason>())
        foreach (var demo in new[] { false, true })
        foreach (var hidden in new[] { false, true })
        foreach (var driver in new[] { false, true })
        foreach (var candidate in new[] { false, true })
        foreach (var parked in new[] { 0, 3 })
        foreach (var since in new[] { TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1) })
        {
            var facts = new DeskFacts(demo, hidden, phase, hold, driver, candidate, parked, 5, since, since.TotalSeconds > 10 ? 5 : 1);
            foreach (var theme in new[] { "Obsidian", "Crimson", "Graphite", "My Photo or GIF" })
            {
                var card = ScreenCardPresenter.Present(family, theme, facts);
                kinds.Add(card.Kind);
                AssertPlain(card.Title + " " + card.Body + " " + card.Primary, $"{family}/{phase}/{hold}");
            }
        }
        Assert.True(kinds.Count >= 13, "only " + kinds.Count + " card states reached");
        foreach (var text in FixCardTexts.All())
            AssertPlain(text, "FixCardTexts");
        foreach (var kind in Enum.GetValues<FixKind>())
        {
            var state = new FixCardState(kind);
            AssertPlain(state.PrimaryLabel + " " + state.Text, kind.ToString());
            foreach (var outcome in Enum.GetValues<FixOutcome>())
            {
                var machine = new FixCardMachine(kind);
                machine.Apply(outcome, DateTimeOffset.UnixEpoch);
                AssertPlain(machine.Text, $"{kind}/{outcome}");
            }
        }
        var xaml = File.ReadAllText(Path.Combine(RepoRoot(), "src", "DualLcd.App", "MainWindow.axaml"));
        xaml = Regex.Replace(xaml, @"https?://\S+", " ");
        AssertPlain(xaml, "MainWindow.axaml");
    }

    [Fact]
    public void Main_window_handlers_are_wired_not_stubbed()
    {
        var code = File.ReadAllText(Path.Combine(RepoRoot(), "src", "DualLcd.App", "MainWindow.axaml.cs"));
        Assert.DoesNotContain("Find My Screen is ready", code);
        Assert.DoesNotContain("SetDriverNeeded(_model.Selected, true)", code);
        Assert.DoesNotContain("Set Up Virtual Display before Wallpaper Engine", code);
        Assert.DoesNotContain("OnAdvanced(object? sender, RoutedEventArgs e) => _model.Save()", code);
        Assert.Contains("_model.OpenFinder()", code);
        Assert.Contains("_model.RunFixCard(card)", code);
        Assert.Contains("_model.OpenWallpaper()", code);
        Assert.Contains("AddWndProcHookCallback", code);
        var xaml = File.ReadAllText(Path.Combine(RepoRoot(), "src", "DualLcd.App", "MainWindow.axaml"));
        Assert.Contains("<local:AdvancedPane/>", xaml);
        Assert.Contains("IsChecked=\"{Binding VirtualMode}\"", xaml);
        var pane = File.ReadAllText(Path.Combine(RepoRoot(), "src", "DualLcd.App", "AdvancedPane.axaml"));
        foreach (var tool in new[] { "OnRetry", "OnRelease", "OnIgnore", "TrofeoModelIndex", "Trofeo113Index", "Copy Support Info" })
            Assert.Contains(tool, pane);
    }

    [Fact]
    public void Helper_progress_lines_parse_into_a_result()
    {
        var result = HelperRunResult.FromLines(HelperProtocol.ExitReboot, [HelperProtocol.Step("BindWinUsb", 1, 1), HelperProtocol.Done("Done"), "not json"]);
        Assert.True(result.Ok);
        Assert.True(result.Reboot);
        var failed = HelperRunResult.FromLines(1, [HelperProtocol.Failed("x", "y")]);
        Assert.False(failed.Ok);
        Assert.Equal("Failed", failed.Outcome);
        Assert.True(HelperRunResult.UserDeclined().Declined);
        Assert.True(HelperProtocol.IsPipeName(HelperProtocol.PipePrefix + Guid.NewGuid().ToString("N")));
        Assert.False(HelperProtocol.IsPipeName("evil"));
    }
}
