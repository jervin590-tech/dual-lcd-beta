namespace DualLcd.Core;

/// <summary>
/// Exact LibreHardwareMonitor 0.9.6 GPU sensor names. The last sensor of a
/// type does not win, and D3D shared memory is never treated as VRAM.
/// </summary>
public static class LhmGpuMapper
{
    public static GpuSensors Map(IEnumerable<(string Kind, string Name, float Value)> sensors, string gpuName, GpuVendor vendor)
    {
        var list = sensors.ToList();
        double? Exact(string kind, string name)
        {
            foreach (var sensor in list)
            {
                if (sensor.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase)
                    && sensor.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return sensor.Value;
            }
            return null;
        }

        var power = Exact("Power", "GPU Package") ?? Exact("Power", "GPU Power") ?? Exact("Power", "GPU Core");
        var used = Exact("SmallData", "GPU Memory Used") ?? Exact("SmallData", "D3D Dedicated Memory Used");
        var total = Exact("SmallData", "GPU Memory Total") ?? Exact("SmallData", "D3D Dedicated Memory Total");
        return new GpuSensors(
            true,
            "lhm",
            gpuName,
            vendor,
            GpuTemperatures.Sanitize(Exact("Temperature", "GPU Core")),
            GpuTemperatures.Sanitize(Exact("Temperature", "GPU Hot Spot")),
            GpuTemperatures.Sanitize(Exact("Temperature", "GPU Memory") ?? Exact("Temperature", "GPU Memory Junction")),
            GpuTemperatures.Finite(power, 0, 2000),
            GpuTemperatures.Finite(Exact("Load", "GPU Power"), 0, 100),
            GpuTemperatures.Finite(Exact("Fan", "GPU Fan") ?? Exact("Fan", "GPU Fan 1"), 0, 10000),
            GpuTemperatures.Finite(Exact("Control", "GPU Fan") ?? Exact("Control", "GPU Fan 1"), 0, 100),
            GpuTemperatures.Finite(Exact("Clock", "GPU Core"), 0, 10000),
            GpuTemperatures.Finite(Exact("Clock", "GPU Memory"), 0, 20000),
            GpuTemperatures.Finite(Exact("Load", "GPU Core"), 0, 100),
            used,
            total);
    }
}
