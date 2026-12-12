#if DUALLCD_WINDOWS
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DualLcd.Core;
using DualLcd.Session;

namespace DualLcd.Platform.Windows;

/// <summary>
/// Find My Screen on Windows: SetupAPI over the Ports class and every present USB device (VID/PID,
/// port name, driver service, problem code), which vendor app may hold it, and serial probe ports.
/// </summary>
public sealed class ScreenFinderService : IScreenInventory
{
    private static readonly Guid PortsClass = new("4D36E978-E325-11CE-BFC1-08002BE10318");
    private static readonly int[] InterestingVids = [0x33C3, 0x0416, 0x1A86, 0xA108];

    public IReadOnlyList<FinderDevice> Enumerate()
    {
        var holders = RunningVendorApps();
        var list = new List<FinderDevice>();
        foreach (var device in Read(PortsClass, null, Present))
        {
            if (!TryVidPid(device.HardwareIds, out var vid, out var pid) || !InterestingVids.Contains(vid))
                continue;
            list.Add(new FinderDevice(vid, pid, device.Port, string.IsNullOrWhiteSpace(device.Service) ? "usbser" : device.Service, device.Problem, device.InstanceId, Holder(vid, holders)));
        }
        foreach (var device in Read(null, "USB", Present | AllClasses))
        {
            if (device.InstanceId.Contains("&MI_", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!TryVidPid(device.HardwareIds, out var vid, out var pid) || !InterestingVids.Contains(vid))
                continue;
            if (list.Any(d => d.Vid == vid && d.Pid == pid))
                continue;
            list.Add(new FinderDevice(vid, pid, null, device.Service, device.Problem, device.InstanceId, Holder(vid, holders)));
        }
        return list;
    }

    public IProbePort OpenProbe(string port, SerialStep step) => new SerialProbePort(new SerialByteLink(port, step.Baud, step.Dtr, step.Rts));

    private sealed class SerialProbePort(SerialByteLink link) : IProbePort
    {
        public void Write(ReadOnlySpan<byte> data) => link.Write(data);
        public int Read(Span<byte> buffer) => link.Read(buffer);
        public void DiscardInput() => link.DiscardInput();
        public void Dispose() => link.Dispose();
    }

    private static string? Holder(int vid, IReadOnlyList<string> running)
    {
        var family = vid == 0x0416 ? ScreenFamily.Trofeo : ScreenFamily.JungleLeopard;
        return VendorLock.Find(family, running);
    }

    private static IReadOnlyList<string> RunningVendorApps()
    {
        var names = new List<string>();
        foreach (var needle in VendorLock.JungleProcesses.Concat(VendorLock.TrofeoProcesses))
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(needle))
                {
                    names.Add(p.ProcessName);
                    p.Dispose();
                }
            }
            catch (InvalidOperationException)
            {
            }
        }
        return names;
    }

    private static bool TryVidPid(IReadOnlyList<string> ids, out int vid, out int pid)
    {
        vid = pid = 0;
        foreach (var id in ids)
            if (SerialByteLink.TryVidPid(id, out vid, out pid))
                return true;
        return false;
    }

    private const uint Present = 0x2;
    private const uint AllClasses = 0x4;

    private sealed record RawDevice(string InstanceId, IReadOnlyList<string> HardwareIds, string Service, int Problem, string? Port);

    private static List<RawDevice> Read(Guid? classGuid, string? enumerator, uint flags)
    {
        var list = new List<RawDevice>();
        IntPtr set;
        if (classGuid is { } g)
        {
            var guid = g;
            set = SetupDiGetClassDevsW(ref guid, enumerator, IntPtr.Zero, flags);
        }
        else
            set = SetupDiGetClassDevsAll(IntPtr.Zero, enumerator, IntPtr.Zero, flags);
        if (set == new IntPtr(-1) || set == IntPtr.Zero)
            return list;
        try
        {
            var data = new SpDevinfoData { Size = Marshal.SizeOf<SpDevinfoData>() };
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                var ids = Encoding.Unicode.GetString(Property(set, ref data, 1)).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                var service = Encoding.Unicode.GetString(Property(set, ref data, 4)).TrimEnd('\0');
                int problem = CM_Get_DevNode_Status(out var status, out var code, data.DevInst, 0) == 0 && (status & 0x400) != 0 ? (int)code : 0;
                var instance = new char[512];
                var id = SetupDiGetDeviceInstanceIdW(set, ref data, instance, instance.Length, out var required)
                    ? new string(instance, 0, Math.Max(0, Math.Min(instance.Length, required) - 1)).TrimEnd('\0')
                    : "";
                list.Add(new RawDevice(id, ids, service, problem, classGuid == null ? null : PortName(set, ref data)));
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
        return list;
    }

    private static byte[] Property(IntPtr set, ref SpDevinfoData data, uint property)
    {
        SetupDiGetDeviceRegistryPropertyW(set, ref data, property, out _, null, 0, out var required);
        if (required == 0)
            return [];
        var buffer = new byte[required];
        return SetupDiGetDeviceRegistryPropertyW(set, ref data, property, out _, buffer, required, out _) ? buffer : [];
    }

    private static string? PortName(IntPtr set, ref SpDevinfoData data)
    {
        var key = SetupDiOpenDevRegKey(set, ref data, 1, 0, 1, 0x20019);
        if (key == IntPtr.Zero || key == new IntPtr(-1))
            return null;
        try
        {
            var buffer = new byte[64];
            int size = buffer.Length;
            if (RegQueryValueExW(key, "PortName", IntPtr.Zero, out _, buffer, ref size) != 0)
                return null;
            return Encoding.Unicode.GetString(buffer, 0, Math.Max(0, size - 2)).TrimEnd('\0');
        }
        finally
        {
            RegCloseKey(key);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevinfoData
    {
        public int Size;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetClassDevsW")]
    private static extern IntPtr SetupDiGetClassDevsAll(IntPtr classGuid, string? enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SpDevinfoData data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref SpDevinfoData data, uint property, out uint type, byte[]? buffer, uint size, out uint required);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SpDevinfoData data, char[] buffer, int size, out int required);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiOpenDevRegKey(IntPtr set, ref SpDevinfoData data, uint scope, uint profile, uint keyType, uint access);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegQueryValueExW(IntPtr key, string name, IntPtr reserved, out int type, byte[] data, ref int length);

    [DllImport("advapi32.dll")]
    private static extern int RegCloseKey(IntPtr key);
}
#endif
