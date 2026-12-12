namespace DualLcd.Core;

public readonly record struct SizePx(int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public bool IsPortrait => Height > Width;
    public SizePx Swapped => new(Height, Width);
    public override string ToString() => $"{Width}×{Height}";
}

public readonly record struct UsbId(int Vid, int Pid)
{
    public string Text => $"{Vid:X4}:{Pid:X4}";
}

public enum ScreenFamily
{
    JungleLeopard,
    Trofeo,
}

public enum TransportKind
{
    UsbSerial,
    Hid,
    LyBulk,
    Ly1Bulk,
}

public enum ScreenMode
{
    Custom,
    VirtualMonitor,
}

public enum ScaleMode
{
    Cover,
    Contain,
    Stretch,
}

public enum MountRotation
{
    Deg0 = 0,
    Deg90 = 90,
    Deg180 = 180,
    Deg270 = 270,
}

/// <summary>Per-screen link. Missing → Opening → Handshake → Streaming, or Backoff.</summary>
public enum PanelPhase
{
    Missing,
    Opening,
    Handshake,
    Streaming,
    Backoff,
    Suspended,
    Released,
    HeldByOtherApp,
    Simulated,
    Failed,
    Unsupported,
}

public enum HeldReason
{
    None,
    Vendor,
    PortBusy,
    Unsupported,
}

public enum BuiltInTheme
{
    Obsidian,
    Graphite,
    Crimson,
}

public sealed record PanelModel(
    string Id,
    ScreenFamily Family,
    string Product,
    UsbId Usb,
    TransportKind Transport,
    SizePx Framebuffer,
    SizePx VirtualMonitor,
    SizePx VirtualFallback,
    string Notes);

public enum GpuVendor
{
    Unknown,
    Nvidia,
    Amd,
    Intel,
}

public sealed record GpuAdapter(string Name, GpuVendor Vendor, bool Discrete);

public sealed record TelemetrySnapshot(
    DateTimeOffset SampledAt,
    string CpuName,
    double? CpuTempC,
    double CpuUsagePercent,
    double CpuClockMhz,
    double CpuPowerW,
    string GpuName,
    double? GpuTempC,
    double? GpuHotspotC,
    double GpuUsagePercent,
    double GpuVramUsedMb,
    double GpuVramTotalMb,
    double GpuClockMhz,
    double RamUsedGb,
    double RamTotalGb,
    double NetUpMbps,
    double NetDownMbps,
    double? CpuFanRpm,
    double? GpuFanRpm,
    string? MediaTitle,
    string? MediaArtist,
    bool MediaPlaying,
    string GpuSource = "simulated",
    double GpuBoardPowerW = 0,
    double GpuMemoryClockMhz = 0,
    double? GpuMemoryTempC = null,
    GpuVendor GpuVendor = GpuVendor.Unknown,
    double? GpuCoreTempC = null,
    double? GpuHotspotTempC = null,
    double? GpuPowerW = null,
    double? GpuPowerPct = null,
    double? GpuFanPct = null)
{
    public static TelemetrySnapshot Empty(DateTimeOffset at) => new(
        at,
        "CPU",
        0, 0, 0, 0,
        "GPU",
        0, 0, 0, 0, 0, 0,
        0, 0,
        0, 0,
        null, null,
        null, null, false);
}

/// <summary>
/// Vendor-neutral GPU sample. Optional sensors stay null when the driver
/// does not expose them or the reading is a known sentinel.
/// </summary>
public sealed record GpuSensors(
    bool Ok,
    string Source,
    string Name,
    GpuVendor Vendor,
    double? CoreTempC,
    double? HotspotTempC,
    double? MemoryTempC,
    double? PowerW,
    double? PowerPct,
    double? FanRpm,
    double? FanPct,
    double? CoreClockMhz,
    double? MemClockMhz,
    double? UtilPct,
    double? VramUsedMb,
    double? VramTotalMb);
