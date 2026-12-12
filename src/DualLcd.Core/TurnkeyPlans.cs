using System.Globalization;
using System.Text;

namespace DualLcd.Core;

/// <summary>PawnIO version rule ported from the old installer: 2.2.0 or newer counts as installed.</summary>
public static class PawnIoVersion
{
    public const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";

    public static bool IsCurrent(string? displayVersion)
    {
        if (string.IsNullOrWhiteSpace(displayVersion))
            return false;
        var text = new string(displayVersion.Trim().TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
        if (!Version.TryParse(text.Contains('.') ? text : text + ".0", out var have))
            return false;
        var want = Version.Parse(AppIdentity.PawnIoMinimum);
        return Normalize(have) >= Normalize(want);
    }

    private static Version Normalize(Version v) => new(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));
}

public enum PnpOutcome
{
    Ok,
    Reboot,
    AccessDenied,
    Signature,
    NotFound,
    AlreadyThere,
    Failed,
}

public sealed record PnpResult(PnpOutcome Outcome, int Code, string Friendly);

/// <summary>Maps pnputil and setup exit codes to outcomes and plain words.</summary>
public static class PnpUtilResult
{
    public const int ErrorSuccessRebootRequired = 3010;
    public const int ErrorAccessDenied = 5;
    public const int ErrorNoMoreItems = 259;
    public const int ErrorNotFound = unchecked((int)0xE000020B);
    public const int CertUntrustedRoot = unchecked((int)0x800B0109);
    public const int TrustNoSignature = unchecked((int)0x800B0100);
    public const int TrustBadDigest = unchecked((int)0x80096010);
    public const int NoMatchingDevice = unchecked((int)0xE000020B);

    public static PnpResult Map(int code) => code switch
    {
        0 => new(PnpOutcome.Ok, code, "Done."),
        ErrorSuccessRebootRequired => new(PnpOutcome.Reboot, code, "Done. Restart your PC to finish."),
        ErrorAccessDenied => new(PnpOutcome.AccessDenied, code, "Windows did not give permission."),
        CertUntrustedRoot or TrustNoSignature or TrustBadDigest => new(PnpOutcome.Signature, code, "Windows did not accept the screen setup's signature."),
        ErrorNoMoreItems => new(PnpOutcome.AlreadyThere, code, "Nothing to change."),
        NoMatchingDevice => new(PnpOutcome.NotFound, code, "The screen is not plugged in."),
        _ => new(PnpOutcome.Failed, code, "Windows could not finish that step."),
    };

    public static bool IsSuccess(int code) => code is 0 or ErrorSuccessRebootRequired or ErrorNoMoreItems;
}

public sealed record PnpDriverPackage(string PublishedName, string OriginalName, string? Provider);

/// <summary>Parses <c>pnputil /enum-drivers</c> and <c>pnputil /add-driver</c> output.</summary>
public static class PnpUtilParser
{
    public static IReadOnlyList<PnpDriverPackage> Packages(string output)
    {
        var list = new List<PnpDriverPackage>();
        string? published = null;
        string? original = null;
        string? provider = null;
        void Flush()
        {
            if (published != null && original != null)
                list.Add(new PnpDriverPackage(published, original, provider));
            published = original = provider = null;
        }
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                Flush();
                continue;
            }
            int colon = line.IndexOf(':');
            if (colon <= 0)
                continue;
            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (key.Equals("Published Name", StringComparison.OrdinalIgnoreCase))
            {
                Flush();
                published = value;
            }
            else if (key.Equals("Original Name", StringComparison.OrdinalIgnoreCase))
                original = value;
            else if (key.Equals("Provider Name", StringComparison.OrdinalIgnoreCase))
                provider = value;
        }
        Flush();
        return list;
    }

    public static string? PublishedNameFor(string output, string originalName) =>
        Packages(output).FirstOrDefault(p => p.OriginalName.Equals(originalName, StringComparison.OrdinalIgnoreCase))?.PublishedName;

    public static IReadOnlyList<string> PublishedNamesFor(string output, string originalName) =>
        Packages(output).Where(p => p.OriginalName.Equals(originalName, StringComparison.OrdinalIgnoreCase)).Select(p => p.PublishedName).ToArray();

    /// <summary>Reads "Driver package added successfully. Published Name: oem12.inf" from /add-driver.</summary>
    public static string? AddedPublishedName(string output)
    {
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            int at = line.IndexOf("Published Name:", StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
                return line[(at + "Published Name:".Length)..].Trim();
        }
        return null;
    }

    public static bool IsOemInf(string? name) =>
        name != null
        && name.StartsWith("oem", StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)
        && name.Length is > 7 and < 16
        && name[3..^4].All(char.IsAsciiDigit);
}

/// <summary>
/// Task Manager's Startup switch lives under Explorer\StartupApproved. A 12-byte value whose first
/// byte is 0x02 (or 0x06) is enabled; 0x03 (or 0x07) is disabled; the last 8 bytes are a FILETIME.
/// </summary>
public static class StartupApproved
{
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    public const string Run32Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
    public const string StartupFolderKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    public static byte[] Disabled(DateTime utc)
    {
        var bytes = new byte[12];
        bytes[0] = 0x03;
        BitConverter.GetBytes(utc.ToFileTimeUtc()).CopyTo(bytes, 4);
        return bytes;
    }

    public static byte[] Enabled() => [0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    public static bool IsDisabled(byte[]? value) => value is { Length: >= 1 } && (value[0] & 0x01) == 0x01;
}

public sealed record ScheduledTaskRow(string TaskName, string TaskToRun, string Status);

/// <summary>Reads <c>schtasks /Query /FO CSV /V</c>.</summary>
public static class ScheduledTaskCsv
{
    public static IReadOnlyList<ScheduledTaskRow> Parse(string csv)
    {
        var rows = new List<ScheduledTaskRow>();
        int nameAt = -1, runAt = -1, statusAt = -1;
        foreach (var raw in csv.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
                continue;
            var cells = Cells(line);
            int header = cells.FindIndex(c => c.Equals("TaskName", StringComparison.OrdinalIgnoreCase));
            if (header >= 0)
            {
                nameAt = header;
                runAt = cells.FindIndex(c => c.Equals("Task To Run", StringComparison.OrdinalIgnoreCase));
                statusAt = cells.FindIndex(c => c.Equals("Scheduled Task State", StringComparison.OrdinalIgnoreCase));
                if (statusAt < 0)
                    statusAt = cells.FindIndex(c => c.Equals("Status", StringComparison.OrdinalIgnoreCase));
                continue;
            }
            if (nameAt < 0 || runAt < 0 || cells.Count <= Math.Max(nameAt, runAt))
                continue;
            rows.Add(new ScheduledTaskRow(cells[nameAt], cells[runAt], statusAt >= 0 && statusAt < cells.Count ? cells[statusAt] : ""));
        }
        return rows;
    }

    public static IReadOnlyList<ScheduledTaskRow> Matching(string csv, IEnumerable<string> imageNames)
    {
        var names = imageNames.ToArray();
        return Parse(csv)
            .Where(row => names.Any(n => ImageMatches(row.TaskToRun, n)))
            .GroupBy(row => row.TaskName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToArray();
    }

    /// <summary>Exact image-name match on the command's file name (without .exe), never a substring.</summary>
    public static bool ImageMatches(string command, string imageName)
    {
        var exe = CommandImage(command);
        return exe != null && exe.Equals(imageName, StringComparison.OrdinalIgnoreCase);
    }

    public static string? CommandImage(string command)
    {
        var text = command.Trim();
        if (text.Length == 0)
            return null;
        string path;
        if (text[0] == '"')
        {
            int close = text.IndexOf('"', 1);
            path = close > 1 ? text[1..close] : text.Trim('"');
        }
        else
        {
            int exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            path = exe > 0 ? text[..(exe + 4)] : text.Split(' ')[0];
        }
        int slash = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
        var file = slash >= 0 ? path[(slash + 1)..] : path;
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
    }

    private static List<string> Cells(string line)
    {
        var cells = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                    quoted = !quoted;
                continue;
            }
            if (c == ',' && !quoted)
            {
                cells.Add(current.ToString());
                current.Clear();
                continue;
            }
            current.Append(c);
        }
        cells.Add(current.ToString());
        return cells;
    }
}

/// <summary>Finds Wallpaper Engine (Steam app 431960) from Steam's library list.</summary>
public static class SteamLibrary
{
    public const int WallpaperEngineAppId = 431960;
    public const string WallpaperEngineUri = "steam://rungameid/431960";
    public static readonly string[] WallpaperEngineProcesses = ["wallpaper64", "wallpaper32"];

    public static IReadOnlyList<string> Paths(string libraryFoldersVdf)
    {
        var list = new List<string>();
        foreach (var raw in libraryFoldersVdf.Split('\n'))
        {
            var tokens = Quoted(raw);
            if (tokens.Count == 2 && tokens[0].Equals("path", StringComparison.OrdinalIgnoreCase))
                list.Add(tokens[1].Replace(@"\\", @"\"));
            else if (tokens.Count == 2 && int.TryParse(tokens[0], out _) && (tokens[1].Contains(":\\") || tokens[1].StartsWith('/')))
                list.Add(tokens[1].Replace(@"\\", @"\"));
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string ManifestName => $"appmanifest_{WallpaperEngineAppId}.acf";

    private static List<string> Quoted(string line)
    {
        var tokens = new List<string>();
        int i = 0;
        while (i < line.Length)
        {
            int open = line.IndexOf('"', i);
            if (open < 0)
                break;
            var sb = new StringBuilder();
            int j = open + 1;
            while (j < line.Length && line[j] != '"')
            {
                if (line[j] == '\\' && j + 1 < line.Length)
                {
                    sb.Append(line[j]).Append(line[j + 1]);
                    j += 2;
                    continue;
                }
                sb.Append(line[j]);
                j++;
            }
            tokens.Add(sb.ToString());
            i = j + 1;
        }
        return tokens;
    }
}

public sealed record SerialStep(int Baud, bool Dtr, bool Rts)
{
    public string Profile => $"{Baud.ToString(CultureInfo.InvariantCulture)}:{(Dtr ? 1 : 0)}:{(Rts ? 1 : 0)}";
}

/// <summary>The Find My Screen probe order for an unlisted 33C3 cooler screen, 1.5 s each.</summary>
public static class SerialLadder
{
    public static readonly TimeSpan StepTime = TimeSpan.FromMilliseconds(1500);
    public static readonly SerialStep Default = new(2_000_000, true, false);

    public static readonly IReadOnlyList<SerialStep> Steps =
    [
        new(2_000_000, true, false),
        new(115_200, true, true),
        new(2_000_000, true, true),
    ];

    /// <summary>Reads a saved profile ("2000000:1:0", or a bare "2000000" from older saves).</summary>
    public static SerialStep Parse(string? profile)
    {
        if (string.IsNullOrWhiteSpace(profile))
            return Default;
        var parts = profile.Split(':');
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var baud) || baud is < 9600 or > 4_000_000)
            return Default;
        bool dtr = parts.Length < 2 || parts[1] != "0";
        bool rts = parts.Length >= 3 && parts[2] == "1";
        return new SerialStep(baud, dtr, rts);
    }
}

/// <summary>The Trofeo screen driver is only for the bulk 9.16"/11.3" models (0416:5408 / 0416:5409).</summary>
public static class TrofeoDriverGate
{
    public static bool Eligible(ScreenFamily family, UsbId usb) =>
        family == ScreenFamily.Trofeo && usb.Vid == 0x0416 && usb.Pid is 0x5408 or 0x5409;
}

/// <summary>Every sentence a fix card or the Find My Screen sheet can show on the main surface.</summary>
public static class FixCardTexts
{
    public const string CloseOffer = "Close it so Dual LCD can show your picture.";
    public const string CloseWorking = "Closing the other app…";
    public const string CloseStillOpen = "It's still open. Close it completely?";
    public const string ClosePermission = "It needs permission to close. Windows will ask once.";
    public const string CloseForceButton = "Close It Completely";
    public const string CloseAutostart = "Don't start it with Windows";
    public const string Connecting = "Connecting to your screen…";
    public const string ConnectingIn = "Connecting in {0} s…";
    public const string AllSet = "All set!";
    public const string NothingChanged = "Nothing changed.";
    public const string DidNotWork = "That didn't work. We'll keep trying in the background.";
    public const string AskPermission = "Windows will ask for permission.";
    public const string DriverOffer = "One click, then Windows asks for permission.";
    public const string DriverInstalling = "Installing the screen setup…";
    public const string DriverVerifying = "Checking your screen…";
    public const string DriverConnected = "Connected!";
    public const string RestartToFinish = "Restart your PC to finish.";
    public const string VirtualOffer = "Make two extra screens for Wallpaper Engine.";
    public const string VirtualWorking = "Setting up the virtual screens…";
    public const string VirtualArranging = "Placing the virtual screens out of your way…";
    public const string VirtualReady = "Virtual screens are ready.";
    public const string WeOpen = "Open Wallpaper Engine";
    public const string WeNotInstalled = "Wallpaper Engine isn't installed. Get it from Steam, then come back.";
    public const string WeStep1 = "Virtual screen ready";
    public const string WeStep2 = "Wallpaper Engine is open";
    public const string WeStep3 = "Picture is moving on the screen";
    public const string FinderTitle = "Find My Screen";
    public const string FinderScanning = "Looking at everything plugged into USB…";
    public const string FinderNothing = "We didn't find a screen.";
    public const string FinderTest = "Test & Connect";
    public const string FinderTesting = "Testing… watch your screen.";
    public const string FinderFoundIt = "Found it! Do you see \"Found it!\" on the screen?";
    public const string FinderSave = "Yes, Save This Screen";
    public const string FinderNotThis = "No, Try Another";
    public const string FinderSaved = "Saved. Dual LCD will use this screen from now on.";
    public const string FinderNoAnswer = "That device didn't answer like a screen.";
    public const string FinderBusy = "Another app is using that screen. Close it and try again.";
    public const string FinderTechnical = "Show technical details";
    public const string CableCheck1 = "Plug the screen's cable straight into the PC, not a hub.";
    public const string CableCheck2 = "Try a different USB socket on the back of the PC.";
    public const string CableCheck3 = "Unplug the screen for 10 seconds, then plug it back in.";
    public const string CopySupport = "Copy Support Info";
    public const string Copied = "Copied ✓";
    public const string Saved = "Saved ✓";
    public const string NotSaved = "Couldn't save your changes";
    public const string DemoBanner = "Demo Mode: showing a sample. Your screens aren't being used.";
    public const string DemoExit = "Exit Demo & Scan for Screens";
    public const string DemoSawScreens = "A screen is plugged in. Leave Demo Mode to use it.";

    public static IEnumerable<string> All() =>
        typeof(FixCardTexts).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!);
}
