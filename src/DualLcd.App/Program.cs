using Avalonia;
using DualLcd.Core;
using DualLcd.Platform;
using DualLcd.Protocols;
using DualLcd.Rendering;
using DualLcd.Session;
using SkiaSharp;

namespace DualLcd.App;

internal static class Program
{
    private static Mutex? _instance;

    [STAThread]
    public static int Main(string[] args)
    {
        AppIdentity.Guard();
        LaunchOptions.Current = LaunchOptions.Parse(args);
        if (LaunchOptions.Current.RegisterStartup)
            return OperatingSystem.IsWindows() ? StartupRegistration.Register(Environment.ProcessPath ?? "") : 0;
        if (LaunchOptions.Current.UnregisterStartup)
            return OperatingSystem.IsWindows() ? StartupRegistration.Unregister() : 0;
        if (args.Contains("--selftest"))
            return SelfTest();
        if (args.Contains("--export-previews"))
        {
            var dir = args.SkipWhile(a => a != "--export-previews").Skip(1).FirstOrDefault() ?? "docs/previews";
            return ExportPreviews(dir);
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLog.Write(e.ExceptionObject?.ToString() ?? "unknown");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write(e.Exception.ToString());
            e.SetObserved();
        };
        if (!AcquireInstance())
            return 0;
        ProcessBudget.ApplyProcess();
        try
        {
            App.StartHidden = args.Contains("--startup");
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            return 0;
        }
        finally
        {
            _instance?.ReleaseMutex();
            _instance?.Dispose();
        }
    }

    private static void SignalAlreadyRunning()
    {
        if (!OperatingSystem.IsWindows())
            return;
        SignalShowEvent();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void SignalShowEvent()
    {
        try
        {
            for (int i = 0; i < 5; i++)
            {
                if (EventWaitHandle.TryOpenExisting(AppIdentity.ShowEventName, out var show))
                {
                    using (show)
                        show.Set();
                    return;
                }
                Thread.Sleep(200);
            }
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool AcquireInstance()
    {
        return AppIdentity.TryClaim(AppIdentity.MutexName, out _instance, SignalAlreadyRunning);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static int SelfTest()
    {
        using var desk = new ScreenDesk();
        desk.Trofeo.Framebuffer = new SizePx(64, 32);
        desk.Trofeo.Rotation = MountRotation.Deg0;
        desk.Tick(DateTimeOffset.Parse("2026-12-11T15:00:00Z"));
        var trofeo = Jpeg420Encoder.Inspect(desk.Trofeo.LastJpeg ?? []);
        if (!trofeo.Sampling420)
            return 1;
        if (desk.Trofeo.LastWire is not { Length: > 4 } wire || wire[0] != 0xDA || wire[1] != 0xDB)
            return 2;
        using var compositor = new PresetCompositor();
        foreach (var preset in BuiltInPresets.All)
        {
            using var frame = compositor.Render(preset, PresetLayout.DesignCanvas, desk.Telemetry, DateTimeOffset.UtcNow);
            if (frame.Width != 1920 || frame.Height != 440)
                return 3;
        }
        Console.WriteLine("selftest ok");
        return 0;
    }

    private static int ExportPreviews(string dir)
    {
        Directory.CreateDirectory(dir);
        var sample = SimulatedTelemetry.Sample(DateTimeOffset.Parse("2026-12-11T15:04:05Z"), true);
        var history = Enumerable.Range(0, 60).Select(i => 48.0 + Math.Sin(i / 6.0) * 18).ToArray();
        var gpu = Enumerable.Range(0, 60).Select(i => 55.0 + Math.Cos(i / 5.0) * 12).ToArray();
        Save(dir, "obsidian-480x960", BuiltInTheme.Obsidian, new SizePx(480, 960), sample, history, gpu);
        Save(dir, "graphite-1280x480", BuiltInTheme.Graphite, new SizePx(1280, 480), sample, history, gpu);
        Save(dir, "crimson-1920x462", BuiltInTheme.Crimson, new SizePx(1920, 462), sample, history, gpu);
        Console.WriteLine(dir);
        return 0;
    }

    private static void Save(string dir, string name, BuiltInTheme theme, SizePx size, TelemetrySnapshot sample, double[] cpu, double[] gpu)
    {
        using var bmp = ThemeStudio.Render(theme, size, sample, sample.SampledAt, cpu, gpu, null, ScaleMode.Cover, false);
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(dir, name + ".png"), data.ToArray());
    }
}
