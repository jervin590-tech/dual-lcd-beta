namespace DualLcd.App;

public sealed class LaunchOptions
{
    public static LaunchOptions Current { get; set; } = new();
    public bool Simulate { get; init; }
    public bool Dev { get; init; }
    public bool RegisterStartup { get; init; }
    public bool UnregisterStartup { get; init; }

    public static LaunchOptions Parse(string[] args)
    {
        var env = Environment.GetEnvironmentVariable("DUALLCD_SIMULATE");
        return new LaunchOptions
        {
            Simulate = args.Contains("--simulate") || env == "1",
            Dev = args.Contains("--dev"),
            RegisterStartup = args.Contains("--register-startup"),
            UnregisterStartup = args.Contains("--unregister-startup"),
        };
    }
}
