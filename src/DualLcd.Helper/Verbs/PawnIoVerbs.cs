using DualLcd.Core;
using Microsoft.Win32;

namespace DualLcd.Helper.Verbs;

internal static class PawnIo
{
    public const string SetupName = "PawnIO_setup.exe";

    public static string? InstalledVersion()
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = hklm.OpenSubKey(PawnIoVersion.UninstallKey);
        return key?.GetValue("DisplayVersion") as string;
    }

    public static VerbResult RunSetup(HelperContext context, string arguments)
    {
        var exe = Path.Combine(context.Payloads, SetupName);
        if (!File.Exists(exe))
            return VerbResult.Fail("The PawnIO setup file is missing.", 2, new { file = SetupName });
        if (!FileHash.Matches(exe, PrereqCatalog.PawnIoSha256))
            return VerbResult.HashMismatch(SetupName);
        var (code, _) = context.Run(exe, arguments, 300_000);
        return code switch
        {
            0 => VerbResult.Ok(),
            HelperProtocol.ExitReboot => VerbResult.RebootNeeded(),
            _ => VerbResult.Fail("PawnIO setup did not finish.", code),
        };
    }
}

public sealed class InstallPawnioVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.InstallPawnio;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        var exe = Path.Combine(context.Payloads, PawnIo.SetupName);
        if (File.Exists(exe) && !FileHash.Matches(exe, PrereqCatalog.PawnIoSha256))
            return VerbResult.HashMismatch(PawnIo.SetupName);
        var version = PawnIo.InstalledVersion();
        if (PawnIoVersion.IsCurrent(version))
        {
            context.Info($"PawnIO {version} is already installed.");
            return VerbResult.Ok("AlreadyInstalled", new { version });
        }
        var result = PawnIo.RunSetup(context, "-install -silent");
        if (result.Success)
        {
            var state = InstallState.Load();
            state.PawnIoInstalledByDualLcd = true;
            state.Save();
        }
        return result;
    }
}

public sealed class RemovePawnioVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.RemovePawnio;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        if (PawnIo.InstalledVersion() == null)
            return VerbResult.Ok("NotInstalled");
        var result = PawnIo.RunSetup(context, "-uninstall -silent");
        if (result.Success)
        {
            var state = InstallState.Load();
            state.PawnIoInstalledByDualLcd = false;
            state.Save();
        }
        return result;
    }
}
