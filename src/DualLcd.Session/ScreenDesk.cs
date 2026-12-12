using DualLcd.Core;
using DualLcd.Protocols;
using DualLcd.Rendering;
using SkiaSharp;

namespace DualLcd.Session;

public sealed class ScreenChannel
{
    public required string Slot { get; init; }
    public required ScreenFamily Family { get; init; }
    public PanelModel Model { get; set; } = PanelCatalog.JungleLeopardPf360;
    public PanelLinkMachine Link { get; } = new();
    public BuiltInTheme Theme { get; set; } = BuiltInTheme.Obsidian;
    public ScreenMode Mode { get; set; } = ScreenMode.Custom;
    public int Brightness { get; set; } = 80;
    public MountRotation Rotation { get; set; } = MountRotation.Deg0;
    public ScaleMode Scale { get; set; } = ScaleMode.Cover;
    public bool OverlayOnCapture { get; set; }
    public bool Paused { get; set; }
    public bool ForceFullHeight { get; set; }
    public bool IgnoreConflict { get; set; }
    public UsbId? UserUsb { get; set; }
    public UsbId EffectiveUsb => UserUsb ?? Model.Usb;
    public string? SerialProfile { get; set; }
    public string? InstanceHash { get; set; }
    public bool NeedsDriver { get; set; }
    public bool Hidden { get; set; }
    public IdentifyStyle IdentifyStyle { get; set; }
    public CapturedDesktop? OwnCapture { get; set; }
    public CapturedDesktop ActiveCapture(CapturedDesktop shared) => OwnCapture ?? shared;
    public string? BackgroundPath { get; set; }
    public string? BackgroundKey { get; set; }
    public string? BackgroundWarning { get; set; }
    public IReadOnlyList<int> FrameDelays { get; set; } = [];
    public SKBitmap? Background { get; set; }
    public SizePx Framebuffer { get; set; }
    public byte[] PreviewPng { get; set; } = [];
    public byte[]? LastJpeg { get; set; }
    public byte[]? LastWire { get; set; }
    public int FrameSeq { get; private set; }
    public int Composes { get; private set; }
    public int ResendSeq { get; private set; }
    public DateTimeOffset LastWireAt { get; set; }
    public FrameKey LastKey { get; set; }
    public bool HasKey { get; set; }
    public DateTimeOffset LastCompose { get; set; }
    public DateTimeOffset LastPreview { get; set; }
    public int SentBrightness { get; set; } = -1;

    public void MarkResend(DateTimeOffset now)
    {
        ResendSeq++;
        LastWireAt = now;
        HostSignals.SignalFrame();
    }
    public byte[] Wire { get; private set; } = [];
    public int WireLength { get; set; }
    public int PreviewW { get; set; }
    public int PreviewH { get; set; }
    public byte[] PreviewBgra { get; set; } = [];
    public SKBitmap? Thumb { get; set; }
    public JpegQuality Jpeg { get; } = new();

    public void EnsureWire(int bytes)
    {
        if (Wire.Length < bytes)
            Wire = GC.AllocateUninitializedArray<byte>(bytes, pinned: true);
    }
    public int LastReportCount { get; set; }
    public double LatencyMs { get; set; }
    public int Pushes { get; set; }
    public DateTimeOffset IdentifyUntil { get; set; }
    public DateTimeOffset LastSeen { get; set; }
    public string? Warning { get; set; }
    public bool DimPixels { get; set; }
    public byte HidPm { get; set; }
    public byte HidSub { get; set; }
    public ulong? LastHash { get; private set; }
    public DateTimeOffset LastPush { get; private set; }
    private ulong? _hash;
    private DateTimeOffset _lastPush = DateTimeOffset.MinValue;

    public SizePx DesignSize =>
        Rotation is MountRotation.Deg90 or MountRotation.Deg270 ? Framebuffer.Swapped : Framebuffer;

    public string Summary =>
        $"{Model.Product}  {Model.Usb.Text}  framebuffer {Framebuffer}  view {DesignSize}  {Link.Phase}";

    public bool Due(DateTimeOffset now, TimeSpan keepalive)
    {
        if (Paused || Link.Phase is PanelPhase.Released or PanelPhase.HeldByOtherApp or PanelPhase.Suspended or PanelPhase.Missing)
            return false;
        return LastJpeg == null || CapturePacer.ShouldEncode(_hash, _hash ?? 0, _lastPush, now, keepalive);
    }

    public void NoteFrame()
    {
        FrameSeq++;
        Composes++;
    }

    public void MarkPushed(DateTimeOffset now, ulong hash)
    {
        _lastPush = now;
        _hash = hash;
        LastPush = now;
        LastHash = hash;
        Pushes++;
    }
}

public sealed class CapturedDesktop
{
    public SizePx Size { get; set; }
    public SKBitmap? Frame { get; set; }
    public bool AccessLost { get; set; }
    public int Recreations { get; set; }

    public void NoteAccessLost()
    {
        AccessLost = true;
        Recreations++;
    }

    public object Sync { get; } = new();
    public int Version { get; private set; }
    private SKBitmap? _front;
    private SKBitmap? _back;

    public SKBitmap Rent(int width, int height)
    {
        lock (Sync)
        {
            if (_back == null || _back.Width != width || _back.Height != height)
            {
                _back?.Dispose();
                _back = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            }
            return _back;
        }
    }

    public void Publish()
    {
        lock (Sync)
        {
            if (_back == null)
                return;
            (_front, _back) = (_back, _front);
            Frame = _front;
            AccessLost = false;
            Size = new SizePx(_front.Width, _front.Height);
            Version++;
        }
    }

    public void Swap(SKBitmap frame)
    {
        lock (Sync)
        {
            var previous = Frame;
            Frame = frame;
            AccessLost = false;
            Size = new SizePx(frame.Width, frame.Height);
            if (!ReferenceEquals(previous, _front) && !ReferenceEquals(previous, _back))
                previous?.Dispose();
            Version++;
        }
    }

    public void Recreated(SKBitmap frame) => Swap(frame);
}

/// <summary>
/// The desk both screens share: simulation, themes, wire packets, conflicts,
/// sleep/wake and the virtual-monitor path. Hardware opens sit behind this.
/// </summary>
public sealed class ScreenDesk : IDisposable
{
    private readonly Sparkline _cpu = new(60);
    private readonly Sparkline _gpu = new(60);
    private int _lastSparkSecond = int.MinValue;
    public ScreenChannel Jungle { get; }
    public ScreenChannel Trofeo { get; }
    public bool Simulation { get; private set; }
    public bool IsDemo => Simulation;
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
    public int ScanCount { get; private set; }
    public bool DemoSawScreens { get; private set; }
    public string? ProfileDirectory { get; set; }
    public ScreenChannel? PreviewChannel { get; set; }
    public bool PreviewWanted { get; set; } = true;
    public bool WritePreviewPng { get; set; } = true;
    public bool Media { get; set; } = true;
    public TelemetrySnapshot Telemetry { get; private set; }
    public CapturedDesktop Capture { get; } = new();
    public RollingLog? Log { get; set; }
    private readonly List<string> _notes = [];
    private readonly object _noteGate = new();
    public IReadOnlyList<string> Notes => NotesSnapshot();

    private readonly string[] _ring = new string[500];
    private int _ringHead;
    private int _ringCount;
    private int _ringRepeat;

    public void AddNote(string line)
    {
        string? logged = null;
        lock (_noteGate)
        {
            int last = _ringCount == 0 ? -1 : (_ringHead - 1 + _ring.Length) % _ring.Length;
            if (last >= 0 && _ring[last] == line)
            {
                _ringRepeat++;
                return;
            }
            if (_ringRepeat > 0 && last >= 0)
                logged = _ring[last] + " ×" + (_ringRepeat + 1);
            _ringRepeat = 0;
            _ring[_ringHead] = line;
            _ringHead = (_ringHead + 1) % _ring.Length;
            if (_ringCount < _ring.Length)
                _ringCount++;
            _notes.Clear();
            for (int i = 0; i < _ringCount; i++)
            {
                int index = (_ringHead - _ringCount + i + _ring.Length) % _ring.Length;
                _notes.Add(_ring[index]);
            }
            logged ??= line;
        }
        try
        {
            if (logged != null && logged != line)
                Log?.Write($"{DateTimeOffset.Now:HH:mm:ss} {logged}");
            Log?.Write($"{DateTimeOffset.Now:HH:mm:ss} {line}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public string[] NotesSnapshot()
    {
        lock (_noteGate)
            return _notes.ToArray();
    }
    public string Banner { get; private set; } = "Simulated preview. Both screens are drawn here even when nothing is plugged in.";
    public ConflictNotice? Conflict { get; private set; }
    public IReadOnlyList<string> Processes { get; private set; } = [];
    public PawnIoStatus Pawn { get; private set; } = PawnIoPolicy.Evaluate(false, null);
    public string CpuLabel { get; set; } = "CPU";
    public string GpuLabel { get; set; } = "GPU";
    public string? ChosenGpu { get; private set; }
    private string? _adapterKey;
    public int BackgroundDecodes { get; private set; }
    public bool UseHwinfo { get; set; } = true;
    public IReadOnlyList<GpuAdapter> Adapters { get; private set; } = [];
    public GpuSensors? LiveGpu { get; set; }
    public LhmSessionPolicy GpuSession { get; } = new();

    public ScreenDesk(bool startSimulated = true)
    {
        Jungle = new ScreenChannel
        {
            Slot = "jungle",
            Family = ScreenFamily.JungleLeopard,
            Model = PanelCatalog.JungleLeopardPf360,
            Framebuffer = PanelCatalog.JungleLeopardPf360.Framebuffer,
            Rotation = MountRotation.Deg90,
            Brightness = 80,
            Theme = BuiltInTheme.Obsidian,
        };
        Trofeo = new ScreenChannel
        {
            Slot = "trofeo",
            Family = ScreenFamily.Trofeo,
            Model = PanelCatalog.Trofeo686,
            Framebuffer = PanelCatalog.Trofeo686.Framebuffer,
            Rotation = MountRotation.Deg0,
            Brightness = 100,
            Theme = BuiltInTheme.Graphite,
            DimPixels = true,
            HidPm = 128,
            HidSub = 1,
        };
        Telemetry = SimulatedTelemetry.Sample(DateTimeOffset.UnixEpoch, true);
        if (startSimulated)
            EnterSimulation();
        else
            BeginLive();
    }

    public static ScreenDesk Live() => new(false);

    public void BeginLive()
    {
        Simulation = false;
        Banner = "Looking for the PF 360 and the Trofeo.";
        Note("Live mode. Scanning for screens.");
    }

    public void EnterDemo() => EnterSimulation();

    public void ExitDemoAndScan()
    {
        LeaveSimulation();
        DemoSawScreens = false;
        HostSignals.Devices.Set();
    }

    public void NoteDemoDevices(IReadOnlyList<DetectedUsb> devices)
    {
        if (devices.Any(d => PanelCatalog.MatchFamily(d.Vid, d.Pid) != null))
            DemoSawScreens = true;
    }

    public void AdoptDevice(ScreenChannel channel, UsbId usb, string? serialProfile)
    {
        channel.UserUsb = usb;
        channel.SerialProfile = serialProfile;
        channel.HasKey = false;
        channel.LastJpeg = null;
        Note($"Saved {channel.Model.Product} as {usb.Text}.");
        if (!string.IsNullOrWhiteSpace(ProfileDirectory))
            SaveProfiles(ProfileDirectory);
    }

    public void ClearAdopt(ScreenChannel channel)
    {
        channel.UserUsb = null;
        channel.SerialProfile = null;
        channel.HasKey = false;
    }

    public void SetDriverNeeded(ScreenChannel channel, bool needed) => channel.NeedsDriver = needed;

    public bool HasJungleCandidate { get; private set; }
    public bool HasTrofeoCandidate { get; private set; }
    private readonly HashSet<string> _candidateKeys = new(StringComparer.OrdinalIgnoreCase);
    private List<DetectedUsb> _candidates = [];
    public IReadOnlyList<DetectedUsb> Candidates => _candidates;

    private static string CandidateKey(DetectedUsb usb) => $"{usb.Vid:X4}:{usb.Pid:X4}:{usb.Port}";

    public void AddCandidate(DetectedUsb usb, string reason)
    {
        if (usb.Vid == 0x33C3)
            HasJungleCandidate = true;
        else
            HasTrofeoCandidate = true;
        if (!_candidates.Any(c => CandidateKey(c) == CandidateKey(usb)))
            _candidates = [.. _candidates, usb];
        if (_candidateKeys.Add(CandidateKey(usb)))
            Note(reason + " " + usb.Path);
    }

    private bool IsAdopted(DetectedUsb usb) =>
        Jungle.UserUsb is { } j && j.Vid == usb.Vid && j.Pid == usb.Pid
        || Trofeo.UserUsb is { } t && t.Vid == usb.Vid && t.Pid == usb.Pid;

    private void RefreshCandidates(IReadOnlyList<DetectedUsb> devices)
    {
        var current = devices.Where(d => d.Candidate && !IsAdopted(d)).ToList();
        HasJungleCandidate = false;
        HasTrofeoCandidate = false;
        _candidates = [];
        foreach (var usb in current)
            AddCandidate(usb, "Found a screen that might be yours:");
        _candidateKeys.IntersectWith(current.Select(CandidateKey));
    }

    /// <summary>Points a screen slot at a device for a trial without saving it.</summary>
    public void TryCandidate(ScreenChannel channel, UsbId usb, string? serialProfile, string? instanceHash)
    {
        lock (_gate)
        {
            channel.UserUsb = usb;
            channel.SerialProfile = serialProfile;
            if (!string.IsNullOrWhiteSpace(instanceHash))
                channel.InstanceHash = instanceHash;
            channel.HasKey = false;
            channel.LastJpeg = null;
            channel.Hidden = false;
            if (usb.Vid == 0x33C3 && _candidates.Any(c => c.Vid == usb.Vid && c.Pid == usb.Pid))
            {
                _candidates = _candidates.Where(c => !(c.Vid == usb.Vid && c.Pid == usb.Pid)).ToList();
                HasJungleCandidate = _candidates.Any(c => c.Vid == 0x33C3);
            }
        }
        Reclaim(channel);
        Note($"Trying {usb.Text} for the {channel.Slot} screen.");
    }

    public void ShowFoundIt(ScreenChannel channel, DateTimeOffset now)
    {
        channel.IdentifyStyle = IdentifyStyle.FoundIt;
        channel.IdentifyUntil = now.AddSeconds(15);
        HostSignals.SignalFrame();
    }

    private static UsbId? ParseUsb(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var parts = text.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber, null, out var vid) || !int.TryParse(parts[1], System.Globalization.NumberStyles.HexNumber, null, out var pid))
            return null;
        return new UsbId(vid, pid);
    }

    private void PublishPreview(ScreenChannel channel, DateTimeOffset now)
    {
        using var frame = Compose(channel, now);
        WriteThumbnail(channel, frame);
        if (WritePreviewPng)
        {
            using var png = frame.Encode(SKEncodedImageFormat.Png, 90);
            channel.PreviewPng = png?.ToArray() ?? [];
        }
        channel.LastPreview = now;
    }

    public void EnterSimulation()
    {
        lock (_gate)
            EnterSimulationCore();
    }

    private void EnterSimulationCore()
    {
        Simulation = true;
        Jungle.Link.MarkSimulated("Simulated PF 360. getInfo on hardware replaces this framebuffer.");
        Trofeo.Link.MarkSimulated("Simulated Trofeo. PM 128 is 1280×480.");
        Jungle.Warning = null;
        Trofeo.Warning = null;
        Conflict = null;
        Banner = "Simulated preview. Turn simulation off on Windows when the panels are plugged in.";
        Note("Simulation on.");
        RememberMachine();
    }

    public void LeaveSimulation()
    {
        lock (_gate)
            LeaveSimulationCore();
    }

    private void LeaveSimulationCore()
    {
        if (!Simulation)
            return;
        var now = DateTimeOffset.UtcNow;
        Simulation = false;
        Jungle.Link.LeaveSimulation(now);
        Trofeo.Link.LeaveSimulation(now);
        Jungle.LastJpeg = null;
        Jungle.LastWire = null;
        Trofeo.LastJpeg = null;
        Trofeo.LastWire = null;
        Banner = "Looking for the PF 360 and the Trofeo.";
        Note("Simulation off.");
        RememberMachine();
    }

    public void Reclaim(ScreenChannel channel)
    {
        var now = DateTimeOffset.UtcNow;
        channel.Link.Reclaim(now);
        if (channel.Model.Usb.Pid == 0x7792)
            channel.Link.EnforceQuietUntil(now + TimeSpan.FromSeconds(10));
        channel.Warning = null;
        Note($"Retry {channel.Model.Product}.");
    }

    public int Trofeo113Height { get; private set; } = 440;

    public void SetTrofeo113Height(int height)
    {
        if (!Trofeo113Sizes.IsChoice(height))
            return;
        Trofeo113Height = height;
        if (Trofeo.Model.Id == "trofeo-11.3")
            Apply113Size();
        Note($"Trofeo 11.3\" picture set to 1920×{height}.");
    }

    public void SelectModel(ScreenChannel channel, string panelId)
    {
        lock (_gate)
            SelectModelCore(channel, panelId);
    }

    private void SelectModelCore(ScreenChannel channel, string panelId)
    {
        var model = PanelCatalog.ById(panelId) ?? channel.Model;
        channel.Model = model;
        channel.Framebuffer = model.Framebuffer;
        channel.DimPixels = model.Family == ScreenFamily.Trofeo;
        if (model.Id == "jl-pf360" || model.Id == "jl-pf360-7792")
            channel.Rotation = MountRotation.Deg90;
        if (model.Id == "trofeo-11.3")
            Apply113Size();
        Note($"Selected {model.Product}.");
    }

    public void ApplyTrofeoLy(TrofeoLyInfo info)
    {
        if (info.ElevenThree)
        {
            SelectModel(Trofeo, PanelCatalog.Trofeo113.Id);
            Trofeo.Link.BeginStreaming($"Trofeo Vision 11.3\" PM {info.Pm}, picture {Trofeo.Framebuffer}. Firmware reported {info.ReportedWidth}×{info.ReportedHeight}.");
            return;
        }
        SelectModel(Trofeo, info.Pm == 69 ? PanelCatalog.Trofeo113.Id : PanelCatalog.Trofeo916.Id);
        Trofeo.Framebuffer = info.Picture;
        Trofeo.Link.BeginStreaming($"Trofeo LY PM {info.Pm}, picture {info.Picture}.");
    }

    private void Apply113Size()
    {
        var size = Trofeo113Sizes.Of(Trofeo113Height);
        Trofeo.Framebuffer = size;
        Trofeo.Model = Trofeo.Model with
        {
            VirtualMonitor = size,
            VirtualFallback = Trofeo113Sizes.Fallback(Trofeo113Height),
        };
    }

    public bool ApplyHongtaiIdentity(ScreenChannel channel, HongtaiIdentity identity)
    {
        channel.Framebuffer = identity.Native;
        channel.DimPixels = identity.Path != HongtaiPath.Family;
        channel.LastJpeg = null;
        channel.LastWire = null;
        return channel.Link.BeginStreaming($"{identity.Model} {identity.Native} fw {identity.Version ?? "?"}");
    }

    public void ApplyTrofeoHid(ScreenChannel channel, byte pm, byte sub)
    {
        channel.HidPm = pm;
        channel.HidSub = sub;
        if (pm is 128 or 68)
        {
            channel.Framebuffer = new SizePx(1280, 480);
            channel.LastJpeg = null;
            channel.LastWire = null;
            channel.Link.BeginStreaming($"Trofeo HID PM {pm} SUB {sub} 1280×480");
        }
        else
        {
            channel.Link.MarkUnsupported($"0416:5302 answered PM {pm}, which is not a Trofeo Vision 6.86\". It was left alone.");
            channel.Warning = channel.Link.Detail;
        }
    }

    public TelemetrySnapshot? LiveTelemetry { get; private set; }

    public void SetLiveTelemetry(TelemetrySnapshot sample)
    {
        LiveTelemetry = sample;
        CpuLabel = sample.CpuName;
        GpuLabel = sample.GpuName;
    }

    public void SetTelemetry(TelemetrySnapshot sample) => Telemetry = sample;

    public void SetPawn(PawnIoStatus status) => Pawn = status;

    public void OnSuspend()
    {
        Jungle.Link.Suspend();
        Trofeo.Link.Suspend();
        Banner = "Asleep. Panel handles are closed.";
        Note("Suspend. Handles closed.");
    }

    public void OnResume(DateTimeOffset now)
    {
        Jungle.Link.Resume(now);
        Trofeo.Link.Resume(now);
        QuietIf7792(Jungle, now);
        QuietIf7792(Trofeo, now);
        GpuSession.OnWake();
        Banner = "Awake. Full re-init in 2 seconds. The PF 360 is not trusted across sleep. The GPU session is reopened so a cached NVML handle is not reused.";
        Note("Resume. Panel re-init scheduled. GPU session marked stale.");
    }

    public void MarkTransportClosed(ScreenChannel channel, DateTimeOffset now, string reason)
    {
        channel.Link.Fail(now, reason);
        QuietIf7792(channel, now);
    }

    private static void QuietIf7792(ScreenChannel channel, DateTimeOffset now)
    {
        if (channel.Model.Usb.Pid == 0x7792)
            channel.Link.EnforceQuietUntil(now + TimeSpan.FromSeconds(10));
    }

    public void Release(ScreenChannel channel)
    {
        channel.Link.ReleaseToVendor();
        channel.LastWire = null;
        channel.Warning = channel.Link.Detail;
        Banner = channel.Link.Detail;
        Note($"Released {channel.Model.Product}.");
    }

    public void IgnoreConflict(ScreenChannel channel)
    {
        channel.IgnoreConflict = true;
        channel.Warning = null;
        Note($"Ignored the conflict on {channel.Slot}.");
    }

    private readonly object _gate = new();

    public void Poll(DateTimeOffset now, IReadOnlyList<DetectedUsb> devices, IReadOnlyList<string> processes, bool openDeniedJungle = false, bool openDeniedTrofeo = false)
    {
        lock (_gate)
            PollCore(now, devices, processes, openDeniedJungle, openDeniedTrofeo);
    }

    private void PollCore(DateTimeOffset now, IReadOnlyList<DetectedUsb> devices, IReadOnlyList<string> processes, bool openDeniedJungle, bool openDeniedTrofeo)
    {
        ScanCount++;
        Processes = processes;
        if (Simulation)
        {
            NoteDemoDevices(devices);
            return;
        }
        RefreshCandidates(devices);
        Consider(Jungle, now, devices, processes, openDeniedJungle);
        Consider(Trofeo, now, devices, processes, openDeniedTrofeo);
        var warning = Jungle.Warning ?? Trofeo.Warning;
        Banner = warning ?? "Hardware scan finished.";
        if (Jungle.Link.Phase == PanelPhase.HeldByOtherApp)
            Conflict = VendorLock.Notice(new VendorWarning(ScreenFamily.JungleLeopard, "holder", Jungle.Warning ?? ""));
        else if (Trofeo.Link.Phase == PanelPhase.HeldByOtherApp)
            Conflict = VendorLock.Notice(new VendorWarning(ScreenFamily.Trofeo, "holder", Trofeo.Warning ?? ""));
        else
            Conflict = null;
    }

    public void LoadBackground(ScreenChannel channel, DateTimeOffset now)
    {
        var prepared = PrepareBackground(channel.BackgroundPath, channel.BackgroundKey, channel.FrameDelays, now);
        lock (_gate)
            CommitBackground(channel, prepared);
    }

    private readonly record struct PreparedBackground(bool Skip, string? Key, SKBitmap? Bitmap, IReadOnlyList<int>? Delays, string? Warning);

    private PreparedBackground PrepareBackground(string? path, string? currentKey, IReadOnlyList<int> delays, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new PreparedBackground(currentKey == null, null, null, [], null);
        if (!File.Exists(path))
            return new PreparedBackground(true, currentKey, null, null, "Background file is missing.");
        try
        {
            var info = new FileInfo(path);
            int frame = delays.Count > 1 ? Playback.FrameIndex(delays, now.TimeOfDay) : 0;
            var key = $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{frame}";
            if (key == currentKey)
                return new PreparedBackground(true, key, null, null, null);
            var loaded = BackgroundLoader.TryLoad(path, now.TimeOfDay, out var warning);
            if (loaded == null)
                return new PreparedBackground(true, currentKey, null, null, warning);
            int shown = loaded.DelaysMs.Count > 1 ? Playback.FrameIndex(loaded.DelaysMs, now.TimeOfDay) : 0;
            return new PreparedBackground(false, $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{shown}", loaded.Bitmap, loaded.DelaysMs, warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException)
        {
            return new PreparedBackground(true, currentKey, null, null, ex.Message);
        }
    }

    private void CommitBackground(ScreenChannel channel, PreparedBackground prepared)
    {
        if (prepared.Warning != null)
            channel.BackgroundWarning = prepared.Warning;
        if (prepared.Skip)
            return;
        BackgroundDecodes++;
        RetireBitmap(channel.Background);
        channel.Background = prepared.Bitmap;
        channel.FrameDelays = prepared.Delays ?? [];
        channel.BackgroundKey = prepared.Key;
        if (prepared.Key == null)
            channel.BackgroundWarning = null;
    }

    public void Tick(DateTimeOffset now)
    {
        string? junglePath;
        string? jungleKey;
        string? trofeoPath;
        string? trofeoKey;
        IReadOnlyList<int> jungleDelays;
        IReadOnlyList<int> trofeoDelays;
        lock (_gate)
        {
            junglePath = Jungle.BackgroundPath;
            jungleKey = Jungle.BackgroundKey;
            jungleDelays = Jungle.FrameDelays;
            trofeoPath = Trofeo.BackgroundPath;
            trofeoKey = Trofeo.BackgroundKey;
            trofeoDelays = Trofeo.FrameDelays;
        }
        var jungleBackground = PrepareBackground(junglePath, jungleKey, jungleDelays, now);
        var trofeoBackground = PrepareBackground(trofeoPath, trofeoKey, trofeoDelays, now);
        lock (_gate)
        {
            CommitBackground(Jungle, jungleBackground);
            CommitBackground(Trofeo, trofeoBackground);
            _ticks++;
        }
        try
        {
            TickCore(now);
        }
        finally
        {
            lock (_gate)
            {
                _ticks--;
                DrainRetired();
            }
        }
    }

    /// <summary>How long the render thread can sleep without missing a compose gap or a keepalive.</summary>
    public TimeSpan NextWake(DateTimeOffset now)
    {
        var wait = Simulation ? TimeSpan.FromMilliseconds(250) : PerformancePlan.ComposeGap;
        Consider(Jungle, PerformancePlan.PfResend);
        Consider(Trofeo, PerformancePlan.TrofeoResend);
        return wait;

        void Consider(ScreenChannel channel, TimeSpan keepalive)
        {
            if (channel.Paused || channel.LastJpeg == null || channel.LastWireAt == default)
                return;
            var remaining = keepalive - (now - channel.LastWireAt);
            if (remaining < TimeSpan.Zero)
                remaining = TimeSpan.Zero;
            if (remaining < wait)
                wait = remaining;
        }
    }

    public void SetPerfMode(PerfMode mode)
    {
        PerformancePlan.Mode = mode;
        PerformancePlan.AutoInGame = false;
        Banner = mode == PerfMode.Eco
            ? "Gaming mode on: telemetry every 2 s, preview slowed."
            : mode == PerfMode.Auto
                ? "Gaming mode follows a fullscreen game."
                : "Gaming mode off.";
        RememberMachine();
        HostSignals.SignalFrame();
    }

    private void TickCore(DateTimeOffset now)
    {
        TelemetrySnapshot sample;
        if (!Simulation && LiveTelemetry != null)
            sample = LiveTelemetry;
        else
        {
            sample = SimulatedTelemetry.Sample(now, Media, CpuLabel, GpuLabel);
            if (!Simulation && LiveGpu is { Ok: true })
                sample = TelemetryMerge.ApplyGpu(sample, LiveGpu);
        }
        Telemetry = sample;
        int second = (int)now.ToUnixTimeSeconds();
        if (second != _lastSparkSecond)
        {
            if (Telemetry.CpuTempC is double cpuTemp)
                _cpu.Push(cpuTemp);
            else
                _cpu.Push(double.NaN);
            if (Telemetry.GpuCoreTempC is double gpuTemp)
                _gpu.Push(gpuTemp);
            else if (Telemetry.GpuTempC is double panelTemp)
                _gpu.Push(panelTemp);
            else
                _gpu.Push(double.NaN);
            _lastSparkSecond = second;
        }
        Push(Jungle, now, PerformancePlan.PfResend);
        Push(Trofeo, now, PerformancePlan.TrofeoResend);
    }

    public string Diagnostics(DateTimeOffset now) => DiagnosticsReport.Build(
        now,
        Simulation,
        Jungle.Summary,
        Trofeo.Summary,
        Pawn,
        Processes,
        Notes);

    public ScreenProfile Profile(ScreenChannel channel) => new()
    {
        Slot = channel.Slot,
        PanelId = channel.Model.Id,
        ThemeId = channel.Theme.ToString().ToLowerInvariant(),
        Brightness = channel.Brightness,
        Rotation = channel.Rotation,
        BackgroundScale = channel.Scale,
        Mode = channel.Mode,
        OverlayOnCapture = channel.OverlayOnCapture,
        ForceFullHeight = channel.ForceFullHeight,
        Trofeo113Height = Trofeo113Height,
        BackgroundPath = channel.BackgroundPath,
        UserUsb = channel.UserUsb?.Text,
        SerialProfile = channel.SerialProfile,
        InstanceHash = channel.InstanceHash,
        Hidden = channel.Hidden,
    };

    public void Apply(ScreenProfile profile)
    {
        var channel = profile.Slot == Trofeo.Slot ? Trofeo : Jungle;
        if (profile.Slot is not ("jungle" or "trofeo") || profile.Slot != channel.Slot)
            return;
        if (PanelCatalog.ById(profile.PanelId) is { } model && model.Family == channel.Family)
            SelectModel(channel, model.Id);
        if (Enum.TryParse<BuiltInTheme>(profile.ThemeId, true, out var theme) && Enum.IsDefined(theme))
            channel.Theme = theme;
        channel.Brightness = Math.Clamp(profile.Brightness, 0, 100);
        if (Enum.IsDefined(profile.Rotation))
            channel.Rotation = profile.Rotation;
        if (Enum.IsDefined(profile.BackgroundScale))
            channel.Scale = profile.BackgroundScale;
        if (Enum.IsDefined(profile.Mode))
            channel.Mode = profile.Mode;
        channel.OverlayOnCapture = profile.OverlayOnCapture;
        channel.ForceFullHeight = profile.ForceFullHeight;
        channel.BackgroundPath = profile.BackgroundPath;
        channel.Hidden = profile.Hidden;
        channel.SerialProfile = profile.SerialProfile;
        channel.InstanceHash = profile.InstanceHash;
        channel.UserUsb = ParseUsb(profile.UserUsb);
        LoadBackground(channel, DateTimeOffset.UtcNow);
        if (channel.Slot == Trofeo.Slot && Trofeo113Sizes.IsChoice(profile.Trofeo113Height))
            SetTrofeo113Height(profile.Trofeo113Height);
    }

    public void SetAdapters(IEnumerable<string> names)
    {
        var next = names.Select(GpuCatalog.Classify).ToArray();
        var pick = GpuCatalog.Select(next, ChosenGpu);
        var key = string.Join("|", next.Select(a => a.Name)) + ">" + pick?.Name;
        if (key == _adapterKey)
        {
            Adapters = next;
            return;
        }
        _adapterKey = key;
        Adapters = next;
        if (pick == null)
            return;
        ChosenGpu = pick.Name;
        GpuLabel = pick.Name;
        Note($"Virtual displays target {pick.Name} ({pick.Vendor}, discrete {pick.Discrete}).");
    }

    public void ChooseGpu(string name)
    {
        ChosenGpu = name;
        GpuLabel = name;
        var again = GpuCatalog.Select(Adapters, name);
        if (again != null)
            GpuLabel = again.Name;
    }

    /// <summary>Everything SaveProfiles writes, as one string, so autosave can tell when something changed.</summary>
    public string ProfileSnapshot() =>
        System.Text.Json.JsonSerializer.Serialize(Profile(Jungle)) + "\n" +
        System.Text.Json.JsonSerializer.Serialize(Profile(Trofeo)) + "\n" +
        System.Text.Json.JsonSerializer.Serialize(new MachineFile(CpuLabel, ChosenGpu, Simulation, PerformancePlan.Mode.ToString()));

    public void SaveProfiles(string directory)
    {
        ProfileStore.Save(directory, Profile(Jungle));
        ProfileStore.Save(directory, Profile(Trofeo));
        ProfileStore.SaveDocument(directory, "machine.json",
            System.Text.Json.JsonSerializer.Serialize(new MachineFile(CpuLabel, ChosenGpu, Simulation, PerformancePlan.Mode.ToString())));
    }

    public void LoadProfiles(string directory)
    {
        var jungle = ProfileStore.TryLoad(directory, Jungle.Slot);
        var trofeo = ProfileStore.TryLoad(directory, Trofeo.Slot);
        if (jungle != null)
            Apply(jungle);
        if (trofeo != null)
            Apply(trofeo);
        var machineJson = ProfileStore.TryReadDocument(directory, "machine.json");
        if (machineJson == null)
            return;
        MachineFile? machine;
        try
        {
            machine = System.Text.Json.JsonSerializer.Deserialize<MachineFile>(machineJson);
        }
        catch (System.Text.Json.JsonException)
        {
            return;
        }
        if (machine == null)
            return;
        if (!string.IsNullOrWhiteSpace(machine.Cpu))
            CpuLabel = machine.Cpu;
        if (!string.IsNullOrWhiteSpace(machine.Gpu))
            ChooseGpu(machine.Gpu);
        if (Enum.TryParse<PerfMode>(machine.PerfMode, true, out var perf))
            PerformancePlan.Mode = perf;
        if (machine.Simulation == false)
            LeaveSimulationCore();
    }

    private sealed record MachineFile(string? Cpu, string? Gpu, bool? Simulation = null, string? PerfMode = null);

    private string? _machineJson;

    private void RememberMachine()
    {
        if (string.IsNullOrWhiteSpace(ProfileDirectory))
            return;
        var json = System.Text.Json.JsonSerializer.Serialize(new MachineFile(CpuLabel, ChosenGpu, Simulation, PerformancePlan.Mode.ToString()));
        if (json == _machineJson)
            return;
        _machineJson = json;
        ProfileStore.SaveDocument(ProfileDirectory, "machine.json", json);
    }

    private void Push(ScreenChannel channel, DateTimeOffset now, TimeSpan keepalive)
    {
        if (channel.Paused)
            return;
        if (channel.Link.Phase is PanelPhase.Released or PanelPhase.HeldByOtherApp or PanelPhase.Suspended)
            return;
        if (!Simulation && channel.Link.Phase is not (PanelPhase.Streaming or PanelPhase.Simulated))
        {
            if (PreviewWanted && (PreviewChannel == null || ReferenceEquals(PreviewChannel, channel))
                && (channel.LastPreview == default || now - channel.LastPreview >= PerformancePlan.PreviewInterval))
                PublishPreview(channel, now);
            return;
        }
        var key = MakeKey(channel, now);
        if (channel.HasKey && channel.LastKey == key && channel.LastJpeg != null)
        {
            channel.LastCompose = now;
            if (channel.LastWire != null && CapturePacer.ResendDue(channel.LastWireAt, now, keepalive))
                channel.MarkResend(now);
            return;
        }
        if (channel.LastJpeg != null && now - channel.LastCompose < PerformancePlan.ComposeGap && channel.Mode != ScreenMode.VirtualMonitor)
            return;

        var started = DateTime.UtcNow;
        var rotation = channel.Rotation;
        var framebuffer = channel.Framebuffer;
        using var frame = Compose(channel, now);
        var hash = Hash(frame);
        if (channel.LastJpeg != null && !CapturePacer.ContentChanged(channel.LastHash, hash, channel.LastPush, now) && channel.LastHash == hash)
        {
            channel.LastCompose = now;
            channel.HasKey = true;
            channel.LastKey = key;
            if (channel.LastWire != null && CapturePacer.ResendDue(channel.LastWireAt, now, keepalive))
                channel.MarkResend(now);
            return;
        }
        var (oriented, owned) = FrameFit.Orient(frame, rotation, framebuffer);
        if (channel.DimPixels)
            FrameFit.Dim(oriented, channel.Brightness);
        int max = channel.Family == ScreenFamily.JungleLeopard ? HongtaiCodec.MaxJpeg : TrofeoHid.MaxJpeg;
        int target = channel.Family == ScreenFamily.JungleLeopard ? HongtaiCodec.TargetJpeg : 350_000;
        byte[] jpeg;
        try
        {
            jpeg = channel.Jpeg.Encode(oriented, max, target);
        }
        catch (ProtocolException ex)
        {
            channel.Warning = ex.Message;
            if (owned)
                oriented.Dispose();
            return;
        }
        if (jpeg.Length > max)
        {
            channel.Warning = $"Frame is {jpeg.Length} bytes, above the {max} byte cap. The previous picture stays on the panel.";
            if (owned)
                oriented.Dispose();
            return;
        }
        channel.LastJpeg = jpeg;
        channel.NoteFrame();
        PublishWire(channel, jpeg);
        channel.MarkPushed(now, hash);
        channel.LastWireAt = now;
        channel.HasKey = true;
        channel.LastKey = key;
        channel.LastCompose = now;
        channel.LatencyMs = (DateTime.UtcNow - started).TotalMilliseconds;
        bool preview = PreviewWanted && (PreviewChannel == null || ReferenceEquals(PreviewChannel, channel))
            && (channel.LastPreview == default || now - channel.LastPreview >= PerformancePlan.PreviewInterval);
        if (preview)
        {
            WriteThumbnail(channel, oriented);
            if (WritePreviewPng)
            {
                using var png = oriented.Encode(SKEncodedImageFormat.Png, 90);
                channel.PreviewPng = png?.ToArray() ?? [];
            }
            channel.LastPreview = now;
        }
        if (owned)
            oriented.Dispose();
        _ = hash;
    }

    private SKBitmap Compose(ScreenChannel channel, DateTimeOffset now)
    {
        var background = channel.Background;
        var theme = channel.Theme;
        var scale = channel.Scale;
        var design = channel.DesignSize;
        if (channel.IdentifyStyle == IdentifyStyle.FoundIt && channel.IdentifyUntil > now)
            return ThemeStudio.FoundIt(design, channel.Model.Product);
        if (channel.IdentifyUntil > now)
            return ThemeStudio.Identify(design, channel.Model.Product, channel.Family == ScreenFamily.JungleLeopard ? ThemeStudio.Amber : ThemeStudio.Crimson);
        if (channel.Mode == ScreenMode.VirtualMonitor)
        {
            SKBitmap captured;
            var disposeCaptured = false;
            var desktop = channel.ActiveCapture(Capture);
            lock (desktop.Sync)
            {
                if (desktop.Frame != null)
                    captured = desktop.Frame;
                else
                {
                    captured = SyntheticWallpaper(channel.Model.VirtualMonitor, channel.Model.Product);
                    disposeCaptured = true;
                }
                var fittedLocked = FrameFit.Fit(captured, design, channel.Scale, SKColors.Black);
                if (disposeCaptured)
                    captured.Dispose();
                captured = fittedLocked;
                disposeCaptured = true;
            }
            var fitted = captured;
            if (disposeCaptured && !ReferenceEquals(captured, fitted))
                captured.Dispose();
            if (channel.OverlayOnCapture)
            {
                using var canvas = new SKCanvas(fitted);
                ThemeStudio.DrawHud(canvas, design, Telemetry);
            }
            return fitted;
        }
        return ThemeStudio.Render(theme, design, Telemetry, now, _cpu.Values(), _gpu.Values(), background, scale, hudOnly: false);
    }

    private static SKBitmap SyntheticWallpaper(SizePx size, string label)
    {
        var bmp = new SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(new SKColor(18, 42, 74));
        using var paint = new SKPaint
        {
            Color = SKColors.White,
            TextSize = Math.Clamp(size.Width / 18f, 14, 42),
            Typeface = SKTypeface.FromFamilyName("DejaVu Sans") ?? SKTypeface.Default,
            IsAntialias = true,
        };
        canvas.DrawText(label, 16, size.Height / 2f, paint);
        return bmp;
    }

    private void Consider(ScreenChannel channel, DateTimeOffset now, IReadOnlyList<DetectedUsb> devices, IReadOnlyList<string> processes, bool openDenied)
    {
        if (channel.Hidden)
            return;
        var usb = channel.EffectiveUsb;
        var present = devices.Any(d => d.Vid == usb.Vid && d.Pid == usb.Pid && (!d.Candidate || channel.UserUsb == usb));
        if (!present)
        {
            var sibling = devices.FirstOrDefault(d => PanelCatalog.Match(d.Vid, d.Pid).Any(m => m.Family == channel.Family));
            if (sibling != null)
            {
                var model = PanelCatalog.Match(sibling.Vid, sibling.Pid).First(m => m.Family == channel.Family);
                if (model.Id != channel.Model.Id && !(channel.Model.Id == "trofeo-11.3" && model.Usb.Pid == 0x5408))
                    SelectModelCore(channel, model.Id);
                present = true;
            }
        }
        if (channel.Link.Phase is PanelPhase.Failed or PanelPhase.Unsupported)
        {
            if (!present)
                channel.Link.DeviceAbsent(now);
            else if (channel.Link.Phase == PanelPhase.Failed && now >= channel.Link.ParkedUntil)
                channel.Link.RearmFromPark(now);
            return;
        }
        if (channel.Link.Phase is PanelPhase.Released or PanelPhase.Suspended)
            return;
        var warning = channel.IgnoreConflict ? null : VendorLock.Detect(channel.Family, processes, openDenied && present);
        if (openDenied && present)
        {
            channel.Link.Held(warning?.Message ?? "The USB device is busy.", HeldReason.PortBusy, now);
            channel.Warning = channel.Link.Detail;
            return;
        }
        if (warning != null && present)
        {
            channel.Link.Held(warning.Message, HeldReason.Vendor);
            channel.Warning = warning.Message;
            return;
        }
        channel.Warning = null;
        if (!present)
        {
            channel.LastSeen = DateTimeOffset.MinValue;
            channel.Link.DeviceAbsent(now);
            return;
        }
        if (channel.Link.Phase == PanelPhase.HeldByOtherApp)
        {
            if (channel.Link.Hold == HeldReason.PortBusy && present)
            {
                var wait = usb.Pid == 0x7792 ? TimeSpan.FromSeconds(10) : TimeSpan.FromSeconds(5);
                if (now - channel.Link.HeldAt >= wait)
                {
                    channel.Link.Reclaim(now);
                    QuietIf7792(channel, now);
                }
                return;
            }
            if (channel.Link.Hold != HeldReason.Vendor)
                return;
            if (!channel.IgnoreConflict && VendorLock.Find(channel.Family, processes) != null)
                return;
            channel.Link.Reclaim(now);
            QuietIf7792(channel, now);
            if (channel.Model.Usb.Pid != 0x7792)
                channel.Link.EnforceQuietUntil(now + ReconnectSchedule.HotplugDebounce);
            return;
        }
        if (channel.Link.Phase is PanelPhase.Missing or PanelPhase.Backoff)
        {
            if (!channel.Link.Due(now))
                return;
            if (channel.LastSeen == DateTimeOffset.MinValue)
            {
                channel.LastSeen = now;
                return;
            }
            if (now - channel.LastSeen < ReconnectSchedule.HotplugDebounce)
                return;
            channel.Link.BeginOpen(now);
            channel.Link.BeginHandshake();
        }
    }

    private void Note(string line)
    {
        AddNote(line);
    }

    public static int JpegEncoderCalls { get; internal set; }

    private static void PublishWire(ScreenChannel channel, byte[] jpeg)
    {
        if (channel.Family == ScreenFamily.JungleLeopard)
        {
            channel.EnsureWire(jpeg.Length + 32);
            int n = WireImage.WriteHongtai(channel.Wire, jpeg);
            channel.WireLength = n;
            channel.LastWire = channel.Wire.AsSpan(0, n).ToArray();
            return;
        }
        if (channel.Model.Transport == TransportKind.Hid)
        {
            int payload = 20 + jpeg.Length;
            int padded = (payload + 511) & ~511;
            channel.EnsureWire(padded);
            int n = WireImage.WriteHid(channel.Wire, channel.Framebuffer.Width, channel.Framebuffer.Height, jpeg);
            channel.WireLength = n;
            channel.LastWire = channel.Wire.AsSpan(0, n).ToArray();
            channel.LastReportCount = n / TrofeoHid.ReportPayload;
            return;
        }
        channel.LastWire = TrofeoLy.BuildTransfer(jpeg, channel.Model.Transport == TransportKind.Ly1Bulk ? TrofeoBulkKind.Ly1 : TrofeoBulkKind.Ly);
        channel.WireLength = channel.LastWire.Length;
    }

    private static void WriteThumbnail(ScreenChannel channel, SKBitmap oriented)
    {
        const int maxEdge = 640;
        int w = oriented.Width;
        int h = oriented.Height;
        if (w > maxEdge || h > maxEdge)
        {
            float scale = maxEdge / (float)Math.Max(w, h);
            w = Math.Max(1, (int)(oriented.Width * scale));
            h = Math.Max(1, (int)(oriented.Height * scale));
        }
        if (channel.Thumb == null || channel.Thumb.Width != w || channel.Thumb.Height != h)
        {
            channel.Thumb?.Dispose();
            channel.Thumb = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        }
        using (var canvas = new SKCanvas(channel.Thumb))
        {
            canvas.DrawBitmap(oriented, new SKRect(0, 0, w, h));
        }
        var span = channel.Thumb.GetPixelSpan();
        if (channel.PreviewBgra.Length != span.Length)
            channel.PreviewBgra = new byte[span.Length];
        span.CopyTo(channel.PreviewBgra);
        channel.PreviewW = w;
        channel.PreviewH = h;
    }

    public static ulong Hash(SKBitmap bmp)
    {
        var span = bmp.GetPixelSpan();
        int rowBytes = bmp.RowBytes;
        int tight = Math.Min(rowBytes, bmp.Width * 4);
        var hash = new System.IO.Hashing.XxHash3();
        for (int y = 0; y < bmp.Height; y++)
            hash.Append(span.Slice(y * rowBytes, tight));
        return hash.GetCurrentHashAsUInt64();
    }

    private FrameKey MakeKey(ScreenChannel channel, DateTimeOffset now)
    {
        var t = Telemetry;
        int step = PerformancePlan.TelemetryQuantStep;
        int fp = TelemetryFingerprint(t, step);
        bool portrait = channel.DesignSize.IsPortrait;
        return new FrameKey(
            (int)channel.Theme,
            channel.DesignSize.Width,
            channel.DesignSize.Height,
            (int)channel.Rotation,
            (int)channel.Scale,
            channel.DimPixels ? channel.Brightness : 100,
            channel.IdentifyUntil > now,
            channel.OverlayOnCapture,
            channel.Mode == ScreenMode.VirtualMonitor,
            channel.BackgroundKey?.GetHashCode() ?? 0,
            PerformancePlan.ClockTick(now, portrait),
            channel.Theme == BuiltInTheme.Crimson ? _lastSparkSecond : 0,
            Capture.Version,
            fp);
    }

    private static int Quant(double? value, int step) =>
        value is double n && double.IsFinite(n) ? (int)(n / step) : int.MinValue;

    private static int Quant(double value, int step) =>
        double.IsFinite(value) ? (int)(value / step) : int.MinValue;

    private static int TelemetryFingerprint(TelemetrySnapshot t, int step)
    {
        var hash = new HashCode();
        hash.Add(Quant(t.CpuTempC, step));
        hash.Add(Quant(t.CpuUsagePercent, step));
        hash.Add(Quant(t.CpuClockMhz, step));
        hash.Add(Quant(t.CpuPowerW, step));
        hash.Add(Quant(t.CpuFanRpm, step));
        hash.Add(t.CpuName);
        hash.Add(Quant(t.GpuTempC, step));
        hash.Add(Quant(t.GpuHotspotC, step));
        hash.Add(Quant(t.GpuCoreTempC, step));
        hash.Add(Quant(t.GpuHotspotTempC, step));
        hash.Add(Quant(t.GpuMemoryTempC, step));
        hash.Add(Quant(t.GpuUsagePercent, step));
        hash.Add(Quant(t.GpuVramUsedMb, step));
        hash.Add(Quant(t.GpuVramTotalMb, step));
        hash.Add(Quant(t.GpuClockMhz, step));
        hash.Add(Quant(t.GpuMemoryClockMhz, step));
        hash.Add(Quant(t.GpuBoardPowerW, step));
        hash.Add(Quant(t.GpuPowerW, step));
        hash.Add(Quant(t.GpuPowerPct, step));
        hash.Add(Quant(t.GpuFanRpm, step));
        hash.Add(Quant(t.GpuFanPct, step));
        hash.Add(t.GpuName);
        hash.Add(Quant(t.RamUsedGb, step));
        hash.Add(Quant(t.RamTotalGb, step));
        hash.Add(Quant(t.NetUpMbps, step));
        hash.Add(Quant(t.NetDownMbps, step));
        hash.Add(t.MediaPlaying);
        hash.Add(t.MediaTitle);
        hash.Add(t.MediaArtist);
        return hash.ToHashCode();
    }

    public bool NeedsTelemetry()
    {
        if (Simulation)
            return false;
        bool theme(ScreenChannel c) => !c.Paused && c.Mode != ScreenMode.VirtualMonitor
            && c.Link.Phase is PanelPhase.Streaming or PanelPhase.Simulated;
        bool hud = (Jungle.Mode == ScreenMode.VirtualMonitor && Jungle.OverlayOnCapture)
            || (Trofeo.Mode == ScreenMode.VirtualMonitor && Trofeo.OverlayOnCapture);
        return theme(Jungle) || theme(Trofeo) || hud || PreviewWanted;
    }

    private int _disposed;
    private int _ticks;
    private readonly List<SKBitmap> _retired = [];

    private void RetireBitmap(SKBitmap? bitmap)
    {
        if (bitmap == null)
            return;
        if (_ticks == 0)
            bitmap.Dispose();
        else
            _retired.Add(bitmap);
    }

    private void DrainRetired()
    {
        if (_ticks != 0)
            return;
        foreach (var bitmap in _retired)
            bitmap.Dispose();
        _retired.Clear();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        lock (_gate)
        {
            RetireBitmap(Jungle.Background);
            RetireBitmap(Trofeo.Background);
            RetireBitmap(Jungle.Thumb);
            RetireBitmap(Trofeo.Thumb);
            Jungle.Background = null;
            Trofeo.Background = null;
            Jungle.Thumb = null;
            Trofeo.Thumb = null;
            DrainRetired();
            lock (Capture.Sync)
            {
                Capture.Frame?.Dispose();
                Capture.Frame = null;
            }
        }
    }
}

public sealed class JpegQuality
{
    public int Q { get; set; } = 50;
    public double Slope { get; set; } = 0.025;
    public int Frames { get; private set; }
    public int Attempts { get; private set; }

    public byte[] Encode(SKBitmap bmp, int maxBytes, int targetBytes)
    {
        int q = Math.Clamp(Q, 5, 80);
        Attempts = 0;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            Attempts++;
            using var data = bmp.Encode(SKEncodedImageFormat.Jpeg, q);
            if (data == null)
                break;
            var bytes = data.ToArray();
            var info = Jpeg420Encoder.Inspect(bytes);
            bool fit = info.Baseline && info.Sampling420 && bytes.Length <= maxBytes && (bytes.Length <= targetBytes || q <= 50);
            if (!fit)
            {
                double ratio = 0.9 * targetBytes / Math.Max(1, bytes.Length);
                int jump = (int)Math.Round(Math.Log(Math.Max(0.05, ratio)) / Math.Clamp(Slope, 0.008, 0.07));
                q = attempt >= 2 ? Math.Max(5, q - 8) : Math.Clamp(q + jump, 5, 80);
                continue;
            }
            Frames++;
            if (bytes.Length < targetBytes * 0.8 && q < 80 && Frames % 4 == 0)
            {
                double up = Math.Log(0.85 * targetBytes / Math.Max(1, bytes.Length)) / Math.Clamp(Slope, 0.008, 0.07);
                Q = Math.Clamp(q + Math.Clamp((int)Math.Round(up), 1, 15), 5, 80);
            }
            else
                Q = q;
            return bytes;
        }
        ScreenDesk.JpegEncoderCalls++;
        return Jpeg420Encoder.EncodeWithin(FrameFit.ToRgb(bmp), bmp.Width, bmp.Height, maxBytes, targetBytes);
    }
}

public readonly record struct FrameKey(
    int Theme, int W, int H, int Rotation, int Scale, int Brightness,
    bool Identify, bool Overlay, bool Virtual, int Background, long Clock, int Spark, int Capture, int Telemetry);

public sealed record DetectedUsb(int Vid, int Pid, string Path, string? Port, string DriverService, bool Candidate = false, string? InstanceHash = null);
