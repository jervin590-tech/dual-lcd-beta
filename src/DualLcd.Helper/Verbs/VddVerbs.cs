using System.IO.Compression;
using System.IO.Pipes;
using System.Text;
using System.Xml.Linq;
using DualLcd.Core;

namespace DualLcd.Helper.Verbs;

/// <summary>The Virtual Display Driver (signed, driver-only 185 KB package): files, devnode, settings and pipe.</summary>
internal static class Vdd
{
    public const string ZipName = "vdd-driver-x64.zip";
    public const string HardwareId = @"Root\MttVDD";
    public const string InfName = "MttVDD.inf";
    public static readonly string[] DriverFiles = ["MttVDD.inf", "MttVDD.cat", "MttVDD.dll"];

    public static string Folder => HelperContext.VddFolder;
    public static string Settings => AppIdentity.SettingsXml;
    public static string Backup => Settings + ".dual-lcd-backup";
    public static string Flag => Path.Combine(HelperContext.DataFolder, "vdd-seeded.flag");
    public static string Inf => Path.Combine(Folder, InfName);

    public static PnpDevice? Device() =>
        DeviceList.Display().FirstOrDefault(d => DeviceList.HasHardwareId(d, HardwareId));

    public static string? ShippedSettings(HelperContext context)
    {
        var zip = Path.Combine(context.Payloads, ZipName);
        if (!File.Exists(zip))
            return null;
        using var archive = ZipFile.OpenRead(zip);
        var entry = archive.Entries.FirstOrDefault(e => e.Name.Equals("vdd_settings.xml", StringComparison.OrdinalIgnoreCase));
        if (entry == null)
            return null;
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static string MinimalSettings() =>
        new XDocument(new XElement("vdd_settings",
            new XElement("monitors", new XElement("count", 1)),
            new XElement("gpu", new XElement("friendlyname", "default")))).ToString();

    public static string? CurrentGpu(string xml)
    {
        try
        {
            return XDocument.Parse(xml).Root?.Element("gpu")?.Element("friendlyname")?.Value;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>Backs up the user's own settings once, then writes the merged file (unknown settings are kept).</summary>
    public static void WriteSettings(HelperContext context, int count, string? gpu)
    {
        Directory.CreateDirectory(Folder);
        Directory.CreateDirectory(HelperContext.DataFolder);
        bool settingsExist = File.Exists(Settings);
        bool flagExists = File.Exists(Flag);
        bool backupFailed = false;
        var plan = BackupPlan.Decide(flagExists, settingsExist, File.Exists(Backup), false);
        if (plan == BackupKind.Original && !File.Exists(Backup))
        {
            try
            {
                File.Copy(Settings, Backup, false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                backupFailed = true;
            }
            plan = BackupPlan.Decide(flagExists, settingsExist, File.Exists(Backup), backupFailed);
        }
        if (plan == BackupKind.Error)
            throw new IOException("Could not back up the existing virtual display settings.");
        if (plan is BackupKind.Original or BackupKind.NoOriginal)
            File.WriteAllText(Flag, plan.ToString());
        var existing = settingsExist ? File.ReadAllText(Settings) : ShippedSettings(context) ?? MinimalSettings();
        var friendly = !string.IsNullOrWhiteSpace(gpu) ? gpu : CurrentGpu(existing) ?? "default";
        var merged = VddSettingsMerge.Merge(existing, count, friendly, VddSettingsMerge.AllModes());
        var temp = Settings + ".tmp";
        File.WriteAllText(temp, merged, new UTF8Encoding(false));
        File.Move(temp, Settings, true);
        context.Info($"Wrote {count} virtual screens for {friendly}.");
    }

    public static bool PipeSend(string command, int connectMs, out string reply)
    {
        reply = "";
        try
        {
            using var pipe = new NamedPipeClientStream(".", AppIdentity.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.Connect(connectMs);
            var bytes = Encoding.Unicode.GetBytes(command);
            pipe.Write(bytes, 0, bytes.Length);
            pipe.Flush();
            var buffer = new byte[1024];
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                int n = pipe.ReadAsync(buffer, 0, buffer.Length, cts.Token).GetAwaiter().GetResult();
                reply = Encoding.Unicode.GetString(buffer, 0, Math.Max(0, n));
            }
            catch (OperationCanceledException)
            {
            }
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool Responds() => PipeSend(VddCommands.Ping, 300, out _);
}

public sealed class StageVddVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.StageVdd;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        var zip = Path.Combine(context.Payloads, Vdd.ZipName);
        if (!File.Exists(zip))
            return VerbResult.Fail("The virtual display files are missing.", 2, new { file = Vdd.ZipName });
        if (!FileHash.Matches(zip, PrereqCatalog.VddZipSha256))
            return VerbResult.HashMismatch(Vdd.ZipName);
        Directory.CreateDirectory(Vdd.Folder);
        using (var archive = ZipFile.OpenRead(zip))
        {
            foreach (var name in Vdd.DriverFiles)
            {
                var entry = archive.Entries.FirstOrDefault(e => e.FullName.Equals(name, StringComparison.OrdinalIgnoreCase) || e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (entry == null)
                    return VerbResult.Fail("The virtual display package is incomplete.", 2, new { missing = name });
                entry.ExtractToFile(Path.Combine(Vdd.Folder, name), true);
            }
        }
        Vdd.WriteSettings(context, command.DisplayCount, command.Gpu);
        var (code, output) = context.PnpUtil($"/add-driver \"{Vdd.Inf}\"");
        var published = PnpUtilParser.AddedPublishedName(output);
        if (PnpUtilResult.IsSuccess(code) && PnpUtilParser.IsOemInf(published))
        {
            var state = InstallState.Load();
            if (!state.VddPublishedInfs.Contains(published!, StringComparer.OrdinalIgnoreCase))
                state.VddPublishedInfs.Add(published!);
            state.Save();
        }
        return VerbResult.FromPnp(code, "Staged", new { published });
    }
}

public sealed class InstallVddVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.InstallVdd;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        var existing = Vdd.Device();
        if (existing != null && !existing.HasProblem)
        {
            context.Info("The virtual display device already exists.");
            return VerbResult.Ok("AlreadyInstalled", new { instance = existing.InstanceId });
        }
        if (!File.Exists(Vdd.Inf))
            return VerbResult.Fail("Stage the virtual display files first.", 2);
        string instance = existing?.InstanceId ?? "";
        if (existing == null)
        {
            var guid = Native.DisplayClass;
            var set = Native.SetupDiCreateDeviceInfoList(ref guid, IntPtr.Zero);
            if (set == Native.InvalidHandle)
                return VerbResult.Fail("Windows could not create the virtual display.", System.Runtime.InteropServices.Marshal.GetLastWin32Error());
            try
            {
                var data = Native.SpDevinfoData.Create();
                if (!Native.SetupDiCreateDeviceInfoW(set, "Display", ref guid, null, IntPtr.Zero, Native.DICD_GENERATE_ID, ref data))
                    return VerbResult.Fail("Windows could not create the virtual display.", System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                var ids = Encoding.Unicode.GetBytes(Native.MultiSz(Vdd.HardwareId));
                if (!Native.SetupDiSetDeviceRegistryPropertyW(set, ref data, Native.SPDRP_HARDWAREID, ids, (uint)ids.Length))
                    return VerbResult.Fail("Windows could not name the virtual display.", System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                if (!Native.SetupDiCallClassInstaller(Native.DIF_REGISTERDEVICE, set, ref data))
                    return VerbResult.Fail("Windows could not register the virtual display.", System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                instance = DeviceList.InstanceId(set, ref data);
            }
            finally
            {
                Native.SetupDiDestroyDeviceInfoList(set);
            }
            var state = InstallState.Load();
            state.VddCreatedByDualLcd = true;
            state.VddInstanceId = instance;
            state.Save();
        }
        if (!Native.UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, Vdd.HardwareId, Vdd.Inf, Native.INSTALLFLAG_FORCE, out bool reboot))
        {
            int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            return VerbResult.Fail(PnpUtilResult.Map(error).Friendly, error, new { instance });
        }
        return reboot ? VerbResult.RebootNeeded("Installed", new { instance }) : VerbResult.Ok("Installed", new { instance });
    }
}

public sealed class WriteVddSettingsVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.WriteVddSettings;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        Vdd.WriteSettings(context, command.DisplayCount, command.Gpu);
        return VerbResult.Ok("Written", new { count = command.DisplayCount });
    }
}

public sealed class RestartVddVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.RestartVdd;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        if (Vdd.PipeSend(VddCommands.SetDisplayCount(command.DisplayCount), 300, out var r1)
            && Vdd.PipeSend(VddCommands.ReloadDriver, 300, out var r2))
        {
            context.Info($"Driver answered: {r1.Trim()} {r2.Trim()}");
            return VerbResult.Ok("Reloaded");
        }
        var device = Vdd.Device();
        if (device == null)
            return VerbResult.Fail("The virtual display is not installed.", 2);
        var (code, _) = context.PnpUtil($"/restart-device \"{device.InstanceId}\"");
        return VerbResult.FromPnp(code, "Restarted");
    }
}

public sealed class RestoreVddSettingsVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.RestoreVddSettings;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        if (!File.Exists(Vdd.Flag))
            return VerbResult.Ok("Untouched");
        var kind = File.ReadAllText(Vdd.Flag).Trim();
        if (kind == nameof(BackupKind.Original) && File.Exists(Vdd.Backup))
        {
            File.Copy(Vdd.Backup, Vdd.Settings, true);
            File.Delete(Vdd.Backup);
            context.Info("Put the original virtual display settings back.");
        }
        else if (kind == nameof(BackupKind.NoOriginal) && File.Exists(Vdd.Settings))
        {
            File.Delete(Vdd.Settings);
            context.Info("Removed the settings file Dual LCD wrote.");
        }
        File.Delete(Vdd.Flag);
        return VerbResult.Ok("Restored");
    }
}

public sealed class RemoveVddVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.RemoveVdd;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        var state = InstallState.Load();
        if (!state.VddCreatedByDualLcd)
            return VerbResult.Ok("NotOurs");
        var worst = VerbResult.Ok("Removed");
        var device = Vdd.Device();
        var instance = device?.InstanceId ?? state.VddInstanceId;
        if (!string.IsNullOrWhiteSpace(instance))
        {
            var (code, _) = context.PnpUtil($"/remove-device \"{instance}\"");
            var removed = VerbResult.FromPnp(code, "DeviceRemoved");
            if (!removed.Success)
                worst = removed;
            else if (removed.Reboot)
                worst = VerbResult.RebootNeeded("Removed");
        }
        var (enumCode, listing) = context.PnpUtil("/enum-drivers");
        var published = enumCode == 0 ? PnpUtilParser.PublishedNamesFor(listing, Vdd.InfName).ToList() : [];
        foreach (var name in state.VddPublishedInfs.Where(PnpUtilParser.IsOemInf))
            if (!published.Contains(name, StringComparer.OrdinalIgnoreCase))
                published.Add(name);
        foreach (var inf in published.Where(PnpUtilParser.IsOemInf))
        {
            var (code, _) = context.PnpUtil($"/delete-driver {inf} /uninstall");
            var deleted = VerbResult.FromPnp(code, "DriverDeleted");
            if (!deleted.Success && code != PnpUtilResult.ErrorNotFound)
                worst = deleted;
        }
        state.VddCreatedByDualLcd = false;
        state.VddInstanceId = null;
        state.VddPublishedInfs.Clear();
        state.Save();
        return worst;
    }
}

/// <summary>One permission prompt for the Wallpaper Engine look: stage and install the driver if it does not answer, write settings, reload.</summary>
public sealed class SetupVirtualDisplayVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.SetupVirtualDisplay;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        bool reboot = false;
        if (!Vdd.Responds())
        {
            context.Step("StageVdd", 1, 4);
            var staged = new StageVddVerb().Run(context, command);
            if (!staged.Success)
                return staged;
            reboot |= staged.Reboot;
            context.Step("InstallVdd", 2, 4);
            var installed = new InstallVddVerb().Run(context, command);
            if (!installed.Success)
                return installed;
            reboot |= installed.Reboot;
        }
        context.Step("WriteVddSettings", 3, 4);
        new WriteVddSettingsVerb().Run(context, command);
        context.Step("RestartVdd", 4, 4);
        var restarted = new RestartVddVerb().Run(context, command);
        if (!restarted.Success)
            return restarted;
        reboot |= restarted.Reboot;
        return reboot ? VerbResult.RebootNeeded("Ready") : VerbResult.Ok("Ready");
    }
}
