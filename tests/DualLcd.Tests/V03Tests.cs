using System.Text.RegularExpressions;
using DualLcd.Core;
using DualLcd.Rendering;
using DualLcd.Session;
using SkiaSharp;

namespace DualLcd.Tests;

public class V03UninstallerTests
{
    private static string Iss() => File.ReadAllText(Path.Combine(V03Paths.Root(), "installer", "DualLcd.iss"));

    /// <summary>Every [Code] procedure or function, by name, with its body.</summary>
    private static Dictionary<string, string> Routines(string iss)
    {
        var code = string.Join("\n", Regex.Split(iss, @"(?m)^\[").Where(s => s.StartsWith("Code]", StringComparison.Ordinal)));
        var heads = Regex.Matches(code, @"(?mi)^\s*(procedure|function)\s+(\w+)");
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < heads.Count; i++)
        {
            int start = heads[i].Index;
            int end = i + 1 < heads.Count ? heads[i + 1].Index : code.Length;
            map[heads[i].Groups[2].Value] = code[start..end];
        }
        return map;
    }

    [Fact]
    public void Uninstall_code_never_calls_ExecAsOriginalUser()
    {
        var routines = Routines(Iss());
        Assert.Contains("CurUninstallStepChanged", routines.Keys);
        Assert.Contains("InitializeUninstall", routines.Keys);
        var reach = new HashSet<string>(routines.Keys.Where(k => k.Contains("Uninstall", StringComparison.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var name in reach.ToArray())
                foreach (var other in routines.Keys)
                    if (!reach.Contains(other) && Regex.IsMatch(routines[name], $@"\b{other}\b") && reach.Add(other))
                        grew = true;
        }
        foreach (var name in reach)
            Assert.DoesNotContain("ExecAsOriginalUser", routines[name], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Uninstaller_stops_the_app_cleans_the_run_key_and_the_folder()
    {
        var iss = Iss();
        Assert.Contains("#define MyAppVersion \"0.3.0\"", iss);
        Assert.Contains(@"{sys}\taskkill.exe", iss);
        Assert.Contains("/IM {#MyAppExe} /T /F", iss);
        Assert.Matches(@"RegDeleteValue\(HKCU, 'Software\\Microsoft\\Windows\\CurrentVersion\\Run', 'DualLcd'\)", iss);
        Assert.Contains("RegDeleteValue(HKLM", iss);
        var delete = iss[iss.IndexOf("[UninstallDelete]", StringComparison.Ordinal)..];
        Assert.Contains(@"{app}\helper-setup.log", delete);
        Assert.Contains(@"{app}\payloads", delete);
    }
}

public class V03PresetTests
{
    private static readonly SizePx[] Sizes = [new(1920, 440), new(1920, 480), new(1920, 400), new(1280, 480)];

    [Fact]
    public void Six_builtin_presets_ship_with_unique_ids()
    {
        var names = BuiltInPresets.All.Select(p => p.Name).ToArray();
        Assert.Equal(["Full Media + HUD", "Split Media + Telemetry", "Dual-Zone Split", "Telemetry Dashboard", "Minimal Clock + Media", "Performance Strip"], names);
        Assert.Equal(6, BuiltInPresets.All.Select(p => p.Id).Distinct().Count());
        Assert.All(BuiltInPresets.All, p => Assert.True(p.BuiltIn));
        Assert.All(BuiltInPresets.All.SelectMany(p => p.SafeZones), z =>
        {
            var c = z.Rect.Clamped();
            Assert.Equal(c.X, z.Rect.X, 6);
            Assert.Equal(c.Y, z.Rect.Y, 6);
            Assert.Equal(c.W, z.Rect.W, 6);
            Assert.Equal(c.H, z.Rect.H, 6);
        });
    }

    [Fact]
    public void Twenty_plus_metrics_are_bindable()
    {
        Assert.True(MetricText.Choices.Count >= 20);
        var t = SimulatedTelemetry.Sample(DateTimeOffset.UnixEpoch, true, "Ryzen 7 7800X3D", "Radeon RX 9070 XT");
        foreach (var metric in MetricText.Choices)
            Assert.NotNull(MetricText.Value(metric, t, DateTimeOffset.UnixEpoch, "Hi"));
        Assert.Equal("Hi", MetricText.Value(MetricBinding.CustomLabel, t, DateTimeOffset.UnixEpoch, "Hi"));
        Assert.Contains("7800X3D", MetricText.Value(MetricBinding.CpuName, t, DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void Every_preset_renders_at_every_trofeo_size()
    {
        using var compositor = new PresetCompositor();
        var t = SimulatedTelemetry.Sample(DateTimeOffset.UnixEpoch, true);
        var now = DateTimeOffset.Parse("2026-12-12T18:30:00Z");
        for (int s = 0; s < 60; s++)
            compositor.Sample(t with { CpuUsagePercent = 20 + s, GpuUsagePercent = 80 - s }, now.AddSeconds(s));
        foreach (var preset in BuiltInPresets.All)
        {
            foreach (var size in Sizes)
            {
                using var frame = compositor.Render(preset, size, t, now);
                Assert.Equal(size.Width, frame.Width);
                Assert.Equal(size.Height, frame.Height);
                var colors = new HashSet<uint>();
                for (int y = 0; y < frame.Height; y += 7)
                    for (int x = 0; x < frame.Width; x += 7)
                        colors.Add((uint)frame.GetPixel(x, y));
                Assert.True(colors.Count > 8, $"{preset.Name} at {size} looks blank");
            }
        }
    }

    [Fact]
    public void Dashboard_reflows_to_two_by_two_on_narrow_panels()
    {
        var dash = BuiltInPresets.ById(BuiltInPresets.TelemetryDashboard)!;
        var wide = PresetLayout.Place(dash, new SizePx(1920, 440)).Where(z => z.Zone.Id.StartsWith('C')).ToArray();
        var narrow = PresetLayout.Place(dash, new SizePx(1280, 480)).Where(z => z.Zone.Id.StartsWith('C')).ToArray();
        Assert.Single(wide.Select(z => z.Y).Distinct());
        Assert.Equal(2, narrow.Select(z => (int)z.Y).Distinct().Count());
        Assert.Equal(2, narrow.Select(z => (int)z.X).Distinct().Count());
        Assert.Equal(0.66f, PresetLayout.FontScale(new SizePx(800, 200)), 3);
        Assert.Equal(1f, PresetLayout.FontScale(new SizePx(1920, 440)), 3);
    }

    [Fact]
    public void Split_cards_drop_to_two_by_two_when_the_zone_gets_tall()
    {
        Assert.Equal((2, 3, 6), PresetLayout.Grid(6, 672, 440, narrow: false));
        var (cols, rows, shown) = PresetLayout.Grid(6, 448, 480, narrow: true);
        Assert.Equal(4, shown);
        Assert.Equal(4, cols * rows);
        Assert.Equal((3, 1, 3), PresetLayout.Grid(3, 768, 53, narrow: false));
    }

    [Fact]
    public void Performance_strip_is_black_with_crimson_lines()
    {
        var strip = BuiltInPresets.ById(BuiltInPresets.PerformanceStrip)!;
        Assert.Equal("#E11D2E", strip.Accent);
        using var compositor = new PresetCompositor();
        var t = SimulatedTelemetry.Sample(DateTimeOffset.UnixEpoch, true);
        var now = DateTimeOffset.UnixEpoch;
        for (int s = 0; s < 30; s++)
            compositor.Sample(t with { CpuUsagePercent = 50 + (s % 2) * 30 }, now.AddSeconds(s));
        using var frame = compositor.Render(strip, new SizePx(1920, 440), t, now.AddSeconds(30));
        Assert.Equal(SKColors.Black, frame.GetPixel(2, 2));
        int red = 0;
        for (int x = 40; x < 730; x++)
            for (int y = 80; y < 400; y++)
            {
                var c = frame.GetPixel(x, y);
                if (c.Red > 180 && c.Green < 80 && c.Blue < 90)
                    red++;
            }
        Assert.True(red > 200, $"only {red} crimson pixels");
    }

    [Fact]
    public void Media_zone_draws_the_picture_with_pan_and_zoom()
    {
        var dir = V03Paths.Temp();
        var path = Path.Combine(dir, "blue.png");
        using (var bmp = new SKBitmap(400, 100))
        {
            bmp.Erase(new SKColor(0, 0, 255));
            using var png = bmp.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, png.ToArray());
        }
        var preset = BuiltInPresets.ById(BuiltInPresets.SplitMediaTelemetry)!;
        preset = preset with { Zones = [preset.Zones[0] with { MediaPath = path }, preset.Zones[1]] };
        using var compositor = new PresetCompositor();
        using var frame = compositor.Render(preset, new SizePx(1920, 440), SimulatedTelemetry.Sample(DateTimeOffset.UnixEpoch, true), DateTimeOffset.UnixEpoch);
        Assert.True(frame.GetPixel(600, 220).Blue > 200);
        Assert.Equal(1, compositor.MediaDecodes);
        using var again = compositor.Render(preset, new SizePx(1920, 440), SimulatedTelemetry.Sample(DateTimeOffset.UnixEpoch, true), DateTimeOffset.UnixEpoch);
        Assert.Equal(1, compositor.MediaDecodes);

        var zone = new ZoneSpec("A", ZoneKind.Media, ZoneRect.Full, Scale: ScaleMode.Cover, Zoom: 2, PanX: 0, PanY: 0);
        var dest = PresetCompositor.Fit(100, 100, SKRect.Create(0, 0, 200, 100), zone);
        Assert.Equal(400, dest.Width, 1);
        Assert.Equal(0, dest.Left, 1);
        var right = PresetCompositor.Fit(100, 100, SKRect.Create(0, 0, 200, 100), zone with { PanX = 1 });
        Assert.Equal(-200, right.Left, 1);
        var stretch = PresetCompositor.Fit(100, 100, SKRect.Create(0, 0, 200, 100), zone with { Scale = ScaleMode.Stretch, Zoom = 1 });
        Assert.Equal((200f, 100f), (stretch.Width, stretch.Height));
    }

    [Fact]
    public void Json_round_trips_and_import_is_validated()
    {
        foreach (var preset in BuiltInPresets.All)
        {
            var back = LayoutPresetJson.TryParse(LayoutPresetJson.Serialize(preset), out var error);
            Assert.Null(error);
            Assert.Equal(LayoutPresetJson.Serialize(LayoutPresetJson.Normalize(preset)), LayoutPresetJson.Serialize(back!));
        }
        Assert.Null(LayoutPresetJson.TryParse("{\"version\":7,\"id\":\"x\",\"name\":\"n\",\"zones\":[]}", out var versionError));
        Assert.NotNull(versionError);
        Assert.Null(LayoutPresetJson.TryParse("not json", out var junk));
        Assert.NotNull(junk);
        var clamped = LayoutPresetJson.TryParse("""{"version":1,"id":"user-x","name":"Big","accent":"red","zones":[{"id":"A","kind":"Media","rect":{"x":-1,"y":0.5,"w":4,"h":9},"zoom":9}]}""", out _)!;
        Assert.Equal(new ZoneRect(0, 0.5, 1, 0.5), clamped.Zones[0].Rect);
        Assert.Equal(3, clamped.Zones[0].Zoom);
        Assert.Equal("#3DDC97", clamped.Accent);
    }

    [Fact]
    public void Preset_library_save_rename_duplicate_delete_import_export()
    {
        var dir = V03Paths.Temp();
        var library = new PresetLibrary(dir);
        var builtIn = BuiltInPresets.ById(BuiltInPresets.FullMediaHud)!;

        var mine = library.Save(builtIn with { Accent = "#E11D2E" });
        Assert.False(mine.BuiltIn);
        Assert.True(PresetLibrary.IsUserId(mine.Id));
        Assert.True(File.Exists(Path.Combine(dir, mine.Id + ".json")));
        Assert.Equal("#3DDC97", BuiltInPresets.ById(BuiltInPresets.FullMediaHud)!.Accent);

        var renamed = library.Rename(mine.Id, "Desk Glow")!;
        Assert.Equal("Desk Glow", renamed.Name);
        Assert.Null(library.Rename(BuiltInPresets.FullMediaHud, "Nope"));

        var copy = library.Duplicate(renamed.Id)!;
        Assert.NotEqual(renamed.Id, copy.Id);
        Assert.Equal("Desk Glow copy", copy.Name);

        var json = library.Export(copy.Id)!;
        var imported = library.Import(json, out var error)!;
        Assert.Null(error);
        Assert.NotEqual(copy.Id, imported.Id);
        Assert.Equal("Desk Glow copy 2", imported.Name);

        var saveAs = library.SaveAs(imported, "Night");
        Assert.Equal("Night", saveAs.Name);

        Assert.False(library.Delete(BuiltInPresets.FullMediaHud));
        Assert.True(library.Delete(copy.Id));
        Assert.False(File.Exists(Path.Combine(dir, copy.Id + ".json")));

        var reloaded = new PresetLibrary(dir);
        Assert.Equal(["Desk Glow", "Desk Glow copy 2", "Night"], reloaded.UserPresets.Select(p => p.Name).ToArray());
        Assert.Equal(9, reloaded.All.Count);
        Assert.Null(library.Import("{}", out var bad));
        Assert.NotNull(bad);
    }

    [Fact]
    public void Desk_draws_the_chosen_layout_and_remembers_it()
    {
        var dir = V03Paths.Temp();
        using var desk = new ScreenDesk();
        desk.Trofeo.Framebuffer = new SizePx(1920, 440);
        desk.Trofeo.LayoutPresetId = BuiltInPresets.PerformanceStrip;
        var now = DateTimeOffset.Parse("2026-12-12T18:00:00Z");
        desk.Tick(now);
        var strip = desk.Trofeo.LastJpeg;
        Assert.NotNull(strip);
        Assert.NotNull(desk.ActivePreset(desk.Trofeo));
        desk.Trofeo.LayoutPresetId = BuiltInPresets.TelemetryDashboard;
        desk.Tick(now.AddSeconds(2));
        Assert.NotEqual(strip, desk.Trofeo.LastJpeg);

        desk.SaveProfiles(dir);
        using var other = new ScreenDesk();
        other.LoadProfiles(dir);
        Assert.Equal(BuiltInPresets.TelemetryDashboard, other.Trofeo.LayoutPresetId);

        desk.Trofeo.Mode = ScreenMode.VirtualMonitor;
        Assert.Null(desk.ActivePreset(desk.Trofeo));
    }

    [Fact]
    public void Classic_photo_fills_the_first_media_zone()
    {
        using var desk = new ScreenDesk();
        desk.Trofeo.BackgroundPath = "C:/pics/a.gif";
        var preset = BuiltInPresets.ById(BuiltInPresets.TelemetryDashboard)!;
        Assert.Equal("C:/pics/a.gif", ScreenDesk.MediaFor(desk.Trofeo, preset, preset.Zones[0]));
        Assert.Null(ScreenDesk.MediaFor(desk.Trofeo, preset, preset.Zones[1]));
        var own = preset.Zones[0] with { MediaPath = "C:/pics/b.png" };
        Assert.Equal("C:/pics/b.png", ScreenDesk.MediaFor(desk.Trofeo, preset, own));
    }
}

public class V03TrofeoOnlyTests
{
    private static readonly Regex Banned = new(@"Jungle|Hongtai|33C3|PF ?360|Find My Screen|COM port|cooler screen", RegexOptions.IgnoreCase);

    [Fact]
    public void No_jungle_leopard_left_in_the_app_or_its_docs()
    {
        var root = V03Paths.Root();
        var files = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => f.EndsWith(".cs") || f.EndsWith(".axaml") || f.EndsWith(".csproj"))
            .Append(Path.Combine(root, "README.md"))
            .Append(Path.Combine(root, "installer", "DualLcd.iss"));
        foreach (var file in files)
        {
            var hit = Banned.Match(File.ReadAllText(file));
            Assert.False(hit.Success, $"{Path.GetFileName(file)} still mentions {hit.Value}");
        }
        Assert.False(File.Exists(Path.Combine(root, "src", "DualLcd.Protocols", "HongtaiCodec.cs")));
        Assert.False(File.Exists(Path.Combine(root, "src", "DualLcd.Platform", "Windows", "SerialPortInventory.cs")));
        Assert.DoesNotContain("System.IO.Ports", File.ReadAllText(Path.Combine(root, "src", "DualLcd.Platform", "DualLcd.Platform.csproj")));
    }

    [Fact]
    public void Catalog_is_trofeo_only()
    {
        Assert.All(PanelCatalog.All, p => Assert.Equal(ScreenFamily.Trofeo, p.Family));
        Assert.Equal(["0416:5302", "0416:5408", "0416:5409"], PanelCatalog.All.Select(p => p.Usb.Text).Distinct().Order().ToArray());
        Assert.Null(PanelCatalog.MatchFamily(0x33C3, 0x7788));
        Assert.Equal(ScreenFamily.Trofeo, PanelCatalog.MatchFamily(0x0416, 0x5408));
        Assert.Equal(["Trofeo"], Enum.GetNames<ScreenFamily>());
    }

    [Fact]
    public void Trofeo_card_and_close_and_connect_still_work()
    {
        using var desk = new ScreenDesk();
        desk.LeaveSimulation();
        var now = DateTimeOffset.UtcNow;
        var usb = new DetectedUsb(0x0416, 0x5302, "usb", null, "hidusb");
        desk.Poll(now, [usb], ["TRCC"]);
        Assert.Equal(PanelPhase.HeldByOtherApp, desk.Trofeo.Link.Phase);
        var card = DeskSurface.Present(desk, desk.Trofeo, now);
        Assert.Equal(CardKind.BusyOtherApp, card.Kind);
        Assert.Equal("Close & Connect", card.Primary);
        Assert.DoesNotContain("Find My Screen", ScreenCardPresenter.Present(ScreenFamily.Trofeo, "Graphite",
            new DeskFacts(false, false, PanelPhase.Missing, HeldReason.None, false, 0, 0, TimeSpan.FromMinutes(1), 10)).Primary ?? "");
    }
}

internal static class V03Paths
{
    public static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "DualLcd.sln")))
            dir = dir.Parent;
        return dir!.FullName;
    }

    public static string Temp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "duallcd-v03-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }
}
