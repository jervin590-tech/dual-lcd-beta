using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace DualLcd.App;

public partial class AdvancedPane : UserControl
{
    public AdvancedPane() => AvaloniaXamlLoader.Load(this);

    private DeskViewModel? Model => DataContext as DeskViewModel;

    private void OnClose(object? sender, RoutedEventArgs e)
    {
        if (Model is { } m)
            m.AdvancedOpen = false;
    }

    private void OnRetry(object? sender, RoutedEventArgs e) => Model?.Retry();
    private void OnRelease(object? sender, RoutedEventArgs e) => Model?.Release();
    private void OnIgnore(object? sender, RoutedEventArgs e) => Model?.Ignore();
    private void OnSave(object? sender, RoutedEventArgs e) => Model?.Save();
    private void OnVirtualSetup(object? sender, RoutedEventArgs e) => Model?.RunVirtualDisplay();

    private void OnFind(object? sender, RoutedEventArgs e)
    {
        if (Model is not { } m)
            return;
        m.AdvancedOpen = false;
        m.OpenFinder();
    }

    private void OnExport(object? sender, RoutedEventArgs e)
    {
        if (Model is not { } m)
            return;
        try
        {
            m.ExportDiagnostics();
            m.Desk.AddNote("Diagnostics saved to " + Path.Combine(m.LogFolder, "diagnostics.txt"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            m.Desk.AddNote("Diagnostics were not saved: " + ex.Message);
        }
    }

    private void OnOpenLogs(object? sender, RoutedEventArgs e)
    {
        if (Model is not { } m)
            return;
        try
        {
            Directory.CreateDirectory(m.LogFolder);
            Process.Start(new ProcessStartInfo(m.LogFolder) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            m.Desk.AddNote("The log folder did not open: " + ex.Message);
        }
    }

    private async void OnCopyScript(object? sender, RoutedEventArgs e)
    {
        if (Model is not { } m || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;
        await clipboard.SetTextAsync(m.Script());
        m.NoteCopied();
    }

    private async void OnCopySupport(object? sender, RoutedEventArgs e)
    {
        if (Model is not { } m || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;
        await clipboard.SetTextAsync(m.SupportText());
        m.NoteCopied();
    }
}
