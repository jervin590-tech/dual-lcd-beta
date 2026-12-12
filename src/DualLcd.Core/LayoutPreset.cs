using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DualLcd.Core;

/// <summary>What a preset zone shows.</summary>
public enum ZoneKind
{
    Media,
    TelemetryCards,
    Sparklines,
    Clock,
    ScreenMirror,
    VirtualMonitorMirror,
    Empty,
}

/// <summary>A value a slot can show. Every binding has a label, a formatted value and, where it makes sense, a 0..1 fraction for bars.</summary>
public enum MetricBinding
{
    None,
    CpuTemp,
    CpuLoad,
    CpuClock,
    CpuWatts,
    CpuFan,
    GpuTemp,
    GpuHotspot,
    GpuLoad,
    GpuClock,
    GpuWatts,
    GpuVram,
    GpuFan,
    RamUsed,
    RamPercent,
    NetUp,
    NetDown,
    TotalWatts,
    Clock,
    Date,
    ClockDate,
    MediaTitle,
    CpuName,
    GpuName,
    CustomLabel,
}

/// <summary>A rectangle in normalized design-canvas units (0..1 of width and height).</summary>
public sealed record ZoneRect(double X, double Y, double W, double H)
{
    public static readonly ZoneRect Full = new(0, 0, 1, 1);

    public ZoneRect Clamped()
    {
        static double C(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;
        double x = C(X), y = C(Y);
        double w = Math.Min(C(W), 1 - x), h = Math.Min(C(H), 1 - y);
        return new ZoneRect(x, y, w, h);
    }
}

public sealed record SlotSpec(MetricBinding Metric, string? Label = null, bool ShowBar = false, bool ShowSparkline = false);

public sealed record ZoneSpec(
    string Id,
    ZoneKind Kind,
    ZoneRect Rect,
    string? MediaPath = null,
    ScaleMode Scale = ScaleMode.Cover,
    double PanX = 0.5,
    double PanY = 0.5,
    double Zoom = 1.0,
    IReadOnlyList<SlotSpec>? Slots = null,
    int? MirrorMonitor = null,
    ZoneRect? MirrorRegion = null,
    double CardAlpha = 0.55,
    bool Frosted = true,
    double Dim = 0);

public sealed record FilterSpec(double Dim = 0, string? Tint = null, double TintAlpha = 0, double Vignette = 0, double TextOpacity = 1);

public sealed record LayoutPreset(
    int Version,
    string Id,
    string Name,
    bool BuiltIn,
    string Accent = "#3DDC97",
    string Font = "Segoe UI",
    IReadOnlyList<ZoneSpec> Zones = null!,
    FilterSpec Filters = null!,
    string Background = "#0B0D12")
{
    public const int CurrentVersion = 1;
    public const int MaxZones = 8;
    public const int MaxSlots = 12;

    public IReadOnlyList<ZoneSpec> SafeZones => Zones ?? [];
    public FilterSpec SafeFilters => Filters ?? new FilterSpec();

    /// <summary>A stable fingerprint so the compositor redraws only when the preset changes.</summary>
    public int Fingerprint() => LayoutPresetJson.Serialize(this).GetHashCode(StringComparison.Ordinal);
}

/// <summary>A zone placed on an actual canvas, in pixels, after scaling and reflow.</summary>
public readonly record struct PlacedZone(ZoneSpec Zone, float X, float Y, float W, float H);

/// <summary>
/// Scales a 1920×440 design onto the real panel: x ratios stay, y ratios follow the height, fonts scale
/// by min(W/1920, H/440) floored at 0.66, and four tall columns reflow to 2×2 when W/H is under 3.
/// </summary>
public static class PresetLayout
{
    public static readonly SizePx DesignCanvas = new(1920, 440);

    public static float FontScale(SizePx canvas) =>
        (float)Math.Max(0.66, Math.Min(canvas.Width / 1920.0, canvas.Height / 440.0));

    public static bool ShouldReflow(SizePx canvas) => canvas.Height > 0 && canvas.Width / (double)canvas.Height < 3.0;

    public static IReadOnlyList<PlacedZone> Place(LayoutPreset preset, SizePx canvas)
    {
        var zones = preset.SafeZones;
        var columns = zones.Where(IsColumn).ToList();
        bool reflow = ShouldReflow(canvas) && columns.Count == 4;
        var list = new List<PlacedZone>(zones.Count);
        foreach (var zone in zones)
        {
            var r = zone.Rect.Clamped();
            if (reflow && IsColumn(zone))
            {
                int i = columns.IndexOf(zone);
                double m = 0.02;
                r = new ZoneRect(m + (i % 2) * 0.5, m + (i / 2) * 0.5, 0.5 - 2 * m, 0.5 - 2 * m);
            }
            list.Add(new PlacedZone(zone, (float)(r.X * canvas.Width), (float)(r.Y * canvas.Height), (float)(r.W * canvas.Width), (float)(r.H * canvas.Height)));
        }
        return list;
    }

    private static bool IsColumn(ZoneSpec zone) =>
        zone.Kind is ZoneKind.TelemetryCards or ZoneKind.Sparklines && zone.Rect.H >= 0.8 && zone.Rect.W <= 0.26;

    /// <summary>Card grid for a zone: one row for strips, otherwise as square-ish as the zone allows; 2×2 at most on narrow panels.</summary>
    public static (int Columns, int Rows, int Shown) Grid(int slots, float w, float h, bool narrow)
    {
        if (slots <= 0 || w <= 0 || h <= 0)
            return (1, 1, 0);
        int shown = narrow && slots > 4 && w / h < 2.2 ? 4 : slots;
        double aspect = w / h;
        if (aspect >= 4.0)
            return (shown, 1, shown);
        if (aspect <= 0.9)
            return (1, shown, shown);
        int best = 1;
        double bestScore = double.MaxValue;
        for (int cols = 1; cols <= shown; cols++)
        {
            int rows = (shown + cols - 1) / cols;
            double cell = (w / cols) / (h / rows);
            double score = Math.Abs(Math.Log(cell / 1.6)) + (cols * rows - shown) * 0.25;
            if (score < bestScore)
            {
                bestScore = score;
                best = cols;
            }
        }
        return (best, (shown + best - 1) / best, shown);
    }
}

/// <summary>The six presets that ship with the app. They are code constants and are never written to disk.</summary>
public static class BuiltInPresets
{
    public const string FullMediaHud = "builtin-full-media-hud";
    public const string SplitMediaTelemetry = "builtin-split-media-telemetry";
    public const string DualZoneSplit = "builtin-dual-zone-split";
    public const string TelemetryDashboard = "builtin-telemetry-dashboard";
    public const string MinimalClockMedia = "builtin-minimal-clock-media";
    public const string PerformanceStrip = "builtin-performance-strip";

    private static SlotSpec S(MetricBinding m, bool bar = false, bool spark = false, string? label = null) => new(m, label, bar, spark);

    public static IReadOnlyList<LayoutPreset> All { get; } =
    [
        new(1, FullMediaHud, "Full Media + HUD", true,
            Zones:
            [
                new("A", ZoneKind.Media, ZoneRect.Full),
                new("HUD", ZoneKind.TelemetryCards, new(0.30, 0.84, 0.40, 0.12),
                    Slots: [S(MetricBinding.CpuTemp), S(MetricBinding.GpuTemp), S(MetricBinding.Clock)], CardAlpha: 0.6),
            ],
            Filters: new FilterSpec(Dim: 0.15, Vignette: 0.3)),
        new(1, SplitMediaTelemetry, "Split Media + Telemetry", true,
            Zones:
            [
                new("A", ZoneKind.Media, new(0, 0, 0.65, 1)),
                new("B", ZoneKind.TelemetryCards, new(0.65, 0, 0.35, 1),
                    Slots: [S(MetricBinding.CpuTemp), S(MetricBinding.CpuLoad, bar: true), S(MetricBinding.GpuTemp), S(MetricBinding.GpuLoad, bar: true), S(MetricBinding.RamPercent, bar: true), S(MetricBinding.Clock)],
                    CardAlpha: 0.55),
            ],
            Filters: new FilterSpec()),
        new(1, DualZoneSplit, "Dual-Zone Split", true,
            Zones:
            [
                new("A", ZoneKind.Media, new(0, 0, 0.4979, 1)),
                new("B", ZoneKind.Sparklines, new(0.5021, 0, 0.4979, 1),
                    Slots: [S(MetricBinding.CpuLoad, spark: true), S(MetricBinding.GpuLoad, spark: true)]),
            ],
            Filters: new FilterSpec()),
        new(1, TelemetryDashboard, "Telemetry Dashboard", true,
            Zones:
            [
                new("BG", ZoneKind.Media, ZoneRect.Full, Dim: 0.6),
                new("C1", ZoneKind.TelemetryCards, new(0.0125, 0.05, 0.235, 0.90),
                    Slots: [S(MetricBinding.CpuTemp), S(MetricBinding.CpuLoad, bar: true), S(MetricBinding.CpuClock), S(MetricBinding.CpuWatts)]),
                new("C2", ZoneKind.TelemetryCards, new(0.2625, 0.05, 0.235, 0.90),
                    Slots: [S(MetricBinding.ClockDate), S(MetricBinding.RamPercent, bar: true), S(MetricBinding.CpuFan), S(MetricBinding.GpuFan)]),
                new("C3", ZoneKind.Sparklines, new(0.5125, 0.05, 0.235, 0.90),
                    Slots: [S(MetricBinding.CpuTemp, spark: true), S(MetricBinding.GpuTemp, spark: true)]),
                new("C4", ZoneKind.TelemetryCards, new(0.7625, 0.05, 0.225, 0.90),
                    Slots: [S(MetricBinding.GpuTemp), S(MetricBinding.GpuHotspot), S(MetricBinding.GpuLoad, bar: true), S(MetricBinding.GpuWatts), S(MetricBinding.GpuVram, bar: true)]),
            ],
            Filters: new FilterSpec()),
        new(1, MinimalClockMedia, "Minimal Clock + Media", true,
            Zones:
            [
                new("A", ZoneKind.Media, ZoneRect.Full, Dim: 0.35),
                new("Time", ZoneKind.Clock, new(0.05, 0.18, 0.45, 0.50), Slots: [S(MetricBinding.Clock)]),
                new("Day", ZoneKind.Clock, new(0.05, 0.68, 0.45, 0.12), Slots: [S(MetricBinding.Date)]),
                new("Status", ZoneKind.TelemetryCards, new(0, 0.90, 1, 0.10),
                    Slots: [S(MetricBinding.CpuTemp), S(MetricBinding.GpuTemp), S(MetricBinding.RamPercent)], CardAlpha: 0.0, Frosted: false),
            ],
            Filters: new FilterSpec(TextOpacity: 0.9)),
        new(1, PerformanceStrip, "Performance Strip", true, Accent: "#E11D2E", Background: "#000000",
            Zones:
            [
                new("CPU", ZoneKind.Sparklines, new(0.02, 0.08, 0.36, 0.84),
                    Slots: [S(MetricBinding.CpuLoad, spark: true), S(MetricBinding.CpuTemp), S(MetricBinding.CpuClock)], CardAlpha: 0.0, Frosted: false),
                new("Spine", ZoneKind.TelemetryCards, new(0.40, 0.05, 0.20, 0.90),
                    Slots: [S(MetricBinding.TotalWatts), S(MetricBinding.CpuClock), S(MetricBinding.GpuClock)], CardAlpha: 0.0, Frosted: false),
                new("GPU", ZoneKind.Sparklines, new(0.62, 0.08, 0.36, 0.84),
                    Slots: [S(MetricBinding.GpuLoad, spark: true), S(MetricBinding.GpuTemp), S(MetricBinding.GpuHotspot)], CardAlpha: 0.0, Frosted: false),
            ],
            Filters: new FilterSpec()),
    ];

    public static LayoutPreset? ById(string? id) => All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Turns metric bindings into plain text. Shared by the compositor and the editor.</summary>
public static class MetricText
{
    public static IReadOnlyList<MetricBinding> Choices { get; } = Enum.GetValues<MetricBinding>().Where(m => m != MetricBinding.None).ToArray();

    public static string Label(MetricBinding metric) => metric switch
    {
        MetricBinding.CpuTemp => "CPU",
        MetricBinding.CpuLoad => "CPU load",
        MetricBinding.CpuClock => "CPU clock",
        MetricBinding.CpuWatts => "CPU power",
        MetricBinding.CpuFan => "CPU fan",
        MetricBinding.GpuTemp => "GPU",
        MetricBinding.GpuHotspot => "Hotspot",
        MetricBinding.GpuLoad => "GPU load",
        MetricBinding.GpuClock => "GPU clock",
        MetricBinding.GpuWatts => "GPU power",
        MetricBinding.GpuVram => "VRAM",
        MetricBinding.GpuFan => "GPU fan",
        MetricBinding.RamUsed => "RAM",
        MetricBinding.RamPercent => "RAM",
        MetricBinding.NetUp => "Upload",
        MetricBinding.NetDown => "Download",
        MetricBinding.TotalWatts => "Total power",
        MetricBinding.Clock => "Time",
        MetricBinding.Date => "Date",
        MetricBinding.ClockDate => "Today",
        MetricBinding.MediaTitle => "Now playing",
        MetricBinding.CpuName => "Processor",
        MetricBinding.GpuName => "Graphics",
        MetricBinding.CustomLabel => "",
        _ => "",
    };

    public static string Value(MetricBinding metric, TelemetrySnapshot t, DateTimeOffset now, string? custom = null)
    {
        var c = CultureInfo.InvariantCulture;
        static string Deg(double? v) => v is double d && double.IsFinite(d) ? d.ToString("0", CultureInfo.InvariantCulture) + "°" : "—";
        return metric switch
        {
            MetricBinding.CpuTemp => Deg(t.CpuTempC),
            MetricBinding.CpuLoad => t.CpuUsagePercent.ToString("0", c) + "%",
            MetricBinding.CpuClock => (t.CpuClockMhz / 1000).ToString("0.00", c) + " GHz",
            MetricBinding.CpuWatts => t.CpuPowerW.ToString("0", c) + " W",
            MetricBinding.CpuFan => t.CpuFanRpm is double cf ? cf.ToString("0", c) + " rpm" : "—",
            MetricBinding.GpuTemp => Deg(t.GpuCoreTempC ?? t.GpuTempC),
            MetricBinding.GpuHotspot => Deg(t.GpuHotspotTempC ?? t.GpuHotspotC),
            MetricBinding.GpuLoad => t.GpuUsagePercent.ToString("0", c) + "%",
            MetricBinding.GpuClock => (t.GpuClockMhz / 1000).ToString("0.00", c) + " GHz",
            MetricBinding.GpuWatts => GpuWatts(t).ToString("0", c) + " W",
            MetricBinding.GpuVram => (t.GpuVramUsedMb / 1024).ToString("0.0", c) + " GB",
            MetricBinding.GpuFan => t.GpuFanRpm is double gf ? gf.ToString("0", c) + " rpm" : "—",
            MetricBinding.RamUsed => t.RamUsedGb.ToString("0.0", c) + " GB",
            MetricBinding.RamPercent => (t.RamTotalGb > 0 ? t.RamUsedGb / t.RamTotalGb * 100 : 0).ToString("0", c) + "%",
            MetricBinding.NetUp => t.NetUpMbps.ToString("0.0", c) + " MB/s",
            MetricBinding.NetDown => t.NetDownMbps.ToString("0.0", c) + " MB/s",
            MetricBinding.TotalWatts => (t.CpuPowerW + GpuWatts(t)).ToString("0", c) + " W",
            MetricBinding.Clock => now.ToLocalTime().ToString("HH:mm", c),
            MetricBinding.Date => now.ToLocalTime().ToString("dddd, MMMM d", c),
            MetricBinding.ClockDate => now.ToLocalTime().ToString("HH:mm  ·  ddd MMM d", c),
            MetricBinding.MediaTitle => t.MediaPlaying && !string.IsNullOrWhiteSpace(t.MediaTitle) ? t.MediaTitle + (string.IsNullOrWhiteSpace(t.MediaArtist) ? "" : " — " + t.MediaArtist) : "Nothing playing",
            MetricBinding.CpuName => t.CpuName,
            MetricBinding.GpuName => t.GpuName,
            MetricBinding.CustomLabel => custom ?? "",
            _ => "",
        };
    }

    /// <summary>0..1 for bars and sparklines; NaN when the metric is not a level.</summary>
    public static double Fraction(MetricBinding metric, TelemetrySnapshot t) => metric switch
    {
        MetricBinding.CpuTemp => (t.CpuTempC ?? double.NaN) / 100.0,
        MetricBinding.CpuLoad => t.CpuUsagePercent / 100.0,
        MetricBinding.CpuClock => t.CpuClockMhz / 6000.0,
        MetricBinding.CpuWatts => t.CpuPowerW / 200.0,
        MetricBinding.CpuFan => (t.CpuFanRpm ?? double.NaN) / 3000.0,
        MetricBinding.GpuTemp => (t.GpuCoreTempC ?? t.GpuTempC ?? double.NaN) / 100.0,
        MetricBinding.GpuHotspot => (t.GpuHotspotTempC ?? t.GpuHotspotC ?? double.NaN) / 110.0,
        MetricBinding.GpuLoad => t.GpuUsagePercent / 100.0,
        MetricBinding.GpuClock => t.GpuClockMhz / 3500.0,
        MetricBinding.GpuWatts => GpuWatts(t) / 400.0,
        MetricBinding.GpuVram => t.GpuVramTotalMb > 0 ? t.GpuVramUsedMb / t.GpuVramTotalMb : double.NaN,
        MetricBinding.GpuFan => (t.GpuFanRpm ?? double.NaN) / 3500.0,
        MetricBinding.RamUsed or MetricBinding.RamPercent => t.RamTotalGb > 0 ? t.RamUsedGb / t.RamTotalGb : double.NaN,
        MetricBinding.NetUp => t.NetUpMbps / 100.0,
        MetricBinding.NetDown => t.NetDownMbps / 100.0,
        MetricBinding.TotalWatts => (t.CpuPowerW + GpuWatts(t)) / 600.0,
        _ => double.NaN,
    };

    public static bool IsLevel(MetricBinding metric) => metric is not (MetricBinding.None or MetricBinding.Clock or MetricBinding.Date or MetricBinding.ClockDate
        or MetricBinding.MediaTitle or MetricBinding.CpuName or MetricBinding.GpuName or MetricBinding.CustomLabel);

    private static double GpuWatts(TelemetrySnapshot t) => t.GpuPowerW ?? t.GpuBoardPowerW;
}

public static class LayoutPresetJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(LayoutPreset preset) => JsonSerializer.Serialize(preset, Options);

    /// <summary>Reads and validates a preset: rejects unknown versions, clamps rectangles, caps zones and slots, fills defaults.</summary>
    public static LayoutPreset? TryParse(string json, out string? error)
    {
        error = null;
        LayoutPreset? raw;
        try
        {
            raw = JsonSerializer.Deserialize<LayoutPreset>(json, Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        {
            error = "This file is not a Dual LCD layout.";
            return null;
        }
        if (raw == null)
        {
            error = "This file is not a Dual LCD layout.";
            return null;
        }
        if (raw.Version != LayoutPreset.CurrentVersion)
        {
            error = $"This layout was made by a different version (version {raw.Version}).";
            return null;
        }
        return Normalize(raw);
    }

    public static LayoutPreset Normalize(LayoutPreset raw)
    {
        var zones = (raw.Zones ?? []).Take(LayoutPreset.MaxZones).Select((z, i) => z with
        {
            Id = string.IsNullOrWhiteSpace(z.Id) ? "Z" + (i + 1).ToString(CultureInfo.InvariantCulture) : z.Id.Trim(),
            Rect = (z.Rect ?? ZoneRect.Full).Clamped(),
            Kind = Enum.IsDefined(z.Kind) ? z.Kind : ZoneKind.Empty,
            Scale = Enum.IsDefined(z.Scale) ? z.Scale : ScaleMode.Cover,
            PanX = Clamp01(z.PanX, 0.5),
            PanY = Clamp01(z.PanY, 0.5),
            Zoom = double.IsFinite(z.Zoom) ? Math.Clamp(z.Zoom, 1, 3) : 1,
            Slots = (z.Slots ?? []).Where(s => s != null && Enum.IsDefined(s.Metric)).Take(LayoutPreset.MaxSlots).ToArray(),
            MirrorRegion = z.MirrorRegion?.Clamped(),
            CardAlpha = Clamp01(z.CardAlpha, 0.55),
            Dim = Math.Clamp(Clamp01(z.Dim, 0), 0, 0.8),
        }).ToArray();
        var f = raw.Filters ?? new FilterSpec();
        var filters = new FilterSpec(
            Math.Clamp(Clamp01(f.Dim, 0), 0, 0.8),
            IsColor(f.Tint) ? f.Tint : null,
            Clamp01(f.TintAlpha, 0),
            Clamp01(f.Vignette, 0),
            Math.Clamp(Clamp01(f.TextOpacity, 1), 0.2, 1));
        var name = string.IsNullOrWhiteSpace(raw.Name) ? "My Layout" : raw.Name.Trim();
        if (name.Length > 60)
            name = name[..60];
        return raw with
        {
            Name = name,
            Accent = IsColor(raw.Accent) ? raw.Accent : "#3DDC97",
            Background = IsColor(raw.Background) ? raw.Background : "#0B0D12",
            Font = string.IsNullOrWhiteSpace(raw.Font) ? "Segoe UI" : raw.Font,
            Zones = zones,
            Filters = filters,
        };
    }

    public static bool IsColor(string? text) =>
        text is { Length: 7 or 9 } && text[0] == '#' && text.Skip(1).All(Uri.IsHexDigit);

    private static double Clamp01(double v, double fallback) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : fallback;
}

/// <summary>
/// Built-in presets plus the user's own, stored one JSON file per preset in %LocalAppData%\DualLcd\presets.
/// Built-ins are never written, renamed or deleted; importing always creates a new user preset.
/// </summary>
public sealed class PresetLibrary
{
    private readonly Dictionary<string, LayoutPreset> _user = new(StringComparer.OrdinalIgnoreCase);

    public PresetLibrary(string? directory = null)
    {
        Directory = directory;
        Reload();
    }

    public string? Directory { get; }
    public int Revision { get; private set; }

    public IReadOnlyList<LayoutPreset> UserPresets => _user.Values.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    public IReadOnlyList<LayoutPreset> All => [.. BuiltInPresets.All, .. UserPresets];

    public LayoutPreset? Find(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : BuiltInPresets.ById(id) ?? (_user.TryGetValue(id, out var p) ? p : null);

    public void Reload()
    {
        _user.Clear();
        if (string.IsNullOrWhiteSpace(Directory) || !System.IO.Directory.Exists(Directory))
            return;
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "user-*.json"))
        {
            var json = ProfileStore.TryReadDocument(Directory, Path.GetFileName(file));
            if (json == null)
                continue;
            var preset = LayoutPresetJson.TryParse(json, out _);
            if (preset != null && !preset.BuiltIn && IsUserId(preset.Id) && Path.GetFileNameWithoutExtension(file) == preset.Id)
                _user[preset.Id] = preset;
        }
        Revision++;
    }

    public static string NewId() => "user-" + Guid.NewGuid().ToString("N")[..8];

    public static bool IsUserId(string? id) =>
        id is { Length: > 5 and <= 40 } && id.StartsWith("user-", StringComparison.Ordinal) && id[5..].All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-');

    /// <summary>Saves edits to a user preset. Editing a built-in saves a new user copy instead and returns it.</summary>
    public LayoutPreset Save(LayoutPreset preset)
    {
        var clean = LayoutPresetJson.Normalize(preset);
        if (clean.BuiltIn || !IsUserId(clean.Id))
            clean = clean with { Id = NewId(), BuiltIn = false, Name = UniqueName(clean.Name) };
        Write(clean);
        return clean;
    }

    public LayoutPreset SaveAs(LayoutPreset preset, string name) =>
        Save(preset with { Id = NewId(), BuiltIn = false, Name = UniqueName(string.IsNullOrWhiteSpace(name) ? preset.Name : name) });

    public LayoutPreset? Rename(string id, string name)
    {
        if (!_user.TryGetValue(id, out var preset) || string.IsNullOrWhiteSpace(name))
            return null;
        var renamed = LayoutPresetJson.Normalize(preset with { Name = name });
        Write(renamed);
        return renamed;
    }

    public LayoutPreset? Duplicate(string id)
    {
        var source = Find(id);
        if (source == null)
            return null;
        return Save(source with { Id = NewId(), BuiltIn = false, Name = UniqueName(source.Name + " copy") });
    }

    public bool Delete(string id)
    {
        if (!_user.Remove(id))
            return false;
        if (!string.IsNullOrWhiteSpace(Directory))
        {
            var path = Path.Combine(Directory, id + ".json");
            if (File.Exists(path))
                File.Delete(path);
        }
        Revision++;
        return true;
    }

    public LayoutPreset? Import(string json, out string? error)
    {
        var parsed = LayoutPresetJson.TryParse(json, out error);
        if (parsed == null)
            return null;
        return Save(parsed with { Id = NewId(), BuiltIn = false, Name = UniqueName(parsed.Name) });
    }

    public string? Export(string id) => Find(id) is { } preset ? LayoutPresetJson.Serialize(preset with { BuiltIn = false }) : null;

    private string UniqueName(string name)
    {
        var baseName = string.IsNullOrWhiteSpace(name) ? "My Layout" : name.Trim();
        var taken = All.Select(p => p.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        if (!taken.Contains(baseName))
            return baseName;
        for (int i = 2; ; i++)
        {
            var next = $"{baseName} {i}";
            if (!taken.Contains(next))
                return next;
        }
    }

    private void Write(LayoutPreset preset)
    {
        _user[preset.Id] = preset;
        if (!string.IsNullOrWhiteSpace(Directory))
            ProfileStore.SaveDocument(Directory, preset.Id + ".json", LayoutPresetJson.Serialize(preset));
        Revision++;
    }
}
