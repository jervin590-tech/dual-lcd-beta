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
                _model.UiTick();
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
        {
            ListenForShow();
            Win32Properties.AddWndProcHookCallback(this, OnWndProc);
        }
        if (App.StartHidden)
        {
            _timer.Stop();
            _model.Desk.PreviewWanted = false;
            _model.Desk.PreviewChannel = null;
            Hide();
            ProcessBudget.SetProcessEco(PerformancePlan.Mode != PerfMode.Normal
                && _model.Desk.Trofeo.Mode != ScreenMode.VirtualMonitor);
        }
    }

    private const uint WmDisplayChange = 0x007E;

    private IntPtr OnWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmDisplayChange && OperatingSystem.IsWindows())
            TurnkeyPlatform.NoteDisplayChange();
        return IntPtr.Zero;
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
                && _model.Desk.Trofeo.Mode != ScreenMode.VirtualMonitor);
            return;
        }
        _renderRun = false;
        _timer.Stop();
        try
        {
            _model.FlushSave();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashLog.Write("Settings were not saved on exit: " + ex.Message);
        }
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

    private void OnDemo(object? sender, RoutedEventArgs e)
    {
        if (_model.Desk.IsDemo)
            _model.ExitDemo();
        else
            _model.EnterDemo();
    }
    private void OnExitDemo(object? sender, RoutedEventArgs e) => _model.ExitDemo();
    private void OnAdvanced(object? sender, RoutedEventArgs e) => _model.AdvancedOpen = !_model.AdvancedOpen;
    private void OnIdentify(object? sender, RoutedEventArgs e)
    {
        _model.Selected.IdentifyStyle = IdentifyStyle.FoundIt;
        _model.Selected.IdentifyUntil = DateTimeOffset.Now.AddSeconds(15);
    }
    private void OnPrimary(object? sender, RoutedEventArgs e)
    {
        if (_model.Surface.PrimaryAction == "Copy Support Info")
            OnCopySupport(sender, e);
        else
            _model.RunPrimary();
    }
    private void OnFixCard(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is FixCardState card)
            _model.RunFixCard(card);
    }
    private async void OnCopySupport(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard is not { } clipboard)
                return;
            await clipboard.SetTextAsync(_model.SupportText());
            _model.NoteCopied();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _model.Desk.AddNote("Support info was not copied: " + ex.Message);
        }
    }
    private void OnWallpaper(object? sender, RoutedEventArgs e) => _model.OpenWallpaper();
    private void OnWallpaperDone(object? sender, RoutedEventArgs e) => _model.CloseWallpaper();
    private void OnOpenEngine(object? sender, RoutedEventArgs e) => _model.LaunchWallpaperEngine();
    private void OnObsidian(object? sender, RoutedEventArgs e) => _model.ThemeIndex = (int)BuiltInTheme.Obsidian;
    private void OnCrimson(object? sender, RoutedEventArgs e) => _model.ThemeIndex = (int)BuiltInTheme.Crimson;
    private void OnRotate(object? sender, RoutedEventArgs e)
    {
        _model.Selected.Rotation = _model.Selected.Rotation switch
        {
            MountRotation.Deg0 => MountRotation.Deg90,
            MountRotation.Deg90 => MountRotation.Deg180,
            MountRotation.Deg180 => MountRotation.Deg270,
            _ => MountRotation.Deg0,
        };
    }
    private async void OnPhoto(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "My Photo or GIF",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Pictures") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp", "*.gif"] }],
            });
            if (files.Count == 0)
                return;
            _model.Selected.Theme = BuiltInTheme.Graphite;
            _model.Selected.BackgroundPath = files[0].TryGetLocalPath();
            _model.Desk.LoadBackground(_model.Selected, DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            _model.Desk.AddNote(ex.Message);
        }
    }

    private void OnLayoutSave(object? sender, RoutedEventArgs e) => _model.Layouts.Save();
    private void OnLayoutSaveAs(object? sender, RoutedEventArgs e) => _model.Layouts.SaveAs();
    private void OnLayoutRename(object? sender, RoutedEventArgs e) => _model.Layouts.Rename();
    private void OnLayoutDuplicate(object? sender, RoutedEventArgs e) => _model.Layouts.Duplicate();
    private void OnLayoutDelete(object? sender, RoutedEventArgs e) => _model.Layouts.Delete();
    private void OnLayoutAccent(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is string color)
            _model.Layouts.SetAccent(color);
    }
    private void OnSlotAdd(object? sender, RoutedEventArgs e)
    {
        if (_model.Layouts.SelectedZone is { } zone)
            _model.Layouts.AddSlot(zone);
    }
    private void OnSlotRemove(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is SlotItem slot)
            _model.Layouts.RemoveSlot(slot);
    }
    private void OnZoneMediaClear(object? sender, RoutedEventArgs e)
    {
        if (_model.Layouts.SelectedZone is { } zone)
            _model.Layouts.SetZoneMedia(zone, null);
    }
    private async void OnZoneMedia(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_model.Layouts.SelectedZone is not { } zone)
                return;
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Photo or GIF for this part of the screen",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Pictures") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp", "*.gif"] }],
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
                _model.Layouts.SetZoneMedia(zone, path);
        }
        catch (Exception ex)
        {
            _model.Desk.AddNote(ex.Message);
        }
    }
    private async void OnLayoutImport(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import a layout",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Dual LCD layout") { Patterns = ["*.json"] }],
            });
            if (files.Count == 0)
                return;
            await using var stream = await files[0].OpenReadAsync();
            using var reader = new StreamReader(stream);
            var text = await reader.ReadToEndAsync();
            if (text.Length > 512 * 1024)
                return;
            _model.Layouts.Import(text);
        }
        catch (Exception ex)
        {
            _model.Desk.AddNote("Layout import: " + ex.Message);
        }
    }
    private async void OnLayoutExport(object? sender, RoutedEventArgs e)
    {
        try
        {
            var json = _model.Layouts.ExportJson();
            if (json == null)
                return;
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export this layout",
                SuggestedFileName = _model.Layouts.ExportName,
                DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType("Dual LCD layout") { Patterns = ["*.json"] }],
            });
            if (file == null)
                return;
            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(json);
            _model.Layouts.NoteExported(file.TryGetLocalPath());
        }
        catch (Exception ex)
        {
            _model.Desk.AddNote("Layout export: " + ex.Message);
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
