#if DUALLCD_WINDOWS
using System.IO.Ports;
using System.Management;
using System.Runtime.InteropServices;
using DualLcd.Core;
using DualLcd.Protocols;
using DualLcd.Rendering;
using DualLcd.Session;
using HidSharp;
using SkiaSharp;

namespace DualLcd.Platform.Windows;

/// <summary>Inbox usbser COM port. 2 Mbaud 8N1, DTR on, RTS off. No Zadig.</summary>
public sealed class SerialByteLink : IByteLink, IDisposable
{
    private readonly SerialPort _port;

    public SerialByteLink(string portName)
        : this(portName, HongtaiCodec.Baud, HongtaiCodec.DtrEnable, HongtaiCodec.RtsEnable)
    {
    }

    public SerialByteLink(string portName, int baud, bool dtr, bool rts)
    {
        _port = new SerialPort(portName, baud, Parity.None, HongtaiCodec.DataBits, StopBits.One)
        {
            Handshake = Handshake.None,
            DtrEnable = dtr,
            RtsEnable = rts,
            ReadTimeout = 50,
            WriteTimeout = HongtaiCodec.WriteTimeoutMs,
        };
        _port.Open();
        _port.DiscardInBuffer();
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        int chunk = HongtaiCodec.WriteChunk;
        for (int i = 0; i < data.Length; i += chunk)
        {
            int n = Math.Min(chunk, data.Length - i);
            _port.BaseStream.Write(data.Slice(i, n));
        }
    }

    private readonly byte[] _read = new byte[512];

    public int Read(Span<byte> buffer)
    {
        if (_port.BytesToRead <= 0)
            return 0;
        try
        {
            int want = Math.Min(buffer.Length, Math.Min(_read.Length, _port.BytesToRead));
            int n = _port.Read(_read, 0, want);
            if (n <= 0)
                return 0;
            _read.AsSpan(0, n).CopyTo(buffer);
            return n;
        }
        catch (TimeoutException)
        {
            return 0;
        }
    }

    public void DiscardInput() => _port.DiscardInBuffer();
    public void Dispose() => _port.Dispose();

    public static IReadOnlyList<(string Port, int Vid, int Pid)> ScanPortsWmi() => ScanPorts();

    public static IReadOnlyList<(string Port, int Vid, int Pid)> ScanPorts()
    {
        var found = new List<(string, int, int)>();
        using var searcher = new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE ClassGuid='{4d36e978-e325-11ce-bfc1-08002be10318}'");
        foreach (ManagementObject item in searcher.Get())
        {
            var pnp = item["PNPDeviceID"] as string ?? "";
            var caption = item["Name"] as string ?? "";
            int open = caption.LastIndexOf("(COM", StringComparison.OrdinalIgnoreCase);
            int close = caption.LastIndexOf(')');
            var port = open >= 0 && close > open ? caption[(open + 1)..close] : "";
            if (TryVidPid(pnp, out var vid, out var pid))
                found.Add((port, vid, pid));
        }
        return found;
    }

    public static bool TryVidPid(string pnp, out int vid, out int pid)
    {
        vid = pid = 0;
        var text = pnp.ToUpperInvariant();
        int v = text.IndexOf("VID_", StringComparison.Ordinal);
        int p = text.IndexOf("PID_", StringComparison.Ordinal);
        if (v < 0 || p < 0 || v + 8 > text.Length || p + 8 > text.Length)
            return false;
        return int.TryParse(text.Substring(v + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out vid)
            && int.TryParse(text.Substring(p + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out pid);
    }
}

/// <summary>0416:5302 HID. Each write is report id 0x00 plus 512 bytes. Never one large buffer.</summary>
public sealed class HidPanelLink : IDisposable
{
    private readonly HidStream _stream;

    public HidPanelLink(HidStream stream) => _stream = stream;

    public static HidPanelLink? TryOpen(int vid, int pid, out string? error)
    {
        error = null;
        var device = DeviceList.Local.GetHidDevices(vid, pid).FirstOrDefault();
        if (device == null)
        {
            error = "HID device was not found.";
            return null;
        }
        if (!device.TryOpen(out var stream))
        {
            error = "HID open failed. Another program has the Trofeo.";
            return null;
        }
        stream.ReadTimeout = 1000;
        stream.WriteTimeout = 1000;
        return new HidPanelLink(stream);
    }

    public void WriteReports(IEnumerable<byte[]> reports)
    {
        foreach (var report in reports)
            _stream.Write(report);
    }

    public byte[] Read(int length)
    {
        var buffer = new byte[Math.Max(length, _stream.CanRead ? length : length)];
        int n = _stream.Read(buffer, 0, buffer.Length);
        if (n > 1 && buffer[0] == 0x00 && buffer[1] == 0xDA)
            return buffer.AsSpan(1, n - 1).ToArray();
        return buffer.AsSpan(0, Math.Max(0, n)).ToArray();
    }

    public void Dispose() => _stream.Dispose();
}

public static class VddPipeClient
{
    public static string PipePath => AppIdentity.PipeName;

    public static byte[] Ping() => VddCommands.EncodeUtf16(VddCommands.Ping);
    public static byte[] Reload() => VddCommands.EncodeUtf16(VddCommands.ReloadDriver);
    public static byte[] DisplayCount(int count) => VddCommands.EncodeUtf16(VddCommands.SetDisplayCount(count));
    public static byte[] Gpu(string friendlyName) => VddCommands.EncodeUtf16(VddCommands.SetGpu(friendlyName));
}

public static class PawnIoProbe
{
    public static PawnIoStatus Read()
    {
        var type = Type.GetType("LibreHardwareMonitor.PawnIo.PawnIo, LibreHardwareMonitorLib");
        if (type == null)
            return PawnIoPolicy.Evaluate(false, null);
        bool installed = false;
        string? version = null;
        try
        {
            installed = type.GetProperty("IsInstalled")?.GetValue(null) as bool? ?? false;
            version = type.GetProperty("Version")?.GetValue(null)?.ToString();
        }
        catch (Exception ex)
        {
            return new PawnIoStatus(false, null, false, "PawnIO could not be queried: " + ex.Message);
        }
        return PawnIoPolicy.Evaluate(installed, version);
    }
}

public static class PowerNative
{
    public const int DeviceNotifyCallback = 2;

    [DllImport("powrprof.dll", SetLastError = true)]
    public static extern int PowerRegisterSuspendResumeNotification(int flags, ref DeviceNotifySubscribeParameters recipient, out IntPtr registration);

    [StructLayout(LayoutKind.Sequential)]
    public struct DeviceNotifySubscribeParameters
    {
        public IntPtr Callback;
        public IntPtr Context;
    }
}

public static class DeviceNotifyNative
{
    public static readonly Guid Ports = new("86E0D1E0-8089-11D0-9CE4-08003E301F73");
    public static readonly Guid Hid = new("4D1E55B2-F16F-11CF-88CB-001111000030");
    public static readonly Guid UsbDevice = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");
    public const int WmDeviceChange = 0x0219;
    public const int DbtDeviceArrival = 0x8000;
    public const int DbtDeviceRemoveComplete = 0x8004;
}

/// <summary>
/// DXGI Desktop Duplication outline. The device is created on the adapter that owns the output.
/// Frames stay B8G8R8A8. ACCESS_LOST recreates the duplication. Unchanged frames are skipped by the pacer.
/// </summary>
public static class DxgiCaptureNotes
{
    public const int DxgiErrorAccessLost = unchecked((int)0x887A0026);
    public const int WmDisplayChange = 0x007E;
    public const string Format = "B8G8R8A8_UNORM";
}

public static class StartupTask
{
    public static string XmlFor(string exe, bool highest) => AutostartPlan.TaskXml(exe, highest);
}

/// <summary>
/// LibreHardwareMonitor 0.9.6 with IsGpuEnabled. RTX 30/40/50 are read through
/// nvapi64.dll and nvml.dll inside that library. This type does not open NVML itself.
/// Reopen() drops the cached handle after sleep or a driver reset.
/// </summary>
public sealed class LhmGpuSession : IDisposable
{
    private readonly LhmSessionPolicy _policy;
    private LibreHardwareMonitor.Hardware.Computer? _computer;
    private LibreHardwareMonitor.Hardware.IHardware? _chosen;
    private DateTimeOffset _reopenAt;

    public LhmGpuSession(LhmSessionPolicy? policy = null) => _policy = policy ?? new LhmSessionPolicy();

    public LhmSessionPolicy Policy => _policy;

    public void Reopen()
    {
        Close();
        _computer = new LibreHardwareMonitor.Hardware.Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = false,
            IsNetworkEnabled = false,
        };
        _computer.Open();
        _policy.MarkOpen();
    }

    public void Close()
    {
        _computer?.Close();
        _computer = null;
        _chosen = null;
        _policy.MarkClosed();
    }

    public void OnWake() => _policy.OnWake();

    public void OnGpuDropout()
    {
        _policy.OnGpuDropout();
        int wait = _policy.OpenCount switch { 0 or 1 => 5, 2 => 10, 3 => 30, _ => 60 };
        _reopenAt = DateTimeOffset.UtcNow.AddSeconds(wait);
        Close();
    }

    public GpuSensors? Read(string? preferName, double? nvapiPowerPct, IReadOnlyList<HwinfoReading>? hwinfo, bool useHwinfo)
    {
        if (_policy.ShouldReopen(true) && DateTimeOffset.UtcNow >= _reopenAt)
            Reopen();
        if (_computer == null)
            return null;
        if (_chosen != null && (preferName == null || _chosen.Name.Contains(preferName, StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                _chosen.Update();
            }
            catch (Exception)
            {
                OnGpuDropout();
                return null;
            }
            return MapChosen(_chosen, nvapiPowerPct, hwinfo, useHwinfo);
        }
        LibreHardwareMonitor.Hardware.IHardware? chosen = null;
        var sawGpu = false;
        foreach (var hardware in _computer.Hardware)
        {
            if (hardware.HardwareType is not (
                LibreHardwareMonitor.Hardware.HardwareType.GpuNvidia
                or LibreHardwareMonitor.Hardware.HardwareType.GpuAmd
                or LibreHardwareMonitor.Hardware.HardwareType.GpuIntel))
                continue;
            sawGpu = true;
            try
            {
                hardware.Update();
            }
            catch (Exception)
            {
                OnGpuDropout();
                return null;
            }
            if (preferName != null && hardware.Name.Contains(preferName, StringComparison.OrdinalIgnoreCase))
            {
                chosen = hardware;
                break;
            }
            if (chosen == null || GpuCatalog.Classify(hardware.Name).Discrete && !GpuCatalog.Classify(chosen.Name).Discrete)
                chosen = hardware;
        }
        if (!sawGpu)
        {
            OnGpuDropout();
            return null;
        }
        if (chosen == null)
            return null;
        _chosen = chosen;
        return MapChosen(chosen, nvapiPowerPct, hwinfo, useHwinfo);
    }

    private static GpuSensors MapChosen(LibreHardwareMonitor.Hardware.IHardware chosen, double? nvapiPowerPct, IReadOnlyList<HwinfoReading>? hwinfo, bool useHwinfo)
    {
        var vendor = chosen.HardwareType switch
        {
            LibreHardwareMonitor.Hardware.HardwareType.GpuNvidia => GpuVendor.Nvidia,
            LibreHardwareMonitor.Hardware.HardwareType.GpuAmd => GpuVendor.Amd,
            _ => GpuVendor.Intel,
        };
        var rows = new List<(string Kind, string Name, float Value)>();
        foreach (var sensor in chosen.Sensors)
        {
            if (sensor.Value is float raw)
                rows.Add((sensor.SensorType.ToString(), sensor.Name, raw));
        }
        var sensors = LhmGpuMapper.Map(rows, chosen.Name, vendor) with { Source = "lhm" };
        sensors = GpuPower.WithPowerFallback(sensors, nvapiPowerPct);
        return hwinfo == null ? sensors : HwinfoGpuOverride.Apply(sensors, hwinfo, useHwinfo);
    }

    public CpuSensors? ReadCpu()
    {
        if (_computer == null)
            return null;
        foreach (var hardware in _computer.Hardware)
        {
            if (hardware.HardwareType != LibreHardwareMonitor.Hardware.HardwareType.Cpu)
                continue;
            try { hardware.Update(); } catch (Exception) { return null; }
            var rows = hardware.Sensors
                .Where(s => s.Value is float)
                .Select(s => (s.SensorType.ToString(), s.Name, s.Value!.Value))
                .ToArray();
            return LhmCpuMapper.Map(hardware.Name, rows);
        }
        return null;
    }

    public void Dispose() => Close();
}
#endif
