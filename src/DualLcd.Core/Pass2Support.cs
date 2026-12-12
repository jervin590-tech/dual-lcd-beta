namespace DualLcd.Core;

public sealed record CpuSensors(string Name, double? TempC, double? LoadPct, double? ClockMhz, double? PowerW);

public static class LhmCpuMapper
{
    public static CpuSensors Map(string hardwareName, IEnumerable<(string Kind, string Name, float Value)> sensors)
    {
        var list = sensors.ToList();
        double? Exact(string kind, string name) => list
            .Where(s => s.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase) && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Select(s => (double?)s.Value)
            .FirstOrDefault();
        var clocks = list
            .Where(s => s.Kind.Equals("Clock", StringComparison.OrdinalIgnoreCase) && s.Name.StartsWith("Core #", StringComparison.OrdinalIgnoreCase))
            .Select(s => (double)s.Value)
            .ToArray();
        return new CpuSensors(
            hardwareName,
            GpuTemperatures.Sanitize(Exact("Temperature", "Core (Tctl/Tdie)") ?? Exact("Temperature", "CPU Package") ?? Exact("Temperature", "Core Max")),
            GpuTemperatures.Finite(Exact("Load", "CPU Total"), 0, 100),
            clocks.Length == 0 ? null : clocks.Max(),
            GpuTemperatures.Finite(Exact("Power", "Package"), 0, 500));
    }
}

public static class NetRate
{
    public static (double UpMBps, double DownMBps) Compute(long previousIn, long previousOut, long currentIn, long currentOut, double seconds)
    {
        if (seconds <= 0)
            return (0, 0);
        double up = Math.Max(0, (currentOut - previousOut) / seconds / 1_000_000d);
        double down = Math.Max(0, (currentIn - previousIn) / seconds / 1_000_000d);
        return (up, down);
    }
}

public static class GpuEngineAggregator
{
    public static double Sum(IEnumerable<(string Instance, double Value)> samples, string? luid)
    {
        double total = 0;
        foreach (var sample in samples)
        {
            if (!sample.Instance.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrEmpty(luid) && !sample.Instance.Contains(luid, StringComparison.OrdinalIgnoreCase))
                continue;
            if (double.IsFinite(sample.Value))
                total += sample.Value;
        }
        return Math.Clamp(total, 0, 100);
    }
}

public sealed record DisplayOutput(string GdiName, string Adapter, string Monitor, int Index, int Width, int Height, bool Primary);

public static class OutputSelector
{
    public static int? Pick(IReadOnlyList<DisplayOutput> outputs, int width, int height) =>
        Pick(outputs, width, height, new HashSet<int>());

    public static int? Pick(IReadOnlyList<DisplayOutput> outputs, int width, int height, IReadOnlySet<int> exclude)
    {
        int? virtualAny = null;
        int? exactFree = null;
        foreach (var output in outputs)
        {
            if (output.Primary || exclude.Contains(output.Index))
                continue;
            bool virtualOutput = IsVirtualName(output.Monitor) || IsVirtualName(output.Adapter);
            bool exact = output.Width == width && output.Height == height;
            if (virtualOutput && exact)
                return output.Index;
            if (virtualOutput && virtualAny == null)
                virtualAny = output.Index;
            if (exact && exactFree == null)
                exactFree = output.Index;
        }
        return virtualAny ?? exactFree;
    }

    public static bool IsVirtualName(string text) =>
        text.Contains("Virtual Display Driver", StringComparison.OrdinalIgnoreCase)
        || text.Contains("MttVDD", StringComparison.OrdinalIgnoreCase)
        || text.Contains("IddSampleDriver", StringComparison.OrdinalIgnoreCase);
}

public sealed class VddCoordinator
{
    private string? _gpu;
    private int _count = -1;
    public int Sends { get; private set; }
    public int Failures { get; private set; }

    public bool OnGpu(string name, Action<string> send, int displayCount = 2)
    {
        if (displayCount <= 0)
            return true;
        if (string.Equals(_gpu, name, StringComparison.Ordinal) && _count == displayCount)
            return true;
        try
        {
            send("SETGPU \"" + name + "\"");
            send("SETDISPLAYCOUNT " + displayCount);
            send("RELOAD_DRIVER");
            _gpu = name;
            _count = displayCount;
            Sends += 3;
            return true;
        }
        catch (Exception)
        {
            Failures++;
            return false;
        }
    }
}

public static class VendorCloser
{
    public static IReadOnlyList<string> Targets(IEnumerable<string> processes, ScreenFamily family) =>
        Targets(processes, family, false);

    public static IReadOnlyList<string> Targets(IEnumerable<string> processes, ScreenFamily family, bool includeShared)
    {
        var hits = new List<string>();
        foreach (var name in processes)
        {
            if (!includeShared && VendorLock.SharedProcesses.Contains(name, StringComparer.OrdinalIgnoreCase))
                continue;
            if (VendorLock.Find(family, [name], includeShared) != null)
                hits.Add(name);
        }
        return hits;
    }
}

public static class HwinfoMutex
{
    public static bool TryHold(Mutex mutex, int milliseconds, out IDisposable? hold)
    {
        bool owned = false;
        try
        {
            owned = mutex.WaitOne(milliseconds);
        }
        catch (AbandonedMutexException)
        {
            owned = true;
        }
        if (!owned)
        {
            hold = null;
            return false;
        }
        hold = new Release(mutex);
        return true;
    }

    private sealed class Release(Mutex mutex) : IDisposable
    {
        public void Dispose() => mutex.ReleaseMutex();
    }
}

