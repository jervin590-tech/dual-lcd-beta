using DualLcd.Core;

namespace DualLcd.Helper.Verbs;

/// <summary>Maps every <see cref="HelperVerb"/> to its one implementation. There is no fallthrough.</summary>
public static class VerbRegistry
{
    public static IReadOnlyDictionary<HelperVerb, IHelperVerb> Create()
    {
        IHelperVerb[] verbs =
        [
            new SetupAllVerb(),
            new InstallPawnioVerb(),
            new RemovePawnioVerb(),
            new StageVddVerb(),
            new InstallVddVerb(),
            new WriteVddSettingsVerb(),
            new RestartVddVerb(),
            new RestoreVddSettingsVerb(),
            new RemoveVddVerb(),
            new BindWinUsbVerb(),
            new UnbindWinUsbVerb(),
            new CloseVendorVerb(),
            new DisableVendorAutostartVerb(),
            new RestoreVendorAutostartVerb(),
            new SetupVirtualDisplayVerb(),
            new SelfTestVerb(),
        ];
        var map = new Dictionary<HelperVerb, IHelperVerb>();
        foreach (var verb in verbs)
            map.Add(verb.Verb, verb);
        return map;
    }

    /// <summary>Lists what is wrong with the table (missing verbs, shared implementations). Empty means complete.</summary>
    public static IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        var map = Create();
        foreach (var verb in Enum.GetValues<HelperVerb>())
        {
            if (!map.TryGetValue(verb, out var impl))
                problems.Add("missing " + verb);
            else if (impl.Verb != verb)
                problems.Add("mismatch " + verb);
        }
        var types = map.Values.Select(v => v.GetType()).ToArray();
        if (types.Distinct().Count() != types.Length)
            problems.Add("shared implementation");
        foreach (var flag in HelperProtocol.Verbs)
            if (!map.ContainsKey(flag.Value))
                problems.Add("unmapped flag " + flag.Key);
        return problems;
    }
}

/// <summary>The installer's single elevated step. Each part logs and the next one still runs if it fails.</summary>
public sealed class SetupAllVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.SetupAll;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        var pids = SafePresentPids(context);
        var steps = new List<(string Name, Func<VerbResult> Body)>
        {
            ("InstallPawnio", () => new InstallPawnioVerb().Run(context, command)),
            ("StageVdd", () => new StageVddVerb().Run(context, command)),
            ("InstallVdd", () => new InstallVddVerb().Run(context, command)),
            ("WriteVddSettings", () => new WriteVddSettingsVerb().Run(context, command)),
        };
        foreach (var pid in pids)
            steps.Add(($"BindWinUsb {pid:X4}", () => new BindWinUsbVerb().Run(context, command with { Vid = 0x0416, Pid = pid })));
        bool reboot = false;
        var failed = new List<string>();
        for (int i = 0; i < steps.Count; i++)
        {
            var (name, body) = steps[i];
            context.Step(name, i + 1, steps.Count);
            try
            {
                var result = body();
                context.Emit(HelperProtocol.Done(result.Outcome, result.Win32, result.Reboot, new { step = name, exit = result.ExitCode, result.Detail }));
                reboot |= result.Reboot;
                if (!result.Success)
                    failed.Add(name);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                context.Emit(HelperProtocol.Failed("A setup step stopped early.", name + ": " + ex.Message));
                failed.Add(name);
            }
        }
        if (failed.Count > 0)
            return new VerbResult(HelperProtocol.ExitFailed, "PartlyDone", reboot, 0, new { failed });
        return reboot ? VerbResult.RebootNeeded("Done") : VerbResult.Ok("Done");
    }

    private static IReadOnlyList<int> SafePresentPids(HelperContext context)
    {
        try
        {
            return TrofeoUsb.PresentPids();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            context.Info("Could not list USB screens: " + ex.Message);
            return [];
        }
    }
}

/// <summary>Checks the pure parts the installer relies on. Runs on any OS (no Windows calls).</summary>
public sealed class SelfTestVerb : IHelperVerb
{
    public HelperVerb Verb => HelperVerb.SelfTest;

    public VerbResult Run(HelperContext context, HelperCommand command)
    {
        var failures = Check();
        foreach (var failure in failures)
            Console.Error.WriteLine("self-test: " + failure);
        return failures.Count == 0 ? VerbResult.Ok("SelfTestOk") : new VerbResult(HelperProtocol.ExitHash, "SelfTestFailed", false, 0, failures);
    }

    public static IReadOnlyList<string> Check()
    {
        var failures = new List<string>(VerbRegistry.Problems());
        void Expect(bool ok, string what)
        {
            if (!ok)
                failures.Add(what);
        }
        Expect(!HelperProtocol.TryParse(["--bind-winusb", "--vid", "0416", "--pid", "5302"], out _, out _), "5302 must be refused");
        Expect(!HelperProtocol.TryParse(["--bind-winusb", "--vid", "1A86", "--pid", "7523"], out _, out _), "Non-Trofeo devices must be refused");
        Expect(HelperProtocol.TryParse(["--bind-winusb", "--vid", "0416", "--pid", "5408"], out _, out _), "5408 must be accepted");
        Expect(HelperProtocol.TryParse(["--bind-winusb", "--vid", "0416", "--pid", "5409"], out _, out _), "5409 must be accepted");
        Expect(!HelperProtocol.TryParse(["--setup-all", "C:\\Windows\\evil.exe"], out _, out _), "stray paths must be refused");
        Expect(HelperProtocol.TryParse(HelperProtocol.SplitCommandLine("--setup-all --pipe-none --log \"C:\\Program Files\\Dual LCD\\helper-setup.log\""), out var setup, out _)
            && setup!.LogPath == @"C:\Program Files\Dual LCD\helper-setup.log", "installer arguments must parse");
        Expect(HelperLogPath.IsUnder(@"C:\Program Files\Dual LCD\helper-setup.log", [@"C:\Program Files\Dual LCD"]), "log under app folder");
        Expect(!HelperLogPath.IsUnder(@"C:\Program Files Evil\x.log", [@"C:\Program Files"]), "sibling folder must not match");
        Expect(PrereqCatalog.PawnIoSha256.Length == 64 && PrereqCatalog.VddZipSha256.Length == 64, "payload hashes");
        Expect(PrereqCatalog.TrofeoInfSigning == "SelfSignedBeta", "signing route");
        Expect(PawnIoVersion.IsCurrent("2.2.0") && !PawnIoVersion.IsCurrent("2.1.9"), "PawnIO version rule");
        Expect(PnpUtilResult.Map(3010).Outcome == PnpOutcome.Reboot && PnpUtilResult.Map(5).Outcome == PnpOutcome.AccessDenied, "pnputil codes");
        Expect(StartupApproved.IsDisabled(StartupApproved.Disabled(DateTime.UtcNow)) && !StartupApproved.IsDisabled(StartupApproved.Enabled()), "StartupApproved bytes");
        Expect(!AppIdentity.Executable.Contains("USBLCD", StringComparison.OrdinalIgnoreCase)
            && !typeof(SelfTestVerb).Assembly.GetName().Name!.Contains("USBLCD", StringComparison.OrdinalIgnoreCase), "names must not contain the banned word");
        return failures;
    }
}
