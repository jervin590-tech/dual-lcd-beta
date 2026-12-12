using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace DualLcd.App;

public partial class App : Application
{
    public static bool StartHidden { get; set; }
    public static Window? HiddenWindow { get; private set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            if (StartHidden)
            {
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                window.ShowInTaskbar = false;
                HiddenWindow = window;
            }
            else
            {
                desktop.MainWindow = window;
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
