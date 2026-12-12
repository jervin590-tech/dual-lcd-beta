using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using DualLcd.Core;

namespace DualLcd.Protocols;

public interface IByteLink
{
    void Write(ReadOnlySpan<byte> data);
    int Read(Span<byte> buffer);
    void DiscardInput();
}

public sealed class ScriptedLink : IByteLink
{
    private readonly Queue<byte> _input = new();
    public List<byte[]> Writes { get; } = [];
    public Func<byte[], byte[]?>? OnWrite { get; set; }

    public void Write(ReadOnlySpan<byte> data)
    {
        var copy = data.ToArray();
        Writes.Add(copy);
        var reply = OnWrite?.Invoke(copy);
        if (reply == null)
            return;
        foreach (var b in reply)
            _input.Enqueue(b);
    }

    public int Read(Span<byte> buffer)
    {
        int n = Math.Min(buffer.Length, _input.Count);
        for (int i = 0; i < n; i++)
            buffer[i] = _input.Dequeue();
        return n;
    }

    public void DiscardInput() => _input.Clear();

    public void Push(ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
            _input.Enqueue(b);
    }
}

public sealed class SleepPacer : IPacer
{
    private readonly List<TimeSpan> _waits = [];
    public IReadOnlyList<TimeSpan> Waits => _waits;
    public void Wait(TimeSpan delay)
    {
        if (delay > TimeSpan.Zero)
            Thread.Sleep(delay);
        _waits.Add(delay);
    }
}

public interface IPacer
{
    IReadOnlyList<TimeSpan> Waits { get; }
    void Wait(TimeSpan delay);
}

public sealed class ImmediatePacer : IPacer
{
    public static readonly ImmediatePacer Instance = new();
    public IReadOnlyList<TimeSpan> Waits { get; } = [];
    public void Wait(TimeSpan delay) { }
}

public sealed class RecordingPacer : IPacer
{
    private readonly List<TimeSpan> _waits = [];
    private readonly Action<TimeSpan>? _onWait;
    public RecordingPacer(Action<TimeSpan>? onWait = null) => _onWait = onWait;
    public IReadOnlyList<TimeSpan> Waits => _waits;
    public void Wait(TimeSpan delay)
    {
        _waits.Add(delay);
        _onWait?.Invoke(delay);
    }
}

public sealed class ProtocolException : Exception
{
    public ProtocolException(string message) : base(message) { }
}
