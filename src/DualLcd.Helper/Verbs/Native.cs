using System.Runtime.InteropServices;
using System.Text;

namespace DualLcd.Helper.Verbs;

/// <summary>setupapi.dll, newdev.dll, cfgmgr32.dll, user32.dll and kernel32.dll calls the helper needs.</summary>
internal static class Native
{
    public static readonly IntPtr InvalidHandle = new(-1);
    public static readonly Guid DisplayClass = new("4D36E968-E325-11CE-BFC1-08002BE10318");
    public static readonly Guid UsbDeviceInterface = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");

    public const uint DIGCF_PRESENT = 0x2;
    public const uint DIGCF_ALLCLASSES = 0x4;
    public const uint DICD_GENERATE_ID = 0x1;
    public const uint DIF_REGISTERDEVICE = 0x19;
    public const uint DIF_REMOVE = 0x05;
    public const uint SPDRP_HARDWAREID = 0x1;
    public const uint SPDRP_SERVICE = 0x4;
    public const uint SPDRP_DRIVER = 0x9;
    public const uint INSTALLFLAG_FORCE = 0x1;
    public const uint WM_CLOSE = 0x0010;
    public const uint TH32CS_SNAPPROCESS = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    public struct SpDevinfoData
    {
        public int Size;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;

        public static SpDevinfoData Create() => new() { Size = Marshal.SizeOf<SpDevinfoData>() };
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetClassDevsW")]
    public static extern IntPtr SetupDiGetClassDevsAll(IntPtr classGuid, string? enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    public static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid classGuid, IntPtr parent);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetupDiCreateDeviceInfoW(IntPtr set, string deviceName, ref Guid classGuid, string? description, IntPtr parent, uint flags, ref SpDevinfoData data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref SpDevinfoData data, uint property, byte[] buffer, uint size);

    [DllImport("setupapi.dll", SetLastError = true)]
    public static extern bool SetupDiCallClassInstaller(uint function, IntPtr set, ref SpDevinfoData data);

    [DllImport("setupapi.dll", SetLastError = true)]
    public static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SpDevinfoData data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref SpDevinfoData data, uint property, out uint type, byte[]? buffer, uint size, out uint required);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SpDevinfoData data, char[] buffer, int size, out int required);

    [DllImport("setupapi.dll", SetLastError = true)]
    public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr parent, string hardwareId, string infPath, uint flags, out bool rebootRequired);

    [DllImport("cfgmgr32.dll")]
    public static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);

    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lparam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lparam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wparam, IntPtr lparam);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr handle);

    public static string MultiSz(params string[] values)
    {
        var sb = new StringBuilder();
        foreach (var v in values)
            sb.Append(v).Append('\0');
        sb.Append('\0');
        return sb.ToString();
    }
}

public sealed record PnpDevice(string InstanceId, IReadOnlyList<string> HardwareIds, string Service, string DriverKey, uint Problem, bool HasProblem);

/// <summary>Enumerates present devices through SetupAPI.</summary>
internal static class DeviceList
{
    public static IReadOnlyList<PnpDevice> Display() => Enumerate(Native.DisplayClass, null, Native.DIGCF_PRESENT);

    public static IReadOnlyList<PnpDevice> Usb() => EnumerateAll("USB", Native.DIGCF_PRESENT | Native.DIGCF_ALLCLASSES);

    public static IReadOnlyList<PnpDevice> Enumerate(Guid classGuid, string? enumerator, uint flags)
    {
        var guid = classGuid;
        var set = Native.SetupDiGetClassDevsW(ref guid, enumerator, IntPtr.Zero, flags);
        return Read(set);
    }

    public static IReadOnlyList<PnpDevice> EnumerateAll(string? enumerator, uint flags)
    {
        var set = Native.SetupDiGetClassDevsAll(IntPtr.Zero, enumerator, IntPtr.Zero, flags);
        return Read(set);
    }

    private static IReadOnlyList<PnpDevice> Read(IntPtr set)
    {
        var list = new List<PnpDevice>();
        if (set == Native.InvalidHandle || set == IntPtr.Zero)
            return list;
        try
        {
            var data = Native.SpDevinfoData.Create();
            for (uint i = 0; Native.SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                var ids = MultiSz(set, ref data, Native.SPDRP_HARDWAREID);
                var service = Text(set, ref data, Native.SPDRP_SERVICE);
                var driver = Text(set, ref data, Native.SPDRP_DRIVER);
                var instance = InstanceId(set, ref data);
                bool hasProblem = Native.CM_Get_DevNode_Status(out var status, out var problem, data.DevInst, 0) == 0 && (status & 0x400) != 0;
                list.Add(new PnpDevice(instance, ids, service, driver, hasProblem ? problem : 0, hasProblem));
            }
        }
        finally
        {
            Native.SetupDiDestroyDeviceInfoList(set);
        }
        return list;
    }

    public static string InstanceId(IntPtr set, ref Native.SpDevinfoData data)
    {
        var buffer = new char[512];
        return Native.SetupDiGetDeviceInstanceIdW(set, ref data, buffer, buffer.Length, out var required)
            ? new string(buffer, 0, Math.Max(0, Math.Min(buffer.Length, required) - 1)).TrimEnd('\0')
            : "";
    }

    private static byte[]? Raw(IntPtr set, ref Native.SpDevinfoData data, uint property)
    {
        Native.SetupDiGetDeviceRegistryPropertyW(set, ref data, property, out _, null, 0, out var required);
        if (required == 0)
            return null;
        var buffer = new byte[required];
        return Native.SetupDiGetDeviceRegistryPropertyW(set, ref data, property, out _, buffer, required, out _) ? buffer : null;
    }

    private static string Text(IntPtr set, ref Native.SpDevinfoData data, uint property)
    {
        var raw = Raw(set, ref data, property);
        return raw == null ? "" : Encoding.Unicode.GetString(raw).TrimEnd('\0');
    }

    private static IReadOnlyList<string> MultiSz(IntPtr set, ref Native.SpDevinfoData data, uint property)
    {
        var raw = Raw(set, ref data, property);
        return raw == null ? [] : Encoding.Unicode.GetString(raw).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    public static bool HasHardwareId(PnpDevice device, string id) =>
        device.HardwareIds.Any(h => h.Equals(id, StringComparison.OrdinalIgnoreCase) || h.StartsWith(id + "&", StringComparison.OrdinalIgnoreCase));
}
