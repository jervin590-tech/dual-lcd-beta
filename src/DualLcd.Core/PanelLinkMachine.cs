namespace DualLcd.Core;

public static class ReconnectSchedule
{
    public static readonly TimeSpan[] Backoff =
    [
        TimeSpan.FromMilliseconds(500),
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(4),
        TimeSpan.FromSeconds(5),
    ];

    public static readonly TimeSpan WakeSettle = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan AbsentPoll = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan HotplugDebounce = TimeSpan.FromMilliseconds(750);
    public static readonly TimeSpan ResumeCollapse = TimeSpan.FromSeconds(5);

    public static TimeSpan Delay(int attempt)
    {
        if (attempt < 0)
            attempt = 0;
        return Backoff[Math.Min(attempt, Backoff.Length - 1)];
    }

    public static TimeSpan Park(int cycle) => cycle <= 0 ? TimeSpan.FromSeconds(15) : TimeSpan.FromSeconds(30);
}

/// <summary>
/// One screen's connection. Time is injected. Suspend closes handles; resume
/// waits two seconds and then requires a full re-init, because the PF 360
/// will accept writes after sleep without drawing them.
/// </summary>
public sealed class PanelLinkMachine
{
    private readonly object _gate = new();
    public PanelPhase Phase { get; private set; } = PanelPhase.Missing;
    public int Attempt { get; private set; }
    public int Generation { get; private set; }
    public int Handshakes { get; private set; }
    public HeldReason Hold { get; private set; }
    public DateTimeOffset NextAttempt { get; private set; } = DateTimeOffset.MinValue;
    public DateTimeOffset HeldAt { get; private set; } = DateTimeOffset.MinValue;
    public DateTimeOffset ParkedUntil { get; private set; } = DateTimeOffset.MaxValue;
    public int ParkedCycles { get; private set; }
    public string Detail { get; private set; } = "No device.";
    public bool CloseHandles { get; private set; }

    public void ConsumeCloseRequest()
    {
        lock (_gate)
            CloseHandles = false;
    }

    public void MarkSimulated(string detail)
    {
        Phase = PanelPhase.Simulated;
        Attempt = 0;
        CloseHandles = false;
        Detail = detail;
    }

    public void LeaveSimulation(DateTimeOffset now)
    {
        if (Phase == PanelPhase.Released)
            return;
        Phase = PanelPhase.Missing;
        Attempt = 0;
        NextAttempt = DateTimeOffset.MinValue;
        CloseHandles = true;
        Detail = "Simulation off. Waiting for the panel.";
        _ = now;
    }

    public void Reclaim(DateTimeOffset now)
    {
        lock (_gate)
        {
            Phase = PanelPhase.Missing;
            Hold = HeldReason.None;
            Attempt = 0;
            ParkedCycles = 0;
            ParkedUntil = DateTimeOffset.MaxValue;
            Generation++;
            NextAttempt = now;
            CloseHandles = true;
            Detail = "Retry. The screen will be opened again.";
        }
    }

    public void EnforceQuietUntil(DateTimeOffset until)
    {
        if (until > NextAttempt)
            NextAttempt = until;
    }

    public void DeviceAbsent(DateTimeOffset now)
    {
        if (Phase is PanelPhase.Simulated or PanelPhase.Released or PanelPhase.Suspended)
            return;
        if (Phase is PanelPhase.Failed or PanelPhase.Unsupported)
            Attempt = 0;
        ParkedCycles = 0;
        ParkedUntil = DateTimeOffset.MaxValue;
        Phase = PanelPhase.Missing;
        CloseHandles = true;
        NextAttempt = now + ReconnectSchedule.AbsentPoll;
        Detail = "USB device is not present.";
    }

    public bool Due(DateTimeOffset now) =>
        Phase is PanelPhase.Missing or PanelPhase.Backoff && now >= NextAttempt;

    public int BeginOpen(DateTimeOffset now)
    {
        lock (_gate)
        {
            Phase = PanelPhase.Opening;
            Detail = "Opening the device.";
            _ = now;
            return Generation;
        }
    }

    public void BeginHandshake()
    {
        lock (_gate)
        {
            Phase = PanelPhase.Handshake;
            Handshakes++;
            Detail = "Reading the panel's own size and version.";
        }
    }

    public bool BeginStreaming(string detail) => BeginStreaming(Generation, detail);

    public bool BeginStreaming(int generation, string detail)
    {
        lock (_gate)
        {
            if (Phase != PanelPhase.Handshake || generation != Generation)
            {
                CloseHandles = true;
                return false;
            }
            Phase = PanelPhase.Streaming;
            Attempt = 0;
            ParkedCycles = 0;
            ParkedUntil = DateTimeOffset.MaxValue;
            CloseHandles = false;
            Detail = detail;
            return true;
        }
    }

    public void Fail(DateTimeOffset now, string reason)
    {
        lock (_gate)
        {
            Attempt++;
            Generation++;
            CloseHandles = true;
            if (Attempt >= ReconnectSchedule.Backoff.Length)
            {
                Phase = PanelPhase.Failed;
                ParkedUntil = now + ReconnectSchedule.Park(ParkedCycles++);
                NextAttempt = DateTimeOffset.MaxValue;
                Detail = reason + " Stopped after the backoff window. Press Retry or replug the panel.";
                return;
            }
            var wait = ReconnectSchedule.Delay(Attempt - 1);
            NextAttempt = now + wait;
            Phase = PanelPhase.Backoff;
            Detail = $"{reason} Retry in {wait.TotalSeconds:0.#}s.";
        }
    }

    public void Held(string message) => Held(message, HeldReason.Vendor);

    public void Held(string message, HeldReason reason) => Held(message, reason, DateTimeOffset.UtcNow);

    public void Held(string message, HeldReason reason, DateTimeOffset at)
    {
        lock (_gate)
        {
            Phase = PanelPhase.HeldByOtherApp;
            Hold = reason;
            HeldAt = at;
            Generation++;
            CloseHandles = true;
            Detail = message;
        }
    }

    public void RearmFromPark(DateTimeOffset now)
    {
        lock (_gate)
        {
            Phase = PanelPhase.Backoff;
            Attempt = ReconnectSchedule.Backoff.Length - 1;
            NextAttempt = now;
            CloseHandles = true;
            Detail = "Trying again automatically.";
        }
    }

    public void MarkUnsupported(string message)
    {
        lock (_gate)
        {
            Phase = PanelPhase.Unsupported;
            Hold = HeldReason.Unsupported;
            Generation++;
            CloseHandles = true;
            Detail = message;
        }
    }

    public void ReleaseToVendor()
    {
        lock (_gate)
        {
            Phase = PanelPhase.Released;
            Generation++;
            CloseHandles = true;
            Detail = "Device released. This app will not reopen it until you press Retry.";
        }
    }

    public void Suspend()
    {
        lock (_gate)
        {
            if (Phase is PanelPhase.Simulated or PanelPhase.Released)
                return;
            Phase = PanelPhase.Suspended;
            Generation++;
            CloseHandles = true;
            Detail = "Asleep. Handles are closed so the panel is not written during suspend.";
        }
    }

    public void Resume(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (Phase != PanelPhase.Suspended)
                return;
            Generation++;
            CloseHandles = true;
            Phase = PanelPhase.Backoff;
            Attempt = 0;
            NextAttempt = now + ReconnectSchedule.WakeSettle;
            Detail = "Awake. Handles closed again. Full re-init after 2s.";
        }
    }
}

public static class PowerBroadcast
{
    public const int PbtApmSuspend = 0x0004;
    public const int PbtApmResumeSuspend = 0x0007;
    public const int PbtApmResumeAutomatic = 0x0012;

    public static bool IsSuspend(int code) => code == PbtApmSuspend;

    public static bool IsResume(int code) =>
        code is PbtApmResumeAutomatic or PbtApmResumeSuspend;
}

/// <summary>
/// .NET PowerModeChanged does not surface PBT_APMRESUMEAUTOMATIC.
/// Duplicate resume broadcasts inside five seconds count as one wake.
/// </summary>
public sealed class PowerEventFold
{
    private DateTimeOffset _lastResume = DateTimeOffset.MinValue;
    private bool _suspended;

    public bool OnCode(int code, DateTimeOffset now)
    {
        if (PowerBroadcast.IsSuspend(code))
        {
            _suspended = true;
            return true;
        }
        if (!PowerBroadcast.IsResume(code))
            return false;
        if (_suspended)
        {
            _suspended = false;
            _lastResume = now;
            return true;
        }
        if (now - _lastResume < TimeSpan.FromSeconds(30))
            return false;
        _lastResume = now;
        return true;
    }

    public bool SawSuspend => _suspended;
}
