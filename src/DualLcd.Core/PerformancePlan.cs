using System.Runtime.InteropServices;

namespace DualLcd.Core;

/// <summary>Process and worker-thread budget. Transport threads stay at normal priority.</summary>
public static class ProcessBudget
{
    public static bool NormalPriority { get; set; }

    public static void ApplyProcess()
    {
        if (!OperatingSystem.IsWindows() || NormalPriority)
            return;
        SetPriorityClass(GetCurrentProcess(), 0x00004000);
    }

    public static void MarkWorker()
    {
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        if (!OperatingSystem.IsWindows())
            return;
        var state = new ThreadPower { Version = 1, ControlMask = 1, StateMask = 1 };
        SetThreadInformation(GetCurrentThread(), 3, ref state, (uint)Marshal.SizeOf<ThreadPower>());
    }

    public static void SetProcessEco(bool enabled)
    {
        if (!OperatingSystem.IsWindows())
            return;
        var state = new ProcessPower { Version = 1, ControlMask = 0x5, StateMask = enabled ? 0x5u : 0 };
        SetProcessInformation(GetCurrentProcess(), 4, ref state, (uint)Marshal.SizeOf<ProcessPower>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThreadPower
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessPower
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll")]
    private static extern bool SetPriorityClass(IntPtr process, uint priorityClass);

    [DllImport("kernel32.dll")]
    private static extern bool SetThreadInformation(IntPtr thread, int informationClass, ref ThreadPower info, uint size);

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessInformation(IntPtr process, int informationClass, ref ProcessPower info, uint size);
}

public static class HostSignals
{
    public static readonly EventWaitHandle Render = new(false, EventResetMode.AutoReset);
    public static readonly EventWaitHandle Jungle = new(false, EventResetMode.AutoReset);
    public static readonly EventWaitHandle Trofeo = new(false, EventResetMode.AutoReset);
    public static readonly EventWaitHandle Devices = new(false, EventResetMode.ManualReset);

    public static void SignalFrame()
    {
        TrySet(Render);
        TrySet(Jungle);
        TrySet(Trofeo);
    }

    private static void TrySet(EventWaitHandle handle)
    {
        try { handle.Set(); } catch (ObjectDisposedException) { }
    }
}

public enum PerfMode
{
    Normal,
    Eco,
    Auto,
}

/// <summary>
/// Cadence for every background loop. Eco does not stretch the PF 360 keepalive.
/// Trofeo Eco stays at 250 ms until a glass test sets <see cref="TrofeoEco500Verified"/>.
/// </summary>
public static class PerformancePlan
{
    public static PerfMode Mode { get; set; } = PerfMode.Auto;
    public static bool TrofeoEco500Verified { get; set; }
    public static bool AutoInGame { get; set; }
    public static bool GpuHot { get; set; }

    public static PerfMode Effective =>
        Mode == PerfMode.Eco || (Mode == PerfMode.Auto && AutoInGame) ? PerfMode.Eco : PerfMode.Normal;

    public static bool Eco => Effective == PerfMode.Eco;
    public static bool ShowSeconds => !Eco;
    public static int TelemetryQuantStep => Eco || GpuHot ? 2 : 1;

    public static TimeSpan PfResend { get; } = TimeSpan.FromMilliseconds(800);
    public static TimeSpan TrofeoResend =>
        Eco && TrofeoEco500Verified ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromMilliseconds(250);
    public static TimeSpan ComposeGap => Eco || GpuHot ? TimeSpan.FromSeconds(1) : TimeSpan.FromMilliseconds(250);
    public static TimeSpan PreviewInterval => Eco ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromMilliseconds(250);
    public static int PreviewHz => Eco ? 2 : 4;
    public static int TelemetryMilliseconds => GpuHot ? 3000 : Eco ? 2000 : 1000;
    public static int VmFps => GpuHot ? 10 : Eco ? 15 : 30;
    public static TimeSpan ClockQuantum(bool portrait) =>
        portrait || !ShowSeconds ? TimeSpan.FromMinutes(1) : TimeSpan.FromSeconds(1);

    public static long ClockTick(DateTimeOffset now, bool portrait) =>
        now.Ticks / ClockQuantum(portrait).Ticks;

    /// <summary>
    /// QUNS_BUSY, QUNS_RUNNING_D3D_FULL_SCREEN, QUNS_PRESENTATION_MODE.
    /// QUNS_ACCEPTS_NOTIFICATIONS (5) is a normal desktop and must stay out.
    /// </summary>
    public static bool GameIsActive(int queryUserNotificationState) =>
        queryUserNotificationState is 2 or 3 or 4;
}
