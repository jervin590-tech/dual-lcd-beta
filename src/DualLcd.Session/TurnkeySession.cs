using System.ComponentModel;
using System.Runtime.CompilerServices;
using DualLcd.Core;

namespace DualLcd.Session;

public enum FixPhase
{
    Offer,
    AskingPermission,
    Working,
    Success,
    Declined,
    Failed,
}

public enum FixOutcome
{
    Succeeded,
    Declined,
    Failed,
    Cancelled,
    NeedsForceConsent,
    NeedsElevation,
}

public enum FixKind
{
    CloseVendor,
    ScreenDriver,
    VirtualDisplay,
}

public sealed record CloseOptions(bool AllowForce, bool DisableAutostart, bool Elevate);

public interface IFixServices
{
    event Action<string, string>? Progress;
    Task<FixOutcome> CloseVendorAndReconnectAsync(string slot, CloseOptions options, CancellationToken cancel);
    Task<FixOutcome> InstallScreenDriverAsync(string slot, CancellationToken cancel);
    Task<FixOutcome> SetupVirtualDisplayAsync(string slot, CancellationToken cancel);
}

/// <summary>What one elevated helper run returned: its exit code, the JSON lines it wrote, and whether the user said no to Windows.</summary>
public sealed record HelperRunResult(int ExitCode, bool Declined, bool Reboot, string Outcome, IReadOnlyList<string> Lines)
{
    public bool Ok => !Declined && (ExitCode == HelperProtocol.ExitOk || ExitCode == HelperProtocol.ExitReboot);

    public static HelperRunResult FromLines(int exitCode, IReadOnlyList<string> lines)
    {
        bool reboot = exitCode == HelperProtocol.ExitReboot;
        string outcome = exitCode == 0 ? "Succeeded" : "Failed";
        foreach (var line in lines)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != System.Text.Json.JsonValueKind.Object)
                    continue;
                if (root.TryGetProperty("done", out var done) && done.ValueKind == System.Text.Json.JsonValueKind.True)
                {
                    if (root.TryGetProperty("outcome", out var o) && o.ValueKind == System.Text.Json.JsonValueKind.String)
                        outcome = o.GetString() ?? outcome;
                    if (root.TryGetProperty("reboot", out var r) && r.ValueKind == System.Text.Json.JsonValueKind.True)
                        reboot = true;
                }
                else if (root.TryGetProperty("outcome", out var failed) && failed.GetString() == "Failed")
                    outcome = "Failed";
            }
            catch (System.Text.Json.JsonException)
            {
            }
        }
        return new HelperRunResult(exitCode, false, reboot, outcome, lines);
    }

    public static HelperRunResult UserDeclined() => new(HelperProtocol.ExitDeclined, true, false, "Declined", []);
}

/// <summary>Runs DualLcd.Helper.exe elevated (one Windows permission prompt per run).</summary>
public interface IHelperRunner
{
    Task<HelperRunResult> RunAsync(IReadOnlyList<string> args, IProgress<string>? progress, CancellationToken cancel);
}

public sealed record VendorCloseAttempt(int Windows, int Posted, bool AccessDenied);

/// <summary>The unelevated, polite half of Close &amp; Connect: find the vendor app and ask its windows to close.</summary>
public interface IVendorWindows
{
    IReadOnlyList<string> Running(ScreenFamily family);
    VendorCloseAttempt PostClose(IReadOnlyList<string> processNames);
}

public interface IVirtualDisplayHost
{
    bool DriverResponds();
    Task<int> WaitForVirtualOutputsAsync(int count, TimeSpan timeout, CancellationToken cancel);
    bool Arrange(IReadOnlyList<SizePx> sizes);
}

public interface IFixClock
{
    DateTimeOffset Now { get; }
    Task Delay(TimeSpan delay, CancellationToken cancel);
}

public sealed class SystemFixClock : IFixClock
{
    public static readonly SystemFixClock Instance = new();
    public DateTimeOffset Now => DateTimeOffset.UtcNow;
    public Task Delay(TimeSpan delay, CancellationToken cancel) => Task.Delay(delay, cancel);
}

/// <summary>Used where there is no elevated helper (anything but an installed Windows copy). It never pretends to succeed.</summary>
public sealed class UnavailableHelperRunner : IHelperRunner
{
    public Task<HelperRunResult> RunAsync(IReadOnlyList<string> args, IProgress<string>? progress, CancellationToken cancel)
    {
        progress?.Report(HelperProtocol.Failed("This step only runs on Windows.", string.Join(' ', args)));
        return Task.FromResult(new HelperRunResult(HelperProtocol.ExitBadArgs, false, false, "Failed", []));
    }
}

/// <summary>
/// The in-app fixes. Close &amp; Connect, the Trofeo screen driver and the virtual screens all
/// run here; the Windows-specific pieces come in through the three interfaces.
/// </summary>
public class TurnkeyFixServices : IFixServices
{
    public static readonly TimeSpan GracefulWait = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan PollEvery = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan ReconnectEvery = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan ReconnectTimeout = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan OutputsTimeout = TimeSpan.FromSeconds(10);

    private readonly ScreenDesk _desk;
    private readonly IHelperRunner _helper;
    private readonly IVendorWindows _vendor;
    private readonly IVirtualDisplayHost _display;
    private readonly IFixClock _clock;

    public TurnkeyFixServices(ScreenDesk desk, IHelperRunner helper, IVendorWindows vendor, IVirtualDisplayHost display, IFixClock? clock = null)
    {
        _desk = desk;
        _helper = helper;
        _vendor = vendor;
        _display = display;
        _clock = clock ?? SystemFixClock.Instance;
    }

    public event Action<string, string>? Progress;
    public bool LastNeedsRestart { get; private set; }
    public IReadOnlyList<IReadOnlyList<string>> HelperCalls => _calls;
    private readonly List<IReadOnlyList<string>> _calls = [];

    private ScreenChannel Channel(string slot) => slot == _desk.Trofeo.Slot ? _desk.Trofeo : _desk.Jungle;

    private void Report(string slot, string text) => Progress?.Invoke(slot, text);

    private async Task<HelperRunResult> Helper(string slot, CancellationToken cancel, params string[] args)
    {
        _calls.Add(args);
        _desk.AddNote("Setup step: " + string.Join(' ', args));
        var result = await _helper.RunAsync(args, null, cancel).ConfigureAwait(false);
        _desk.AddNote($"Setup step finished: exit {result.ExitCode}, {result.Outcome}.");
        if (result.Reboot)
            LastNeedsRestart = true;
        _ = slot;
        return result;
    }

    public static string FamilyFlag(ScreenFamily family) => family == ScreenFamily.JungleLeopard ? "jungle" : "trofeo";

    public async Task<FixOutcome> CloseVendorAndReconnectAsync(string slot, CloseOptions options, CancellationToken cancel)
    {
        var channel = Channel(slot);
        var family = channel.Family;
        var flag = FamilyFlag(family);
        LastNeedsRestart = false;
        if (!options.AllowForce)
        {
            var targets = VendorCloser.Targets(_vendor.Running(family), family);
            if (targets.Count > 0)
            {
                Report(slot, FixCardTexts.CloseWorking);
                var attempt = _vendor.PostClose(targets);
                if (attempt.AccessDenied || options.Elevate)
                    return FixOutcome.NeedsElevation;
                var until = _clock.Now + GracefulWait;
                while (VendorCloser.Targets(_vendor.Running(family), family).Count > 0)
                {
                    if (_clock.Now >= until)
                        return FixOutcome.NeedsForceConsent;
                    await _clock.Delay(PollEvery, cancel).ConfigureAwait(false);
                }
            }
        }
        else
        {
            Report(slot, FixCardTexts.CloseWorking);
            var closed = await Helper(slot, cancel, "--close-vendor", "--family", flag).ConfigureAwait(false);
            if (closed.Declined)
                return FixOutcome.Declined;
            if (!closed.Ok)
                return FixOutcome.Failed;
        }
        if (options.DisableAutostart)
        {
            var autostart = await Helper(slot, cancel, "--disable-vendor-autostart", "--family", flag).ConfigureAwait(false);
            if (autostart.Declined)
                _desk.AddNote("Kept the other app's start-with-Windows setting.");
        }
        return await ReconnectAsync(slot, channel, cancel).ConfigureAwait(false) ? FixOutcome.Succeeded : FixOutcome.Failed;
    }

    private async Task<bool> ReconnectAsync(string slot, ScreenChannel channel, CancellationToken cancel)
    {
        channel.IgnoreConflict = false;
        _desk.Reclaim(channel);
        HostSignals.Devices.Set();
        var until = _clock.Now + ReconnectTimeout;
        while (true)
        {
            if (channel.Link.Phase == PanelPhase.Streaming)
                return true;
            var now = _clock.Now;
            if (now >= until)
                return false;
            int wait = (int)Math.Ceiling((channel.Link.NextAttempt - now).TotalSeconds);
            Report(slot, wait > 0 ? string.Format(System.Globalization.CultureInfo.InvariantCulture, FixCardTexts.ConnectingIn, wait) : FixCardTexts.Connecting);
            if (channel.Link.Phase is PanelPhase.Failed or PanelPhase.HeldByOtherApp && wait <= 0)
                _desk.Reclaim(channel);
            HostSignals.Devices.Set();
            await _clock.Delay(ReconnectEvery, cancel).ConfigureAwait(false);
        }
    }

    public async Task<FixOutcome> InstallScreenDriverAsync(string slot, CancellationToken cancel)
    {
        var channel = Channel(slot);
        var usb = channel.EffectiveUsb;
        LastNeedsRestart = false;
        if (!TrofeoDriverGate.Eligible(channel.Family, usb))
            return FixOutcome.Failed;
        Report(slot, FixCardTexts.DriverInstalling);
        var bound = await Helper(slot, cancel, "--bind-winusb", "--vid", "0416", "--pid", usb.Pid.ToString("X4", System.Globalization.CultureInfo.InvariantCulture)).ConfigureAwait(false);
        if (bound.Declined)
            return FixOutcome.Declined;
        if (!bound.Ok)
            return FixOutcome.Failed;
        _desk.SetDriverNeeded(channel, false);
        Report(slot, FixCardTexts.DriverVerifying);
        if (bound.Reboot)
        {
            Report(slot, FixCardTexts.RestartToFinish);
            return FixOutcome.Succeeded;
        }
        if (!await ReconnectAsync(slot, channel, cancel).ConfigureAwait(false))
            return FixOutcome.Failed;
        Report(slot, FixCardTexts.DriverConnected);
        return FixOutcome.Succeeded;
    }

    public static SizePx VirtualSize(ScreenDesk desk, ScreenChannel channel) =>
        channel.Model.Id == PanelCatalog.Trofeo113.Id ? Trofeo113Sizes.Of(desk.Trofeo113Height) : channel.Model.VirtualMonitor;

    public async Task<FixOutcome> SetupVirtualDisplayAsync(string slot, CancellationToken cancel)
    {
        var channel = Channel(slot);
        LastNeedsRestart = false;
        var wanted = new[] { _desk.Jungle, _desk.Trofeo }
            .Where(c => !c.Hidden && (c.Mode == ScreenMode.VirtualMonitor || ReferenceEquals(c, channel)))
            .ToArray();
        int count = wanted.Length;
        Report(slot, FixCardTexts.VirtualWorking);
        var args = new List<string> { "--setup-virtual-display", "--count", count.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        if (!string.IsNullOrWhiteSpace(_desk.ChosenGpu) && HelperProtocol.IsGpuName(_desk.ChosenGpu))
        {
            args.Add("--gpu");
            args.Add(_desk.ChosenGpu);
        }
        if (_display.DriverResponds())
            _desk.AddNote("The virtual display driver already answers; refreshing its settings.");
        var setup = await Helper(slot, cancel, args.ToArray()).ConfigureAwait(false);
        if (setup.Declined)
            return FixOutcome.Declined;
        if (!setup.Ok)
            return FixOutcome.Failed;
        if (setup.Reboot)
        {
            Report(slot, FixCardTexts.RestartToFinish);
            return FixOutcome.Succeeded;
        }
        int seen = await _display.WaitForVirtualOutputsAsync(count, OutputsTimeout, cancel).ConfigureAwait(false);
        if (seen < count)
        {
            _desk.AddNote($"Only {seen} of {count} virtual screens appeared.");
            return FixOutcome.Failed;
        }
        Report(slot, FixCardTexts.VirtualArranging);
        if (!_display.Arrange(wanted.Select(c => VirtualSize(_desk, c)).ToArray()))
            _desk.AddNote("Windows kept its own layout for the virtual screens.");
        foreach (var c in wanted)
            c.Mode = ScreenMode.VirtualMonitor;
        Report(slot, FixCardTexts.VirtualReady);
        return FixOutcome.Succeeded;
    }
}

public sealed class FixCardMachine
{
    private readonly FixKind _kind;

    public FixCardMachine(FixKind kind = FixKind.CloseVendor)
    {
        _kind = kind;
        Text = OfferText;
    }

    public FixPhase Phase { get; private set; } = FixPhase.Offer;
    public string Text { get; private set; }
    public DateTimeOffset? StepStarted { get; private set; }
    public bool Collapsed { get; private set; }
    public bool NeedsConsent { get; private set; }

    private string OfferText => _kind switch
    {
        FixKind.ScreenDriver => FixCardTexts.DriverOffer,
        FixKind.VirtualDisplay => FixCardTexts.VirtualOffer,
        _ => FixCardTexts.CloseOffer,
    };

    private string WorkingText => _kind switch
    {
        FixKind.ScreenDriver => FixCardTexts.DriverInstalling,
        FixKind.VirtualDisplay => FixCardTexts.VirtualWorking,
        _ => FixCardTexts.CloseWorking,
    };

    public void Offer()
    {
        Phase = FixPhase.Offer;
        Text = OfferText;
        Collapsed = false;
        NeedsConsent = false;
    }

    public void Asking()
    {
        Phase = FixPhase.AskingPermission;
        Text = FixCardTexts.AskPermission;
    }

    public void Working(DateTimeOffset now)
    {
        Phase = FixPhase.Working;
        Text = WorkingText;
        StepStarted = now;
        Collapsed = false;
    }

    public void Progress(string text, DateTimeOffset now)
    {
        if (Phase != FixPhase.Working)
            return;
        Text = text;
        StepStarted = now;
    }

    public void Apply(FixOutcome outcome, DateTimeOffset now)
    {
        Phase = outcome switch
        {
            FixOutcome.Succeeded => FixPhase.Success,
            FixOutcome.Declined => FixPhase.Declined,
            FixOutcome.NeedsElevation => FixPhase.AskingPermission,
            FixOutcome.NeedsForceConsent => FixPhase.Offer,
            _ => FixPhase.Failed,
        };
        NeedsConsent = outcome is FixOutcome.NeedsForceConsent or FixOutcome.NeedsElevation;
        Text = outcome switch
        {
            FixOutcome.Succeeded => FixCardTexts.AllSet,
            FixOutcome.Declined => FixCardTexts.NothingChanged,
            FixOutcome.NeedsForceConsent => FixCardTexts.CloseStillOpen,
            FixOutcome.NeedsElevation => FixCardTexts.ClosePermission,
            _ => FixCardTexts.DidNotWork,
        };
        StepStarted = now;
    }

    public void Tick(DateTimeOffset now, TimeSpan stepLimit)
    {
        if (Phase == FixPhase.Working && StepStarted != null && now - StepStarted > stepLimit)
            Apply(FixOutcome.Failed, now);
        if (Phase == FixPhase.Success && StepStarted != null && now - StepStarted >= TimeSpan.FromMilliseconds(2500))
            Collapsed = true;
    }
}

/// <summary>Bindable wrapper around <see cref="FixCardMachine"/> for one fix card on the main surface.</summary>
public sealed class FixCardState : INotifyPropertyChanged
{
    private bool _visible;
    private string _slot = "jungle";
    private bool _disableAutostart;
    private bool _busy;

    public FixCardState(FixKind kind)
    {
        Kind = kind;
        Machine = new FixCardMachine(kind);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public FixKind Kind { get; }
    public FixCardMachine Machine { get; }
    public string Slot => _slot;
    public bool Visible => _visible;
    public bool Busy => _busy;
    public string Text => Machine.Text;
    public FixPhase Phase => Machine.Phase;
    public bool NeedsConsent => Machine.NeedsConsent;
    public bool ShowAutostart => Kind == FixKind.CloseVendor && Machine.Phase is FixPhase.Offer or FixPhase.AskingPermission;
    public bool ShowPrimary => !_busy && Machine.Phase is FixPhase.Offer or FixPhase.AskingPermission or FixPhase.Failed or FixPhase.Declined;
    public string PrimaryLabel => Kind switch
    {
        FixKind.CloseVendor when Machine.NeedsConsent => FixCardTexts.CloseForceButton,
        FixKind.CloseVendor => "Close & Connect",
        FixKind.ScreenDriver => "Set Up Screen",
        _ => "Set Up Virtual Display",
    };

    public bool DisableAutostart
    {
        get => _disableAutostart;
        set
        {
            if (_disableAutostart == value)
                return;
            _disableAutostart = value;
            Raise();
        }
    }

    public void Show(string slot)
    {
        _slot = slot;
        if (!_visible || Machine.Phase is FixPhase.Success or FixPhase.Declined or FixPhase.Failed)
            Machine.Offer();
        _visible = true;
        RaiseAll();
    }

    public void Hide()
    {
        if (_busy)
            return;
        _visible = false;
        Machine.Offer();
        RaiseAll();
    }

    public void Begin(DateTimeOffset now)
    {
        _busy = true;
        _visible = true;
        Machine.Working(now);
        RaiseAll();
    }

    public void Report(string text, DateTimeOffset now)
    {
        Machine.Progress(text, now);
        Raise(nameof(Text));
    }

    public void Finish(FixOutcome outcome, DateTimeOffset now)
    {
        _busy = false;
        Machine.Apply(outcome, now);
        RaiseAll();
    }

    public void Tick(DateTimeOffset now, TimeSpan stepLimit)
    {
        var phase = Machine.Phase;
        Machine.Tick(now, stepLimit);
        if (phase != Machine.Phase)
        {
            _busy = false;
            RaiseAll();
        }
        if (Machine.Collapsed && _visible)
        {
            _visible = false;
            RaiseAll();
        }
    }

    private void RaiseAll()
    {
        Raise(nameof(Visible));
        Raise(nameof(Busy));
        Raise(nameof(Text));
        Raise(nameof(Phase));
        Raise(nameof(NeedsConsent));
        Raise(nameof(ShowAutostart));
        Raise(nameof(ShowPrimary));
        Raise(nameof(PrimaryLabel));
        Raise(nameof(Slot));
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class VendorClosePlanner
{
    public static FixOutcome Decide(bool elevated, bool stillAlive, bool allowForce, bool imageUnderWindows)
    {
        if (elevated)
            return FixOutcome.NeedsElevation;
        if (stillAlive && !allowForce)
            return FixOutcome.NeedsForceConsent;
        if (stillAlive && imageUnderWindows)
            return FixOutcome.Failed;
        return FixOutcome.Succeeded;
    }
}

public sealed class AutosaveScheduler
{
    private readonly Func<DateTimeOffset> _clock;
    private readonly Action _flush;
    private string? _pending;
    private string? _last;
    private DateTimeOffset _dirtyAt;

    public AutosaveScheduler(Func<DateTimeOffset> clock, Action flush)
    {
        _clock = clock;
        _flush = flush;
    }

    public bool Dirty { get; private set; }
    public string Status { get; private set; } = "";
    public int Writes { get; private set; }

    /// <summary>Records what is already on disk so the first look at it does not write again.</summary>
    public void Prime(string snapshot)
    {
        _last = snapshot;
        _pending = null;
        Dirty = false;
    }

    public void Mark(string snapshot, DateTimeOffset now)
    {
        if (snapshot == _last)
        {
            _pending = null;
            Dirty = false;
            return;
        }
        if (snapshot == _pending)
            return;
        _pending = snapshot;
        _dirtyAt = now;
        Dirty = true;
        Status = "";
    }

    public void Tick(DateTimeOffset? now = null)
    {
        if (!Dirty || _pending == null)
            return;
        var at = now ?? _clock();
        if (at - _dirtyAt < TimeSpan.FromMilliseconds(1000))
            return;
        Flush();
    }

    public void Flush()
    {
        if (_pending == null)
            return;
        try
        {
            _flush();
            Writes++;
            _last = _pending;
            _pending = null;
            Dirty = false;
            Status = FixCardTexts.Saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = FixCardTexts.NotSaved;
        }
    }
}

public static class SupportBundle
{
    public static string Build(ScreenDesk desk, DateTimeOffset now, string? userName) =>
        Build(desk, now, userName, null, null);

    public static string Build(ScreenDesk desk, DateTimeOffset now, string? userName, string? machineName, string? userProfile)
    {
        var raw = new System.Text.StringBuilder(desk.Diagnostics(now));
        raw.AppendLine("Screens:");
        foreach (var channel in new[] { desk.Jungle, desk.Trofeo })
        {
            raw.AppendLine($"  {channel.Slot}: {channel.Model.Id} {channel.EffectiveUsb.Text} phase={channel.Link.Phase} hold={channel.Link.Hold} mode={channel.Mode} needsSetup={channel.NeedsDriver} hidden={channel.Hidden}");
            if (!string.IsNullOrWhiteSpace(channel.InstanceHash))
                raw.AppendLine($"    instance={channel.InstanceHash}");
            if (!string.IsNullOrWhiteSpace(channel.SerialProfile))
                raw.AppendLine($"    line={channel.SerialProfile}");
        }
        raw.AppendLine("Possible screens:");
        foreach (var candidate in desk.Candidates)
            raw.AppendLine($"  {candidate.Vid:X4}:{candidate.Pid:X4} {candidate.Path} {candidate.DriverService}");
        return SupportSanitizer.Clean(raw.ToString(), userName, machineName, userProfile);
    }
}

/// <summary>Off Windows there are no vendor apps to close; reports that nothing is running.</summary>
public sealed class NoVendorWindows : IVendorWindows
{
    public IReadOnlyList<string> Running(ScreenFamily family) => [];
    public VendorCloseAttempt PostClose(IReadOnlyList<string> processNames) => new(0, 0, false);
}

/// <summary>Off Windows there is no virtual display driver; every check honestly says no.</summary>
public sealed class NoVirtualDisplayHost : IVirtualDisplayHost
{
    public bool DriverResponds() => false;
    public Task<int> WaitForVirtualOutputsAsync(int count, TimeSpan timeout, CancellationToken cancel) => Task.FromResult(0);
    public bool Arrange(IReadOnlyList<SizePx> sizes) => false;
}

/// <summary>Off Windows nothing is listed, so Find My Screen shows the cable checks.</summary>
public sealed class NoScreenInventory : IScreenInventory
{
    public IReadOnlyList<FinderDevice> Enumerate() => [];
    public IProbePort OpenProbe(string port, SerialStep step) => throw new PlatformNotSupportedException("Screen testing runs on Windows.");
}
