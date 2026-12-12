#if DUALLCD_WINDOWS
using System.Diagnostics;
using System.IO.Pipes;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using DualLcd.Core;
using DualLcd.Protocols;
using DualLcd.Rendering;
using DualLcd.Session;
using SkiaSharp;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace DualLcd.Platform.Windows;

public static class WindowsRuntimeHost
{
    private static CancellationTokenSource? _linked;
    private static Thread? _transport;
    private static Thread? _trofeo;
    private static Thread? _telemetry;
    private static Thread? _capture;
    private static readonly object _jungleLock = new();
    private static readonly object _trofeoLock = new();
    private static IDisposable? _jungleHandle;
    private static IDisposable? _trofeoHandle;
    private static IntPtr _deviceNotify;
    private static LhmGpuSession? Sensors;
    private static readonly ScanClock Scans = new();
    private static List<DetectedUsb> _lastDevices = [];
    private static string[] _lastNames = [];
    private static readonly ManualResetEventSlim HandlesClosed = new(true);
    private static IntPtr _powerRegistration;
    private static long _lastNetIn;
    private static long _lastNetOut;
    private static DateTimeOffset _lastNetAt;

    public static void Start(ScreenDesk desk, CancellationToken token)
    {
        _linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        var cancel = _linked.Token;
        Sensors = new LhmGpuSession(desk.GpuSession);
        RegisterPower(desk);
        DeviceNotify.Register(ref _deviceNotify);
        _transport = StartThread("DualLcd.Transport", ThreadPriority.Normal, () => TransportLoop(desk, cancel));
        _trofeo = StartThread("DualLcd.Trofeo", ThreadPriority.Normal, () => TrofeoLoop(desk, cancel));
        _telemetry = StartThread("DualLcd.Telemetry", ThreadPriority.BelowNormal, () => { ProcessBudget.MarkWorker(); TelemetryLoop(desk, cancel); });
        _capture = StartThread("DualLcd.Capture", ThreadPriority.BelowNormal, () => { ProcessBudget.MarkWorker(); CaptureLoop(desk, cancel); });
    }

    private static Thread StartThread(string name, ThreadPriority priority, ThreadStart body)
    {
        var thread = new Thread(body) { IsBackground = true, Name = name, Priority = priority };
        thread.Start();
        return thread;
    }

    public static void Stop()
    {
        try
        {
            _linked?.Cancel();
            try
            {
                _transport?.Join(TimeSpan.FromSeconds(3));
                _trofeo?.Join(TimeSpan.FromSeconds(3));
                _telemetry?.Join(TimeSpan.FromSeconds(3));
                _capture?.Join(TimeSpan.FromSeconds(3));
            }
            catch (Exception)
            {
            }
        }
        finally
        {
            try
            {
                if (_powerRegistration != IntPtr.Zero)
                {
                    PowerUnregisterSuspendResumeNotification(_powerRegistration);
                    _powerRegistration = IntPtr.Zero;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                Sensors?.Dispose();
            }
            catch (Exception)
            {
            }
            Sensors = null;
            DeviceNotify.Unregister(ref _deviceNotify);
            _transport = null;
            _trofeo = null;
            _telemetry = null;
            _capture = null;
        }
    }

    private static void TransportLoop(ScreenDesk desk, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            if (desk.Simulation)
            {
                HandlesClosed.Set();
                var demoNow = DateTimeOffset.UtcNow;
                if (Scans.Due(demoNow, TimeSpan.FromSeconds(3)))
                {
                    try
                    {
                        _lastDevices = Scan();
                        desk.Poll(demoNow, _lastDevices, []);
                    }
                    catch (Exception ex)
                    {
                        desk.AddNote("Demo scan: " + ex.Message);
                    }
                }
                WaitTransport(cancel, 200, HostSignals.Jungle);
                continue;
            }
            var now = DateTimeOffset.UtcNow;
            try
            {
            List<DetectedUsb> devices = _lastDevices;
            string[] names = [];
            bool opening = desk.Jungle.Link.Phase is PanelPhase.Backoff or PanelPhase.Handshake
                || desk.Trofeo.Link.Phase is PanelPhase.Backoff or PanelPhase.Handshake;
            bool held = desk.Jungle.Link.Phase == PanelPhase.HeldByOtherApp || desk.Trofeo.Link.Phase == PanelPhase.HeldByOtherApp;
            bool streaming = desk.Jungle.Link.Phase == PanelPhase.Streaming && desk.Trofeo.Link.Phase == PanelPhase.Streaming;
            if (Scans.Due(now, ScanSchedule.Interval(opening, held, streaming)))
            {
                devices = Scan();
                _lastDevices = devices;
                bool denied = _deniedJungle || _deniedTrofeo;
                if (!ScanSchedule.WantProcessList(streaming, denied))
                {
                    names = _lastNames;
                    goto polled;
                }
                names = VendorProcessNames();
                _lastNames = names;
                polled:
                desk.Poll(now, devices, names, _deniedJungle, _deniedTrofeo);
                _deniedJungle = false;
                _deniedTrofeo = false;
            }
            lock (_jungleLock)
            {
                _jungleHandle = OpenIfHandshake(desk, desk.Jungle, _jungleHandle, now, devices);
                WriteIfDue(desk, desk.Jungle, _jungleHandle, now);
                if (desk.Jungle.Link.CloseHandles)
                {
                    _jungleHandle?.Dispose();
                    _jungleHandle = null;
                    desk.Jungle.Link.ConsumeCloseRequest();
                }
            }
            }
            catch (Exception ex)
            {
                desk.AddNote("Transport: " + ex.Message);
                WaitTransport(cancel, 500, HostSignals.Jungle);
            }
            if (!desk.Jungle.Link.CloseHandles && !desk.Trofeo.Link.CloseHandles)
                HandlesClosed.Set();
            WaitTransport(cancel, TransportWait(desk), HostSignals.Jungle);
        }
        lock (_jungleLock)
        {
            _jungleHandle?.Dispose();
            _jungleHandle = null;
        }
    }

    private static void TrofeoLoop(ScreenDesk desk, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            if (desk.Simulation)
            {
                WaitTransport(cancel, 200, HostSignals.Trofeo);
                continue;
            }
            var now = DateTimeOffset.UtcNow;
            try
            {
                lock (_trofeoLock)
                {
                    _trofeoHandle = OpenIfHandshake(desk, desk.Trofeo, _trofeoHandle, now, _lastDevices);
                    WriteIfDue(desk, desk.Trofeo, _trofeoHandle, now);
                    if (desk.Trofeo.Link.CloseHandles)
                    {
                        _trofeoHandle?.Dispose();
                        _trofeoHandle = null;
                        desk.Trofeo.Link.ConsumeCloseRequest();
                    }
                }
            }
            catch (Exception ex)
            {
                desk.AddNote("Transport: " + ex.Message);
            }
            WaitTransport(cancel, TransportWait(desk), HostSignals.Trofeo);
        }
        lock (_trofeoLock)
        {
            _trofeoHandle?.Dispose();
            _trofeoHandle = null;
        }
    }

    private static string[] VendorProcessNames()
    {
        var names = new List<string>();
        foreach (var needle in VendorLock.JungleProcesses.Concat(VendorLock.TrofeoProcesses).Concat(VendorLock.SharedProcesses))
        {
            Process[] found;
            try
            {
                found = Process.GetProcessesByName(needle);
            }
            catch (Exception)
            {
                continue;
            }
            foreach (var proc in found)
            {
                names.Add(proc.ProcessName);
                proc.Dispose();
            }
        }
        return names.ToArray();
    }

    private static int TransportWait(ScreenDesk desk)
    {
        int next = (int)desk.NextWake(DateTimeOffset.UtcNow).TotalMilliseconds;
        if (next < 15)
            return 15;
        return next > 1000 ? 1000 : next;
    }

    private static void WaitTransport(CancellationToken cancel, int milliseconds, EventWaitHandle frame)
    {
        if (HostSignals.Devices.WaitOne(0))
            HostSignals.Devices.Reset();
        WaitHandle.WaitAny([cancel.WaitHandle, frame, HostSignals.Devices], milliseconds);
    }

    private static IDisposable? OpenIfHandshake(ScreenDesk desk, ScreenChannel channel, IDisposable? current, DateTimeOffset now, IReadOnlyList<DetectedUsb> devices)
    {
        if (channel.Link.Phase != PanelPhase.Handshake || current != null)
            return current;
        HandlesClosed.Reset();
        SerialByteLink? link = null;
        HidPanelLink? hid = null;
        TrofeoBulkPort? bulk = null;
        try
        {
            if (channel.Family == ScreenFamily.JungleLeopard)
            {
                var usb = channel.EffectiveUsb;
                var port = devices.FirstOrDefault(d => d.Vid == usb.Vid && d.Pid == usb.Pid)?.Port;
                if (string.IsNullOrWhiteSpace(port))
                {
                    desk.MarkTransportClosed(channel, now, "COM port not resolved");
                    return null;
                }
                var line = SerialLadder.Parse(channel.SerialProfile);
                link = new SerialByteLink(port, line.Baud, line.Dtr, line.Rts);
                var session = new HongtaiSession(link, usb.Pid, channel.Framebuffer, PerformancePlan.PfResend, new SleepPacer());
                var identity = session.Open();
                if (!desk.ApplyHongtaiIdentity(channel, identity))
                {
                    try { session.Close(); } catch (Exception) { }
                    link.Dispose();
                    return null;
                }
                var opened = link;
                link = null;
                return new SerialSession(opened, session);
            }
            if (channel.Model.Transport is TransportKind.LyBulk or TransportKind.Ly1Bulk)
            {
                bulk = TrofeoBulkPort.TryOpen(channel.Model.Usb.Vid, channel.Model.Usb.Pid, out var bulkError);
                if (bulk == null)
                {
                    if (channel.Model.Usb.Pid is 0x5408 or 0x5409)
                        desk.SetDriverNeeded(channel, true);
                    throw new InvalidOperationException(bulkError ?? "The screen driver is not ready.");
                }
                var info = bulk.Handshake(channel.Model.Transport == TransportKind.Ly1Bulk ? TrofeoBulkKind.Ly1 : TrofeoBulkKind.Ly);
                desk.ApplyTrofeoLy(info);
                var opened = bulk;
                bulk = null;
                return opened;
            }
            if (channel.Model.Transport == TransportKind.Hid)
            {
                hid = HidPanelLink.TryOpen(channel.Model.Usb.Vid, channel.Model.Usb.Pid, out var error);
                if (hid == null)
                    throw new InvalidOperationException(error ?? "HID open failed.");
                hid.WriteReports([TrofeoHid.HandshakeReport()]);
                var reply = hid.Read(513);
                if (!TrofeoHid.TryParse(reply, out var pm, out var sub, out _))
                    throw new InvalidOperationException("Trofeo handshake was not understood.");
                desk.ApplyTrofeoHid(channel, pm, sub);
                var opened = hid;
                hid = null;
                return opened;
            }
            return current;
        }
        catch (UnauthorizedAccessException ex)
        {
            link?.Dispose();
            hid?.Dispose();
            bulk?.Dispose();
            channel.Link.Held(ex.Message, HeldReason.PortBusy, now);
            if (channel.Family == ScreenFamily.JungleLeopard)
                _deniedJungle = true;
            else
                _deniedTrofeo = true;
            return null;
        }
        catch (Exception ex)
        {
            link?.Dispose();
            hid?.Dispose();
            bulk?.Dispose();
            desk.MarkTransportClosed(channel, now, ex.Message);
            return null;
        }
    }

    private static bool _deniedJungle;
    private static bool _deniedTrofeo;
    private static int _jungleSeq;
    private static int _trofeoSeq;
    private static int _jungleResend;
    private static int _trofeoResend;

    private static void WriteIfDue(ScreenDesk desk, ScreenChannel channel, IDisposable? transport, DateTimeOffset now)
    {
        if (transport == null || channel.Link.Phase != PanelPhase.Streaming)
            return;
        TransportGuard.Write(desk, channel, now, () =>
        {
            if (transport is SerialSession serial)
            {
                bool fresh = channel.FrameSeq != _jungleSeq && channel.LastJpeg != null;
                bool resend = channel.ResendSeq != _jungleResend && channel.LastWire != null;
                if (fresh)
                {
                    serial.Session.Show(channel.LastJpeg!, now);
                    _jungleSeq = channel.FrameSeq;
                    _jungleResend = channel.ResendSeq;
                }
                else if (resend)
                {
                    if (channel.LastWire != null)
                        serial.Session.ResendCached(channel.LastWire, now);
                    else
                        serial.Session.Resend(now);
                    _jungleResend = channel.ResendSeq;
                }
                else if (serial.Session.KeepaliveDue(now))
                    serial.Session.Resend(now);
                var scratch = new byte[64];
                int n = serial.Link.Read(scratch);
                if (n > 0)
                    serial.Session.Ingest(scratch.AsSpan(0, n));
                if (channel.Model.Usb.Pid == 0x7788 && channel.Brightness != channel.SentBrightness)
                {
                    serial.Session.SetBrightness(channel.Brightness);
                    channel.SentBrightness = channel.Brightness;
                }
                if (serial.Session.Fault != null)
                    desk.MarkTransportClosed(channel, now, serial.Session.Fault);
            }
            else if (transport is HidPanelLink hid && channel.LastWire != null && (channel.FrameSeq != _trofeoSeq || channel.ResendSeq != _trofeoResend))
            {
                hid.WriteReports(TrofeoHid.Reports(channel.LastWire));
                _trofeoSeq = channel.FrameSeq;
                _trofeoResend = channel.ResendSeq;
            }
            else if (transport is TrofeoBulkPort bulk && channel.LastWire != null && (channel.FrameSeq != _trofeoSeq || channel.ResendSeq != _trofeoResend))
            {
                bulk.WriteFrame(channel.LastWire);
                _trofeoSeq = channel.FrameSeq;
                _trofeoResend = channel.ResendSeq;
            }
        });
    }

    private static List<DetectedUsb> Scan()
    {
        var hid = new List<(int Vid, int Pid)>();
        var bulk = new List<(int Vid, int Pid, string Path)>();
        foreach (var model in PanelCatalog.All)
        {
            if (model.Transport == TransportKind.Hid
                && HidSharp.DeviceList.Local.GetHidDevices(model.Usb.Vid, model.Usb.Pid).Any())
                hid.Add((model.Usb.Vid, model.Usb.Pid));
            if (model.Transport is TransportKind.LyBulk or TransportKind.Ly1Bulk
                && TrofeoBulkPort.IsPresent(model.Usb.Vid, model.Usb.Pid, out var path))
                bulk.Add((model.Usb.Vid, model.Usb.Pid, path ?? model.Usb.Text));
        }
        return DeviceScan.Build(SerialPortInventory.Scan(), hid, bulk).ToList();
    }

    private static void TelemetryLoop(ScreenDesk desk, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                if (desk.Simulation || Sensors == null || !desk.NeedsTelemetry())
                {
                    cancel.WaitHandle.WaitOne(PerformancePlan.TelemetryMilliseconds);
                    continue;
                }
                var gpu = Sensors.Read(desk.ChosenGpu, null, null, desk.UseHwinfo);
                GpuSensors? adlx = null;
                GpuSensors? counters = null;
                if (gpu is not { Ok: true })
                {
                    adlx = AdlxGpu.TryRead(desk.ChosenGpu);
                    if (adlx is not { Ok: true })
                        counters = GpuCounters.TryRead();
                }
                var chain = GpuTelemetryChain.Select(gpu?.Vendor ?? GpuVendor.Unknown, gpu, adlx, counters);
                if (desk.UseHwinfo && (chain == null || chain.CoreTempC == null || chain.HotspotTempC == null))
                {
                    var readings = HwinfoReader.TryRead(desk.ChosenGpu);
                    if (readings != null && chain != null)
                        chain = HwinfoGpuOverride.Apply(chain, readings, true);
                }
                var now = DateTimeOffset.UtcNow;
                NoteGame(now);
                var sample = BuildSample(desk, now, chain);
                NoteGpuHeat(sample.GpuUsagePercent, now);
                desk.SetLiveTelemetry(sample);
                if (_hwCacheAt == default || now - _hwCacheAt >= TimeSpan.FromSeconds(30))
                {
                    desk.SetPawn(PawnIoProbe.Read());
                    desk.SetAdapters(VideoControllers());
                    _hwCacheAt = now;
                }
                int vm = (desk.Jungle.Mode == ScreenMode.VirtualMonitor ? 1 : 0) + (desk.Trofeo.Mode == ScreenMode.VirtualMonitor ? 1 : 0);
                if (desk.ChosenGpu != null && vm > 0)
                {
                    try
                    {
                        Displays.OnGpu(desk.ChosenGpu, command => { VddPipe.Send(command); }, vm);
                    }
                    catch (Exception ex)
                    {
                        desk.AddNote("Virtual display pipe: " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                desk.AddNote("Telemetry: " + ex.Message);
            }
            cancel.WaitHandle.WaitOne(PerformancePlan.TelemetryMilliseconds);
        }
    }

    private static DateTimeOffset _hwCacheAt;
    private static DateTimeOffset _qunsAt;
    private static DateTimeOffset _quietSince;
    private static int _hotSamples;
    private static DateTimeOffset _coolSince;

    private static void NoteGame(DateTimeOffset now)
    {
        if (PerformancePlan.Mode != PerfMode.Auto || now - _qunsAt < TimeSpan.FromSeconds(3))
            return;
        _qunsAt = now;
        if (SHQueryUserNotificationState(out int state) != 0)
            return;
        bool busy = PerformancePlan.GameIsActive(state);
        if (busy)
        {
            PerformancePlan.AutoInGame = true;
            _quietSince = default;
            return;
        }
        if (!PerformancePlan.AutoInGame)
            return;
        if (_quietSince == default)
            _quietSince = now;
        else if (now - _quietSince >= TimeSpan.FromSeconds(10))
            PerformancePlan.AutoInGame = false;
    }

    private static void NoteGpuHeat(double usage, DateTimeOffset now)
    {
        if (usage >= 90)
        {
            _hotSamples++;
            _coolSince = default;
            if (_hotSamples >= 3)
                PerformancePlan.GpuHot = true;
            return;
        }
        _hotSamples = 0;
        if (!PerformancePlan.GpuHot)
            return;
        if (usage < 75)
        {
            if (_coolSince == default)
                _coolSince = now;
            else if (now - _coolSince >= TimeSpan.FromSeconds(5))
                PerformancePlan.GpuHot = false;
        }
        else
            _coolSince = default;
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    private static TelemetrySnapshot BuildSample(ScreenDesk desk, DateTimeOffset now, GpuSensors? gpu)
    {
        var blank = TelemetrySnapshot.Empty(now) with
        {
            CpuName = string.IsNullOrWhiteSpace(desk.CpuLabel) ? "CPU" : desk.CpuLabel,
            GpuName = gpu?.Name ?? desk.GpuLabel,
            GpuSource = gpu?.Source ?? "unavailable",
        };
        var merged = TelemetryMerge.ApplyGpu(blank, gpu);
        var (up, down) = NetMbps(now);
        var cpu = Sensors?.ReadCpu();
        return merged with
        {
            NetUpMbps = up,
            NetDownMbps = down,
            RamUsedGb = RamUsed(),
            RamTotalGb = RamTotal(),
            CpuName = cpu?.Name ?? merged.CpuName,
            CpuTempC = cpu?.TempC,
            CpuUsagePercent = cpu?.LoadPct ?? merged.CpuUsagePercent,
            CpuClockMhz = cpu?.ClockMhz ?? merged.CpuClockMhz,
            CpuPowerW = cpu?.PowerW ?? merged.CpuPowerW,
        };
    }

    private static (double Up, double Down) NetMbps(DateTimeOffset now)
    {
        long inn = 0, outb = 0;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;
            var stat = nic.GetIPStatistics();
            inn += stat.BytesReceived;
            outb += stat.BytesSent;
        }
        if (_lastNetAt == default)
        {
            _lastNetAt = now;
            _lastNetIn = inn;
            _lastNetOut = outb;
            return (0, 0);
        }
        var seconds = Math.Max(0.1, (now - _lastNetAt).TotalSeconds);
        var rate = NetRate.Compute(_lastNetIn, _lastNetOut, inn, outb, seconds);
        _lastNetAt = now;
        _lastNetIn = inn;
        _lastNetOut = outb;
        return (rate.UpMBps, rate.DownMBps);
    }

    private static double RamUsed()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? (status.TotalPhys - status.AvailPhys) / 1024d / 1024d / 1024d : 0;
    }

    private static double RamTotal()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? status.TotalPhys / 1024d / 1024d / 1024d : 0;
    }

    private static IEnumerable<string> VideoControllers()
    {
        using var searcher = new System.Management.ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
        foreach (System.Management.ManagementObject item in searcher.Get())
        {
            if (item["Name"] is string name)
                yield return name;
        }
    }

    private static void CaptureLoop(ScreenDesk desk, CancellationToken cancel)
    {
        // One capture per screen in Virtual Monitor mode, each on its own virtual output.
        var captures = new PerChannelCapture(desk, (width, height, exclude) => new DxgiDuplication(width, height, exclude));
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                captures.Sync();
                if (desk.Jungle.Mode == ScreenMode.VirtualMonitor || desk.Trofeo.Mode == ScreenMode.VirtualMonitor)
                    DisplayArranger.Reverify(desk);
                cancel.WaitHandle.WaitOne(250);
            }
        }
        finally
        {
            captures.StopAll();
        }
    }

    private static void RegisterPower(ScreenDesk desk)
    {
        _power = (context, type, setting) =>
        {
            var now = DateTimeOffset.UtcNow;
            if (!_fold.OnCode(type, now))
                return 0;
            if (PowerBroadcast.IsSuspend(type))
            {
                desk.OnSuspend();
                HandlesClosed.Reset();
                HandlesClosed.Wait(TimeSpan.FromMilliseconds(1500));
            }
            else
                desk.OnResume(now);
            return 0;
        };
        var parameters = new PowerNative.DeviceNotifySubscribeParameters
        {
            Callback = Marshal.GetFunctionPointerForDelegate(_power),
        };
        PowerNative.PowerRegisterSuspendResumeNotification(PowerNative.DeviceNotifyCallback, ref parameters, out _powerRegistration);
    }

    private static readonly PowerEventFold _fold = new();
    private static readonly VddCoordinator Displays = new();

    [DllImport("powrprof.dll", EntryPoint = "PowerUnregisterSuspendResumeNotification", ExactSpelling = true)]
    private static extern uint PowerUnregisterSuspendResumeNotification(IntPtr registration);

    private static PowerCallback? _power;

    private delegate int PowerCallback(IntPtr context, int type, IntPtr setting);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    private sealed class SerialSession(SerialByteLink link, HongtaiSession session) : IDisposable
    {
        public SerialByteLink Link { get; } = link;
        public HongtaiSession Session { get; } = session;
        public void Dispose()
        {
            try { Session.Close(); } catch (Exception) { }
            Link.Dispose();
        }
    }
}

public static class VddPipe
{
    public static string ClientName => AppIdentity.PipeName;

    public static string Send(string command, int connectMilliseconds = 2000)
    {
        using var pipe = new NamedPipeClientStream(".", ClientName, PipeDirection.InOut, PipeOptions.Asynchronous);
        pipe.Connect(connectMilliseconds);
        var bytes = Encoding.Unicode.GetBytes(command);
        pipe.Write(bytes, 0, bytes.Length);
        pipe.Flush();
        var buffer = new byte[512];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        int n = pipe.ReadAsync(buffer, 0, buffer.Length, cts.Token).GetAwaiter().GetResult();
        return Encoding.Unicode.GetString(buffer, 0, Math.Max(0, n));
    }
}

public static class AdlxGpu
{
    private static bool? _present;

    public static GpuSensors? TryRead(string? name)
    {
        _present ??= File.Exists(Path.Combine(Environment.SystemDirectory, "amdadlx64.dll"))
            || File.Exists(Path.Combine(AppContext.BaseDirectory, "amdadlx64.dll"));
        if (_present == false)
            return null;
        _ = name;
        return null;
    }
}

public static class GpuCounters
{
    private static readonly Dictionary<string, PerformanceCounter> Cached = new();
    private static string[] _names = [];
    private static DateTimeOffset _namesAt;

    public static GpuSensors? TryRead()
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (_names.Length == 0 || now - _namesAt >= TimeSpan.FromSeconds(30))
            {
                _names = new PerformanceCounterCategory("GPU Engine").GetInstanceNames();
                _namesAt = now;
                var live = new HashSet<string>(_names);
                foreach (var key in Cached.Keys.ToArray())
                {
                    if (live.Contains(key))
                        continue;
                    Cached[key].Dispose();
                    Cached.Remove(key);
                }
                if (Cached.Count > 256)
                {
                    foreach (var counter in Cached.Values)
                        counter.Dispose();
                    Cached.Clear();
                }
            }
            var samples = new List<(string Instance, double Value)>();
            foreach (var name in _names)
            {
                if (!name.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!Cached.TryGetValue(name, out var counter))
                {
                    counter = new PerformanceCounter("GPU Engine", "Utilization Percentage", name, true);
                    Cached[name] = counter;
                    counter.NextValue();
                    continue;
                }
                samples.Add((name, counter.NextValue()));
            }
            if (samples.Count == 0)
                return null;
            double util = GpuEngineAggregator.Sum(samples, null);
            return new GpuSensors(true, "counters", "GPU", GpuVendor.Unknown, null, null, null, null, null, null, null, null, null, util, null, null);
        }
        catch (Exception)
        {
            return null;
        }
    }
}

public static class HwinfoReader
{
    private static DateTimeOffset _offUntil;
    private static Mutex? _mutex;
    private static System.IO.MemoryMappedFiles.MemoryMappedFile? _map;
    private static readonly byte[] _buffer = new byte[1024 * 1024];

    public static IReadOnlyList<HwinfoReading>? TryRead(string? gpuName)
    {
        if (DateTimeOffset.UtcNow < _offUntil)
            return null;
        try
        {
            _mutex ??= Mutex.OpenExisting(@"Global\HWiNFO_SM2_MUTEX");
            if (!HwinfoMutex.TryHold(_mutex, 100, out var hold) || hold == null)
                return null;
            using (hold)
            {
                _map ??= System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(HwinfoMemory.MappingName, System.IO.MemoryMappedFiles.MemoryMappedFileRights.Read);
                using var view = _map.CreateViewStream(0, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read);
                int n = view.Read(_buffer, 0, _buffer.Length);
                if (!HwinfoMemory.TrySelect(_buffer.AsSpan(0, n).ToArray(), DateTimeOffset.UtcNow, gpuName ?? "", out var readings, out _))
                    return null;
                return readings;
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            _offUntil = DateTimeOffset.UtcNow.AddSeconds(12);
            _mutex = null;
            _map = null;
            return null;
        }
    }
}

/// <summary>
/// The polite, unelevated half of Close &amp; Connect: finds the whitelisted vendor process tree and
/// posts WM_CLOSE to its top-level windows. A UIPI refusal (error 5) means the app runs elevated.
/// </summary>
public sealed class VendorWindowNative : IVendorWindows
{
    public IReadOnlyList<string> Running(ScreenFamily family)
    {
        var names = family == ScreenFamily.JungleLeopard ? VendorLock.JungleProcesses : VendorLock.TrofeoProcesses;
        var found = new List<string>();
        foreach (var name in names)
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(name);
            }
            catch (InvalidOperationException)
            {
                continue;
            }
            foreach (var process in processes)
            {
                found.Add(process.ProcessName);
                process.Dispose();
            }
        }
        return found;
    }

    public VendorCloseAttempt PostClose(IReadOnlyList<string> processNames) => Close(processNames);

    public static VendorCloseAttempt Close(IReadOnlyList<string> names)
    {
        var tree = ProcessTree(names);
        int windows = 0;
        int posted = 0;
        bool denied = false;
        if (tree.Count == 0)
            return new VendorCloseAttempt(0, 0, false);
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (!tree.Contains(pid))
                return true;
            windows++;
            if (PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero))
                posted++;
            else if (Marshal.GetLastWin32Error() == 5)
                denied = true;
            return true;
        }, IntPtr.Zero);
        return new VendorCloseAttempt(windows, posted, denied);
    }

    /// <summary>Exact image-name matches plus every child process (Electron helpers), via a Toolhelp parent-PID walk.</summary>
    public static HashSet<uint> ProcessTree(IReadOnlyList<string> names)
    {
        var parents = new Dictionary<uint, (uint Parent, string Image)>();
        var snap = CreateToolhelp32Snapshot(2, 0);
        if (snap != new IntPtr(-1))
        {
            try
            {
                var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
                if (Process32FirstW(snap, ref entry))
                {
                    do
                    {
                        var image = entry.ExeFile ?? "";
                        if (image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            image = image[..^4];
                        parents[entry.ProcessId] = (entry.ParentProcessId, image);
                    }
                    while (Process32NextW(snap, ref entry));
                }
            }
            finally
            {
                CloseHandle(snap);
            }
        }
        var tree = parents.Where(p => names.Contains(p.Value.Image, StringComparer.OrdinalIgnoreCase)).Select(p => p.Key).ToHashSet();
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var (pid, info) in parents)
            {
                if (!tree.Contains(pid) && info.Parent != 0 && tree.Contains(info.Parent))
                {
                    tree.Add(pid);
                    grew = true;
                }
            }
        }
        return tree;
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lparam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumWindows(EnumProc proc, IntPtr lparam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wparam, IntPtr lparam);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}

public sealed class TrofeoBulkPort : IBulkPipe
{
    public byte OutId { get; private set; } = 0x09;
    public byte InId { get; private set; } = 0x81;
    public TrofeoBulkKind Kind { get; private set; } = TrofeoBulkKind.Ly;
    private readonly IntPtr _file;
    private readonly IntPtr _iface;
    private int _disposed;

    private TrofeoBulkPort(IntPtr file, IntPtr iface)
    {
        _file = file;
        _iface = iface;
        DiscoverPipes();
        SetTimeout(OutId, 2000);
        SetTimeout(InId, 1000);
    }

    public static bool IsPresent(int vid, int pid, out string? path)
    {
        path = FindPath(vid, pid, UsbDeviceGuid);
        return path != null;
    }

    public static TrofeoBulkPort? TryOpen(int vid, int pid, out string? error)
    {
        error = null;
        string? path = FindPath(vid, pid);
        if (path == null)
        {
            error = $"WinUSB device {vid:X4}:{pid:X4} was not found.";
            return null;
        }
        var handle = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (handle == new IntPtr(-1))
        {
            error = "WinUSB open failed. The Trofeo may still be using another driver.";
            return null;
        }
        if (!WinUsb_Initialize(handle, out var iface))
        {
            CloseHandle(handle);
            var alternate = FindPath(vid, pid, ReadDeviceInterfaceGuid(vid, pid) ?? UsbDeviceGuid);
            if (alternate == null || alternate == path)
            {
                error = "WinUsb_Initialize failed. The screen driver is not ready.";
                return null;
            }
            return TryOpenPath(alternate, out error);
        }
        return new TrofeoBulkPort(handle, iface);
    }

    private static TrofeoBulkPort? TryOpenPath(string path, out string? error)
    {
        error = null;
        var handle = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (handle == new IntPtr(-1) || !WinUsb_Initialize(handle, out var iface))
        {
            if (handle != new IntPtr(-1))
                CloseHandle(handle);
            error = "WinUsb_Initialize failed on the device interface GUID.";
            return null;
        }
        return new TrofeoBulkPort(handle, iface);
    }

    public TrofeoLyInfo Handshake(TrofeoBulkKind kind)
    {
        Kind = kind;
        return LySession.Handshake(this, kind);
    }

    public void WriteFrame(byte[] wire)
    {
        foreach (var burst in TrofeoLy.Bursts(wire, Kind))
            Write(burst);
        var ack = Read(512);
        if (!TrofeoLy.AckOk(ack))
            throw new IOException("The Trofeo did not acknowledge the frame.");
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        if (!WinUsb_WritePipe(_iface, OutId, data.ToArray(), (uint)data.Length, out _, IntPtr.Zero))
            throw new IOException("WinUSB write failed (" + Marshal.GetLastWin32Error() + ").");
    }

    public byte[] Read(int length)
    {
        var buffer = new byte[length];
        if (!WinUsb_ReadPipe(_iface, InId, buffer, (uint)buffer.Length, out uint got, IntPtr.Zero))
            throw new TimeoutException("WinUSB read failed (" + Marshal.GetLastWin32Error() + ").");
        return buffer.AsSpan(0, (int)Math.Min(got, (uint)buffer.Length)).ToArray();
    }

    private void DiscoverPipes()
    {
        var found = new List<(byte Id, int PipeType)>();
        if (WinUsb_QueryInterfaceSettings(_iface, 0, out var settings))
        {
            for (byte i = 0; i < settings.NumEndpoints; i++)
            {
                if (WinUsb_QueryPipe(_iface, 0, i, out var pipe))
                    found.Add((pipe.PipeId, pipe.PipeType));
            }
        }
        if (found.Count > 0)
            (OutId, InId) = LySession.PickPipes(found);
    }

    private void SetTimeout(byte pipe, int milliseconds)
    {
        WinUsb_SetPipePolicy(_iface, pipe, 3, 4, ref milliseconds);
        byte clear = 1;
        WinUsb_SetPipePolicy(_iface, pipe, 2, 1, ref clear);
    }

    private static readonly Guid UsbDeviceGuid = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");

    private static string? FindPath(int vid, int pid)
    {
        var path = FindPath(vid, pid, TrofeoDriver.InterfaceGuid);
        if (path != null)
            return path;
        var recorded = ReadDeviceInterfaceGuid(vid, pid);
        if (recorded != null)
        {
            path = FindPath(vid, pid, recorded.Value);
            if (path != null)
                return path;
        }
        return FindPath(vid, pid, UsbDeviceGuid);
    }

    private static string? FindPath(int vid, int pid, Guid guid)
    {
        var list = SetupDiGetClassDevs(ref guid, null, IntPtr.Zero, 0x12);
        if (list == new IntPtr(-1))
            return null;
        try
        {
            var info = new SpDeviceInfoData { Size = Marshal.SizeOf<SpDeviceInfoData>() };
            for (uint index = 0; SetupDiEnumDeviceInfo(list, index, ref info); index++)
            {
                var buffer = new byte[512];
                if (!SetupDiGetDeviceInstanceId(list, ref info, buffer, buffer.Length / 2, out _))
                    continue;
                var id = Encoding.Unicode.GetString(buffer).TrimEnd('\0');
                if (!id.Contains($"VID_{vid:X4}", StringComparison.OrdinalIgnoreCase) || !id.Contains($"PID_{pid:X4}", StringComparison.OrdinalIgnoreCase))
                    continue;
                var iface = new SpDeviceInterfaceData { Size = Marshal.SizeOf<SpDeviceInterfaceData>() };
                if (!SetupDiEnumDeviceInterfaces(list, ref info, ref guid, 0, ref iface))
                    continue;
                SetupDiGetDeviceInterfaceDetail(list, ref iface, IntPtr.Zero, 0, out uint needed, ref info);
                var detail = Marshal.AllocHGlobal((int)needed);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(list, ref iface, detail, needed, out _, ref info))
                        continue;
                    return Marshal.PtrToStringUni(detail + 4);
                }
                finally
                {
                    Marshal.FreeHGlobal(detail);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(list);
        }
        return null;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        if (_iface != IntPtr.Zero)
            WinUsb_Free(_iface);
        if (_file != IntPtr.Zero && _file != new IntPtr(-1))
            CloseHandle(_file);
    }

    private static Guid? ReadDeviceInterfaceGuid(int vid, int pid)
    {
        var keyPath = $@"SYSTEM\CurrentControlSet\Enum\USB\VID_{vid:X4}&PID_{pid:X4}";
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(keyPath);
            var instance = key?.GetSubKeyNames().FirstOrDefault();
            if (instance == null)
                return null;
            using var device = key!.OpenSubKey(instance + @"\Device Parameters");
            var raw = device?.GetValue("DeviceInterfaceGUIDs") as string[];
            if (raw == null || raw.Length == 0 || !Guid.TryParse(raw[0], out var guid))
                return null;
            return guid;
        }
        catch (Exception)
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Initialize(IntPtr device, out IntPtr iface);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Free(IntPtr iface);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_WritePipe(IntPtr iface, byte pipe, byte[] buffer, uint length, out uint transferred, IntPtr overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ReadPipe(IntPtr iface, byte pipe, byte[] buffer, uint length, out uint transferred, IntPtr overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_QueryInterfaceSettings(IntPtr iface, byte alt, out UsbInterfaceDescriptor descriptor);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_QueryPipe(IntPtr iface, byte alt, byte index, out WinUsbPipeInformation pipe);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_SetPipePolicy(IntPtr iface, byte pipe, uint policy, uint length, ref int value);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_SetPipePolicy(IntPtr iface, byte pipe, uint policy, uint length, ref byte value);

    [StructLayout(LayoutKind.Sequential)]
    private struct UsbInterfaceDescriptor
    {
        public byte Length;
        public byte DescriptorType;
        public byte InterfaceNumber;
        public byte AlternateSetting;
        public byte NumEndpoints;
        public byte InterfaceClass;
        public byte InterfaceSubClass;
        public byte InterfaceProtocol;
        public byte Interface;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinUsbPipeInformation
    {
        public int PipeType;
        public byte PipeId;
        public ushort MaximumPacketSize;
        public byte Interval;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid guid, string? enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr list, uint index, ref SpDeviceInfoData info);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstanceId(IntPtr list, ref SpDeviceInfoData info, byte[] buffer, int length, out int required);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr list, ref SpDeviceInfoData info, ref Guid guid, uint index, ref SpDeviceInterfaceData data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr list, ref SpDeviceInterfaceData data, IntPtr detail, uint length, out uint required, ref SpDeviceInfoData info);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr list);

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInfoData
    {
        public int Size;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public int Size;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }
}

public sealed class DxgiDuplication : ICaptureSource
{
    public int OutputIndex { get; }

    private readonly IDXGIFactory1 _factory;
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private IDXGIOutputDuplication? _dup;
    private ID3D11Texture2D? _staging;

    public DxgiDuplication(int wantedWidth, int wantedHeight)
        : this(wantedWidth, wantedHeight, new HashSet<int>())
    {
    }

    public DxgiDuplication(int wantedWidth, int wantedHeight, IReadOnlySet<int> exclude)
    {
        IDXGIFactory1? factory = null;
        try
        {
            factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            var catalog = new List<(IDXGIAdapter1 Adapter, IDXGIOutput Output, DisplayOutput Meta)>();
            for (uint adapterIndex = 0; factory.EnumAdapters1(adapterIndex, out IDXGIAdapter1 adapter).Success; adapterIndex++)
            {
                string adapterName = adapter.Description1.Description ?? "";
                for (uint outputIndex = 0; adapter.EnumOutputs(outputIndex, out IDXGIOutput candidate).Success; outputIndex++)
                {
                    var bounds = candidate.Description.DesktopCoordinates;
                    int width = bounds.Right - bounds.Left;
                    int height = bounds.Bottom - bounds.Top;
                    string gdi = candidate.Description.DeviceName ?? "";
                    string monitor = MonitorString(gdi);
                    bool primary = bounds.Left == 0 && bounds.Top == 0;
                    catalog.Add((adapter, candidate, new DisplayOutput(gdi, adapterName, monitor, catalog.Count, width, height, primary)));
                }
            }
            int? picked = OutputSelector.Pick(catalog.Select(item => item.Meta).ToArray(), wantedWidth, wantedHeight, exclude);
            if (picked == null)
            {
                foreach (var item in catalog)
                    item.Output.Dispose();
                foreach (var adapter in catalog.Select(item => item.Adapter).Distinct())
                    adapter.Dispose();
                throw new InvalidOperationException($"virtual monitor {wantedWidth}×{wantedHeight} not found");
            }
            OutputIndex = picked.Value;
            var chosen = catalog[picked.Value];
            D3D11.D3D11CreateDevice(chosen.Adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, Array.Empty<FeatureLevel>(), out _device, out _context).CheckError();
            using var output1 = chosen.Output.QueryInterface<IDXGIOutput1>();
            _dup = output1.DuplicateOutput(_device);
            _factory = factory;
            factory = null;
            foreach (var item in catalog)
            {
                item.Output.Dispose();
                if (!ReferenceEquals(item.Adapter, chosen.Adapter))
                    item.Adapter.Dispose();
            }
            chosen.Adapter.Dispose();
        }
        finally
        {
            factory?.Dispose();
        }
    }

    private static string MonitorString(string gdiName)
    {
        var device = new DisplayDevice { Cb = Marshal.SizeOf<DisplayDevice>() };
        if (!EnumDisplayDevices(gdiName, 0, ref device, 1))
            return "";
        return device.DeviceString ?? "";
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint devNum, ref DisplayDevice displayDevice, uint flags);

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

    private uint _idleTimeout = 250;
    private int _idleFrames;
    private long _nextAccept;
    private bool _pending;

    public void Pump(ScreenDesk desk, CancellationToken cancel) => Pump(desk.Capture, cancel);

    public void Pump(CapturedDesktop target, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested && _dup != null)
        {
            var result = _dup.AcquireNextFrame(_idleTimeout, out var info, out var resource);
            if (result.Code == unchecked((int)0x887A0027))
            {
                _idleFrames++;
                if (_idleFrames > 8)
                    _idleTimeout = Math.Min(1000, _idleTimeout + 250);
                continue;
            }
            if (result.Code == DxgiCaptureNotes.DxgiErrorAccessLost)
            {
                target.AccessLost = true;
                return;
            }
            if (result.Failure)
                continue;
            try
            {
                bool presented = info.LastPresentTime != 0 && info.AccumulatedFrames > 0;
                bool early = Environment.TickCount64 < _nextAccept;
                if (!presented && !_pending)
                {
                    _idleFrames++;
                    if (_idleFrames > 8)
                        _idleTimeout = Math.Min(1000, _idleTimeout + 250);
                    continue;
                }
                if (early)
                {
                    if (presented)
                        _pending = true;
                    _idleFrames++;
                    continue;
                }
                if (presented && !_pending && !HasDirty(info))
                {
                    _idleFrames++;
                    continue;
                }
                using var texture = resource.QueryInterface<ID3D11Texture2D>();
                Copy(target, texture);
                _pending = false;
                _idleFrames = 0;
                _idleTimeout = 250;
                int fps = Math.Max(1, PerformancePlan.VmFps);
                _nextAccept = Environment.TickCount64 + 1000 / fps;
            }
            finally
            {
                _dup.ReleaseFrame();
                resource.Dispose();
            }
        }
    }

    private bool HasDirty(OutduplFrameInfo info)
    {
        if (info.TotalMetadataBufferSize <= 0)
            return info.AccumulatedFrames > 0;
        int rects = Math.Max(_dirty.Length, (int)(info.TotalMetadataBufferSize / 16));
        if (rects > 4096)
            return info.AccumulatedFrames > 0;
        if (rects > _dirty.Length)
            _dirty = new Vortice.RawRect[rects];
        try
        {
            _dup!.GetFrameDirtyRects((uint)(_dirty.Length * 16), _dirty, out uint written);
            return written > 0;
        }
        catch (Exception)
        {
            return info.AccumulatedFrames > 0;
        }
    }

    private Vortice.RawRect[] _dirty = new Vortice.RawRect[16];

    private void Copy(CapturedDesktop target, ID3D11Texture2D source)
    {
        var desc = source.Description;
        desc.Usage = ResourceUsage.Staging;
        desc.BindFlags = BindFlags.None;
        desc.CPUAccessFlags = CpuAccessFlags.Read;
        desc.MiscFlags = ResourceOptionFlags.None;
        if (_staging != null && (_staging.Description.Width != desc.Width || _staging.Description.Height != desc.Height))
        {
            _staging.Dispose();
            _staging = null;
        }
        _staging ??= _device.CreateTexture2D(desc);
        _context.CopyResource(_staging, source);
        var mapped = _context.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        var bitmap = target.Rent((int)desc.Width, (int)desc.Height);
        FrameCopy.CopyRows(mapped.DataPointer, (int)mapped.RowPitch, bitmap);
        _context.Unmap(_staging, 0);
        target.Publish();
    }

    public void Dispose()
    {
        _dup?.Dispose();
        _staging?.Dispose();
        _context.Dispose();
        _device.Dispose();
        _factory.Dispose();
    }
}

static class DeviceNotify
{
    private static readonly CmCallback Callback = OnNotify;
    private static readonly IntPtr[] Handles = new IntPtr[3];

    public static void Register(ref IntPtr handle)
    {
        var guids = new[]
        {
            new Guid("86E0D1E0-8089-11D0-9CE4-08003E301F73"),
            new Guid("4D1E55B2-F16F-11CF-88CB-001111000030"),
            new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED"),
        };
        for (int i = 0; i < guids.Length; i++)
        {
            var filter = new CmFilter
            {
                Size = 416,
                FilterType = 0,
                ClassGuid = guids[i],
            };
            if (CM_Register_Notification(ref filter, IntPtr.Zero, Callback, out var one) == 0)
            {
                Handles[i] = one;
                if (handle == IntPtr.Zero)
                    handle = one;
            }
        }
    }

    public static void Unregister(ref IntPtr handle)
    {
        for (int i = 0; i < Handles.Length; i++)
        {
            if (Handles[i] == IntPtr.Zero)
                continue;
            CM_Unregister_Notification(Handles[i]);
            Handles[i] = IntPtr.Zero;
        }
        handle = IntPtr.Zero;
    }

    private static uint OnNotify(IntPtr notify, IntPtr context, int action, IntPtr data, int size)
    {
        try { HostSignals.Devices.Set(); } catch (ObjectDisposedException) { }
        return 0;
    }

    [StructLayout(LayoutKind.Explicit, Size = 416)]
    private struct CmFilter
    {
        [FieldOffset(0)] public int Size;
        [FieldOffset(4)] public int Flags;
        [FieldOffset(8)] public int FilterType;
        [FieldOffset(12)] public int Reserved;
        [FieldOffset(16)] public Guid ClassGuid;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint CmCallback(IntPtr notify, IntPtr context, int action, IntPtr data, int size);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Register_Notification(ref CmFilter filter, IntPtr context, CmCallback callback, out IntPtr handle);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Unregister_Notification(IntPtr handle);
}
#endif
