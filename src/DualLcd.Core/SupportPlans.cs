using System.Text;
using System.Xml.Linq;

namespace DualLcd.Core;

public sealed record PawnIoStatus(bool Installed, string? Version, bool MeetsMinimum, string Message);

public static class PawnIoPolicy
{
    public static readonly Version Minimum = new(2, 2, 0);

    public static PawnIoStatus Evaluate(bool installed, string? version)
    {
        if (!installed)
        {
            return new PawnIoStatus(false, version, false,
                "PawnIO is not installed. CPU temperature and clocks need it. Nvidia and AMD GPU sensors still come from LibreHardwareMonitor's user-mode driver path (nvapi64.dll / nvml.dll) or ADLX. Silent install, after you accept the PawnIO license: PawnIO_setup.exe -install -silent");
        }
        if (!Version.TryParse(Normalize(version), out var parsed))
        {
            return new PawnIoStatus(true, version, false,
                "PawnIO is installed but its version could not be read. 2.2.0 or newer is required; 2.1.0 breaks Ryzen 7 7800X3D clocks.");
        }
        if (parsed < Minimum)
        {
            return new PawnIoStatus(true, parsed.ToString(), false,
                $"PawnIO {parsed} is too old for {CpuLabel}. Install 2.2.0 or newer. 2.1.0 reports bad clocks.");
        }
        return new PawnIoStatus(true, parsed.ToString(), true, $"PawnIO {parsed} is new enough for the {CpuLabel}.");
    }

    public static string CpuLabel { get; set; } = "detected CPU";

    private static string Normalize(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return "";
        var chars = version.Trim().TakeWhile(c => char.IsDigit(c) || c == '.').ToArray();
        return new string(chars);
    }
}

public static class GpuTemperatures
{
    /// <summary>
    /// 0 is the RTX 50 hotspot sentinel. 255 is the OEM Blackwell memory sentinel.
    /// Anything above 150 °C, or NaN, is not a temperature.
    /// </summary>
    public static double? Sanitize(double? celsius)
    {
        if (celsius is not double value || double.IsNaN(value) || double.IsInfinity(value))
            return null;
        if (value <= 0 || value == 255 || value > 150)
            return null;
        return value;
    }

    public static string Format(double? celsius) =>
        Sanitize(celsius) is double value ? $"{value:0}°" : "—";

    public static double? Finite(double? value, double min, double max)
    {
        if (value is not double number || double.IsNaN(number) || double.IsInfinity(number))
            return null;
        if (number < min || number > max)
            return null;
        return number;
    }
}

public static class TelemetryMerge
{
    public static TelemetrySnapshot ApplyGpu(TelemetrySnapshot baseSample, GpuSensors? gpu)
    {
        if (gpu is not { Ok: true })
            return baseSample;
        var core = GpuTemperatures.Sanitize(gpu.CoreTempC);
        var hotspot = GpuTemperatures.Sanitize(gpu.HotspotTempC);
        var memory = GpuTemperatures.Sanitize(gpu.MemoryTempC);
        return baseSample with
        {
            GpuCoreTempC = core,
            GpuTempC = core,
            GpuHotspotTempC = hotspot,
            GpuHotspotC = hotspot,
            GpuMemoryTempC = memory,
            GpuUsagePercent = gpu.UtilPct ?? baseSample.GpuUsagePercent,
            GpuVramUsedMb = gpu.VramUsedMb ?? baseSample.GpuVramUsedMb,
            GpuVramTotalMb = gpu.VramTotalMb is > 0 ? gpu.VramTotalMb.Value : baseSample.GpuVramTotalMb,
            GpuClockMhz = gpu.CoreClockMhz ?? baseSample.GpuClockMhz,
            GpuMemoryClockMhz = gpu.MemClockMhz ?? 0,
            GpuPowerW = gpu.PowerW,
            GpuBoardPowerW = gpu.PowerW ?? 0,
            GpuPowerPct = gpu.PowerPct,
            GpuFanRpm = gpu.FanRpm ?? baseSample.GpuFanRpm,
            GpuFanPct = gpu.FanPct,
            GpuSource = gpu.Source,
            GpuName = string.IsNullOrWhiteSpace(gpu.Name) ? baseSample.GpuName : gpu.Name,
            GpuVendor = gpu.Vendor == GpuVendor.Unknown ? baseSample.GpuVendor : gpu.Vendor,
        };
    }
}

/// <summary>
/// Nvidia RTX 30/40/50: LibreHardwareMonitor 0.9.6 with the GPU enabled. It already
/// talks to nvapi64.dll and nvml.dll. AMD prefers ADLX, then the same library.
/// Performance counters are the last resort.
/// </summary>
public static class GpuTelemetryChain
{
    public static GpuSensors? Select(GpuVendor vendor, GpuSensors? lhm, GpuSensors? adlx, GpuSensors? counters)
    {
        GpuSensors?[] order = vendor switch
        {
            GpuVendor.Nvidia => [lhm, counters],
            GpuVendor.Amd => [adlx, lhm, counters],
            _ => [lhm, adlx, counters],
        };
        return order.FirstOrDefault(s => s is { Ok: true });
    }
}

/// <summary>
/// LHM 0.9.6 caches an NVML handle. After a driver reset or wake that handle
/// crashes the next read, so the session is closed and opened again.
/// </summary>
public sealed class LhmSessionPolicy
{
    public bool IsOpen { get; private set; }
    public bool Stale { get; private set; }
    public int OpenCount { get; private set; }

    public void MarkOpen()
    {
        IsOpen = true;
        Stale = false;
        OpenCount++;
    }

    public void MarkClosed() => IsOpen = false;

    public void OnWake() => Stale = true;

    public void OnGpuDropout()
    {
        Stale = true;
        IsOpen = false;
    }

    public bool ShouldReopen(bool gpuPresent) => gpuPresent && (Stale || !IsOpen);
}

public static class GpuPower
{
    /// <summary>After sleep, package watts often come back null. NVAPI power percent still moves.</summary>
    public static GpuSensors WithPowerFallback(GpuSensors sensors, double? nvapiPowerPct)
    {
        if (sensors.PowerW is not null || nvapiPowerPct is not double pct)
            return sensors;
        if (double.IsNaN(pct) || pct < 0 || pct > 100)
            return sensors;
        var source = sensors.Source.Contains("nvapi-power", StringComparison.Ordinal)
            ? sensors.Source
            : sensors.Source + "+nvapi-power";
        return sensors with { PowerPct = pct, Source = source };
    }
}

public static class HwinfoGpuOverride
{
    public static GpuSensors Apply(GpuSensors sensors, IReadOnlyList<HwinfoReading> readings, bool enabled)
    {
        if (!enabled || readings.Count == 0)
            return sensors;
        var hotspot = BestTemp(readings, static label =>
            label.Contains("hot spot", StringComparison.OrdinalIgnoreCase)
            || label.Contains("hotspot", StringComparison.OrdinalIgnoreCase));
        var memory = BestTemp(readings, static label =>
            label.Contains("memory", StringComparison.OrdinalIgnoreCase)
            && (label.Contains("temp", StringComparison.OrdinalIgnoreCase)
                || label.Contains("junction", StringComparison.OrdinalIgnoreCase)));
        return sensors with
        {
            HotspotTempC = hotspot ?? sensors.HotspotTempC,
            MemoryTempC = memory ?? sensors.MemoryTempC,
            Source = hotspot is not null || memory is not null
                ? sensors.Source + "+hwinfo"
                : sensors.Source,
        };
    }

    private static double? BestTemp(IReadOnlyList<HwinfoReading> readings, Func<string, bool> match)
    {
        double? best = null;
        foreach (var reading in readings)
        {
            if (!match(reading.Label))
                continue;
            var clean = GpuTemperatures.Sanitize(reading.Value);
            if (clean is double value && (best is null || value > best))
                best = value;
        }
        return best;
    }
}

public sealed record HwinfoReading(string Label, string Unit, double Value, int Type, int SensorIndex = 0);

public static class HwinfoMemory
{
    public const uint Signature = 0x53695748;
    public const string MappingName = @"Global\HWiNFO_SENS_SM2";

    public static bool TryParse(ReadOnlySpan<byte> buffer, out IReadOnlyList<HwinfoReading> readings)
    {
        readings = Array.Empty<HwinfoReading>();
        if (buffer.Length < 44)
            return false;
        uint signature = BitConverter.ToUInt32(buffer);
        if (signature != Signature)
            return false;
        uint offset = BitConverter.ToUInt32(buffer.Slice(32));
        uint element = BitConverter.ToUInt32(buffer.Slice(36));
        uint count = BitConverter.ToUInt32(buffer.Slice(40));
        if (element < 32 || count > 10_000)
            return false;
        var list = new List<HwinfoReading>();
        for (uint i = 0; i < count; i++)
        {
            long start = offset + (long)i * element;
            if (start < 0 || start + element > buffer.Length)
                break;
            var slice = buffer.Slice((int)start, (int)element);
            int type = BitConverter.ToInt32(slice);
            int sensorIndex = slice.Length >= 8 ? BitConverter.ToInt32(slice.Slice(4)) : 0;
            string label = ReadAscii(slice.Slice(12, Math.Min(128, slice.Length - 12)));
            string unit = slice.Length >= 12 + 128 + 128 + 16
                ? ReadAscii(slice.Slice(12 + 128 + 128, 16))
                : "";
            double value = slice.Length >= 12 + 128 + 128 + 16 + 8
                ? BitConverter.ToDouble(slice.Slice(12 + 128 + 128 + 16, 8))
                : 0;
            if (!string.IsNullOrWhiteSpace(label))
                list.Add(new HwinfoReading(label, unit, value, type, sensorIndex));
        }
        readings = list;
        return true;
    }

    public static bool TrySelect(ReadOnlySpan<byte> buffer, DateTimeOffset now, string gpuName, out IReadOnlyList<HwinfoReading> readings, out string note)
    {
        readings = Array.Empty<HwinfoReading>();
        note = "HWiNFO shared memory off";
        if (!TryParse(buffer, out var parsed))
            return false;
        uint poll = BitConverter.ToUInt32(buffer.Slice(12));
        var polled = DateTimeOffset.FromUnixTimeSeconds(poll);
        if (now - polled > TimeSpan.FromSeconds(5))
        {
            note = "HWiNFO poll is stale.";
            return false;
        }
        var sensors = ReadSensors(buffer);
        if (string.IsNullOrWhiteSpace(gpuName))
        {
            note = "no GPU name";
            return true;
        }
        if (sensors.Count > 0)
        {
            var ids = sensors
                .Where(s => s.Name.Contains(gpuName, StringComparison.OrdinalIgnoreCase))
                .Select(s => s.Index)
                .ToHashSet();
            readings = parsed.Where(r => r.Type == 1 && ids.Contains(r.SensorIndex)).ToArray();
        }
        else
        {
            readings = parsed.Where(r => r.Type == 1 && r.Label.Contains(gpuName, StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        note = "";
        return true;
    }

    public static List<(int Index, string Name)> ReadSensors(ReadOnlySpan<byte> buffer)
    {
        var list = new List<(int, string)>();
        if (buffer.Length < 32)
            return list;
        uint offset = BitConverter.ToUInt32(buffer.Slice(20));
        uint element = BitConverter.ToUInt32(buffer.Slice(24));
        uint count = BitConverter.ToUInt32(buffer.Slice(28));
        if (offset == 0 || element < 16 || count == 0 || count > 10_000)
            return list;
        for (uint i = 0; i < count; i++)
        {
            long start = offset + (long)i * element;
            if (start < 0 || start + 16 > buffer.Length)
                break;
            int index = (int)i;
            int nameLen = Math.Min(128, (int)element - 8);
            if (nameLen <= 0 || start + 8 + nameLen > buffer.Length)
                break;
            string name = ReadAscii(buffer.Slice((int)start + 8, nameLen));
            if (!string.IsNullOrWhiteSpace(name))
                list.Add((index, name));
        }
        return list;
    }

    private static string ReadAscii(ReadOnlySpan<byte> bytes)
    {
        int n = bytes.IndexOf((byte)0);
        if (n < 0)
            n = bytes.Length;
        return Encoding.Latin1.GetString(bytes[..n]).Trim();
    }
}

public static class AutostartPlan
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private static XElement El(string name, params object[] content) => new(Ns + name, content);

    public static string TaskXml(string exePath, bool highest)
    {
        var runLevel = highest ? "HighestAvailable" : "LeastPrivilege";
        var exe = new XText(exePath);
        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-16", null),
            El("Task",
                new XAttribute("version", "1.2"),
                El("Triggers",
                    El("LogonTrigger",
                        El("Enabled", "true"),
                        El("Delay", "PT3S"))),
                El("Principals",
                    El("Principal",
                        El("RunLevel", runLevel))),
                El("Settings",
                    El("MultipleInstancesPolicy", "IgnoreNew"),
                    El("DisallowStartIfOnBatteries", "false"),
                    El("StopIfGoingOnBatteries", "false"),
                    El("ExecutionTimeLimit", "PT0S"),
                    El("RestartOnFailure",
                        El("Interval", "PT1M"),
                        El("Count", "3"))),
                El("Actions",
                    El("Exec",
                        El("Command", exe),
                        El("Arguments", "--startup")))));
        return doc.Declaration + Environment.NewLine + doc.ToString();
    }

    public static byte[] TaskXmlUtf16(string exePath, bool highest)
    {
        var text = TaskXml(exePath, highest);
        var body = Encoding.Unicode.GetBytes(text);
        var bom = new byte[] { 0xFF, 0xFE };
        var all = new byte[bom.Length + body.Length];
        bom.CopyTo(all, 0);
        body.CopyTo(all, bom.Length);
        return all;
    }
}

public static class DiagnosticsReport
{
    public static string Build(
        DateTimeOffset now,
        bool simulation,
        string junglePhase,
        string trofeoPhase,
        PawnIoStatus pawn,
        IEnumerable<string> processes,
        IEnumerable<string> notes)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{AppIdentity.Product} diagnostics");
        sb.AppendLine(now.ToString("u"));
        sb.AppendLine($"Process: {AppIdentity.ProcessName}");
        sb.AppendLine($"Simulation: {simulation}");
        sb.AppendLine($"Jungle Leopard: {junglePhase}");
        sb.AppendLine($"Trofeo: {trofeoPhase}");
        sb.AppendLine($"LibreHardwareMonitorLib pin: {AppIdentity.LhmPackageVersion} (PawnIO, not WinRing0)");
        sb.AppendLine($"PawnIO: {pawn.Message}");
        sb.AppendLine("Processes of interest:");
        foreach (var name in processes.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (VendorLock.Find(ScreenFamily.JungleLeopard, [name]) != null
                || VendorLock.Find(ScreenFamily.Trofeo, [name]) != null)
                sb.AppendLine("  " + name);
        }
        sb.AppendLine("Notes:");
        foreach (var note in notes)
            sb.AppendLine("  " + note);
        sb.AppendLine("Dual LCD does not kill vendor apps unless you click Close It Completely. Use Release device to drop our handle.");
        return sb.ToString();
    }
}
