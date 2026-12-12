namespace DualLcd.Core;

public enum ConflictAction
{
    ReleaseDevice,
    AskToClose,
    Retry,
    Ignore,
    DisableVendorAutostart,
}

public sealed record VendorWarning(ScreenFamily Family, string ProcessName, string Message);

public sealed record ConflictNotice(
    ScreenFamily Family,
    string ProcessName,
    string Message,
    IReadOnlyList<ConflictAction> Actions);

/// <summary>
/// Detects programs that can hold a panel. This app never kills them.
/// Release device closes our handle. Ask to close is a WM_CLOSE, not a kill.
/// </summary>
public static class VendorLock
{
    public static readonly string[] JungleProcesses =
    [
        "Jungle Leopard Display",
        "SystemInfos",
        "JungleLeopardDisplayManager",
    ];

    public static readonly string[] TrofeoProcesses =
    [
        "TRCC",
        "USBLCD",
        "USBLCDNEW",
        "TRCCLCDAPP",
        "TRCCService",
        "TrofeoLCD",
    ];

    public static readonly string[] SharedProcesses =
    [
        "SignalRGB",
        "Libre Panel",
        "libre-panel",
        "InfoPanel",
    ];

    public static VendorWarning? Detect(ScreenFamily family, IEnumerable<string> processNames, bool openDenied)
    {
        var hit = Find(family, processNames, includeShared: openDenied);
        if (hit is null && !openDenied)
            return null;

        var who = hit ?? "another program";
        var message = family == ScreenFamily.JungleLeopard
            ? $"{who} is using the Jungle Leopard screen. Close it from its own tray, or press Release device if Dual LCD still holds the COM port. Dual LCD will not kill it without your OK."
            : $"{who} is using the Trofeo. Close it from its own tray, or press Release device if Dual LCD still holds the USB device. Dual LCD will not kill it without your OK.";

        if (hit is null)
        {
            message = family == ScreenFamily.JungleLeopard
                ? "The PF 360 COM port is busy (access denied or sharing violation). Another program has the handle."
                : "The Trofeo USB device is busy (access denied or device busy). Another program has the handle.";
        }

        return new VendorWarning(family, hit ?? "(access denied)", message);
    }

    public static ConflictNotice Notice(VendorWarning warning) => new(
        warning.Family,
        warning.ProcessName,
        warning.Message,
        [
            ConflictAction.ReleaseDevice,
            ConflictAction.AskToClose,
            ConflictAction.Retry,
            ConflictAction.Ignore,
            ConflictAction.DisableVendorAutostart,
        ]);

    public static string? Find(ScreenFamily family, IEnumerable<string> processNames, bool includeShared = false)
    {
        var needles = family == ScreenFamily.JungleLeopard
            ? JungleProcesses.AsEnumerable()
            : TrofeoProcesses.AsEnumerable();
        if (includeShared)
            needles = needles.Concat(SharedProcesses);
        foreach (var name in processNames)
        {
            foreach (var needle in needles)
            {
                if (string.Equals(name, needle, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileNameWithoutExtension(name), needle, StringComparison.OrdinalIgnoreCase))
                    return name;
            }
        }
        return null;
    }

    public static bool IsSharingViolation(Exception ex)
    {
        var text = ex.ToString();
        return ex is UnauthorizedAccessException
            || text.Contains("denied", StringComparison.OrdinalIgnoreCase)
            || text.Contains("sharing violation", StringComparison.OrdinalIgnoreCase)
            || text.Contains("being used", StringComparison.OrdinalIgnoreCase)
            || text.Contains("LIBUSB_ERROR_ACCESS", StringComparison.OrdinalIgnoreCase)
            || text.Contains("LIBUSB_ERROR_BUSY", StringComparison.OrdinalIgnoreCase)
            || text.Contains("in use", StringComparison.OrdinalIgnoreCase);
    }
}
