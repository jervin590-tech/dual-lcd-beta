#if DUALLCD_WINDOWS
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using DualLcd.Core;
using DualLcd.Session;

namespace DualLcd.Platform.Windows;

/// <summary>
/// Launches the installed DualLcd.Helper.exe elevated (one Windows permission prompt), streams its
/// JSON progress lines over a private named pipe, waits for it and returns its exit code.
/// </summary>
public sealed class HelperClient : IHelperRunner
{
    public const int ErrorCancelled = 1223;

    public static string HelperPath => Path.Combine(AppContext.BaseDirectory, "DualLcd.Helper.exe");
    public static string HashPath => HelperPath + ".sha256";

    /// <summary>
    /// The helper must sit in Dual LCD's installed folder under Program Files (only administrators can
    /// write there) and match the SHA-256 recorded next to it when the installer was built.
    /// </summary>
    public static bool Verify(out string reason)
    {
        reason = "";
        var path = Path.GetFullPath(HelperPath);
        if (!File.Exists(path))
        {
            reason = "Dual LCD's setup helper is missing. Reinstall Dual LCD.";
            return false;
        }
        bool installed = false;
        foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var root = Environment.GetFolderPath(special);
            if (string.IsNullOrWhiteSpace(root))
                continue;
            if (path.StartsWith(Path.GetFullPath(root).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                installed = true;
        }
        if (!installed)
        {
            reason = "Install Dual LCD with DualLcd-Setup.exe to use this fix.";
            return false;
        }
        if (!File.Exists(HashPath))
        {
            reason = "Dual LCD's setup helper could not be checked. Reinstall Dual LCD.";
            return false;
        }
        var expected = File.ReadAllText(HashPath).Trim().Split(' ', '\t')[0];
        string actual;
        using (var stream = File.OpenRead(path))
            actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
        if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
        {
            reason = "Dual LCD's setup helper was changed. Reinstall Dual LCD.";
            return false;
        }
        return true;
    }

    public static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '"']) < 0)
            return arg;
        return "\"" + arg.Replace("\"", "\\\"") + "\"";
    }

    public async Task<HelperRunResult> RunAsync(IReadOnlyList<string> args, IProgress<string>? progress, CancellationToken cancel)
    {
        if (!Verify(out var reason))
        {
            progress?.Report(HelperProtocol.Failed(reason, HelperPath));
            return new HelperRunResult(HelperProtocol.ExitBadArgs, false, false, "Failed", [HelperProtocol.Failed(reason, HelperPath)]);
        }
        var pipeName = HelperProtocol.PipePrefix + Guid.NewGuid().ToString("N");
        var security = new PipeSecurity();
        using (var me = WindowsIdentity.GetCurrent())
            security.AddAccessRule(new PipeAccessRule(me.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        using var server = NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
        var all = args.Concat(["--pipe", pipeName]).Select(Quote);
        var start = new ProcessStartInfo(HelperPath)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            Arguments = string.Join(' ', all),
            WorkingDirectory = AppContext.BaseDirectory,
        };
        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return HelperRunResult.UserDeclined();
        }
        if (process == null)
            return new HelperRunResult(HelperProtocol.ExitFailed, false, false, "Failed", []);
        var lines = new List<string>();
        using var stopReading = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var reader = Task.Run(async () =>
        {
            try
            {
                await server.WaitForConnectionAsync(stopReading.Token).ConfigureAwait(false);
                using var text = new StreamReader(server, new UTF8Encoding(false));
                while (await text.ReadLineAsync(stopReading.Token).ConfigureAwait(false) is { } line)
                {
                    lock (lines)
                        lines.Add(line);
                    progress?.Report(line);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
            }
        }, CancellationToken.None);
        using (process)
        {
            await process.WaitForExitAsync(cancel).ConfigureAwait(false);
            if (!server.IsConnected)
                stopReading.CancelAfter(TimeSpan.FromSeconds(2));
            await Task.WhenAny(reader, Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None)).ConfigureAwait(false);
            stopReading.Cancel();
            List<string> copy;
            lock (lines)
                copy = lines.ToList();
            return HelperRunResult.FromLines(process.ExitCode, copy);
        }
    }
}
#endif
