using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using DualLcd.Core;

namespace DualLcd.Helper.Verbs;

public sealed record VerbResult(int ExitCode, string Outcome, bool Reboot = false, int Win32 = 0, object? Detail = null)
{
    public static VerbResult Ok(string outcome = "Succeeded", object? detail = null) => new(HelperProtocol.ExitOk, outcome, false, 0, detail);
    public static VerbResult RebootNeeded(string outcome = "Succeeded", object? detail = null) => new(HelperProtocol.ExitReboot, outcome, true, 0, detail);
    public static VerbResult Fail(string outcome, int win32 = 0, object? detail = null) => new(HelperProtocol.ExitFailed, outcome, false, win32, detail);
    public static VerbResult HashMismatch(string file) => new(HelperProtocol.ExitHash, "HashMismatch", false, 0, new { file });
    public bool Success => ExitCode is HelperProtocol.ExitOk or HelperProtocol.ExitReboot;

    public static VerbResult FromPnp(int code, string step, object? detail = null)
    {
        var mapped = PnpUtilResult.Map(code);
        return mapped.Outcome switch
        {
            PnpOutcome.Ok or PnpOutcome.AlreadyThere => Ok(step, detail),
            PnpOutcome.Reboot => RebootNeeded(step, detail),
            _ => Fail(mapped.Friendly, code, detail),
        };
    }
}

/// <summary>One helper verb. Every <see cref="HelperVerb"/> has exactly one implementation (see <see cref="VerbRegistry"/>).</summary>
public interface IHelperVerb
{
    HelperVerb Verb { get; }
    VerbResult Run(HelperContext context, HelperCommand command);
}

/// <summary>Where the helper writes: stdout, the app's progress pipe, %ProgramData%\DualLcd\helper.log and an optional --log file.</summary>
public sealed class HelperContext : IDisposable
{
    private readonly object _gate = new();
    private StreamWriter? _extra;
    private NamedPipeClientStream? _pipe;
    private StreamWriter? _pipeWriter;

    public HelperContext(string appFolder)
    {
        AppFolder = appFolder;
    }

    public string AppFolder { get; }
    public string Payloads => Path.Combine(AppFolder, "payloads");
    public static string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DualLcd");
    public static string HelperLog => Path.Combine(DataFolder, "helper.log");
    public static string VddFolder => Path.GetDirectoryName(AppIdentity.SettingsXml)!;
    public static string System32(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    public void OpenExtraLog(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _extra = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
    }

    public void ConnectPipe(string name)
    {
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.None);
        pipe.Connect(5000);
        _pipe = pipe;
        _pipeWriter = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
    }

    public void Emit(string json)
    {
        lock (_gate)
        {
            Console.WriteLine(json);
            try
            {
                _pipeWriter?.WriteLine(json);
            }
            catch (IOException)
            {
                _pipeWriter = null;
            }
            var stamped = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss ") + json;
            try
            {
                Directory.CreateDirectory(DataFolder);
                File.AppendAllText(HelperLog, stamped + Environment.NewLine, new UTF8Encoding(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            try
            {
                _extra?.WriteLine(stamped);
            }
            catch (IOException)
            {
            }
        }
    }

    public void Step(string name, int index, int count) => Emit(HelperProtocol.Step(name, index, count));
    public void Info(string text) => Emit(HelperProtocol.Info(text));

    /// <summary>Runs a Windows tool by full path with no window and returns its exit code and output.</summary>
    public (int Code, string Output) Run(string file, string arguments, int timeoutMs = 180_000)
    {
        var start = new ProcessStartInfo(file, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start " + Path.GetFileName(file));
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit(timeoutMs))
        {
            try { process.Kill(true); } catch (InvalidOperationException) { }
            Info($"{Path.GetFileName(file)} timed out");
            return (unchecked((int)0x800705B4), output.ToString());
        }
        process.WaitForExit();
        Info($"{Path.GetFileName(file)} {arguments} -> {process.ExitCode}");
        return (process.ExitCode, output.ToString());
    }

    public (int Code, string Output) PnpUtil(string arguments) => Run(System32("pnputil.exe"), arguments);

    public void Dispose()
    {
        _pipeWriter?.Dispose();
        _pipe?.Dispose();
        _extra?.Dispose();
    }
}

/// <summary>%ProgramData%\DualLcd\install.json: what Dual LCD itself created, so uninstall removes only that.</summary>
public sealed class InstallState
{
    public bool VddCreatedByDualLcd { get; set; }
    public string? VddInstanceId { get; set; }
    public List<string> VddPublishedInfs { get; set; } = [];
    public List<string> TrofeoPublishedInfs { get; set; } = [];
    public List<int> TrofeoBoundPids { get; set; } = [];
    public string? CertThumbprint { get; set; }
    public bool PawnIoInstalledByDualLcd { get; set; }

    public static string FilePath => Path.Combine(HelperContext.DataFolder, "install.json");

    public static InstallState Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<InstallState>(File.ReadAllText(FilePath)) ?? new InstallState();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return new InstallState();
    }

    public void Save()
    {
        Directory.CreateDirectory(HelperContext.DataFolder);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, FilePath, true);
    }
}

public static class FileHash
{
    public static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static bool Matches(string path, string expected) =>
        File.Exists(path) && string.Equals(Sha256(path), expected, StringComparison.OrdinalIgnoreCase);
}
