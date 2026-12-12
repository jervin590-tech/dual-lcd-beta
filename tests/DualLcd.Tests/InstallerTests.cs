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
        Assert.Contains("Name: \"app\"", iss);
        Assert.Contains("Name: \"pawnio\"", iss);
        Assert.Contains("Name: \"vdd\"", iss);
        Assert.Contains("Name: \"zadig\"", iss);
        Assert.Contains("Local\\DualLcd.Instance", iss);
        Assert.Contains("#define MyAppExe \"DualLcd.exe\"", iss);
        Assert.Contains("0416:5408", iss);
        Assert.Contains("0416:5302", iss);
        Assert.Contains("33C3", iss);
        Assert.Contains("1920x440", iss);
        Assert.Contains("1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032", iss);
        Assert.Contains("875b905fdc1b4b589f99bf96cdfa31cb3b813e7755738645326cee80e275f1cc", iss);
        Assert.Contains("4ecaa95df3da3621486a043aef8b3050b8bafe7c901402871e816229ef82039b", iss);
        Assert.Contains("does not install WinRing0", iss);
        Assert.DoesNotContain("Name: \"ffmpeg\"", iss, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Name: \"winring0\"", iss, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("USBLCD.exe", iss, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Name: \"startup\"", iss);
        Assert.Contains("-install -silent", iss);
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
