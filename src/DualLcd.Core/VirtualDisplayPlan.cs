using System.Text;
using System.Xml.Linq;

namespace DualLcd.Core;

public sealed record VirtualMode(string Label, SizePx Size, int Hertz, bool Fallback);

public static class VddCommands
{
    public const string ReloadDriver = "RELOAD_DRIVER";
    public const string Ping = "PING";
    public const string GetSettings = "GETSETTINGS";

    public static string SetDisplayCount(int count) => $"SETDISPLAYCOUNT {count}";

    public static string SetGpu(string friendlyName) => $"SETGPU \"{friendlyName}\"";

    public static byte[] EncodeUtf16(string command) => Encoding.Unicode.GetBytes(command);
}

public static class VirtualDisplayPlan
{
    public static IReadOnlyList<VirtualMode> Modes(PanelModel jungle, PanelModel trofeo)
    {
        var list = new List<VirtualMode>();
        Add(list, jungle);
        Add(list, trofeo);
        return list;
    }

    public static string Xml(PanelModel jungle, PanelModel trofeo, string gpuFriendlyName, int monitorCount = 2)
    {
        var resolutions = new XElement("resolutions");
        foreach (var mode in Modes(jungle, trofeo).Where(m => m.Hertz == 30))
        {
            resolutions.Add(new XElement("resolution",
                new XElement("width", mode.Size.Width),
                new XElement("height", mode.Size.Height),
                new XElement("refresh_rate", 30)));
        }
        var doc = new XDocument(
            new XElement("vdd_settings",
                new XElement("monitors", new XElement("count", monitorCount)),
                new XElement("gpu", new XElement("friendlyname", gpuFriendlyName)),
                new XElement("global",
                    new XElement("g_refresh_rate", 60),
                    new XElement("g_refresh_rate", 30)),
                resolutions,
                new XElement("colour",
                    new XElement("SDR10bit", "false"),
                    new XElement("HDRPlus", "false"))));
        return doc.ToString();
    }

    public static string PowerShell(PanelModel jungle, PanelModel trofeo, string gpuFriendlyName)
    {
        var xml = Xml(jungle, trofeo, gpuFriendlyName);
        var gpu = VddCommands.SetGpu(gpuFriendlyName);
        return string.Join('\n',
        [
            "# Dual LCD virtual monitors for Wallpaper Engine.",
            "# Driver: VirtualDrivers/Virtual-Display-Driver (signed, no test signing).",
            "# https://github.com/VirtualDrivers/Virtual-Display-Driver/releases",
            "# This script only writes C:\\VirtualDisplayDriver\\vdd_settings.xml.",
            "# It does not download or install a kernel driver.",
            "",
            @"$ErrorActionPreference = 'Stop'",
            @"$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())",
            @"if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {",
            $"    Write-Error 'Run this script from an elevated PowerShell so it can write {AppIdentity.SettingsXml}.'",
            "}",
            "",
            @"$driverRoot = 'C:\VirtualDisplayDriver'",
            @"$dest = Join-Path $driverRoot 'vdd_settings.xml'",
            @"if (-not (Test-Path $driverRoot)) {",
            "    Write-Host 'Virtual Display Driver is not installed in C:\\VirtualDisplayDriver.'",
            "    Write-Host 'Install the signed driver from Virtual Driver Control, then re-run this script.'",
            "    exit 2",
            "}",
            "if ((Test-Path $dest) -and -not (Test-Path ($dest + '.dual-lcd-backup'))) {",
            "    Copy-Item $dest ($dest + '.dual-lcd-backup')",
            "    Write-Host \"Backed up the existing settings once to $dest.dual-lcd-backup\"",
            "}",
            "",
            @"$xml = @'",
            xml,
            "'@",
            "[IO.File]::WriteAllText($dest, $xml, (New-Object System.Text.UTF8Encoding $false))",
            @"Write-Host ""Wrote $dest""",
            $"Write-Host 'GPU is pinned to {gpuFriendlyName.Replace("'", "''")}. Integrated adapters are not used when a discrete RTX or Radeon is present.'",
            "Write-Host 'SDR 8-bit is pinned (HDRPlus and SDR10bit are false).'",
            "Write-Host 'After the file is in place, Dual LCD sends these UTF-16 pipe commands:'",
            $"Write-Host '  {gpu.Replace("'", "''")}'",
            $"Write-Host '  {VddCommands.SetDisplayCount(2)}'",
            $"Write-Host '  {VddCommands.ReloadDriver}'",
            $"Write-Host 'Pipe: {AppIdentity.PipeName}'",
            "",
        ]);
    }

    private static void Add(List<VirtualMode> list, PanelModel panel)
    {
        if (panel.Id == "trofeo-11.3")
        {
            foreach (var height in PanelCatalog.Trofeo113Heights)
            {
                var native = new SizePx(1920, height);
                var doubled = new SizePx(3840, height * 2);
                list.Add(new VirtualMode($"{panel.Product} {native}", native, 30, height != 440));
                list.Add(new VirtualMode($"{panel.Product} {doubled}", doubled, 30, true));
            }
            return;
        }
        list.Add(new VirtualMode(panel.Product, panel.VirtualMonitor, 60, false));
        list.Add(new VirtualMode(panel.Product, panel.VirtualMonitor, 30, false));
        list.Add(new VirtualMode(panel.Product + " 2×", panel.VirtualFallback, 60, true));
        list.Add(new VirtualMode(panel.Product + " 2×", panel.VirtualFallback, 30, true));
    }
}

public static class CornerLock
{
    /// <summary>
    /// Places a virtual monitor so it overlaps the primary by a single pixel at the
    /// bottom-right corner. The pointer cannot travel onto it along an edge.
    /// </summary>
    public static (int X, int Y) Touch(int primaryRight, int primaryBottom) =>
        (primaryRight, primaryBottom);

    public static IReadOnlyList<(int X, int Y)> Plan(IReadOnlyList<(int X, int Y, int W, int H)> physical, IReadOnlyList<SizePx> virtualSizes)
    {
        int right = 0;
        int bottom = 0;
        foreach (var rect in physical)
        {
            right = Math.Max(right, rect.X + rect.W);
            bottom = Math.Max(bottom, rect.Y + rect.H);
        }
        var placed = new List<(int X, int Y)>();
        int x = right;
        int y = bottom;
        foreach (var size in virtualSizes)
        {
            placed.Add((x, y));
            x += size.Width;
            y += size.Height;
        }
        return placed;
    }

    /// <summary>
    /// Fallback when Windows will not keep corner-only contact: the first virtual screen sits
    /// right of the physical desktop on the bottom row, the next ones edge-adjacent to it.
    /// </summary>
    public static IReadOnlyList<(int X, int Y)> EdgePlan(IReadOnlyList<(int X, int Y, int W, int H)> physical, IReadOnlyList<SizePx> virtualSizes)
    {
        int right = 0;
        int bottom = 0;
        foreach (var rect in physical)
        {
            right = Math.Max(right, rect.X + rect.W);
            bottom = Math.Max(bottom, rect.Y + rect.H);
        }
        var placed = new List<(int X, int Y)>();
        int x = right;
        foreach (var size in virtualSizes)
        {
            placed.Add((x, Math.Max(0, bottom - size.Height)));
            x += size.Width;
        }
        return placed;
    }

    public static bool Matches(IReadOnlyList<(int X, int Y)> wanted, IReadOnlyList<(int X, int Y)> actual) =>
        wanted.Count == actual.Count && wanted.Zip(actual).All(pair => pair.First == pair.Second);

    public static bool TouchesWithoutOverlap(int primaryRight, int primaryBottom, int virtualWidth, int virtualHeight)
    {
        var (x, y) = Touch(primaryRight, primaryBottom);
        int overlapW = Math.Min(primaryRight, x + virtualWidth) - Math.Max(0, x);
        int overlapH = Math.Min(primaryBottom, y + virtualHeight) - Math.Max(0, y);
        bool sharesCorner = x == primaryRight && y == primaryBottom;
        return sharesCorner && overlapW <= 0 && overlapH <= 0 && virtualWidth > 0 && virtualHeight > 0;
    }
}

public static class CapturePacer
{
    public const int MinPushFps = 15;
    public const int MaxPushFps = 30;

    public static bool ContentChanged(ulong? previousHash, ulong hash, DateTimeOffset lastPush, DateTimeOffset now, int maxFps = MaxPushFps)
    {
        if (previousHash != hash)
            return now - lastPush >= TimeSpan.FromSeconds(1.0 / Math.Clamp(maxFps, 1, MaxPushFps));
        return false;
    }

    public static bool ResendDue(DateTimeOffset lastWrite, DateTimeOffset now, TimeSpan keepalive) =>
        lastWrite == default || now - lastWrite >= keepalive;

    public static bool ShouldEncode(ulong? previousHash, ulong hash, DateTimeOffset lastPush, DateTimeOffset now, TimeSpan keepalive, int maxFps = MaxPushFps)
    {
        if (ContentChanged(previousHash, hash, lastPush, now, maxFps))
            return true;
        if (previousHash == hash)
            return ResendDue(lastPush, now, keepalive);
        return false;
    }
}
