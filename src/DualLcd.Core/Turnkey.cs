using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace DualLcd.Core;

public static class TrofeoDriver
{
    public const string InterfaceGuidText = "7E2A9C14-5B63-4F08-A1D7-6C8E0F3B24A9";
    public static readonly Guid InterfaceGuid = new(InterfaceGuidText);
    public const string SigningRoute = "SelfSignedBeta";
}

public enum CardKind
{
    Demo,
    Searching,
    NotFound,
    CandidateFound,
    Connecting,
    Reconnecting,
    CouldNotConnect,
    Connected,
    BusyOtherApp,
    BusyUnknown,
    NeedsDriver,
    Unsupported,
    Sleeping,
    HandedBack,
    NotUsed,
}

public enum IdentifyStyle
{
    Normal,
    FoundIt,
}

public sealed record DeskFacts(
    bool Demo,
    bool Hidden,
    PanelPhase Phase,
    HeldReason Hold,
    bool NeedsDriver,
    bool HasCandidate,
    int ParkedCycles,
    int CountdownSeconds,
    TimeSpan SinceStart,
    int ScanCount);

public sealed record ScreenCard(CardKind Kind, string Title, string Body, string? Primary);

public static class VendorNames
{
    public static string Friendly(string? process)
    {
        if (string.IsNullOrWhiteSpace(process))
            return "Another app";
        if (process.Contains("Jungle", StringComparison.OrdinalIgnoreCase) || process.Contains("SystemInfos", StringComparison.OrdinalIgnoreCase))
            return "Jungle Leopard";
        if (process.Contains("TRCC", StringComparison.OrdinalIgnoreCase) || process.Contains("Trofeo", StringComparison.OrdinalIgnoreCase))
            return "Trofeo";
        if (process.Contains("SignalRGB", StringComparison.OrdinalIgnoreCase))
            return "SignalRGB";
        return "Another app";
    }
}

public static class FriendlyText
{
    public static string Screen(ScreenFamily family) =>
        family == ScreenFamily.JungleLeopard ? "cooler screen" : "Trofeo screen";

    public static string Warning(string? engine) =>
        string.IsNullOrWhiteSpace(engine) ? "Something got in the way. We'll keep trying." : "Something got in the way. We'll keep trying.";
}

public static class ScreenCardPresenter
{
    public static ScreenCard Present(ScreenFamily family, string theme, DeskFacts facts)
    {
        var screen = FriendlyText.Screen(family);
        if (facts.Demo)
            return new(CardKind.Demo, "Demo Mode", "Showing a sample. Your screens aren't being used.", "Exit Demo Mode");
        if (facts.Hidden)
            return new(CardKind.NotUsed, "Not used", "", "Use This Screen");
        return facts.Phase switch
        {
            PanelPhase.Streaming or PanelPhase.Simulated => new(CardKind.Connected, "Connected", $"{screen} · {theme}", null),
            PanelPhase.Opening or PanelPhase.Handshake => new(CardKind.Connecting, "Connecting…", "", null),
            PanelPhase.Backoff => new(CardKind.Reconnecting, "Reconnecting…", $"Trying again in {facts.CountdownSeconds} s.", "Try Now"),
            PanelPhase.Failed when facts.ParkedCycles < 3 => new(CardKind.Reconnecting, "Reconnecting…", $"Trying again in {facts.CountdownSeconds} s.", "Try Now"),
            PanelPhase.Failed => new(CardKind.CouldNotConnect, $"Couldn't connect to your {screen}", "We'll keep trying in the background.", "Find My Screen"),
            PanelPhase.HeldByOtherApp when facts.Hold == HeldReason.Vendor => new(CardKind.BusyOtherApp, $"Another app is using your {screen}", "Close it so Dual LCD can show your picture.", "Close & Connect"),
            PanelPhase.HeldByOtherApp => new(CardKind.BusyUnknown, $"Another app is using your {screen}", "", "Try Again"),
            PanelPhase.Unsupported => new(CardKind.Unsupported, "This screen isn't supported yet", "", "Copy Support Info"),
            PanelPhase.Suspended => new(CardKind.Sleeping, "Paused while your PC sleeps", "", null),
            PanelPhase.Released => new(CardKind.HandedBack, "Shared with another app", "", "Take It Back"),
            _ => Missing(screen, facts),
        };
    }

    private static ScreenCard Missing(string screen, DeskFacts facts)
    {
        if (facts.NeedsDriver)
            return new(CardKind.NeedsDriver, $"Your {screen} needs a quick setup", "One click, then Windows asks for permission.", "Set Up Screen");
        if (facts.HasCandidate)
            return new(CardKind.CandidateFound, $"We found a screen that might be your {screen}", "", "Test & Connect");
        if (facts.SinceStart < TimeSpan.FromSeconds(8) || facts.ScanCount < 3)
            return new(CardKind.Searching, "Looking for your screen…", "This takes a few seconds.", null);
        return new(CardKind.NotFound, $"We can't see your {screen}", "Check that its USB cable is plugged in.", "Find My Screen");
    }
}

public sealed record ScreenCandidate(int Vid, int Pid, string? Port, string? Service, string Friendly, string Diagnosis, bool Supported);

public static class ScreenFinder
{
    public static ScreenCandidate Classify(int vid, int pid, string? port, string? service, int problem)
    {
        bool known = vid is 0x33C3 or 0x0416;
        bool blocked = pid == 0xF101 || vid is 0x1A86 or 0xA108;
        string friendly = (vid, pid) switch
        {
            (0x33C3, _) when pid != 0xF101 => "Cooler screen",
            (0x0416, 0x5302) => "Trofeo screen",
            (0x0416, 0x5408 or 0x5409) => "Trofeo screen",
            _ => "USB device",
        };
        string diagnosis = blocked
            ? "Not a screen Dual LCD supports"
            : problem == 28 ? "Needs a screen setup"
            : known ? "Ready to test"
            : "Shown only under other devices";
        return new(vid, pid, port, service, friendly, diagnosis, known && !blocked);
    }
}

public static class SupportSanitizer
{
    private static readonly System.Text.RegularExpressions.Regex InstancePath = new(
        @"(?<head>(?:USB|HID|FTDIBUS|USBSTOR|SWD|ROOT)\\[^\\\s]+\\)(?<tail>[^\s""',;)]+)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex SerialField = new(
        @"(?<head>\b(?:serial(?:\s*number)?|sn|instance(?:\s*id)?|instancehash)\s*[:=]\s*)(?<tail>[A-Za-z0-9&_#{}\-\.\\]{3,})",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static string Hash8(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes)[..8].ToLowerInvariant();
    }

    public static string Clean(string text, string? userName) => Clean(text, userName, null, null);

    /// <summary>
    /// Removes what identifies the person or the PC from a support text: the profile path,
    /// the user name, the computer name, and raw serial numbers or device instance ids
    /// (those are replaced by an 8-character hash so two reports can still be compared).
    /// </summary>
    public static string Clean(string text, string? userName, string? machineName, string? userProfile)
    {
        var cleaned = text;
        if (!string.IsNullOrWhiteSpace(userProfile))
            cleaned = cleaned.Replace(userProfile.TrimEnd('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        cleaned = InstancePath.Replace(cleaned, m => m.Groups["head"].Value + "#" + Hash8(m.Groups["tail"].Value));
        cleaned = SerialField.Replace(cleaned, m => m.Groups["head"].Value + "#" + Hash8(m.Groups["tail"].Value));
        if (!string.IsNullOrWhiteSpace(machineName))
            cleaned = Word(machineName).Replace(cleaned, "[this PC]");
        if (!string.IsNullOrWhiteSpace(userName))
            cleaned = Word(userName).Replace(cleaned, "%USERNAME%");
        return cleaned;
    }

    private static System.Text.RegularExpressions.Regex Word(string value) => new(
        @"(?<![A-Za-z0-9])" + System.Text.RegularExpressions.Regex.Escape(value) + @"(?![A-Za-z0-9])",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}

public enum HelperVerb
{
    SetupAll,
    InstallPawnio,
    RemovePawnio,
    StageVdd,
    InstallVdd,
    WriteVddSettings,
    RestartVdd,
    RestoreVddSettings,
    RemoveVdd,
    BindWinUsb,
    UnbindWinUsb,
    CloseVendor,
    DisableVendorAutostart,
    RestoreVendorAutostart,
    SetupVirtualDisplay,
    SelfTest,
}

public sealed record HelperCommand(HelperVerb Verb, int Vid, int Pid, string? Family, string? Include, int DisplayCount, string? LogPath = null, string? PipeName = null, string? Gpu = null);

public static class HelperProtocol
{
    public const int ExitOk = 0;
    public const int ExitReboot = 3010;
    public const int ExitBadArgs = 64;
    public const int ExitHash = 65;
    public const int ExitFailed = 1;
    public const int ExitDeclined = 1223;
    public const string PipePrefix = "DualLcd.Helper.";

    private static readonly string[] ValueFlags = ["--vid", "--pid", "--family", "--include", "--count", "--log", "--pipe", "--gpu"];

    public static readonly IReadOnlyDictionary<string, HelperVerb> Verbs = new Dictionary<string, HelperVerb>(StringComparer.Ordinal)
    {
        ["--setup-all"] = HelperVerb.SetupAll,
        ["--install-pawnio"] = HelperVerb.InstallPawnio,
        ["--remove-pawnio"] = HelperVerb.RemovePawnio,
        ["--stage-vdd"] = HelperVerb.StageVdd,
        ["--install-vdd"] = HelperVerb.InstallVdd,
        ["--write-vdd-settings"] = HelperVerb.WriteVddSettings,
        ["--restart-vdd"] = HelperVerb.RestartVdd,
        ["--restore-vdd-settings"] = HelperVerb.RestoreVddSettings,
        ["--remove-vdd"] = HelperVerb.RemoveVdd,
        ["--bind-winusb"] = HelperVerb.BindWinUsb,
        ["--unbind-winusb"] = HelperVerb.UnbindWinUsb,
        ["--close-vendor"] = HelperVerb.CloseVendor,
        ["--disable-vendor-autostart"] = HelperVerb.DisableVendorAutostart,
        ["--restore-vendor-autostart"] = HelperVerb.RestoreVendorAutostart,
        ["--setup-virtual-display"] = HelperVerb.SetupVirtualDisplay,
        ["--self-test"] = HelperVerb.SelfTest,
    };

    public static string Flag(HelperVerb verb) => Verbs.First(pair => pair.Value == verb).Key;

    /// <summary>
    /// Parses the helper command line. Values follow their flag (--vid 0416). Only --log may carry
    /// a path, and only a rooted Windows path to a .log or .txt file. Any other argument with a
    /// slash, a backslash or a URL is refused, so the helper never runs a caller-chosen file.
    /// </summary>
    public static bool TryParse(string[] args, out HelperCommand? command, out string error)
    {
        command = null;
        error = "";
        string? verbText = null;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (ValueFlags.Contains(arg))
            {
                if (i + 1 >= args.Length)
                {
                    error = arg + " needs a value.";
                    return false;
                }
                var value = args[++i];
                if (values.ContainsKey(arg))
                {
                    error = arg + " was given twice.";
                    return false;
                }
                if (arg != "--log" && LooksLikePath(value))
                {
                    error = "Paths and URLs are not accepted.";
                    return false;
                }
                values[arg] = value;
                continue;
            }
            if (arg == "--pipe-none")
                continue;
            if (Verbs.ContainsKey(arg))
            {
                if (verbText != null)
                {
                    error = "Only one step can run at a time.";
                    return false;
                }
                verbText = arg;
                continue;
            }
            error = LooksLikePath(arg) ? "Paths and URLs are not accepted." : arg.StartsWith("--", StringComparison.Ordinal) ? "Unknown verb." : "Unexpected argument.";
            return false;
        }
        if (verbText == null)
        {
            error = "Missing verb.";
            return false;
        }
        var parsed = Verbs[verbText];
        int vid = ReadHex(values, "--vid");
        int pid = ReadHex(values, "--pid");
        int count = 2;
        if (values.TryGetValue("--count", out var countText) && (!int.TryParse(countText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out count)))
        {
            error = "Display count must be a number.";
            return false;
        }
        values.TryGetValue("--family", out var family);
        values.TryGetValue("--include", out var include);
        values.TryGetValue("--log", out var log);
        values.TryGetValue("--pipe", out var pipe);
        values.TryGetValue("--gpu", out var gpu);
        if (gpu != null && !IsGpuName(gpu))
        {
            error = "That graphics card name was not understood.";
            return false;
        }
        if (log != null && !HelperLogPath.IsWellFormed(log))
        {
            error = "The log has to be a .log or .txt file with a full path.";
            return false;
        }
        if (pipe != null && !IsPipeName(pipe))
        {
            error = "Unknown progress pipe.";
            return false;
        }
        if (parsed is HelperVerb.BindWinUsb or HelperVerb.UnbindWinUsb)
        {
            if (vid != 0x0416 || pid is not (0x5408 or 0x5409))
            {
                error = "Only Trofeo 0416:5408 and 0416:5409 can use the screen driver.";
                return false;
            }
        }
        if (parsed is HelperVerb.CloseVendor or HelperVerb.DisableVendorAutostart && family is not ("jungle" or "trofeo"))
        {
            error = "Close needs a known screen family.";
            return false;
        }
        if (parsed == HelperVerb.RestoreVendorAutostart && family is not (null or "jungle" or "trofeo"))
        {
            error = "Unknown screen family.";
            return false;
        }
        if (count is < 1 or > 4)
        {
            error = "Display count must be 1 to 4.";
            return false;
        }
        if (include != null && !VendorLock.JungleProcesses.Concat(VendorLock.TrofeoProcesses).Concat(VendorLock.SharedProcesses).Contains(include, StringComparer.OrdinalIgnoreCase))
        {
            error = "That app is not on the close list.";
            return false;
        }
        command = new HelperCommand(parsed, vid, pid, family, include, count, log, pipe, gpu);
        return true;
    }

    public static bool IsGpuName(string name) =>
        name.Length is > 0 and <= 128
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '(' or ')' or '-' or '_' or '.' or '+' or '@' or ',' or '&');

    public static bool IsPipeName(string name) =>
        name.Length == PipePrefix.Length + 32
        && name.StartsWith(PipePrefix, StringComparison.Ordinal)
        && name[PipePrefix.Length..].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool LooksLikePath(string value) =>
        value.Contains("://", StringComparison.Ordinal) || value.Contains('\\') || value.Contains('/') || value.Contains("..", StringComparison.Ordinal);

    private static int ReadHex(Dictionary<string, string> values, string name) =>
        values.TryGetValue(name, out var text) && text.Length <= 4 && int.TryParse(text, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 0;

    /// <summary>Splits a command line the way Windows does for a simple argument list (quotes group words).</summary>
    public static string[] SplitCommandLine(string line)
    {
        var list = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        bool any = false;
        foreach (var c in line)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
                continue;
            }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any)
                    list.Add(current.ToString());
                current.Clear();
                any = false;
                continue;
            }
            current.Append(c);
            any = true;
        }
        if (any)
            list.Add(current.ToString());
        return list.ToArray();
    }

    public static string Step(string name, int index, int count) =>
        JsonSerializer.Serialize(new { step = name, index, count });

    public static string Info(string text) =>
        JsonSerializer.Serialize(new { info = text });

    public static string Done(string outcome, int win32 = 0, bool reboot = false) =>
        JsonSerializer.Serialize(new { done = true, outcome, win32, reboot });

    public static string Done(string outcome, int win32, bool reboot, object? detail) =>
        JsonSerializer.Serialize(new { done = true, outcome, win32, reboot, detail });

    public static string Failed(string friendly, string detail) =>
        JsonSerializer.Serialize(new { outcome = "Failed", friendly, detail });
}

public static class HelperLogPath
{
    public static bool IsWellFormed(string path)
    {
        if (path.Length is < 8 or > 240)
            return false;
        if (!(char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\'))
            return false;
        if (path.Contains("..", StringComparison.Ordinal) || path.Contains("://", StringComparison.Ordinal) || path.Contains('/'))
            return false;
        if (path.IndexOfAny(['<', '>', '"', '|', '?', '*', '\0']) >= 0 || path.IndexOf(':', 2) >= 0)
            return false;
        return path.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when the (already full) path sits inside one of the allowed folders.</summary>
    public static bool IsUnder(string path, IEnumerable<string?> roots)
    {
        if (!IsWellFormed(path))
            return false;
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            var folder = root.TrimEnd('\\') + "\\";
            if (path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}

public static class PrereqCatalog
{
    public const string PawnIoSha256 = "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032";
    public const string VddZipSha256 = "9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066";
    public const string TrofeoInfSigning = TrofeoDriver.SigningRoute;
}

public enum BackupKind
{
    Untouched,
    Original,
    NoOriginal,
    Error,
}

public static class BackupPlan
{
    public static BackupKind Decide(bool flagExists, bool settingsExist, bool backupExists, bool backupFailed)
    {
        if (flagExists)
            return BackupKind.Untouched;
        if (!settingsExist)
            return BackupKind.NoOriginal;
        if (backupFailed)
            return BackupKind.Error;
        _ = backupExists;
        return BackupKind.Original;
    }
}

public static class VddSettingsMerge
{
    public static string Merge(string existingXml, int monitorCount, string gpu, IEnumerable<XElement> resolutions)
    {
        var doc = XDocument.Parse(existingXml, LoadOptions.PreserveWhitespace);
        var root = doc.Root ?? throw new InvalidOperationException("Settings file has no root.");
        Set(root, "monitors", "count", monitorCount.ToString());
        Set(root, "gpu", "friendlyname", gpu);
        root.Element("resolutions")?.Remove();
        var resolutionsElement = new XElement("resolutions", resolutions);
        root.Add(resolutionsElement);
        var colour = root.Element("colour") ?? new XElement("colour");
        if (colour.Parent == null)
            root.Add(colour);
        SetLeaf(colour, "SDR10bit", "false");
        SetLeaf(colour, "HDRPlus", "false");
        foreach (var options in root.Elements("options").ToArray())
        {
            options.Element("HDRPlus")?.Remove();
            options.Element("SDR10bit")?.Remove();
        }
        return doc.ToString();
    }

    public static IEnumerable<XElement> AllModes()
    {
        foreach (var panel in PanelCatalog.All)
        {
            if (panel.Id == "trofeo-11.3")
            {
                foreach (var height in PanelCatalog.Trofeo113Heights)
                {
                    yield return Mode(1920, height);
                    yield return Mode(3840, height * 2);
                }
                continue;
            }
            yield return Mode(panel.VirtualMonitor.Width, panel.VirtualMonitor.Height);
            yield return Mode(panel.VirtualFallback.Width, panel.VirtualFallback.Height);
        }
    }

    private static XElement Mode(int width, int height) => new("resolution",
        new XElement("width", width),
        new XElement("height", height),
        new XElement("refresh_rate", 30));

    private static void Set(XElement root, string parent, string child, string value)
    {
        var node = root.Element(parent) ?? new XElement(parent);
        if (node.Parent == null)
            root.Add(node);
        SetLeaf(node, child, value);
    }

    private static void SetLeaf(XElement parent, string name, string value)
    {
        var leaf = parent.Element(name) ?? new XElement(name);
        if (leaf.Parent == null)
            parent.Add(leaf);
        leaf.Value = value;
    }
}

public sealed class AutostartEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Location { get; set; } = "";
    public bool DisabledByDualLcd { get; set; }
    /// <summary>Run, Run32, StartupFolder or Task.</summary>
    public string Kind { get; set; } = "";
    /// <summary>HKCU or HKLM for StartupApproved values; empty for tasks.</summary>
    public string Hive { get; set; } = "";
    /// <summary>The StartupApproved value name, or the task name.</summary>
    public string ValueName { get; set; } = "";
    /// <summary>The StartupApproved bytes before Dual LCD changed them (base64), or null when there were none.</summary>
    public string? Previous { get; set; }
    public string Family { get; set; } = "";
}

public static class AutostartLedger
{
    public static string Save(IEnumerable<AutostartEntry> entries) =>
        JsonSerializer.Serialize(entries);

    public static IReadOnlyList<AutostartEntry> Load(string json) =>
        JsonSerializer.Deserialize<List<AutostartEntry>>(json) ?? [];
}
