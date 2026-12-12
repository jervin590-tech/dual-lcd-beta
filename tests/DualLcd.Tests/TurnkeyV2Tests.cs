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
    public async Task Saying_no_to_windows_changes_nothing()
    {
        var rig = Rig();
        using var desk = rig.Desk;
        rig.Helper.Reply = _ => HelperRunResult.UserDeclined();
        var outcome = await rig.Fix.CloseVendorAndReconnectAsync(desk.Trofeo.Slot, new CloseOptions(true, false, false), CancellationToken.None);
        Assert.Equal(FixOutcome.Declined, outcome);
        Assert.Equal(["--close-vendor --family trofeo"], rig.Helper.Calls);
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

    private sealed class FakeSource(int index) : ICaptureSource
    {
        public int OutputIndex => index;
        public void Pump(CapturedDesktop target, CancellationToken cancel) => cancel.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(20));
        public void Dispose()
        {
        }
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

    // ---------- P1: support info and plain language ----------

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
        foreach (var parked in new[] { 0, 3 })
        foreach (var since in new[] { TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1) })
        {
            var facts = new DeskFacts(demo, hidden, phase, hold, driver, parked, 5, since, since.TotalSeconds > 10 ? 5 : 1);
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
