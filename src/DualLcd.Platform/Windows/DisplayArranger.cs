#if DUALLCD_WINDOWS
using System.Runtime.InteropServices;
using DualLcd.Core;
using DualLcd.Session;

namespace DualLcd.Platform.Windows;

public sealed record DisplayInfo(string Name, string Adapter, string Monitor, bool Attached, bool Primary, bool Virtual, int X, int Y, int Width, int Height, int Frequency);

/// <summary>
/// Places the virtual screens off the primary display with ChangeDisplaySettingsEx (corner plan,
/// edge-adjacent fallback) and re-checks the layout when Windows reports a display change.
/// </summary>
public static class DisplayArranger
{
    private const int EnumCurrentSettings = -1;
    private const int DisplayAttached = 0x1;
    private const int DisplayPrimary = 0x4;
    private const int DmPosition = 0x20;
    private const int DmPelsWidth = 0x80000;
    private const int DmPelsHeight = 0x100000;
    private const int DmDisplayFrequency = 0x400000;
    private const uint CdsUpdateRegistry = 0x1;
    private const uint CdsTest = 0x2;
    private const uint CdsNoReset = 0x10000000;
    private const uint SdcTopologyExtend = 0x4;
    private const uint SdcApply = 0x80;

    private static readonly object Gate = new();
    private static IReadOnlyList<SizePx>? _lastSizes;
    private static IReadOnlyList<(int X, int Y)>? _lastPlan;
    private static long _lastApply;
    private static volatile bool _displayChanged;

    public static IReadOnlyList<DisplayInfo> Displays()
    {
        var list = new List<DisplayInfo>();
        for (uint i = 0; ; i++)
        {
            var adapter = new DisplayDevice { Cb = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevicesW(null, i, ref adapter, 0))
                break;
            var monitor = new DisplayDevice { Cb = Marshal.SizeOf<DisplayDevice>() };
            string monitorText = EnumDisplayDevicesW(adapter.DeviceName, 0, ref monitor, 0) ? monitor.DeviceString ?? "" : "";
            bool attached = (adapter.StateFlags & DisplayAttached) != 0;
            bool primary = (adapter.StateFlags & DisplayPrimary) != 0;
            bool isVirtual = OutputSelector.IsVirtualName(adapter.DeviceString ?? "") || OutputSelector.IsVirtualName(monitorText);
            var mode = NewMode();
            int x = 0, y = 0, w = 0, h = 0, f = 0;
            if (EnumDisplaySettingsExW(adapter.DeviceName, EnumCurrentSettings, ref mode, 0))
            {
                x = mode.dmPositionX;
                y = mode.dmPositionY;
                w = mode.dmPelsWidth;
                h = mode.dmPelsHeight;
                f = mode.dmDisplayFrequency;
            }
            list.Add(new DisplayInfo(adapter.DeviceName ?? "", adapter.DeviceString ?? "", monitorText, attached, primary, isVirtual, x, y, w, h, f));
        }
        return list;
    }

    public static IReadOnlyList<DisplayInfo> VirtualOutputs() => Displays().Where(d => d.Virtual && !d.Primary).ToArray();

    /// <summary>Gives each virtual output its screen's exact size and places it off the primary display.</summary>
    public static bool Arrange(IReadOnlyList<SizePx> sizes)
    {
        lock (Gate)
        {
            var all = Displays();
            if (all.Where(d => d.Virtual).Any(d => !d.Attached))
            {
                SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, SdcTopologyExtend | SdcApply);
                all = Displays();
            }
            var physical = all.Where(d => d.Attached && !d.Virtual).Select(d => (d.X, d.Y, d.Width, d.Height)).ToArray();
            var virtuals = Order(all.Where(d => d.Virtual && !d.Primary).ToList(), sizes);
            if (virtuals.Count < sizes.Count || physical.Length == 0)
                return false;
            var plan = CornerLock.Plan(physical, sizes);
            bool ok = Apply(virtuals, sizes, plan) && CornerLock.Matches(plan, Positions(virtuals));
            if (!ok)
            {
                plan = CornerLock.EdgePlan(physical, sizes);
                ok = Apply(virtuals, sizes, plan) && CornerLock.Matches(plan, Positions(virtuals));
            }
            _lastSizes = sizes.ToArray();
            _lastPlan = plan;
            _lastApply = Environment.TickCount64;
            return ok;
        }
    }

    /// <summary>Called on WM_DISPLAYCHANGE; the capture loop then re-checks the layout.</summary>
    public static void NoteDisplayChange() => _displayChanged = true;

    /// <summary>If Windows moved the virtual screens (display change), put them back where the plan says.</summary>
    public static void Reverify(ScreenDesk desk)
    {
        if (!_displayChanged || _lastSizes == null || _lastPlan == null)
            return;
        if (Environment.TickCount64 - _lastApply < 5000)
            return;
        _displayChanged = false;
        lock (Gate)
        {
            var virtuals = Order(VirtualOutputs().ToList(), _lastSizes);
            if (virtuals.Count >= _lastSizes.Count && CornerLock.Matches(_lastPlan, Positions(virtuals)))
                return;
        }
        if (!Arrange(_lastSizes))
            desk.AddNote("Windows moved the virtual screens and kept its own layout.");
        else
            desk.AddNote("Put the virtual screens back after a display change.");
    }

    private static List<DisplayInfo> Order(List<DisplayInfo> virtuals, IReadOnlyList<SizePx> sizes)
    {
        var ordered = new List<DisplayInfo>();
        var left = virtuals.ToList();
        foreach (var size in sizes)
        {
            var exact = left.FirstOrDefault(d => d.Width == size.Width && d.Height == size.Height);
            if (exact != null)
            {
                ordered.Add(exact);
                left.Remove(exact);
            }
            else
                ordered.Add(null!);
        }
        for (int i = 0; i < ordered.Count; i++)
        {
            if (ordered[i] != null)
                continue;
            if (left.Count == 0)
                return ordered.Where(d => d != null).ToList();
            ordered[i] = left[0];
            left.RemoveAt(0);
        }
        return ordered;
    }

    private static IReadOnlyList<(int X, int Y)> Positions(IReadOnlyList<DisplayInfo> outputs)
    {
        var now = Displays();
        return outputs.Select(o => now.FirstOrDefault(d => d.Name == o.Name) is { } d ? (d.X, d.Y) : (int.MinValue, int.MinValue)).ToArray();
    }

    private static bool Apply(IReadOnlyList<DisplayInfo> outputs, IReadOnlyList<SizePx> sizes, IReadOnlyList<(int X, int Y)> plan)
    {
        if (!Stage(outputs, sizes, plan, withFrequency: true) && !Stage(outputs, sizes, plan, withFrequency: false))
            return false;
        return ChangeDisplaySettingsExW(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero) == 0;
    }

    private static bool Stage(IReadOnlyList<DisplayInfo> outputs, IReadOnlyList<SizePx> sizes, IReadOnlyList<(int X, int Y)> plan, bool withFrequency)
    {
        var modes = new List<(string Name, DevMode Mode)>();
        for (int i = 0; i < outputs.Count; i++)
        {
            var mode = NewMode();
            if (!EnumDisplaySettingsExW(outputs[i].Name, EnumCurrentSettings, ref mode, 0))
                return false;
            mode.dmPositionX = plan[i].X;
            mode.dmPositionY = plan[i].Y;
            mode.dmPelsWidth = sizes[i].Width;
            mode.dmPelsHeight = sizes[i].Height;
            mode.dmFields = DmPosition | DmPelsWidth | DmPelsHeight;
            if (withFrequency)
            {
                mode.dmFields |= DmDisplayFrequency;
                if (mode.dmDisplayFrequency <= 1)
                    mode.dmDisplayFrequency = 60;
            }
            if (ChangeDisplaySettingsExW(outputs[i].Name, ref mode, IntPtr.Zero, CdsUpdateRegistry | CdsNoReset | CdsTest, IntPtr.Zero) != 0)
                return false;
            modes.Add((outputs[i].Name, mode));
        }
        foreach (var (name, mode) in modes)
        {
            var copy = mode;
            if (ChangeDisplaySettingsExW(name, ref copy, IntPtr.Zero, CdsUpdateRegistry | CdsNoReset, IntPtr.Zero) != 0)
                return false;
        }
        return true;
    }

    private static DevMode NewMode() => new() { dmSize = (short)Marshal.SizeOf<DevMode>(), dmDeviceName = "", dmFormName = "" };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? device, uint index, ref DisplayDevice displayDevice, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsExW(string? device, int mode, ref DevMode devMode, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string? device, ref DevMode devMode, IntPtr hwnd, uint flags, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "ChangeDisplaySettingsExW")]
    private static extern int ChangeDisplaySettingsExW(string? device, IntPtr devMode, IntPtr hwnd, uint flags, IntPtr param);

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(uint pathCount, IntPtr paths, uint modeCount, IntPtr modes, uint flags);
}

/// <summary>Wallpaper Engine (Steam app 431960): is it installed, is it running, open it.</summary>
public static class WallpaperEngineApp
{
    public static bool Running()
    {
        foreach (var name in SteamLibrary.WallpaperEngineProcesses)
        {
            var found = System.Diagnostics.Process.GetProcessesByName(name);
            bool any = found.Length > 0;
            foreach (var p in found)
                p.Dispose();
            if (any)
                return true;
        }
        return false;
    }

    public static bool Installed()
    {
        using var steamKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        var steam = (steamKey?.GetValue("SteamPath") as string)?.Replace('/', '\\');
        if (string.IsNullOrWhiteSpace(steam))
            return false;
        var libraries = new List<string> { steam };
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
            libraries.AddRange(SteamLibrary.Paths(File.ReadAllText(vdf)));
        return libraries.Any(root => File.Exists(Path.Combine(root.Replace('/', '\\'), "steamapps", SteamLibrary.ManifestName)));
    }

    public static void Open() =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SteamLibrary.WallpaperEngineUri) { UseShellExecute = true })?.Dispose();
}

public sealed class WindowsVirtualDisplayHost : IVirtualDisplayHost
{
    public bool DriverResponds()
    {
        try
        {
            VddPipe.Send(VddCommands.Ping, 300);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return false;
        }
    }

    public async Task<int> WaitForVirtualOutputsAsync(int count, TimeSpan timeout, CancellationToken cancel)
    {
        var until = DateTime.UtcNow + timeout;
        int seen = 0;
        while (DateTime.UtcNow < until)
        {
            seen = DisplayArranger.VirtualOutputs().Count;
            if (seen >= count)
                return seen;
            await Task.Delay(500, cancel).ConfigureAwait(false);
        }
        return seen;
    }

    public bool Arrange(IReadOnlyList<SizePx> sizes) => DisplayArranger.Arrange(sizes);
}

/// <summary>The real in-app fixes on Windows: elevated helper, UIPI-aware window closing, virtual display host.</summary>
public sealed class WindowsFixServices : TurnkeyFixServices
{
    public WindowsFixServices(ScreenDesk desk)
        : base(desk, new HelperClient(), new VendorWindowNative(), new WindowsVirtualDisplayHost())
    {
    }
}
#endif
