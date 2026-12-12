#if DUALLCD_WINDOWS
using System.Runtime.InteropServices;
using System.Text;

namespace DualLcd.Platform.Windows;

public static class SerialPortInventory
{
    private static readonly Guid PortsClass = new("4D36E978-E325-11CE-BFC1-08002BE10318");

    private static readonly TimeSpan WmiEvery = TimeSpan.FromSeconds(30);
    private static readonly object WmiGate = new();
    private static DateTimeOffset _wmiAt = DateTimeOffset.MinValue;
    private static IReadOnlyList<(string Port, int Vid, int Pid)> _wmiLast = [];

    /// <summary>
    /// SetupAPI first. An empty list is the normal "nothing plugged in" answer and is returned as is;
    /// WMI is only asked when SetupAPI itself fails, and then at most every 30 s.
    /// </summary>
    public static IReadOnlyList<(string Port, int Vid, int Pid)> Scan()
    {
        try
        {
            return ScanSetupDi();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return WmiFallback(DateTimeOffset.UtcNow);
        }
    }

    private static IReadOnlyList<(string Port, int Vid, int Pid)> WmiFallback(DateTimeOffset now)
    {
        lock (WmiGate)
        {
            if (now - _wmiAt < WmiEvery)
                return _wmiLast;
            _wmiAt = now;
            try
            {
                _wmiLast = SerialByteLink.ScanPortsWmi();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _wmiLast = [];
            }
            return _wmiLast;
        }
    }

    private static List<(string Port, int Vid, int Pid)> ScanSetupDi()
    {
        var list = new List<(string, int, int)>();
        var guid = PortsClass;
        var handle = SetupDiGetClassDevsW(ref guid, null, IntPtr.Zero, 2);
        if (handle == new IntPtr(-1))
            return list;
        try
        {
            var info = new SpDeviceInfoData { Size = Marshal.SizeOf<SpDeviceInfoData>() };
            for (uint index = 0; SetupDiEnumDeviceInfo(handle, index, ref info); index++)
            {
                var hardware = Property(handle, ref info, 1);
                if (!SerialByteLink.TryVidPid(hardware, out var vid, out var pid))
                    continue;
                var port = PortName(handle, ref info);
                if (string.IsNullOrWhiteSpace(port))
                    continue;
                list.Add((port, vid, pid));
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(handle);
        }
        return list;
    }

    private static string Property(IntPtr handle, ref SpDeviceInfoData info, uint property)
    {
        var buffer = new byte[512];
        if (!SetupDiGetDeviceRegistryPropertyW(handle, ref info, property, out _, buffer, (uint)buffer.Length, out _))
            return "";
        return Encoding.Unicode.GetString(buffer).TrimEnd('\0');
    }

    private static string PortName(IntPtr handle, ref SpDeviceInfoData info)
    {
        var key = SetupDiOpenDevRegKey(handle, ref info, 1, 0, 1, 0x20019);
        if (key == IntPtr.Zero || key == new IntPtr(-1))
            return "";
        try
        {
            var buffer = new byte[64];
            int size = buffer.Length;
            if (RegQueryValueExW(key, "PortName", IntPtr.Zero, out _, buffer, ref size) != 0)
                return "";
            return Encoding.Unicode.GetString(buffer, 0, Math.Max(0, size - 2)).TrimEnd('\0');
        }
        finally
        {
            RegCloseKey(key);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInfoData
    {
        public int Size;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SpDeviceInfoData deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr deviceInfoSet, ref SpDeviceInfoData deviceInfoData, uint property, out uint regType, byte[] buffer, uint size, out uint required);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiOpenDevRegKey(IntPtr deviceInfoSet, ref SpDeviceInfoData deviceInfoData, uint scope, uint hwProfile, uint keyType, uint samDesired);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegQueryValueExW(IntPtr key, string name, IntPtr reserved, out int type, byte[] data, ref int length);

    [DllImport("advapi32.dll")]
    private static extern int RegCloseKey(IntPtr key);
}
#endif
