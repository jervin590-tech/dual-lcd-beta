using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using DualLcd.Platform;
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
    private readonly IFixServices _fix;
    private readonly ScreenFinderFlow _finder;
    private readonly AutosaveScheduler _autosave;
    private readonly WallpaperChecklist _wallpaper = new();
    private readonly CancellationTokenSource _stop = new();
    private bool _advancedOpen;
    private string _savedText = "";
    private string _copiedText = "";
    private DateTimeOffset _copiedAt;
    private DateTimeOffset _slowCheckAt;
    private int _virtualOutputs;
    private bool _engineInstalled;
    private bool _engineRunning;
    private bool _wallpaperOpen;
    private bool _finderOpen;
    private bool _finderBusy;
    private bool _finderConfirm;
    private bool _finderShowTechnical;
    private string _finderStatus = "";
    private FinderRow? _finderPending;
    private ProbeResult? _finderProbe;

    public DeskViewModel()
    {
        var options = LaunchOptions.Current;
        Desk = new ScreenDesk(startSimulated: options.Simulate || !OperatingSystem.IsWindows());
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
        _fix = OperatingSystem.IsWindows()
            ? TurnkeyPlatform.CreateFixServices(Desk)
            : new TurnkeyFixServices(Desk, new UnavailableHelperRunner(), new NoVendorWindows(), new NoVirtualDisplayHost());
        _fix.Progress += (slot, text) => Dispatcher.UIThread.Post(() =>
        {
            foreach (var card in FixCards)
                if (card.Busy && card.Slot == slot)
                    card.Report(text, DateTimeOffset.Now);
        });
        _finder = OperatingSystem.IsWindows()
            ? TurnkeyPlatform.CreateFinder(Desk)
            : new ScreenFinderFlow(Desk, new NoScreenInventory());
        _autosave = new AutosaveScheduler(() => DateTimeOffset.Now, () =>
        {
            Directory.CreateDirectory(_profiles);
            Desk.SaveProfiles(_profiles);
        });
        _autosave.Prime(Desk.ProfileSnapshot());
        Surface.Refresh(Desk, Selected, DateTimeOffset.Now);
    }

    public DeskSurface Surface { get; } = new();
    public FixCardState CloseCard { get; } = new(FixKind.CloseVendor);
    public FixCardState DriverCard { get; } = new(FixKind.ScreenDriver);
    public FixCardState VirtualCard { get; } = new(FixKind.VirtualDisplay);
    private IEnumerable<FixCardState> FixCards => [CloseCard, DriverCard, VirtualCard];

    /// <summary>The one big button under the cards; hidden while a fix card offers its own button.</summary>
    public bool ShowMainPrimary => Surface.HasPrimary && !CloseCard.Visible && !DriverCard.Visible && !Surface.ShowCopySupport;
    public bool ShowCableChecks => Surface.SelectedKind is CardKind.NotFound or CardKind.CouldNotConnect;
    public string CableCheck1 => FixCardTexts.CableCheck1;
    public string CableCheck2 => FixCardTexts.CableCheck2;
    public string CableCheck3 => FixCardTexts.CableCheck3;
    public string DemoBanner => FixCardTexts.DemoBanner;
    public string CopiedText => _copiedText;

    public bool WallpaperOpen { get => _wallpaperOpen; private set { if (_wallpaperOpen == value) return; _wallpaperOpen = value; Raise(); } }
    public bool EngineInstalled => _engineInstalled;
    public bool EngineMissing => !_engineInstalled;
    public string EngineMissingText => FixCardTexts.WeNotInstalled;
    public string WallpaperStep1 => (_wallpaper.VirtualReady ? "✓  " : "○  ") + FixCardTexts.WeStep1;
    public string WallpaperStep2 => (_wallpaper.EngineOpen ? "✓  " : "○  ") + FixCardTexts.WeStep2;
    public string WallpaperStep3 => (_wallpaper.FrameChanged ? "✓  " : "○  ") + FixCardTexts.WeStep3;
    public string WallpaperProgress => $"{_wallpaper.Done} of 3 done";

    public bool FinderOpen { get => _finderOpen; private set { if (_finderOpen == value) return; _finderOpen = value; Raise(); } }
    public bool FinderBusy { get => _finderBusy; private set { if (_finderBusy == value) return; _finderBusy = value; Raise(); Raise(nameof(FinderIdle)); } }
    public bool FinderIdle => !_finderBusy;
    public bool FinderConfirm { get => _finderConfirm; private set { if (_finderConfirm == value) return; _finderConfirm = value; Raise(); } }
    public bool FinderShowTechnical { get => _finderShowTechnical; set { if (_finderShowTechnical == value) return; _finderShowTechnical = value; Raise(); foreach (var row in FinderRows) row.ShowTechnical = value; } }
    public string FinderStatus { get => _finderStatus; private set { if (_finderStatus == value) return; _finderStatus = value; Raise(); } }
    public bool FinderNothing => !_finderBusy && FinderRows.Count == 0;
    public ObservableCollection<FinderRow> FinderRows { get; } = [];

    public ScreenDesk Desk { get; }
    public bool AdvancedOpen { get => _advancedOpen; set { if (_advancedOpen == value) return; _advancedOpen = value; Raise(); if (value) RaiseAdvanced(); } }
    public string SavedText { get => _savedText; private set { if (_savedText == value) return; _savedText = value; Raise(); } }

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
            Surface.Refresh(Desk, Selected, DateTimeOffset.Now);
            Raise(nameof(ShowMainPrimary));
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
    public int Brightness { get => Selected.Brightness; set { Selected.Brightness = value; Raise(); MarkChanged(); } }
    public bool VirtualMode
    {
        get => Selected.Mode == ScreenMode.VirtualMonitor;
        set
        {
            Selected.Mode = value ? ScreenMode.VirtualMonitor : ScreenMode.Custom;
            Raise();
            Raise(nameof(CustomMode));
            if (value && _virtualOutputs < WantedVirtualOutputs())
                VirtualCard.Show(Selected.Slot);
            else if (!value)
                VirtualCard.Hide();
            MarkChanged();
        }
    }
    public bool CustomMode { get => !VirtualMode; set { if (value) VirtualMode = false; } }
    public bool Overlay { get => Selected.OverlayOnCapture; set { Selected.OverlayOnCapture = value; Raise(); MarkChanged(); } }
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
            MarkChanged();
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
            MarkChanged();
        }
    }
    public int ThemeIndex
    {
        get => (int)Selected.Theme;
        set { if (value >= 0 && value <= 2) Selected.Theme = (BuiltInTheme)value; Raise(); MarkChanged(); }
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
            MarkChanged();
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
            MarkChanged();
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
    public void Save()
    {
        _autosave.Mark(Desk.ProfileSnapshot(), DateTimeOffset.Now);
        _autosave.Flush();
        SavedText = _autosave.Status;
    }

    public void FlushSave()
    {
        _autosave.Mark(Desk.ProfileSnapshot(), DateTimeOffset.Now);
        _autosave.Flush();
    }

    private void MarkChanged() => _autosave.Mark(Desk.ProfileSnapshot(), DateTimeOffset.Now);

    private int WantedVirtualOutputs() => new[] { Desk.Jungle, Desk.Trofeo }.Count(c => !c.Hidden && c.Mode == ScreenMode.VirtualMonitor);

    /// <summary>Runs on the UI timer: refreshes the cards, fix cards, autosave and the Wallpaper Engine checklist.</summary>
    public void UiTick()
    {
        var now = DateTimeOffset.Now;
        Surface.Refresh(Desk, Selected, now);
        if (now - _slowCheckAt >= TimeSpan.FromSeconds(2))
        {
            _slowCheckAt = now;
            _virtualOutputs = (OperatingSystem.IsWindows() ? TurnkeyPlatform.VirtualOutputCount() : 0);
            if (WallpaperOpen)
            {
                _engineInstalled = (OperatingSystem.IsWindows() && TurnkeyPlatform.WallpaperEngineInstalled());
                _engineRunning = (OperatingSystem.IsWindows() && TurnkeyPlatform.WallpaperEngineRunning());
            }
        }
        var kind = Surface.SelectedKind;
        if (kind == CardKind.BusyOtherApp)
        {
            if (!CloseCard.Visible || CloseCard.Slot != Selected.Slot)
                CloseCard.Show(Selected.Slot);
        }
        else if (!CloseCard.Busy && CloseCard.Phase != FixPhase.Success)
            CloseCard.Hide();
        if (kind == CardKind.NeedsDriver && TrofeoDriverGate.Eligible(Selected.Family, Selected.EffectiveUsb))
        {
            if (!DriverCard.Visible || DriverCard.Slot != Selected.Slot)
                DriverCard.Show(Selected.Slot);
        }
        else if (!DriverCard.Busy && DriverCard.Phase != FixPhase.Success)
            DriverCard.Hide();
        if (VirtualMode && _virtualOutputs < WantedVirtualOutputs())
        {
            if (!VirtualCard.Visible)
                VirtualCard.Show(Selected.Slot);
        }
        else if (!VirtualCard.Busy && VirtualCard.Phase != FixPhase.Success)
            VirtualCard.Hide();
        foreach (var card in FixCards)
            card.Tick(now, card.Kind == FixKind.CloseVendor ? TimeSpan.FromSeconds(60) : TimeSpan.FromMinutes(4));
        _autosave.Mark(Desk.ProfileSnapshot(), now);
        _autosave.Tick(now);
        SavedText = _autosave.Status;
        if (_copiedText.Length > 0 && now - _copiedAt > TimeSpan.FromSeconds(3))
        {
            _copiedText = "";
            Raise(nameof(CopiedText));
        }
        var capture = Selected.OwnCapture ?? Desk.Capture;
        _wallpaper.Update(_virtualOutputs >= Math.Max(1, WantedVirtualOutputs()) && VirtualMode, _engineRunning, capture.Version, now);
        Raise(nameof(ShowMainPrimary));
        Raise(nameof(ShowCableChecks));
        if (WallpaperOpen)
        {
            Raise(nameof(EngineInstalled));
            Raise(nameof(EngineMissing));
            Raise(nameof(WallpaperStep1));
            Raise(nameof(WallpaperStep2));
            Raise(nameof(WallpaperStep3));
            Raise(nameof(WallpaperProgress));
        }
        if (AdvancedOpen)
            RaiseAdvanced();
    }

    /// <summary>The main button: does what the selected card says, inside the app.</summary>
    public void RunPrimary()
    {
        switch (Surface.PrimaryAction)
        {
            case "Exit Demo Mode":
                ExitDemo();
                break;
            case "Use This Screen":
                Selected.Hidden = false;
                MarkChanged();
                break;
            case "Try Now":
            case "Try Again":
            case "Take It Back":
                Retry();
                break;
            case "Close & Connect":
                RunClose();
                break;
            case "Set Up Screen":
                if (TrofeoDriverGate.Eligible(Selected.Family, Selected.EffectiveUsb))
                    RunDriver();
                else
                    OpenFinder();
                break;
            default:
                OpenFinder();
                break;
        }
    }

    public void ExitDemo()
    {
        Desk.ExitDemoAndScan();
        Desk.PreviewChannel = Selected;
        Raise(nameof(Simulation));
    }

    public void EnterDemo()
    {
        Desk.EnterDemo();
        Raise(nameof(Simulation));
    }

    public async void RunClose()
    {
        var card = CloseCard;
        if (card.Busy)
            return;
        var slot = Selected.Slot;
        var options = new CloseOptions(card.NeedsConsent, card.DisableAutostart, false);
        card.Begin(DateTimeOffset.Now);
        card.Finish(await RunFix(() => _fix.CloseVendorAndReconnectAsync(slot, options, _stop.Token)), DateTimeOffset.Now);
    }

    public async void RunDriver()
    {
        var card = DriverCard;
        if (card.Busy)
            return;
        var slot = Selected.Slot;
        card.Show(slot);
        card.Begin(DateTimeOffset.Now);
        card.Finish(await RunFix(() => _fix.InstallScreenDriverAsync(slot, _stop.Token)), DateTimeOffset.Now);
    }

    public async void RunVirtualDisplay()
    {
        var card = VirtualCard;
        if (card.Busy)
            return;
        var slot = Selected.Slot;
        card.Show(slot);
        card.Begin(DateTimeOffset.Now);
        var outcome = await RunFix(() => _fix.SetupVirtualDisplayAsync(slot, _stop.Token));
        card.Finish(outcome, DateTimeOffset.Now);
        _virtualOutputs = (OperatingSystem.IsWindows() ? TurnkeyPlatform.VirtualOutputCount() : 0);
        Raise(nameof(VirtualMode));
        Raise(nameof(CustomMode));
        MarkChanged();
    }

    public void RunFixCard(FixCardState card)
    {
        switch (card.Kind)
        {
            case FixKind.CloseVendor:
                RunClose();
                break;
            case FixKind.ScreenDriver:
                RunDriver();
                break;
            default:
                RunVirtualDisplay();
                break;
        }
    }

    private async Task<FixOutcome> RunFix(Func<Task<FixOutcome>> fix)
    {
        try
        {
            return await fix();
        }
        catch (OperationCanceledException)
        {
            return FixOutcome.Cancelled;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Desk.AddNote("A fix stopped: " + ex.Message);
            return FixOutcome.Failed;
        }
    }

    public void OpenWallpaper()
    {
        WallpaperOpen = true;
        _engineInstalled = (OperatingSystem.IsWindows() && TurnkeyPlatform.WallpaperEngineInstalled());
        _engineRunning = (OperatingSystem.IsWindows() && TurnkeyPlatform.WallpaperEngineRunning());
        _slowCheckAt = default;
        if (!VirtualMode)
            VirtualMode = true;
        else if (_virtualOutputs < WantedVirtualOutputs())
            VirtualCard.Show(Selected.Slot);
        Raise(nameof(EngineInstalled));
        Raise(nameof(EngineMissing));
    }

    public void CloseWallpaper() => WallpaperOpen = false;

    public void LaunchWallpaperEngine()
    {
        try
        {
            if (!OperatingSystem.IsWindows() || !TurnkeyPlatform.OpenWallpaperEngine())
                Desk.AddNote("Wallpaper Engine opens on Windows.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Desk.AddNote("Wallpaper Engine did not open: " + ex.Message);
        }
        _slowCheckAt = default;
    }

    public async void OpenFinder()
    {
        FinderOpen = true;
        await RescanFinder();
    }

    public void CloseFinder()
    {
        if (FinderConfirm && _finderPending != null)
            _finder.Reject();
        FinderConfirm = false;
        _finderPending = null;
        _finderProbe = null;
        FinderOpen = false;
    }

    public async Task RescanFinder()
    {
        if (FinderBusy)
            return;
        FinderBusy = true;
        FinderStatus = FixCardTexts.FinderScanning;
        try
        {
            var entries = await Task.Run(() => _finder.Scan());
            FinderRows.Clear();
            foreach (var entry in entries)
                FinderRows.Add(new FinderRow(entry) { ShowTechnical = FinderShowTechnical });
            FinderStatus = entries.Count == 0 ? FixCardTexts.FinderNothing : "";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Desk.AddNote("Find My Screen: " + ex.Message);
            FinderStatus = FixCardTexts.FinderNothing;
        }
        finally
        {
            FinderBusy = false;
            Raise(nameof(FinderNothing));
        }
    }

    public async void FinderAct(FinderRow row)
    {
        if (FinderBusy)
            return;
        var entry = row.Entry;
        if (entry.NeedsDriver && entry.Family == ScreenFamily.Trofeo)
        {
            JungleSelected = false;
            FinderOpen = false;
            RunDriver();
            return;
        }
        if (!entry.CanTest)
            return;
        FinderBusy = true;
        FinderConfirm = false;
        FinderStatus = FixCardTexts.FinderTesting;
        try
        {
            var probe = await Task.Run(() => _finder.Probe(entry, _stop.Token));
            if (probe.Found)
            {
                JungleSelected = true;
                _finder.TryConnect(entry, probe, DateTimeOffset.Now);
                _finderPending = row;
                _finderProbe = probe;
                FinderStatus = FixCardTexts.FinderFoundIt;
                FinderConfirm = true;
            }
            else
                FinderStatus = probe.Busy ? FixCardTexts.FinderBusy : FixCardTexts.FinderNoAnswer;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Desk.AddNote("Find My Screen: " + ex.Message);
            FinderStatus = FixCardTexts.FinderNoAnswer;
        }
        finally
        {
            FinderBusy = false;
        }
    }

    public void FinderSave()
    {
        if (_finderPending == null || _finderProbe == null)
            return;
        _finder.Save(_finderPending.Entry, _finderProbe);
        _autosave.Prime(Desk.ProfileSnapshot());
        FinderStatus = FixCardTexts.FinderSaved;
        FinderConfirm = false;
        _finderPending = null;
        _finderProbe = null;
    }

    public void FinderNotThis()
    {
        _finder.Reject();
        FinderConfirm = false;
        _finderPending = null;
        _finderProbe = null;
        FinderStatus = "";
    }

    public string SupportText() => SupportBundle.Build(Desk, DateTimeOffset.Now, Environment.UserName, Environment.MachineName,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public void NoteCopied()
    {
        _copiedText = FixCardTexts.Copied;
        _copiedAt = DateTimeOffset.Now;
        Raise(nameof(CopiedText));
    }

    public string NotesText => string.Join(Environment.NewLine, Desk.NotesSnapshot().TakeLast(60));
    public string HelperState => OperatingSystem.IsWindows() ? "Setup helper: runs with one Windows permission prompt per fix." : "Setup helper: Windows only.";

    private void RaiseAdvanced()
    {
        Raise(nameof(NotesText));
        Raise(nameof(TelemetryText));
        Raise(nameof(PawnText));
        Raise(nameof(VirtualText));
        Raise(nameof(JungleStatus));
        Raise(nameof(TrofeoStatus));
        Raise(nameof(FpsText));
        Raise(nameof(ResolutionText));
    }
    public void ExportDiagnostics()
    {
        var path = Path.Combine(_logs, "diagnostics.txt");
        Directory.CreateDirectory(_logs);
        File.WriteAllText(path, Desk.Diagnostics(DateTimeOffset.Now));
    }
    public string Script() => VirtualDisplayPlan.PowerShell(Desk.Jungle.Model, Desk.Trofeo.Model, Desk.GpuLabel);
    public void Exit() => _exiting = true;

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
        Desk.Dispose();
    }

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

/// <summary>One line on the Find My Screen sheet.</summary>
public sealed class FinderRow : INotifyPropertyChanged
{
    private bool _showTechnical;

    public FinderRow(FinderEntry entry) => Entry = entry;

    public event PropertyChangedEventHandler? PropertyChanged;
    public FinderEntry Entry { get; }
    public string Title => Entry.Title;
    public string Status => Entry.Status;
    public string Technical => Entry.Technical;
    public bool HasAction => Entry.CanTest || (Entry.NeedsDriver && Entry.Family == ScreenFamily.Trofeo);
    public string ActionLabel => Entry.NeedsDriver && Entry.Family == ScreenFamily.Trofeo ? "Set Up Screen" : FixCardTexts.FinderTest;
    public bool ShowTechnical
    {
        get => _showTechnical;
        set
        {
            if (_showTechnical == value)
                return;
            _showTechnical = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowTechnical)));
        }
    }
}
