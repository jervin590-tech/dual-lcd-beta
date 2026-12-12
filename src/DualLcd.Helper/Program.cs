using System.Security.Principal;
using DualLcd.Core;
using DualLcd.Helper.Verbs;

namespace DualLcd.Helper;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (!HelperProtocol.TryParse(args, out var command, out var error) || command == null)
        {
            Console.Error.WriteLine(HelperProtocol.Failed("That request was not understood.", error));
            return HelperProtocol.ExitBadArgs;
        }
        var verbs = VerbRegistry.Create();
        if (command.Verb == HelperVerb.SelfTest)
        {
            var result = verbs[HelperVerb.SelfTest].Run(new HelperContext(AppContext.BaseDirectory), command);
            Console.WriteLine(result.Success ? "helper self-test ok" : "helper self-test failed");
            return result.ExitCode;
        }
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine(HelperProtocol.Failed("This step only runs on Windows.", command.Verb.ToString()));
            return HelperProtocol.ExitBadArgs;
        }
        var path = Environment.ProcessPath ?? "";
        var folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        if (!InstalledFolder(path))
        {
            Console.WriteLine(HelperProtocol.Failed("Dual LCD setup has to run from its installed folder.", path));
            return HelperProtocol.ExitBadArgs;
        }
        if (!IsAdministrator())
        {
            Console.WriteLine(HelperProtocol.Failed("Dual LCD setup needs Windows permission.", "not elevated"));
            return HelperProtocol.ExitBadArgs;
        }
        using var context = new HelperContext(folder);
        if (command.LogPath != null)
        {
            var full = Path.GetFullPath(command.LogPath);
            var roots = new[] { Path.GetTempPath(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"), folder };
            if (!HelperLogPath.IsUnder(full, roots))
            {
                Console.WriteLine(HelperProtocol.Failed("That log folder is not allowed.", full));
                return HelperProtocol.ExitBadArgs;
            }
            context.OpenExtraLog(full);
        }
        if (command.PipeName != null)
        {
            try
            {
                context.ConnectPipe(command.PipeName);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine("progress pipe unavailable: " + ex.Message);
            }
        }
        context.Step(command.Verb.ToString(), 1, 1);
        try
        {
            var result = verbs[command.Verb].Run(context, command);
            context.Emit(HelperProtocol.Done(result.Outcome, result.Win32, result.Reboot, result.Detail));
            return result.ExitCode;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            context.Emit(HelperProtocol.Failed("That step stopped early.", ex.GetType().Name + ": " + ex.Message));
            context.Emit(HelperProtocol.Done("Failed", ex.HResult, false));
            return HelperProtocol.ExitFailed;
        }
    }

    private static bool InstalledFolder(string processPath)
    {
        var full = Path.GetFullPath(processPath);
        foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var root = Environment.GetFolderPath(special);
            if (string.IsNullOrWhiteSpace(root))
                continue;
            var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
