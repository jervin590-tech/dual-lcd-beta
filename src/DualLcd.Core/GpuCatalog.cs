namespace DualLcd.Core;

/// <summary>
/// Picks the discrete GPU the virtual displays should use.
/// An AMD Ryzen iGPU is named "Radeon Graphics" and must lose to an RTX or Radeon RX.
/// </summary>
public static class GpuCatalog
{
    public static GpuAdapter Classify(string name)
    {
        var vendor = VendorOf(name);
        var discrete = vendor switch
        {
            GpuVendor.Nvidia => !IsIntegrated(name),
            GpuVendor.Amd => !IsAmdIntegrated(name),
            GpuVendor.Intel => IsIntelDiscrete(name),
            _ => false,
        };
        return new GpuAdapter(name.Trim(), vendor, discrete);
    }

    public static GpuAdapter? Select(IReadOnlyList<GpuAdapter> adapters, string? userChoice)
    {
        if (adapters.Count == 0)
            return null;
        if (!string.IsNullOrWhiteSpace(userChoice))
        {
            var chosen = adapters.FirstOrDefault(a =>
                string.Equals(a.Name, userChoice, StringComparison.OrdinalIgnoreCase));
            if (chosen != null)
                return chosen;
        }
        return adapters.FirstOrDefault(a => a.Discrete)
            ?? adapters.FirstOrDefault(a => a.Vendor is GpuVendor.Nvidia or GpuVendor.Amd)
            ?? adapters[0];
    }

    public static GpuVendor VendorOf(string name)
    {
        if (name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
            || name.Contains("GeForce", StringComparison.OrdinalIgnoreCase)
            || name.Contains("RTX", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Quadro", StringComparison.OrdinalIgnoreCase))
            return GpuVendor.Nvidia;
        if (name.Contains("Radeon", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AMD", StringComparison.OrdinalIgnoreCase))
            return GpuVendor.Amd;
        if (name.Contains("Intel", StringComparison.OrdinalIgnoreCase)
            || name.Contains("UHD", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Iris", StringComparison.OrdinalIgnoreCase))
            return GpuVendor.Intel;
        return GpuVendor.Unknown;
    }

    public static bool IsAmdIntegrated(string name)
    {
        if (!name.Contains("Radeon", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("AMD", StringComparison.OrdinalIgnoreCase))
            return false;
        if (name.Contains("RX", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Pro", StringComparison.OrdinalIgnoreCase)
            || name.Contains("VII", StringComparison.OrdinalIgnoreCase))
            return false;
        return name.Contains("Graphics", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Raphael", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Phoenix", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Rembrandt", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsIntelDiscrete(string name) =>
        name.Contains("Arc", StringComparison.OrdinalIgnoreCase)
        && !name.Contains("Arc Graphics", StringComparison.OrdinalIgnoreCase);

    public static bool IsIntegrated(string name) =>
        IsAmdIntegrated(name)
        || name.Contains("Intel", StringComparison.OrdinalIgnoreCase)
        || name.Contains("UHD", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Iris", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase);
}
