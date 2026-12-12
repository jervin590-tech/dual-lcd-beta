using DualLcd.Core;
using DualLcd.Protocols;

namespace DualLcd.Session;

/// <summary>One USB device as Windows lists it (serial ports and USB devices).</summary>
public sealed record FinderDevice(int Vid, int Pid, string? Port, string? Service, int Problem, string? InstanceId, string? Holder);

/// <summary>A line on the Find My Screen sheet: plain words up front, the technical ids behind an expander.</summary>
public sealed record FinderEntry(
    FinderDevice Device,
    ScreenCandidate Candidate,
    ScreenFamily? Family,
    string Title,
    string Status,
    string Technical,
    bool CanTest,
    bool NeedsDriver,
    bool Connected)
{
    public string InstanceHash => string.IsNullOrWhiteSpace(Device.InstanceId) ? "" : SupportSanitizer.Hash8(Device.InstanceId);
}

public interface IProbePort : IByteLink, IDisposable
{
}

/// <summary>Lists devices and opens a serial port with one ladder step's line settings.</summary>
public interface IScreenInventory
{
    IReadOnlyList<FinderDevice> Enumerate();
    IProbePort OpenProbe(string port, SerialStep step);
}

public sealed record ProbeResult(bool Found, bool Busy, SerialStep? Step, HongtaiIdentity? Identity, IReadOnlyList<SerialStep> Tried);

/// <summary>
/// Find My Screen. Lists everything that could be a screen, probes an unlisted cooler screen with
/// the read-only getInfo request over the 3-step line-setting ladder, then lets the user test it
/// (the screen shows "Found it!") and save it for good.
/// </summary>
public sealed class ScreenFinderFlow
{
    private readonly ScreenDesk _desk;
    private readonly IScreenInventory _inventory;
    private readonly IPacer _pacer;
    private readonly TimeSpan _stepTime;

    public ScreenFinderFlow(ScreenDesk desk, IScreenInventory inventory, IPacer? pacer = null, TimeSpan? stepTime = null)
    {
        _desk = desk;
        _inventory = inventory;
        _pacer = pacer ?? new SleepPacer();
        _stepTime = stepTime ?? SerialLadder.StepTime;
    }

    public IReadOnlyList<FinderEntry> Scan()
    {
        var list = new List<FinderEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var device in _inventory.Enumerate())
        {
            var key = $"{device.Vid:X4}:{device.Pid:X4}:{device.Port}:{device.InstanceId}";
            if (!seen.Add(key))
                continue;
            var entry = Describe(device);
            if (entry != null)
                list.Add(entry);
        }
        foreach (var candidate in _desk.Candidates)
        {
            var key = $"{candidate.Vid:X4}:{candidate.Pid:X4}:{candidate.Port}:";
            if (list.Any(e => e.Device.Vid == candidate.Vid && e.Device.Pid == candidate.Pid))
                continue;
            if (!seen.Add(key))
                continue;
            var entry = Describe(new FinderDevice(candidate.Vid, candidate.Pid, candidate.Port, candidate.DriverService, 0, null, null));
            if (entry != null)
                list.Add(entry);
        }
        return list
            .OrderByDescending(e => e.CanTest || e.NeedsDriver)
            .ThenByDescending(e => e.Candidate.Supported)
            .ToArray();
    }

    public FinderEntry? Describe(FinderDevice device)
    {
        var candidate = ScreenFinder.Classify(device.Vid, device.Pid, device.Port, device.Service, device.Problem);
        var family = PanelCatalog.MatchFamily(device.Vid, device.Pid);
        if (family == null && !candidate.Supported && device.Vid is not (0x1A86 or 0xA108))
            return null;
        var channel = family == ScreenFamily.Trofeo ? _desk.Trofeo : _desk.Jungle;
        bool mine = family != null && channel.EffectiveUsb.Vid == device.Vid && channel.EffectiveUsb.Pid == device.Pid;
        bool connected = mine && channel.Link.Phase == PanelPhase.Streaming;
        bool needsDriver = family == ScreenFamily.Trofeo
            && TrofeoDriverGate.Eligible(ScreenFamily.Trofeo, new UsbId(device.Vid, device.Pid))
            && (device.Problem == 28 || !string.Equals(device.Service, "WinUSB", StringComparison.OrdinalIgnoreCase));
        bool listed = PanelCatalog.Match(device.Vid, device.Pid).Any();
        bool canTest = family == ScreenFamily.JungleLeopard
            && candidate.Supported
            && !connected
            && !string.IsNullOrWhiteSpace(device.Port)
            && (!listed || !mine || channel.Link.Phase is PanelPhase.Failed or PanelPhase.Missing);
        string status = connected ? "Connected"
            : !string.IsNullOrWhiteSpace(device.Holder) ? $"{VendorNames.Friendly(device.Holder)} is using it"
            : needsDriver ? "Needs a quick setup"
            : canTest ? "Ready to test"
            : candidate.Supported ? "Dual LCD is already trying this screen"
            : "Not a screen Dual LCD supports";
        string technical = $"{device.Vid:X4}:{device.Pid:X4}"
            + (string.IsNullOrWhiteSpace(device.Port) ? "" : " · " + device.Port)
            + (string.IsNullOrWhiteSpace(device.Service) ? "" : " · " + device.Service)
            + (device.Problem != 0 ? $" · problem {device.Problem}" : "")
            + (string.IsNullOrWhiteSpace(device.InstanceId) ? "" : " · id " + SupportSanitizer.Hash8(device.InstanceId));
        return new FinderEntry(device, candidate, family, candidate.Friendly, status, technical, canTest, needsDriver, connected);
    }

    public ProbeResult Probe(FinderEntry entry, CancellationToken cancel)
    {
        var tried = new List<SerialStep>();
        if (!entry.CanTest || string.IsNullOrWhiteSpace(entry.Device.Port) || entry.Device.Vid != 0x33C3 || entry.Device.Pid == 0xF101)
            return new ProbeResult(false, false, null, null, tried);
        bool busy = false;
        foreach (var step in SerialLadder.Steps)
        {
            if (cancel.IsCancellationRequested)
                break;
            tried.Add(step);
            try
            {
                using var port = _inventory.OpenProbe(entry.Device.Port!, step);
                var identity = HongtaiProbe.TryRead(port, _pacer, entry.Device.Pid, _desk.Jungle.Model.Framebuffer, _stepTime);
                if (identity != null)
                {
                    _desk.AddNote($"Find My Screen: {entry.Device.Vid:X4}:{entry.Device.Pid:X4} answered at {step.Profile} ({identity.Native}).");
                    return new ProbeResult(true, false, step, identity, tried);
                }
            }
            catch (UnauthorizedAccessException)
            {
                busy = true;
                break;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ProtocolException or TimeoutException or ArgumentException)
            {
                _desk.AddNote($"Find My Screen: {step.Profile} {ex.Message}");
            }
        }
        return new ProbeResult(false, busy, null, null, tried);
    }

    /// <summary>Points the cooler-screen slot at the device for a trial and shows "Found it!" for 15 s.</summary>
    public void TryConnect(FinderEntry entry, ProbeResult probe, DateTimeOffset now)
    {
        var channel = _desk.Jungle;
        _desk.TryCandidate(channel, new UsbId(entry.Device.Vid, entry.Device.Pid), probe.Step?.Profile ?? SerialLadder.Default.Profile, entry.InstanceHash);
        _desk.ShowFoundIt(channel, now);
    }

    public void Save(FinderEntry entry, ProbeResult probe)
    {
        var channel = _desk.Jungle;
        channel.InstanceHash = string.IsNullOrWhiteSpace(entry.InstanceHash) ? channel.InstanceHash : entry.InstanceHash;
        _desk.AdoptDevice(channel, new UsbId(entry.Device.Vid, entry.Device.Pid), probe.Step?.Profile ?? SerialLadder.Default.Profile);
    }

    public void Reject()
    {
        _desk.ClearAdopt(_desk.Jungle);
        _desk.Reclaim(_desk.Jungle);
    }
}
