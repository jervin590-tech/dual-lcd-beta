namespace DualLcd.App;

public static class CrashLog
{
    public static string DirectoryPath { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DualLcd", "logs");

    public static void Write(string text)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var path = Path.Combine(DirectoryPath, "crash-" + DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss") + ".txt");
            File.WriteAllText(path, text);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
