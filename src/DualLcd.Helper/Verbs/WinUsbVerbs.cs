using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DualLcd.Core;

namespace DualLcd.Helper.Verbs;

internal static class TrofeoUsb
{
    public const string InfName = "dual-lcd-trofeo.inf";
    public const string CatName = "dual-lcd-trofeo.cat";
    public const string CerName = "dual-lcd-trofeo.cer";
    public static string BackupFile => Path.Combine(HelperContext.DataFolder, "driver-backup.json");

    public static string HardwareId(int pid) => $@"USB\VID_0416&PID_{pid:X4}";

    public static IReadOnlyList<PnpDevice> Devices(int pid) =>
        DeviceList.Usb().Where(d => DeviceList.HasHardwareId(d, HardwareId(pid)) && !d.InstanceId.Contains("&MI_", StringComparison.OrdinalIgnoreCase)).ToArray();

    public static bool IsWinUsb(PnpDevice device) => device.Service.Equals("WinUSB", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<int> PresentPids() =>
        new[] { 0x5408, 0x5409 }.Where(pid => Devices(pid).Count > 0).ToArray();

    /// <summary>Route B (beta): trust the CI-signed catalog by importing its public certificate. Nothing happens for an attestation-signed catalog (no .cer shipped).</summary>
    public static string? TrustCatalog(HelperContext context)
    {
        var cer = Path.Combine(context.Payloads, CerName);
        if (!File.Exists(cer))
            return null;
        using var cert = new X509Certificate2(cer);
        foreach (var name in new[] { StoreName.Root, StoreName.TrustedPublisher })
        {
            using var store = new X509Store(name, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadWrite);
            if (store.Certificates.Find(X509FindType.FindByThumbprint, cert.Thumbprint, false).Count == 0)
                store.Add(cert);
        }
        context.Info("Trusted the screen setup's publisher " + cert.Thumbprint);
        return cert.Thumbprint;
    }

    public static void Untrust(HelperContext context, string thumbprint)
    {
        foreach (var name in new[] { StoreName.Root, StoreName.TrustedPublisher })
        {
            using var store = new X509Store(name, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadWrite);
            foreach (var cert in store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, false))
            {
                store.Remove(cert);
                cert.Dispose();
            }
        }
        context.Info("Removed the screen setup's publisher " + thumbprint);
    }
}

public sealed class BindWinUsbVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.BindWinUsb;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        if (command.Vid != 0x0416 || command.Pid is not (0x5408 or 0x5409))
            return new VerbResult(HelperProtocol.ExitBadArgs, "NotAllowed");
        var devices = TrofeoUsb.Devices(command.Pid);
        if (devices.Count > 0 && devices.All(TrofeoUsb.IsWinUsb))
        {
            context.Info("The Trofeo screen already uses the screen driver.");
            return VerbResult.Ok("AlreadyBound");
        }
        var inf = Path.Combine(context.Payloads, TrofeoUsb.InfName);
        var cat = Path.Combine(context.Payloads, TrofeoUsb.CatName);
        if (!File.Exists(inf) || !File.Exists(cat))
            return VerbResult.Fail("The screen setup files are missing.", 2);
        Directory.CreateDirectory(HelperContext.DataFolder);
        File.WriteAllText(TrofeoUsb.BackupFile, JsonSerializer.Serialize(devices.Select(d => new { d.InstanceId, d.Service, d.DriverKey, pid = command.Pid }), new JsonSerializerOptions { WriteIndented = true }));
        var state = InstallState.Load();
        var thumbprint = TrofeoUsb.TrustCatalog(context);
        if (thumbprint != null)
        {
            state.CertThumbprint = thumbprint;
            state.Save();
        }
        var (code, output) = context.PnpUtil($"/add-driver \"{inf}\" /install");
        var added = VerbResult.FromPnp(code, "Added");
        if (!added.Success)
            return added;
        var published = PnpUtilParser.AddedPublishedName(output);
        if (PnpUtilParser.IsOemInf(published) && !state.TrofeoPublishedInfs.Contains(published!, StringComparer.OrdinalIgnoreCase))
            state.TrofeoPublishedInfs.Add(published!);
        bool reboot = added.Reboot;
        if (devices.Count > 0 && !TrofeoUsb.Devices(command.Pid).All(TrofeoUsb.IsWinUsb))
        {
            if (!Native.UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, TrofeoUsb.HardwareId(command.Pid), inf, Native.INSTALLFLAG_FORCE, out bool needReboot))
            {
                int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                state.Save();
                return VerbResult.Fail(PnpUtilResult.Map(error).Friendly, error);
            }
            reboot |= needReboot;
        }
        if (!state.TrofeoBoundPids.Contains(command.Pid))
            state.TrofeoBoundPids.Add(command.Pid);
        state.Save();
        if (devices.Count == 0)
        {
            context.Info("The screen is not plugged in; Windows will use the screen driver when it is.");
            return reboot ? VerbResult.RebootNeeded("Staged") : VerbResult.Ok("Staged");
        }
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < until)
        {
            var now = TrofeoUsb.Devices(command.Pid);
            if (now.Count > 0 && now.All(TrofeoUsb.IsWinUsb))
                return reboot ? VerbResult.RebootNeeded("Bound") : VerbResult.Ok("Bound");
            Thread.Sleep(500);
        }
        return reboot ? VerbResult.RebootNeeded("Bound") : VerbResult.Fail("The screen did not switch to the screen driver.", 0, new { service = TrofeoUsb.Devices(command.Pid).FirstOrDefault()?.Service });
    }
}

public sealed class UnbindWinUsbVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.UnbindWinUsb;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        var state = InstallState.Load();
        var (code, listing) = context.PnpUtil("/enum-drivers");
        var published = code == 0 ? PnpUtilParser.PublishedNamesFor(listing, TrofeoUsb.InfName).ToList() : [];
        foreach (var name in state.TrofeoPublishedInfs.Where(PnpUtilParser.IsOemInf))
            if (!published.Contains(name, StringComparer.OrdinalIgnoreCase))
                published.Add(name);
        var worst = VerbResult.Ok(published.Count == 0 ? "NotBound" : "Unbound");
        foreach (var inf in published.Where(PnpUtilParser.IsOemInf))
        {
            var (deleteCode, _) = context.PnpUtil($"/delete-driver {inf} /uninstall /force");
            var deleted = VerbResult.FromPnp(deleteCode, "Unbound");
            if (!deleted.Success && deleteCode != PnpUtilResult.ErrorNotFound)
                worst = deleted;
            else if (deleted.Reboot)
                worst = VerbResult.RebootNeeded("Unbound");
        }
        if (!string.IsNullOrWhiteSpace(state.CertThumbprint))
        {
            TrofeoUsb.Untrust(context, state.CertThumbprint);
            state.CertThumbprint = null;
        }
        state.TrofeoPublishedInfs.Clear();
        state.TrofeoBoundPids.Clear();
        state.Save();
        return worst;
    }
}
