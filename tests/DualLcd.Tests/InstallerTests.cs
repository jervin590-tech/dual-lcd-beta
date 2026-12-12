using DualLcd.Core;

namespace DualLcd.Tests;

public class InstallerTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "DualLcd.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void Installer_menu_lists_the_required_components_and_not_ffmpeg_or_winring0()
    {
        var iss = File.ReadAllText(Path.Combine(RepoRoot(), "installer", "DualLcd.iss"));
        Assert.Contains("PrivilegesRequired=admin", iss);
        Assert.Contains("{autopf}", iss);
        Assert.Contains("--setup-all", iss);
        Assert.Contains("Local\\DualLcd.Instance", iss);
        Assert.Contains("#define MyAppExe \"DualLcd.exe\"", iss);
        Assert.Contains("1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032", iss, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("9238068C6288E05445381E7BFB111D71E1A554D44F5F9293D5156D181C83C066", iss, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(PrereqCatalog.PawnIoSha256, iss, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(PrereqCatalog.VddZipSha256, iss, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("WinRing0 is never", iss);
        Assert.DoesNotContain("Name: \"ffmpeg\"", iss, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Name: \"winring0\"", iss, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Name: \"zadig\"", iss, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("USBLCD.exe", iss, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Name: \"startup\"", iss);
        Assert.Contains("Flags: checkedonce", iss);
        Assert.Contains("MB_DEFBUTTON2", iss);
        Assert.Contains("--remove-pawnio", iss);
    }

    [Fact]
    public void Installer_script_blocks_are_balanced()
    {
        var iss = File.ReadAllText(Path.Combine(RepoRoot(), "installer", "DualLcd.iss"));
        var options = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
        var begin = System.Text.RegularExpressions.Regex.Matches(iss, @"\bbegin\b", options).Count;
        var end = System.Text.RegularExpressions.Regex.Matches(iss, @"\bend\b", options).Count;
        var tries = System.Text.RegularExpressions.Regex.Matches(iss, @"\btry\b", options).Count;
        Assert.Equal(begin + tries, end);
        Assert.True(begin >= 8);
    }
}
