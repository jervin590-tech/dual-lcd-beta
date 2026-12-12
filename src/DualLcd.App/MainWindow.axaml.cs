using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DualLcd.Core;
using DualLcd.Platform;
using DualLcd.Session;
using SkiaSharp;

namespace DualLcd.App;

public partial class MainWindow : Window
{
    private readonly DeskViewModel _model = new();
    private readonly DispatcherTimer _timer;
    private readonly Thread _render;
    private volatile bool _renderRun = true;
    private readonly DeviceHost? _host;
    private EventWaitHandle? _show;

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void ListenForShow()
    {
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, AppIdentity.ShowEventName);
        var show = _show;
        var thread = new Thread(() =>
        {
            while (show.WaitOne())
                Dispatcher.UIThread.Post(() =>
                {
                    if (_model.Exiting)
                        return;
                    Show();
                    ShowInTaskbar = true;
                    WindowState = WindowState.Normal;
                    Activate();
                });
        })
        { IsBackground = true };
        thread.Start();
    }

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _model;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _timer.Tick += (_, _) =>
        {
            try
            {
                _model.RefreshPreview();
            }
            catch (Exception ex)
            {
                _model.Desk.AddNote(ex.Message);
            }
        };
        _timer.Start();
        _model.Desk.WritePreviewPng = false;
        _render = new Thread(() =>
        {
            ProcessBudget.MarkWorker();
            while (_renderRun)
            {
                var started = Environment.TickCount64;
                try
                {
                    _model.Tick();
                }
                catch (Exception ex)
                {
                    _model.Desk.AddNote(ex.Message);
                }
                var spent = Environment.TickCount64 - started;
                int pause = (int)_model.Desk.NextWake(DateTimeOffset.UtcNow).TotalMilliseconds;
                var rest = pause - (int)spent;
                if (rest > 0)
                    HostSignals.Render.WaitOne(rest);
            }
        })
        { IsBackground = true, Name = "DualLcd.Render" };
        _render.Start();
        InstallTray();
        _host = OperatingSystem.IsWindows() ? new DeviceHost(_model.Desk) : null;
        if (OperatingSystem.IsWindows())
            _host?.Start();
        if (OperatingSystem.IsWindows())
            ListenForShow();
        if (App.StartHidden)
        {
            _timer.Stop();
            _model.Desk.PreviewWanted = false;
            _model.Desk.PreviewChannel = null;
            Hide();
            ProcessBudget.SetProcessEco(PerformancePlan.Mode != PerfMode.Normal
                && _model.Desk.Jungle.Mode != ScreenMode.VirtualMonitor
                && _model.Desk.Trofeo.Mode != ScreenMode.VirtualMonitor);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && WindowState == WindowState.Minimized)
        {
            _timer.Stop();
            _model.Desk.PreviewWanted = false;
            _model.Desk.PreviewChannel = null;
        }
    }

    private void InstallTray()
    {
        using var bmp = new SKBitmap(32, 32, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(new SKColor(15, 17, 21));
            using var paint = new SKPaint { Color = new SKColor(245, 165, 36), IsAntialias = true };
            canvas.DrawCircle(16, 16, 10, paint);
        }
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        var open = new NativeMenuItem("Open");
        open.Click += (_, _) =>
        {
            if (_model.Exiting)
                return;
            _model.Desk.PreviewWanted = true;
            _model.Desk.PreviewChannel = _model.Selected;
            ProcessBudget.SetProcessEco(false);
            _timer.Start();
            Show();
            WindowState = WindowState.Normal;
            Activate();
        };
        var gaming = new NativeMenuItem("Gaming mode");
        gaming.Click += (_, _) => _model.GamingMode = !_model.GamingMode;
        var release = new NativeMenuItem("Release device");
        release.Click += (_, _) => _model.Release();
        var exit = new NativeMenuItem("Exit");
        exit.Click += (_, _) =>
        {
            _model.Exit();
            Close();
            Dispatcher.UIThread.Post(() => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown());
        };
        var menu = new NativeMenu();
        menu.Add(open);
        menu.Add(gaming);
        menu.Add(release);
        menu.Add(exit);
        var icons = new TrayIcons
        {
            new TrayIcon
            {
                ToolTipText = "Dual LCD",
                Icon = new WindowIcon(new MemoryStream(data.ToArray())),
                Menu = menu,
            },
        };
        if (Application.Current is { } app)
            TrayIcon.SetIcons(app, icons);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (e.CloseReason is WindowCloseReason.OSShutdown || e.CloseReason.ToString() == "ApplicationShutdown")
            _model.Exit();
        if (_model.CloseToTray && !_model.Exiting)
        {
            e.Cancel = true;
            _timer.Stop();
            _model.Desk.PreviewWanted = false;
            _model.Desk.PreviewChannel = null;
            Hide();
            ProcessBudget.SetProcessEco(PerformancePlan.Mode != PerfMode.Normal
                && _model.Desk.Jungle.Mode != ScreenMode.VirtualMonitor
                && _model.Desk.Trofeo.Mode != ScreenMode.VirtualMonitor);
            return;
        }
        _renderRun = false;
        _timer.Stop();
        var shutdownError = ShutdownSequence.Run(
            () => _render.Join(2000),
            () =>
            {
                if (OperatingSystem.IsWindows())
                    _host?.Dispose();
            },
            () => _model.Dispose());
        if (shutdownError != null)
            CrashLog.Write(shutdownError.ToString());
        base.OnClosing(e);
    }

    private void OnPickJungle(object? sender, RoutedEventArgs e) { _model.JungleSelected = true; _model.Page = "Preview"; }
    private void OnPickTrofeo(object? sender, RoutedEventArgs e) { _model.JungleSelected = false; _model.Page = "Preview"; }
    private void OnPreview(object? sender, RoutedEventArgs e) => _model.Page = "Preview";
    private void OnSensors(object? sender, RoutedEventArgs e) => ShowNote("Sensors", _model.TelemetryText + "\n\n" + _model.PawnText);
    private void OnVirtual(object? sender, RoutedEventArgs e) => ShowNote("Virtual displays", _model.VirtualText + "\n\n" + _model.Script());
    private void OnSettings(object? sender, RoutedEventArgs e)
    {
        _model.ExportDiagnostics();
        ShowNote("Settings", "Diagnostics were written under " + _model.LogFolder + ".\nSimulation is " + (_model.Simulation ? "on" : "off") + ".\nClose hides to the tray. Exit is on the tray menu once the icon is installed on Windows.\nAutostart is the HKCU Run value DualLcd with --startup.");
    }
    private void OnIdentify(object? sender, RoutedEventArgs e) => _model.Identify();
    private void OnRelease(object? sender, RoutedEventArgs e) => _model.Release();
    private void OnAsk(object? sender, RoutedEventArgs e)
    {
        var names = VendorCloser.Targets(_model.Desk.Processes, _model.Selected.Family);
        _model.Desk.AddNote(names.Count == 0
            ? "No vendor window to ask. Dual LCD does not kill other programs."
            : "Asked " + string.Join(", ", names) + " to close with WM_CLOSE. Dual LCD does not kill them.");
        if (OperatingSystem.IsWindows())
            VendorWindow.CloseByName(names);
    }
    private void OnRetry(object? sender, RoutedEventArgs e) => _model.Retry();
    private void OnIgnore(object? sender, RoutedEventArgs e) => _model.Ignore();
    private void OnSave(object? sender, RoutedEventArgs e) => _model.Save();

    private async void OnBackground(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Background",
                AllowMultiple = false,
            });
            if (files.Count == 0)
                return;
            _model.Selected.BackgroundPath = files[0].TryGetLocalPath();
            _model.Desk.LoadBackground(_model.Selected, DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            _model.Desk.AddNote(ex.Message);
        }
    }

    private async void ShowNote(string title, string body)
    {
        try
        {
        var dialog = new Window
        {
            Title = title,
            Width = 640,
            Height = 480,
            Background = Avalonia.Media.Brush.Parse("#161A22"),
            Content = new ScrollViewer
            {
                Content = new TextBlock
                {
                    Text = body,
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                    Margin = new Avalonia.Thickness(16),
                    Foreground = Avalonia.Media.Brush.Parse("#E8EEF4"),
                },
            },
        };
        await dialog.ShowDialog(this);
        }
        catch (Exception ex)
        {
            _model.Desk.AddNote("Note: " + ex.Message);
        }
    }
}
