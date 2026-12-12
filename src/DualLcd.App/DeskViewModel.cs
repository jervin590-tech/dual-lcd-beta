using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using DualLcd.Core;
using DualLcd.Session;

namespace DualLcd.App;

public sealed class DeskViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly string _profiles;
    private readonly string _logs;
    private Bitmap? _preview;
    private WriteableBitmap? _live;
    private bool _jungleSelected = true;
    private string _page = "Preview";
    private bool _exiting;

    public DeskViewModel()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DualLcd");
        _profiles = Path.Combine(root, "profiles");
        _logs = Path.Combine(root, "logs");
        try
        {
            Desk.ProfileDirectory = _profiles;
            Desk.PreviewChannel = Desk.Jungle;
            Desk.Log = new RollingLog(_logs);
            Desk.LoadProfiles(_profiles);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Desk.AddNote("Profiles were not loaded: " + ex.Message);
        }
    }

    public ScreenDesk Desk { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool Exiting => _exiting;
    public bool CloseToTray { get; set; } = true;
    public string Page { get => _page; set { _page = value; Raise(); Raise(nameof(ShowPreview)); Raise(nameof(ShowSensors)); Raise(nameof(ShowVirtual)); Raise(nameof(ShowSettings)); } }
    public bool ShowPreview => Page == "Preview";
    public bool ShowSensors => Page == "Sensors";
    public bool ShowVirtual => Page == "Virtual";
    public bool ShowSettings => Page == "Settings";
    public bool JungleSelected
    {
        get => _jungleSelected;
        set
        {
            _jungleSelected = value;
            if (Desk.PreviewWanted)
                Desk.PreviewChannel = Selected;
            Raise();
            Refresh();
        }
    }
    public ScreenChannel Selected => JungleSelected ? Desk.Jungle : Desk.Trofeo;
    public Bitmap? Preview { get => _preview; private set { _preview = value; Raise(); } }
    public string Banner => Desk.Banner;
    public string JungleStatus => Desk.Jungle.Summary;
    public string TrofeoStatus => Desk.Trofeo.Summary;
    public string SelectedTitle => Selected.Model.Product;
    public string FpsText => $"{Selected.Pushes} frames  ·  {Selected.LatencyMs:0} ms encode";
    public string ResolutionText => $"Framebuffer {Selected.Framebuffer}   ·   view {Selected.DesignSize}   ·   {Selected.Model.Usb.Text}";
    public int Brightness { get => Selected.Brightness; set { Selected.Brightness = value; Raise(); } }
    public bool VirtualMode { get => Selected.Mode == ScreenMode.VirtualMonitor; set { Selected.Mode = value ? ScreenMode.VirtualMonitor : ScreenMode.Custom; Raise(); Raise(nameof(CustomMode)); } }
    public bool CustomMode { get => !VirtualMode; set { if (value) VirtualMode = false; } }
    public bool Overlay { get => Selected.OverlayOnCapture; set { Selected.OverlayOnCapture = value; Raise(); } }
    public bool Paused { get => Selected.Paused; set { Selected.Paused = value; Raise(); } }
    public bool Simulation { get => Desk.Simulation; set { if (value) Desk.EnterSimulation(); else Desk.LeaveSimulation(); Desk.PreviewChannel = value ? null : Selected; Raise(); } }
    public bool GamingMode
    {
        get => PerformancePlan.Mode == PerfMode.Eco;
        set
        {
            Desk.SetPerfMode(value ? PerfMode.Eco : PerfMode.Normal);
            Raise(nameof(PerfText));
        }
    }

    public string PerfText => PerformancePlan.Eco
        ? "Gaming mode on: telemetry every 2 s, preview slowed."
        : PerformancePlan.Mode == PerfMode.Auto
            ? "Auto: Gaming mode turns on in a fullscreen game."
            : "Performance is normal. Gaming mode slows telemetry and preview.";
    public bool TrofeoSelected => !JungleSelected;
    public bool ShowTrofeo113 => TrofeoSelected && Desk.Trofeo.Model.Id == "trofeo-11.3";
    public int TrofeoModelIndex
    {
        get => Desk.Trofeo.Model.Id switch
        {
            "trofeo-9.16" or "trofeo-9.16-ly1" => 1,
            "trofeo-11.3" => 2,
            _ => 0,
        };
        set
        {
            var id = value switch
            {
                1 => PanelCatalog.Trofeo916.Id,
                2 => PanelCatalog.Trofeo113.Id,
                _ => PanelCatalog.Trofeo686.Id,
            };
            Desk.SelectModel(Desk.Trofeo, id);
            Raise();
            Raise(nameof(ShowTrofeo113));
            Raise(nameof(Trofeo113Index));
            Raise(nameof(ResolutionText));
            Raise(nameof(SelectedTitle));
        }
    }
    public int Trofeo113Index
    {
        get => Desk.Trofeo113Height switch
        {
            400 => 1,
            480 => 2,
            _ => 0,
        };
        set
        {
            Desk.SetTrofeo113Height(value switch
            {
                1 => 400,
                2 => 480,
                _ => 440,
            });
            Raise();
            Raise(nameof(ResolutionText));
        }
    }
    public int ThemeIndex
    {
        get => (int)Selected.Theme;
        set { if (value >= 0 && value <= 2) Selected.Theme = (BuiltInTheme)value; Raise(); }
    }
    public int RotationIndex
    {
        get => Selected.Rotation switch
        {
            MountRotation.Deg90 => 1,
            MountRotation.Deg180 => 2,
            MountRotation.Deg270 => 3,
            _ => 0,
        };
        set
        {
            Selected.Rotation = value switch
            {
                1 => MountRotation.Deg90,
                2 => MountRotation.Deg180,
                3 => MountRotation.Deg270,
                _ => MountRotation.Deg0,
            };
            Raise();
        }
    }
    public string Warning => Selected.BackgroundWarning ?? Selected.Warning ?? "";
    public string TelemetryText =>
        $"{Desk.Telemetry.CpuName}\n{Desk.Telemetry.CpuTempC:0.0} °C   {Desk.Telemetry.CpuUsagePercent:0}%   {Desk.Telemetry.CpuClockMhz:0} MHz   {Desk.Telemetry.CpuPowerW:0.0} W\n\n{Desk.Telemetry.GpuName}  ({Desk.Telemetry.GpuSource})\nCore {GpuTemperatures.Format(Desk.Telemetry.GpuCoreTempC)}   hot {GpuTemperatures.Format(Desk.Telemetry.GpuHotspotTempC)}   mem {GpuTemperatures.Format(Desk.Telemetry.GpuMemoryTempC)}   {Desk.Telemetry.GpuUsagePercent:0}%\nVRAM {Desk.Telemetry.GpuVramUsedMb:0} / {Desk.Telemetry.GpuVramTotalMb:0} MB   {Desk.Telemetry.GpuClockMhz:0}/{Desk.Telemetry.GpuMemoryClockMhz:0} MHz   fan {Desk.Telemetry.GpuFanRpm?.ToString("0") ?? "—"} rpm\nPower {Desk.Telemetry.GpuPowerW?.ToString("0") ?? "—"} W   {Desk.Telemetry.GpuPowerPct?.ToString("0") ?? "—"}%\n\nRAM {Desk.Telemetry.RamUsedGb:0.0} / {Desk.Telemetry.RamTotalGb:0} GB\nNET ↑ {Desk.Telemetry.NetUpMbps:0.0}  ↓ {Desk.Telemetry.NetDownMbps:0.0} MB/s";
    public string PawnText => Desk.Pawn.Message;
    public IReadOnlyList<string> GpuNames => Desk.Adapters.Select(a => a.Name).ToArray();
    public int GpuIndex
    {
        get
        {
            var names = GpuNames;
            var at = names.ToList().FindIndex(n => string.Equals(n, Desk.ChosenGpu, StringComparison.OrdinalIgnoreCase));
            return at < 0 ? 0 : at;
        }
        set
        {
            var names = GpuNames.ToList();
            if (value >= 0 && value < names.Count)
                Desk.ChooseGpu(names[value]);
            Raise();
            Raise(nameof(VirtualText));
        }
    }
    public string VirtualText =>
        $"Native modes and 2× fallbacks are written to {AppIdentity.SettingsXml}.\nVirtual displays attach to {Desk.GpuLabel}. Integrated GPUs (Radeon Graphics on a Ryzen, Intel UHD) are skipped when a discrete RTX or Radeon is present. Pick another adapter below if you have more than one.\nPipe {AppIdentity.PipeName} (UTF-16): PING, GETSETTINGS, SETGPU, SETDISPLAYCOUNT, RELOAD_DRIVER.\nNvidia RTX 30/40/50 sensors come from LibreHardwareMonitor {AppIdentity.LhmPackageVersion} (IsGpuEnabled), which uses nvapi64.dll and nvml.dll itself. AMD prefers ADLX, then the same library. Windows GPU counters are the last resort. HWiNFO shared memory ({HwinfoMemory.MappingName}) can override hotspot and memory temperature.\nKeep the virtual displays in SDR 8-bit. If Windows rejects a side under 640, use the 2× mode and Dual LCD scales it down.";
    public string LogFolder => _logs;

    public void Tick() => Desk.Tick(DateTimeOffset.Now);

    public void RefreshPreview()
    {
        if (Selected.PreviewW > 0 && Selected.PreviewBgra.Length >= Selected.PreviewW * Selected.PreviewH * 4)
        {
            var size = new PixelSize(Selected.PreviewW, Selected.PreviewH);
            if (_live == null || _live.PixelSize != size)
            {
                var previousLive = _live;
                _live = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                previousLive?.Dispose();
            }
            using (var fb = _live.Lock())
            {
                int bytes = Math.Min(Selected.PreviewBgra.Length, fb.RowBytes * fb.Size.Height);
                Marshal.Copy(Selected.PreviewBgra, 0, fb.Address, bytes);
            }
            if (!ReferenceEquals(Preview, _live))
            {
                var previous = Preview;
                Preview = _live;
                if (!ReferenceEquals(previous, _live))
                    previous?.Dispose();
            }
        }
        else
        {
            var png = Selected.PreviewPng;
            if (png.Length > 0)
            {
                var next = new Bitmap(new MemoryStream(png));
                var previous = Preview;
                Preview = next;
                previous?.Dispose();
            }
        }
        Raise(nameof(Banner));
        Raise(nameof(JungleStatus));
        Raise(nameof(TrofeoStatus));
        Raise(nameof(FpsText));
        Raise(nameof(ResolutionText));
        Raise(nameof(Warning));
        Raise(nameof(TelemetryText));
        Raise(nameof(SelectedTitle));
    }

    public void Identify() => Selected.IdentifyUntil = DateTimeOffset.Now.AddSeconds(2);
    public void Release() => Desk.Release(Selected);
    public void Retry()
    {
        Selected.IgnoreConflict = false;
        if (Desk.Simulation)
            Desk.EnterSimulation();
        else
            Desk.Reclaim(Selected);
    }
    public void Ignore() => Desk.IgnoreConflict(Selected);
    public void Save() => Desk.SaveProfiles(_profiles);
    public void ExportDiagnostics()
    {
        var path = Path.Combine(_logs, "diagnostics.txt");
        Directory.CreateDirectory(_logs);
        File.WriteAllText(path, Desk.Diagnostics(DateTimeOffset.Now));
    }
    public string Script() => VirtualDisplayPlan.PowerShell(Desk.Jungle.Model, Desk.Trofeo.Model, Desk.GpuLabel);
    public void Exit() => _exiting = true;

    public void Dispose() => Desk.Dispose();

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void Refresh()
    {
        Raise(nameof(SelectedTitle));
        Raise(nameof(Brightness));
        Raise(nameof(VirtualMode));
        Raise(nameof(CustomMode));
        Raise(nameof(Overlay));
        Raise(nameof(Paused));
        Raise(nameof(ThemeIndex));
        Raise(nameof(RotationIndex));
        Raise(nameof(ResolutionText));
        Raise(nameof(Warning));
        Raise(nameof(TrofeoSelected));
        Raise(nameof(ShowTrofeo113));
        Raise(nameof(TrofeoModelIndex));
        Raise(nameof(Trofeo113Index));
    }
}
