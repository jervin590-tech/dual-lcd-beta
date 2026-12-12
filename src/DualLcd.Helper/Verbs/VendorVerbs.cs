using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DualLcd.Core;
using Microsoft.Win32;

namespace DualLcd.Helper.Verbs;

internal static class VendorApps
{
    public static ScreenFamily Family(string? flag) => flag == "trofeo" ? ScreenFamily.Trofeo : ScreenFamily.JungleLeopard;

    /// <summary>The whitelisted image names for a family, plus one shared app only when --include names it.</summary>
    public static IReadOnlyList<string> Names(HelperCommand command)
    {
        var family = Family(command.Family);
        var names = (family == ScreenFamily.JungleLeopard ? VendorLock.JungleProcesses : VendorLock.TrofeoProcesses).ToList();
        if (command.Include != null)
            names.Add(VendorLock.SharedProcesses.Concat(VendorLock.JungleProcesses).Concat(VendorLock.TrofeoProcesses)
                .First(n => n.Equals(command.Include, StringComparison.OrdinalIgnoreCase)));
        return names;
    }

    public static Dictionary<uint, (uint Parent, string Image)> Snapshot()
    {
        var map = new Dictionary<uint, (uint, string)>();
        var snap = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPPROCESS, 0);
        if (snap == Native.InvalidHandle)
            return map;
        try
        {
            var entry = new Native.ProcessEntry32 { Size = (uint)Marshal.SizeOf<Native.ProcessEntry32>() };
            if (!Native.Process32FirstW(snap, ref entry))
                return map;
            do
            {
                var image = entry.ExeFile ?? "";
                if (image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    image = image[..^4];
                map[entry.ProcessId] = (entry.ParentProcessId, image);
            }
            while (Native.Process32NextW(snap, ref entry));
        }
        finally
        {
            Native.CloseHandle(snap);
        }
        return map;
    }

    /// <summary>Target PIDs (exact image-name match) plus every descendant (Electron children) and an elevate.exe parent.</summary>
    public static HashSet<uint> Tree(IReadOnlyList<string> names, Dictionary<uint, (uint Parent, string Image)> snapshot)
    {
        var roots = snapshot.Where(p => names.Contains(p.Value.Image, StringComparer.OrdinalIgnoreCase)).Select(p => p.Key).ToHashSet();
        var all = new HashSet<uint>(roots);
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var (pid, info) in snapshot)
            {
                if (!all.Contains(pid) && all.Contains(info.Parent) && info.Parent != 0 && pid != (uint)Environment.ProcessId)
                {
                    all.Add(pid);
                    grew = true;
                }
            }
        }
        foreach (var pid in roots)
        {
            if (snapshot.TryGetValue(pid, out var info) && snapshot.TryGetValue(info.Parent, out var parent)
                && parent.Image.Equals("elevate", StringComparison.OrdinalIgnoreCase))
                all.Add(info.Parent);
        }
        return all;
    }

    public static int PostClose(HashSet<uint> pids)
    {
        int posted = 0;
        Native.EnumWindows((hwnd, _) =>
        {
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            if (pids.Contains(pid) && Native.PostMessageW(hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero))
                posted++;
            return true;
        }, IntPtr.Zero);
        return posted;
    }

    public static string? CommandImage(string? command) => command == null ? null : ScheduledTaskCsv.CommandImage(command);
}

/// <summary>Closes a whitelisted vendor app after the user's second, force-consent click: WM_CLOSE, 3 s, then terminate survivors.</summary>
public sealed class CloseVendorVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.CloseVendor;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        var names = VendorApps.Names(command);
        var snapshot = VendorApps.Snapshot();
        var tree = VendorApps.Tree(names, snapshot);
        if (tree.Count == 0)
            return VerbResult.Ok("NothingRunning", new { closed = Array.Empty<string>(), survivors = Array.Empty<string>() });
        var processes = new List<Process>();
        foreach (var pid in tree)
        {
            try
            {
                processes.Add(Process.GetProcessById((int)pid));
            }
            catch (ArgumentException)
            {
            }
        }
        var windowless = processes.Where(p => SafeName(p).Equals("USBLCDNEW", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var p in windowless)
            Kill(context, p);
        int posted = VendorApps.PostClose(tree);
        context.Info($"Asked {posted} windows to close.");
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        foreach (var p in processes)
        {
            var left = deadline - DateTime.UtcNow;
            if (left > TimeSpan.Zero)
                WaitExit(p, left);
        }
        var closed = new List<string>();
        var survivors = new List<string>();
        foreach (var p in processes)
        {
            var name = SafeName(p);
            if (HasExited(p))
            {
                closed.Add(name);
                continue;
            }
            Kill(context, p);
            if (WaitExit(p, TimeSpan.FromSeconds(2)))
                closed.Add(name);
            else
                survivors.Add(name);
        }
        foreach (var p in processes)
            p.Dispose();
        var detail = new { closed = closed.Distinct().ToArray(), survivors = survivors.Distinct().ToArray() };
        return survivors.Count == 0 ? VerbResult.Ok("Closed", detail) : VerbResult.Fail("Some of it is still running.", 0, detail);
    }

    private static string SafeName(Process p)
    {
        try { return p.ProcessName; } catch (InvalidOperationException) { return "?"; }
    }

    private static bool HasExited(Process p)
    {
        try { return p.HasExited; } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return true; }
    }

    private static bool WaitExit(Process p, TimeSpan time)
    {
        try { return p.WaitForExit(time); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return true; }
    }

    private static void Kill(HelperContext context, Process p)
    {
        try
        {
            if (!p.HasExited)
            {
                p.Kill();
                context.Info("Closed " + SafeName(p));
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            context.Info("Could not close " + SafeName(p) + ": " + ex.Message);
        }
    }
}

/// <summary>Turns a vendor app's start-with-Windows entries off the way Task Manager does (nothing is deleted), with a ledger to undo it.</summary>
internal static class Autostart
{
    public const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static string LedgerFile => Path.Combine(HelperContext.DataFolder, "vendor-autostart.json");

    public static List<AutostartEntry> Load() =>
        File.Exists(LedgerFile) ? AutostartLedger.Load(File.ReadAllText(LedgerFile)).ToList() : [];

    public static void Save(IEnumerable<AutostartEntry> entries)
    {
        Directory.CreateDirectory(HelperContext.DataFolder);
        File.WriteAllText(LedgerFile, AutostartLedger.Save(entries));
    }

    public static RegistryKey Base(string hive, RegistryView view) =>
        RegistryKey.OpenBaseKey(hive == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, view);

    public static IEnumerable<AutostartEntry> Find(IReadOnlyList<string> names, string family)
    {
        foreach (var (hive, view, kind) in new[] { ("HKCU", RegistryView.Registry64, "Run"), ("HKLM", RegistryView.Registry64, "Run"), ("HKLM", RegistryView.Registry32, "Run32") })
        {
            using var root = Base(hive, view);
            using var run = root.OpenSubKey(RunPath);
            if (run == null)
                continue;
            foreach (var value in run.GetValueNames())
            {
                var image = VendorApps.CommandImage(run.GetValue(value) as string);
                if (image != null && names.Contains(image, StringComparer.OrdinalIgnoreCase))
                    yield return new AutostartEntry { Id = $"{hive}:{kind}:{value}", Name = image, Location = $@"{hive}\{RunPath}", Kind = kind, Hive = hive, ValueName = value, Family = family };
            }
        }
        foreach (var (hive, folder) in new[] { ("HKCU", Environment.GetFolderPath(Environment.SpecialFolder.Startup)), ("HKLM", Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)) })
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                continue;
            foreach (var file in Directory.EnumerateFiles(folder, "*.lnk"))
            {
                var image = ShortcutTarget(file, names);
                if (image != null)
                    yield return new AutostartEntry { Id = $"{hive}:StartupFolder:{Path.GetFileName(file)}", Name = image, Location = folder, Kind = "StartupFolder", Hive = hive, ValueName = Path.GetFileName(file), Family = family };
            }
        }
    }

    /// <summary>Finds which whitelisted .exe a shortcut points at by reading its link target text.</summary>
    public static string? ShortcutTarget(string file, IReadOnlyList<string> names)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        var text = Encoding.Unicode.GetString(bytes) + "\n" + Encoding.Latin1.GetString(bytes);
        foreach (var name in names)
        {
            var needle = "\\" + name + ".exe";
            if (text.Contains(needle, StringComparison.OrdinalIgnoreCase))
                return name;
        }
        return null;
    }

    public static string ApprovedKey(string kind) => kind switch
    {
        "Run32" => StartupApproved.Run32Key,
        "StartupFolder" => StartupApproved.StartupFolderKey,
        _ => StartupApproved.RunKey,
    };
}

public sealed class DisableVendorAutostartVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.DisableVendorAutostart;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        var names = VendorApps.Names(command);
        var ledger = Autostart.Load();
        var changed = new List<string>();
        foreach (var entry in Autostart.Find(names, command.Family ?? ""))
        {
            using var root = Autostart.Base(entry.Hive, RegistryView.Registry64);
            using var approved = root.CreateSubKey(Autostart.ApprovedKey(entry.Kind), true);
            var previous = approved.GetValue(entry.ValueName) as byte[];
            if (StartupApproved.IsDisabled(previous))
                continue;
            approved.SetValue(entry.ValueName, StartupApproved.Disabled(DateTime.UtcNow), RegistryValueKind.Binary);
            entry.Previous = previous == null ? null : Convert.ToBase64String(previous);
            entry.DisabledByDualLcd = true;
            ledger.RemoveAll(e => e.Id == entry.Id);
            ledger.Add(entry);
            changed.Add(entry.Name);
        }
        var schtasks = HelperContext.System32("schtasks.exe");
        var (code, csv) = context.Run(schtasks, "/Query /FO CSV /V");
        if (code == 0)
        {
            foreach (var task in ScheduledTaskCsv.Matching(csv, names))
            {
                if (task.Status.Equals("Disabled", StringComparison.OrdinalIgnoreCase))
                    continue;
                var (changeCode, _) = context.Run(schtasks, $"/Change /TN \"{task.TaskName}\" /DISABLE");
                if (changeCode != 0)
                    continue;
                var id = "Task:" + task.TaskName;
                ledger.RemoveAll(e => e.Id == id);
                ledger.Add(new AutostartEntry { Id = id, Name = ScheduledTaskCsv.CommandImage(task.TaskToRun) ?? "", Location = "Task Scheduler", Kind = "Task", ValueName = task.TaskName, DisabledByDualLcd = true, Family = command.Family ?? "" });
                changed.Add(task.TaskName);
            }
        }
        Autostart.Save(ledger);
        return VerbResult.Ok(changed.Count == 0 ? "NothingToChange" : "Disabled", new { changed });
    }
}

public sealed class RestoreVendorAutostartVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.RestoreVendorAutostart;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        var ledger = Autostart.Load();
        var keep = new List<AutostartEntry>();
        var restored = new List<string>();
        var schtasks = HelperContext.System32("schtasks.exe");
        foreach (var entry in ledger)
        {
            if (!entry.DisabledByDualLcd || command.Family != null && entry.Family != command.Family)
            {
                keep.Add(entry);
                continue;
            }
            try
            {
                if (entry.Kind == "Task")
                {
                    var (code, _) = context.Run(schtasks, $"/Change /TN \"{entry.ValueName}\" /ENABLE");
                    if (code != 0)
                    {
                        keep.Add(entry);
                        continue;
                    }
                }
                else
                {
                    using var root = Autostart.Base(entry.Hive, RegistryView.Registry64);
                    using var approved = root.CreateSubKey(Autostart.ApprovedKey(entry.Kind), true);
                    if (entry.Previous != null)
                        approved.SetValue(entry.ValueName, Convert.FromBase64String(entry.Previous), RegistryValueKind.Binary);
                    else
                        approved.SetValue(entry.ValueName, StartupApproved.Enabled(), RegistryValueKind.Binary);
                }
                restored.Add(entry.Name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or FormatException)
            {
                context.Info("Could not restore " + entry.Id + ": " + ex.Message);
                keep.Add(entry);
            }
        }
        Autostart.Save(keep);
        return VerbResult.Ok(restored.Count == 0 ? "NothingToRestore" : "Restored", new { restored });
    }
}
