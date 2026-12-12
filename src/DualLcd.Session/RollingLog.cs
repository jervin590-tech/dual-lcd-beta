namespace DualLcd.Session;

public sealed class RollingLog : IDisposable
{
    private readonly string _directory;
    private readonly int _maxFiles;
    private readonly int _maxBytes;
    private readonly object _gate = new();
    private StreamWriter? _writer;
    private long _length;
    private DateTime _flushed = DateTime.UtcNow;

    public RollingLog(string directory, int maxFiles = 5, int maxBytes = 5 * 1024 * 1024)
    {
        _directory = directory;
        _maxFiles = Math.Max(1, maxFiles);
        _maxBytes = Math.Max(1024, maxBytes);
        Directory.CreateDirectory(directory);
    }

    public string DirectoryPath => _directory;

    public void Write(string line)
    {
        lock (_gate)
        {
            var path = Path.Combine(_directory, "dual-lcd.log");
            var text = line.EndsWith('\n') ? line : line + Environment.NewLine;
            _writer ??= new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = false };
            _writer.Write(text);
            _length += text.Length;
            bool warning = line.Contains("warn", StringComparison.OrdinalIgnoreCase) || line.Contains("error", StringComparison.OrdinalIgnoreCase);
            if (warning || DateTime.UtcNow - _flushed >= TimeSpan.FromSeconds(5) || _length >= _maxBytes)
            {
                _writer.Flush();
                _flushed = DateTime.UtcNow;
            }
            if (_length < _maxBytes)
                return;
            _writer.Dispose();
            _writer = null;
            _length = 0;
            for (int i = _maxFiles - 1; i >= 1; i--)
            {
                var older = Path.Combine(_directory, $"dual-lcd.{i}.log");
                var newer = i == 1 ? path : Path.Combine(_directory, $"dual-lcd.{i - 1}.log");
                if (File.Exists(older))
                    File.Delete(older);
                if (File.Exists(newer) && newer != path)
                    File.Move(newer, older);
            }
            if (File.Exists(path))
            {
                var first = Path.Combine(_directory, "dual-lcd.1.log");
                if (File.Exists(first))
                    File.Delete(first);
                File.Move(path, first);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Flush();
            _writer?.Dispose();
            _writer = null;
        }
    }
}
